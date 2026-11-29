using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher.Tests;

internal static class UpdateCheckTests
{
    internal static void VerifiesInstallerBeforeStaging()
    {
        using var key = RSA.Create(3072);
        var trustedKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] installer = [1, 2, 3];
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = "9.9.9",
            Installer = "KL-Corrector-9.9.9-win-x64-setup.exe",
            Size = installer.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(installer))
        });
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        foreach (var (tamper, redirect) in new[] { (0, false), (1, false), (2, false), (0, true) })
        {
            var downloaded = false;
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Payload = payload,
                Signature = tamper == 1 ? new byte[signature.Length] : signature
            });
            var releases = JsonSerializer.Serialize(new[]
            {
                new
                {
                    tag_name = "v9.9.9",
                    draft = false,
                    prerelease = false,
                    assets = new[]
                    {
                        new { id = 1, name = "KL-Corrector-update.json", state = "uploaded", size = manifest.Length },
                        new { id = 2, name = "KL-Corrector-9.9.9-win-x64-setup.exe", state = "uploaded", size = installer.Length }
                    }
                }
            });
            using var client = new HttpClient(new AssetResponse(request =>
            {
                Require(request.Headers.Authorization is null && request.Method == HttpMethod.Get,
                    "Only unauthenticated GETs are allowed.");
                const string prefix = "https://api.github.com/repos/Gh0StCK/kl-corrector/releases/assets/";
                return request.RequestUri?.AbsoluteUri switch
                {
                    "https://api.github.com/repos/Gh0StCK/kl-corrector/releases?per_page=30" =>
                        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releases) },
                    prefix + "1" when redirect => new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://untrusted.invalid/update") }
                    },
                    prefix + "1" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) },
                    prefix + "2" => InstallerResponse(),
                    _ => throw new InvalidOperationException("An unexpected address was contacted.")
                };
            }));
            var service = new UpdateCheckService(client, trustedKey);
            var release = service.CheckAsync("0.9.0-beta.1").GetAwaiter().GetResult();
            Require(service.CanInstall(release) && !new UpdateCheckService(client).CanInstall(release),
                "The paired release assets are usable only when a trusted public key is configured.");
            using var staged = service.DownloadAsync(release, default).GetAwaiter().GetResult();
            Require((staged is not null) == (tamper == 0 && !redirect), "Only a verified original installer may be staged.");
            Require(downloaded == (tamper != 1 && !redirect), "The installer must not be fetched before the signature is verified.");
            if (staged is not null)
            {
                var path = staged.StagedPath;
                Require(Path.GetExtension(path) == ".part" && !File.Exists(Path.ChangeExtension(path, ".exe")),
                    "Before handoff, no executable file should exist.");
                staged.Dispose();
                Require(!File.Exists(path), "Abandoned staging must be deleted on close.");
            }

            HttpResponseMessage InstallerResponse()
            {
                downloaded = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(tamper == 2 ? [2, 2, 3] : installer)
                };
            }
        }
    }

    private sealed class AssetResponse(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    internal static void SelectsNewestEligibleRelease()
    {
        using var client = new HttpClient(new ReleaseResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            Release("0.9.0-beta.9", beta: true),
            Release("v0.9.0-beta.10", beta: true),
            Release("v3.0.0", draft: true),
            Release("v2.0.0", assetState: "new"),
            Release("v1.0.0", assetName: "other.exe"),
            Release("v09.0.0"),
            Release("v8.0.0-beta.2"),
            Release("v7.0.0", assetSize: 0)
        })));
        var result = new UpdateCheckService(client).CheckAsync("0.9.0-beta.2").GetAwaiter().GetResult();
        Require(result.Status == UpdateCheckStatus.Available && result.Version == "0.9.0-beta.10",
            "Select the newest eligible beta by version, not date or text order.");
        Require(result.ReleasePage?.AbsoluteUri == "https://github.com/Gh0StCK/kl-corrector/releases/tag/v0.9.0-beta.10",
            "Never use a URL returned in the release payload.");
    }

    internal static void StableAndCurrentVersions()
    {
        using var client = new HttpClient(new ReleaseResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            Release("v5.0.0-beta.1", beta: true), Release("v0.9.0"), Release("v0.8.0")
        })));
        var service = new UpdateCheckService(client);
        Require(service.CheckAsync("0.9.0").GetAwaiter().GetResult().Status == UpdateCheckStatus.Current,
            "Stable builds must not offer betas or equal/older versions.");

        using var stableClient = new HttpClient(new ReleaseResponse(HttpStatusCode.OK,
            JsonSerializer.Serialize(new[] { Release("v0.9.0") })));
        Require(new UpdateCheckService(stableClient).CheckAsync("0.9.0-beta.10").GetAwaiter().GetResult().Version == "0.9.0",
            "A stable release must supersede a beta with the same base version.");
    }

    internal static void UnavailableChannel()
    {
        foreach (var (status, body) in new[]
        {
            (HttpStatusCode.NotFound, "{}"), (HttpStatusCode.Forbidden, "{}"),
            (HttpStatusCode.TooManyRequests, "{}"), (HttpStatusCode.OK, "not JSON"),
            (HttpStatusCode.OK, "{}"), (HttpStatusCode.OK, "[{}]"),
            (HttpStatusCode.OK, "[{\"tag_name\":\"\\uD800\",\"draft\":false,\"prerelease\":false,\"assets\":[]}]")
        })
        {
            using var client = new HttpClient(new ReleaseResponse(status, body));
            var result = new UpdateCheckService(client).CheckAsync("0.9.0").GetAwaiter().GetResult();
            Require(result.Status == UpdateCheckStatus.Unavailable && result.ReleasePage is null,
                "An unavailable channel must not be reported as up to date or offer a link.");
        }
    }

    internal static HttpClient CreateCheckClient(Action requested) => new(new ReleaseResponse(
        HttpStatusCode.OK, JsonSerializer.Serialize(new[] { Release("v9.9.9") }), requested));

    internal static HttpClient CreatePendingCheckClient(Action started, Action cancelled) =>
        new(new PendingResponse(started, cancelled));

    internal static void TreatsTimeoutAsUnavailable()
    {
        using var client = CreatePendingCheckClient(() => { }, () => { });
        client.Timeout = TimeSpan.FromMilliseconds(100);
        var result = new UpdateCheckService(client).CheckAsync("0.9.0")
            .WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        Require(result.Status == UpdateCheckStatus.Unavailable && result.ReleasePage is null,
            "A timed-out request must leave the channel unavailable and offer no link.");
    }

    private static object Release(string tag, bool beta = false, bool draft = false,
        string? assetName = null, string assetState = "uploaded", int assetSize = 1234) =>
        new
        {
            tag_name = tag,
            draft,
            prerelease = beta,
            html_url = "https://untrusted.invalid/release.exe",
            assets = new[]
            {
                new { name = assetName ?? $"KL-Corrector-{tag.TrimStart('v')}-win-x64-setup.exe", state = assetState, size = assetSize }
            }
        };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ReleaseResponse(HttpStatusCode status, string body, Action? requested = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Require(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                "https://api.github.com/repos/Gh0StCK/kl-corrector/releases?per_page=30",
                "Only the designated GitHub Releases endpoint may be contacted.");
            Require(request.Headers.Authorization is null, "No account credentials should be sent.");
            requested?.Invoke();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class PendingResponse(Action started, Action cancelled) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            started();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("A pending check should be cancelled.");
            }
            finally { cancelled(); }
        }
    }
}
