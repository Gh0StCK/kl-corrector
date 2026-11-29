using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LanguageSwitcher.Updates;

internal enum UpdateCheckStatus { Unavailable, Current, Available }

internal readonly record struct UpdateDownload(long ManifestId, long InstallerId, int InstallerBytes);
internal readonly record struct UpdateCheckResult(UpdateCheckStatus Status, string? Version = null,
    Uri? ReleasePage = null, UpdateDownload? Download = null);

internal sealed partial class UpdateCheckService(HttpClient client, string? trustedPublicKey = null)
{
    private const string ReleasesEndpoint = "https://api.github.com/repos/Gh0StCK/kl-corrector/releases?per_page=30";
    private const string AssetEndpoint = "https://api.github.com/repos/Gh0StCK/kl-corrector/releases/assets/";
    private const string ReleasePagePrefix = "https://github.com/Gh0StCK/kl-corrector/releases/tag/";
    private const string ManifestName = "KL-Corrector-update.json";
    private const int MaxInstallerBytes = 128 * 1024 * 1024;
    private const int MaxManifestBytes = 16 * 1024;

    internal static UpdateCheckService Default { get; } = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    }, typeof(UpdateCheckService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == "KLUpdatePublicKey")?.Value);

    internal bool CanInstall(UpdateCheckResult result) => !string.IsNullOrWhiteSpace(trustedPublicKey) &&
        result is { Status: UpdateCheckStatus.Available, Version: not null, Download: not null };

    internal async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        if (!TryParseVersion(currentVersion, out var installed)) return default;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesEndpoint);
            request.Headers.UserAgent.ParseAdd("KL-Corrector");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return default;
            using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var releases = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ReadUpdate(releases.RootElement, installed);
        }
        catch (HttpRequestException) { return default; }
        catch (JsonException) { return default; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return default; }
    }

    internal async Task<VerifiedUpdateInstaller?> DownloadAsync(UpdateCheckResult release, CancellationToken cancellationToken)
    {
        if (!CanInstall(release) || release.Download is not { } asset || asset.ManifestId <= 0 || asset.InstallerId <= 0 ||
            asset.InstallerBytes is <= 0 or > MaxInstallerBytes || !TryParseVersion(release.Version!, out _)) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        FileStream? staging = null;
        try
        {
            using var metadata = await GetAssetAsync(asset.ManifestId, token).ConfigureAwait(false);
            if (metadata is null) return null;
            using var metadataStream = await metadata.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            if (await CopyBoundedAsync(metadataStream, buffer, MaxManifestBytes, token).ConfigureAwait(false) < 0) return null;
            var digest = VerifyManifest(buffer.ToArray(), release.Version!, asset.InstallerBytes);
            if (digest is null) return null;

            using var installer = await GetAssetAsync(asset.InstallerId, token).ConfigureAwait(false);
            if (installer is null || installer.Content.Headers.ContentLength is long length && length != asset.InstallerBytes)
                return null;
            using var installerStream = await installer.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var path = Path.Combine(Path.GetTempPath(), $"KL-Corrector-update-{Guid.NewGuid():N}.part");
            staging = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            if (await CopyBoundedAsync(installerStream, staging, asset.InstallerBytes, token).ConfigureAwait(false) != asset.InstallerBytes)
                return null;
            staging.Position = 0;
            var downloadedDigest = await SHA256.HashDataAsync(staging, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(digest, downloadedDigest)) return null;
            token.ThrowIfCancellationRequested();
            var staged = new VerifiedUpdateInstaller(staging, digest);
            staging = null;
            return staged;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or
            JsonException or FormatException or CryptographicException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        finally { staging?.Dispose(); }
    }

    private byte[]? VerifyManifest(byte[] bytes, string version, int installerBytes)
    {
        var manifest = JsonSerializer.Deserialize<SignedManifest>(bytes);
        if (manifest?.Payload is not { Length: > 0 } payload || manifest.Signature is not { Length: > 0 } signature)
            return null;
        var key = Convert.FromBase64String(trustedPublicKey!);
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(key, out var bytesRead);
        if (bytesRead != key.Length || rsa.KeySize < 3072 ||
            !rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return null;

        var package = JsonSerializer.Deserialize<ManifestPayload>(payload);
        return package?.Version == version && package.Installer == InstallerName(version) && package.Size == installerBytes &&
            package.Sha256 is { Length: 64 } hash ? Convert.FromHexString(hash) : null;
    }

    private async Task<HttpResponseMessage?> GetAssetAsync(long id, CancellationToken cancellationToken)
    {
        var uri = new Uri(AssetEndpoint + id.ToString(CultureInfo.InvariantCulture));
        for (var redirect = 0; redirect < 2; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("KL-Corrector");
            request.Headers.Accept.ParseAdd("application/octet-stream");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            var location = response.StatusCode == HttpStatusCode.Found ? response.Headers.Location : null;
            response.Dispose();
            if (location is not { IsAbsoluteUri: true } || location.Scheme != Uri.UriSchemeHttps || !location.IsDefaultPort ||
                location.UserInfo.Length != 0 || location.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                return null;
            uri = location;
        }
        return null;
    }

    private static async Task<int> CopyBoundedAsync(Stream source, Stream destination, int maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        var total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (read > maxBytes - total) return -1;
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            total += read;
        }
        return total;
    }

    private sealed record SignedManifest(byte[]? Payload, byte[]? Signature);
    private sealed record ManifestPayload(string? Version, string? Installer, int Size, string? Sha256);

    private static UpdateCheckResult ReadUpdate(JsonElement releases, (Version Core, int? Beta) installed)
    {
        try { return FindUpdate(releases, installed); }
        // JSON strings are decoded lazily, so malformed Unicode may fail here rather than at ParseAsync.
        catch (InvalidOperationException) { return default; }
    }

    private static UpdateCheckResult FindUpdate(JsonElement releases, (Version Core, int? Beta) installed)
    {
        if (releases.ValueKind != JsonValueKind.Array) return default;

        string? newestTag = null;
        var newest = installed;
        UpdateDownload? download = null;
        var understoodResponse = releases.GetArrayLength() == 0;
        foreach (var release in releases.EnumerateArray())
        {
            if (!TryReadRelease(release, out var tag, out var draft, out var prerelease, out var assets)) continue;
            understoodResponse = true;
            var version = tag.StartsWith('v') ? tag[1..] : tag;
            if (draft || !TryParseVersion(version, out var candidate) || prerelease != candidate.Beta.HasValue ||
                (!installed.Beta.HasValue && prerelease) || Compare(candidate, newest) <= 0 ||
                FindAsset(assets, InstallerName(version)) is not { } installer) continue;

            newest = candidate;
            newestTag = tag;
            download = installer is { Id: > 0, Size: <= MaxInstallerBytes } &&
                FindAsset(assets, ManifestName) is { Id: > 0, Size: <= MaxManifestBytes } manifest
                ? new UpdateDownload(manifest.Id, installer.Id, (int)installer.Size) : null;
        }

        if (newestTag is not null)
            return new(UpdateCheckStatus.Available, newestTag.TrimStart('v'), new Uri(ReleasePagePrefix + newestTag), download);
        return understoodResponse ? new(UpdateCheckStatus.Current) : default;
    }

    private static bool TryReadRelease(JsonElement release, out string tag, out bool draft, out bool prerelease, out JsonElement assets)
    {
        tag = string.Empty;
        draft = prerelease = false;
        assets = default;
        if (release.ValueKind != JsonValueKind.Object ||
            !release.TryGetProperty("tag_name", out var tagValue) || tagValue.ValueKind != JsonValueKind.String ||
            !release.TryGetProperty("draft", out var draftValue) || draftValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !release.TryGetProperty("prerelease", out var preValue) || preValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !release.TryGetProperty("assets", out assets) || assets.ValueKind != JsonValueKind.Array) return false;
        tag = tagValue.GetString()!;
        draft = draftValue.GetBoolean();
        prerelease = preValue.GetBoolean();
        return true;
    }

    private static string InstallerName(string version) => $"KL-Corrector-{version}-win-x64-setup.exe";

    private static (long Id, long Size)? FindAsset(JsonElement assets, string expected)
    {
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object ||
                !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || !name.ValueEquals(expected) ||
                !asset.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String || !state.ValueEquals("uploaded") ||
                !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var length) || length <= 0)
                continue;
            var id = asset.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.Number &&
                idValue.TryGetInt64(out var value) ? value : 0;
            return (id, length);
        }
        return null;
    }

    private static bool TryParseVersion(string text, out (Version Core, int? Beta) version)
    {
        version = default;
        if (text.Length > 49) return false;
        var match = ReleaseVersionPattern().Match(text);
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var core)) return false;
        var beta = match.Groups[2];
        if (beta.Success)
        {
            if (!int.TryParse(beta.ValueSpan, out var number)) return false;
            version = (core, number);
        }
        else version = (core, null);
        return true;
    }

    private static int Compare((Version Core, int? Beta) left, (Version Core, int? Beta) right)
    {
        var core = left.Core.CompareTo(right.Core);
        if (core != 0) return core;
        if (left.Beta is null) return right.Beta is null ? 0 : 1;
        return right.Beta is int beta ? left.Beta.Value.CompareTo(beta) : -1;
    }

    [GeneratedRegex(@"\A((?:0|[1-9][0-9]{0,9})(?:\.(?:0|[1-9][0-9]{0,9})){2})(?:-beta\.(0|[1-9][0-9]{0,9}))?\z")]
    private static partial Regex ReleaseVersionPattern();
}
