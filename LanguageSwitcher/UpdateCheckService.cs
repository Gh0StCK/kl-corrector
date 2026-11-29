using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LanguageSwitcher.Updates;

internal enum UpdateCheckStatus { Unavailable, Current, Available }

internal readonly record struct UpdateCheckResult(UpdateCheckStatus Status, string? Version = null,
    Uri? ReleasePage = null, string? Tag = null);

internal sealed partial class UpdateCheckService(HttpClient client, string? trustedPublicKey = null)
{
    private const string Releases = "https://github.com/Gh0StCK/kl-corrector/releases";
    private const string ReleasePagePrefix = Releases + "/tag/";
    private const int MaxFeedCharacters = 2 * 1024 * 1024;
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
        MaxResponseContentBufferSize = MaxFeedCharacters
    }, typeof(UpdateCheckService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == "KLUpdatePublicKey")?.Value);

    internal bool HasTrustedKey => !string.IsNullOrWhiteSpace(trustedPublicKey);

    internal bool CanInstall(UpdateCheckResult result) => HasTrustedKey &&
        result is { Status: UpdateCheckStatus.Available, Version: { } version, Tag: { } tag } &&
        TryParseVersion(version, out _) && (tag == version || tag == "v" + version);

    internal async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        if (!TryParseVersion(currentVersion, out var installed)) return default;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Releases + ".atom");
            request.Headers.UserAgent.ParseAdd("KL-Corrector");
            request.Headers.Accept.ParseAdd("application/atom+xml");
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return default;
            using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = XmlReader.Create(body, new XmlReaderSettings
            {
                Async = true,
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxFeedCharacters
            });
            var feed = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
            var candidate = FindUpdate(feed.Root, installed);
            // Atom does not include GitHub's prerelease flag. Only GitHub's stable release
            // may be installed by a stable build, even if a prerelease has a numeric tag.
            return installed.Beta is null && candidate.Status == UpdateCheckStatus.Available
                ? await CheckLatestStableAsync(installed, cancellationToken).ConfigureAwait(false)
                : candidate;
        }
        catch (HttpRequestException) { return default; }
        catch (XmlException) { return default; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return default; }
    }

    private async Task<UpdateCheckResult> CheckLatestStableAsync((Version Core, int? Beta) installed,
        CancellationToken cancellationToken)
    {
        var endpoint = new Uri(Releases + "/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.UserAgent.ParseAdd("KL-Corrector");
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(UpdateCheckStatus.Current);
        if (response.StatusCode != HttpStatusCode.Found || response.Headers.Location is not { } location ||
            !Uri.TryCreate(endpoint, location, out var release)) return default;
        if (release.AbsoluteUri == Releases) return new(UpdateCheckStatus.Current);

        var href = release.AbsoluteUri;
        if (!href.StartsWith(ReleasePagePrefix, StringComparison.Ordinal)) return default;
        var tag = href[ReleasePagePrefix.Length..];
        var version = VersionFromTag(tag);
        if (!TryParseVersion(version, out var candidate) || candidate.Beta.HasValue) return default;
        return Compare(candidate, installed) > 0
            ? new(UpdateCheckStatus.Available, version, release, tag)
            : new(UpdateCheckStatus.Current);
    }

    internal async Task<VerifiedUpdateInstaller?> DownloadAsync(UpdateCheckResult release, CancellationToken cancellationToken,
        bool requireSilent = false)
    {
        if (!CanInstall(release)) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        FileStream? staging = null;
        try
        {
            using var metadata = await GetAssetAsync(release.Tag!, ManifestName, token).ConfigureAwait(false);
            if (metadata is null) return null;
            using var metadataStream = await metadata.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            if (await CopyBoundedAsync(metadataStream, buffer, MaxManifestBytes, token).ConfigureAwait(false) < 0) return null;
            var verified = VerifyManifest(buffer.ToArray(), release.Version!, requireSilent);
            if (verified is not { } package) return null;

            using var installer = await GetAssetAsync(release.Tag!, InstallerName(release.Version!), token).ConfigureAwait(false);
            if (installer is null || installer.Content.Headers.ContentLength is long length && length != package.Size)
                return null;
            using var installerStream = await installer.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var path = Path.Combine(Path.GetTempPath(), $"KL-Corrector-update-{Guid.NewGuid():N}.part");
            staging = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            if (await CopyBoundedAsync(installerStream, staging, package.Size, token).ConfigureAwait(false) != package.Size)
                return null;
            staging.Position = 0;
            var downloadedDigest = await SHA256.HashDataAsync(staging, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(package.Digest, downloadedDigest)) return null;
            token.ThrowIfCancellationRequested();
            var staged = new VerifiedUpdateInstaller(staging, package.Digest, silentProtocolVerified: requireSilent);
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

    private (int Size, byte[] Digest)? VerifyManifest(byte[] bytes, string version, bool requireSilent)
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
        return package?.Version == version && package.Installer == InstallerName(version) && package.Size is > 0 and <= MaxInstallerBytes &&
            (!requireSilent || package.SilentUpdateProtocol == 1) &&
            package.Sha256 is { Length: 64 } hash ? (package.Size, Convert.FromHexString(hash)) : null;
    }

    private async Task<HttpResponseMessage?> GetAssetAsync(string tag, string fileName, CancellationToken cancellationToken)
    {
        var uri = new Uri($"{Releases}/download/{tag}/{fileName}");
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
    private sealed record ManifestPayload(string? Version, string? Installer, int Size, string? Sha256, int SilentUpdateProtocol = 0);

    private static UpdateCheckResult FindUpdate(XElement? feed, (Version Core, int? Beta) installed)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        if (feed?.Name != atom + "feed") return default;

        string? newestTag = null;
        string? newestVersion = null;
        var newest = installed;
        foreach (var entry in feed.Elements(atom + "entry"))
            foreach (var link in entry.Elements(atom + "link"))
            {
                var href = (string?)link.Attribute("href");
                if ((string?)link.Attribute("rel") != "alternate" || href is null ||
                    !href.StartsWith(ReleasePagePrefix, StringComparison.Ordinal)) continue;
                var tag = href[ReleasePagePrefix.Length..];
                var version = VersionFromTag(tag);
                if (!TryParseVersion(version, out var candidate) ||
                    (!installed.Beta.HasValue && candidate.Beta.HasValue) || Compare(candidate, newest) <= 0) continue;

                newest = candidate;
                newestTag = tag;
                newestVersion = version;
            }

        return newestTag is not null
            ? new(UpdateCheckStatus.Available, newestVersion, new Uri(ReleasePagePrefix + newestTag), newestTag)
            : new(UpdateCheckStatus.Current);
    }

    private static string VersionFromTag(string tag) => tag.StartsWith('v') ? tag[1..] : tag;

    private static string InstallerName(string version) => $"KL-Corrector-{version}-win-x64-setup.exe";

    private static bool TryParseVersion(string text, out (Version Core, int? Beta) version)
    {
        version = default;
        if (text.Length > 49) return false;
        var match = ReleaseVersionPattern().Match(text);
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var core)) return false;
        var beta = match.Groups[2];
        if (beta.Success)
        {
            if (!int.TryParse(beta.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return false;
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
