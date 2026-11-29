using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher.Tests;

internal static class UpdateCheckTests
{
    internal static void UpdateCacheKeepsNewBusyAndUnrelatedFiles()
    {
        var directory = Directory.CreateTempSubdirectory("kl-update-cache-test-").FullName;
        var now = DateTime.UtcNow;
        var expired = Create("KL-Corrector-cache-00112233445566778899aabbccddeeff.exe", old: true);
        var current = Create("KL-Corrector-cache-00112233445566778899aabbccddeef0.exe", old: false);
        var busy = Create("KL-Corrector-cache-00112233445566778899aabbccddeef1.ready", old: true);
        var unrelated = Create("KL-Corrector-cache-saved-copy.exe", old: true);
        var text = Create("KL-Corrector-cache-00112233445566778899aabbccddeef2.txt", old: true);
        var spaced = Create("KL-Corrector-cache-00112233445566778899aabbccddeef3 .exe", old: true);
        var legacy = Create("KL-Corrector-update-00112233445566778899aabbccddeef4.exe", old: true);
        var nested = Directory.CreateDirectory(Path.Combine(directory, "nested")).FullName;
        var nestedFile = Path.Combine(nested, Path.GetFileName(expired));
        File.WriteAllText(nestedFile, "fixture");
        File.SetLastWriteTimeUtc(nestedFile, now.AddDays(-2));
        try
        {
            using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                UpdatePackageCache.RemoveExpired(directory, now);
                Require(!File.Exists(expired), "An expired package in the cache should be removed.");
                Require(File.Exists(busy), "A package in use must not be removed.");
            }
            UpdatePackageCache.RemoveExpired(directory, now);
            Require(!File.Exists(busy), "An abandoned staging file should be removed once no longer in use.");
            Require(File.Exists(current) && File.Exists(unrelated) && File.Exists(text) && File.Exists(spaced) &&
                    File.Exists(legacy) && File.Exists(nestedFile),
                "Do not remove recent, legacy or unrelated files or anything in a subdirectory.");
        }
        finally
        {
            foreach (var path in new[] { expired, current, busy, unrelated, text, spaced, legacy, nestedFile })
                File.Delete(path);
            Directory.Delete(nested);
            Directory.Delete(directory);
        }

        string Create(string name, bool old)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, "fixture");
            File.SetLastWriteTimeUtc(path, old ? now.AddDays(-2) : now.AddHours(-1));
            return path;
        }
    }

    internal static void UpdateCacheDoesNotFollowDirectoryLinks()
    {
        var root = Directory.CreateTempSubdirectory("kl-update-link-test-").FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        var alias = Path.Combine(root, "linked");
        var outsideFile = Path.Combine(target, "KL-Corrector-cache-00112233445566778899aabbccddeeff.exe");
        File.WriteAllText(outsideFile, "fixture");
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(outsideFile, now.AddDays(-2));
        try
        {
            // Junctions on NTFS can be created without administrator rights or Developer Mode.
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/d /v:off /c mklink /j \"%KLC_TEST_LINK%\" \"%KLC_TEST_LINK_TARGET%\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment["KLC_TEST_LINK"] = alias;
            start.Environment["KLC_TEST_LINK_TARGET"] = target;
            using var process = Process.Start(start);
            Require(process is not null && process.WaitForExit(5000), "The directory link fixture did not finish.");
            if (process!.ExitCode != 0)
            {
                Console.WriteLine("  SKIP directory link check: junctions are unavailable on the test volume.");
                return;
            }

            Require((File.GetAttributes(alias) & FileAttributes.ReparsePoint) != 0, "The fixture must be a directory link.");
            UpdatePackageCache.RemoveExpired(alias, now);
            Require(File.Exists(outsideFile), "The cleanup must not follow a link outside the cache.");
        }
        finally
        {
            if (Directory.Exists(alias)) Directory.Delete(alias);
            File.Delete(outsideFile);
            Directory.Delete(target);
            Directory.Delete(root);
        }
    }

    internal static void ReadsPublicReleaseFeedWithoutApiQuota()
    {
        using var client = new HttpClient(new AssetResponse(request =>
            request.RequestUri?.AbsoluteUri == "https://github.com/Gh0StCK/kl-corrector/releases.atom"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <feed xmlns="http://www.w3.org/2005/Atom">
                          <entry><link rel="alternate" href="https://github.com/Gh0StCK/kl-corrector/releases/tag/v0.9.0-beta.10"/></entry>
                          <entry><link rel="alternate" href="https://github.com/Gh0StCK/kl-corrector-fake/releases/tag/v99.0.0"/></entry>
                        </feed>
                        """)
                }
                : new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var result = new UpdateCheckService(client).CheckAsync("0.9.0-beta.3").GetAwaiter().GetResult();
        Require(result is { Status: UpdateCheckStatus.Available, Version: "0.9.0-beta.10" },
            "The public feed must find a newer beta without using the rate-limited API.");
    }

    internal static void VerifiesInstallerBeforeStaging() => VerifyInstaller(requireSilent: false);

    internal static void VerifiesSilentProtocol() => VerifyInstaller(requireSilent: true);

    internal static void AutomaticLaunchArguments()
    {
        const string directory = @"D:\Sample folder\KL Corrector";
        var args = VerifiedUpdateInstaller.CreateStartInfo(@"D:\temp\setup.exe", directory, 1234).ArgumentList;
        Require(args.SequenceEqual(new[]
        {
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS",
            "/SP-", "/KLCUPDATE=1", "/KLCOLDPID=1234", "/DIR=" + directory
        }), "Automatic update must be quiet, stay in the current directory, not close other apps or reboot the system.");
        Require(VerifiedUpdateInstaller.CreateStartInfo(@"D:\temp\setup.exe", null, 1234).ArgumentList.Count == 0,
            "Manual update must keep the installer visible.");
    }

    private static void VerifyInstaller(bool requireSilent)
    {
        using var key = RSA.Create(3072);
        var trustedKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var installer = new byte[81_921]; // Two reads at the production buffer size.
        installer[0] = 1;
        var corrupted = installer.ToArray();
        corrupted[^1] = 2;
        foreach (var (tamper, redirect, protocol) in new[]
        {
            (0, false, 1), (1, false, 1), (2, false, 1), (3, false, 1), (4, false, 1), (5, false, 1),
            (0, true, 1), (0, false, 0), (0, false, 2)
        })
        {
            var downloaded = false;
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = tamper == 5 ? "9.9.8" : "9.9.9",
                Installer = "KL-Corrector-9.9.9-win-x64-setup.exe",
                Size = tamper == 4 ? 129 * 1024 * 1024 : tamper == 3 ? installer.Length + 1 : installer.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(installer)),
                SilentUpdateProtocol = protocol
            });
            var signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Payload = payload,
                Signature = tamper == 1 ? new byte[signature.Length] : signature
            });
            using var client = new HttpClient(new AssetResponse(request =>
            {
                Require(request.Headers.Authorization is null && request.Method == HttpMethod.Get,
                    "Only unauthenticated GETs are allowed.");
                return request.RequestUri?.AbsoluteUri switch
                {
                    FeedUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed("v9.9.9")) },
                    ManifestUrl when redirect => new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://untrusted.invalid/update") }
                    },
                    ManifestUrl => new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://release-assets.githubusercontent.com/mock-manifest") }
                    },
                    "https://release-assets.githubusercontent.com/mock-manifest" =>
                        new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) },
                    InstallerUrl => InstallerResponse(),
                    _ => throw new InvalidOperationException("An unexpected address was contacted.")
                };
            }));
            var service = new UpdateCheckService(client, trustedKey);
            var release = service.CheckAsync("0.9.0-beta.1").GetAwaiter().GetResult();
            Require(service.CanInstall(release) && !new UpdateCheckService(client).CanInstall(release),
                "The paired release assets are usable only when a trusted public key is configured.");
            using var staged = service.DownloadAsync(release, default, requireSilent).GetAwaiter().GetResult();
            var allowsPackage = !requireSilent || protocol == 1;
            Require((staged is not null) == (tamper == 0 && !redirect && allowsPackage),
                "Only a verified original installer with the required protocol may be staged.");
            Require(downloaded == (tamper is 0 or 2 or 3 && !redirect && allowsPackage),
                "The installer must not be fetched before verifying the signature and protocol.");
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
                    Content = new ByteArrayContent(tamper == 2 ? corrupted : installer)
                };
            }
        }
    }

    private sealed class AssetResponse(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    internal static HttpClient CreateSilentReleaseClient(RSA key, Action assetRequested)
    {
        byte[] installer = [5, 6, 7];
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = "9.9.9",
            Installer = "KL-Corrector-9.9.9-win-x64-setup.exe",
            Size = installer.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(installer)),
            SilentUpdateProtocol = 1
        });
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Payload = payload,
            Signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        });
        return new HttpClient(new AssetResponse(request =>
        {
            if (request.RequestUri?.AbsoluteUri == FeedUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed("v9.9.9")) };

            var blob = request.RequestUri?.AbsoluteUri switch
            {
                ManifestUrl => manifest,
                InstallerUrl => installer,
                _ => throw new InvalidOperationException("Unexpected release file request.")
            };
            assetRequested();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob) };
        }));
    }

    internal static void SelectsNewestEligibleRelease()
    {
        using var client = new HttpClient(new ReleaseResponse(HttpStatusCode.OK,
            Feed("0.9.0-beta.9", "v0.9.0-beta.10", "v09.0.0", "v8.0.0-rc.2", "vv7.0.0", "v5.0.0?invalid")));
        var result = new UpdateCheckService(client).CheckAsync("0.9.0-beta.2").GetAwaiter().GetResult();
        Require(result.Status == UpdateCheckStatus.Available && result.Version == "0.9.0-beta.10",
            "Select the newest eligible beta by version, not date or text order.");
        Require(result.ReleasePage?.AbsoluteUri == "https://github.com/Gh0StCK/kl-corrector/releases/tag/v0.9.0-beta.10",
            "Never use a URL returned in the release payload.");
    }

    internal static void StableAndCurrentVersions()
    {
        using var client = new HttpClient(new ReleaseResponse(HttpStatusCode.OK, Feed("v5.0.0-beta.1", "v0.9.0", "v0.8.0")));
        var service = new UpdateCheckService(client);
        Require(service.CheckAsync("0.9.0").GetAwaiter().GetResult().Status == UpdateCheckStatus.Current,
            "Stable builds must not offer betas or equal/older versions.");

        using var stableClient = new HttpClient(new ReleaseResponse(HttpStatusCode.OK,
            Feed("v0.9.0")));
        Require(new UpdateCheckService(stableClient).CheckAsync("0.9.0-beta.10").GetAwaiter().GetResult().Version == "0.9.0",
            "A stable release must supersede a beta with the same base version.");

        using var unreleasedClient = new HttpClient(new AssetResponse(request => request.RequestUri?.AbsoluteUri switch
        {
            FeedUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed("v9.9.9", "v1.1.0")) },
            "https://github.com/Gh0StCK/kl-corrector/releases/latest" => new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("/Gh0StCK/kl-corrector/releases/tag/v1.1.0", UriKind.Relative) }
            },
            _ => throw new InvalidOperationException("Unexpected GitHub request.")
        }));
        Require(new UpdateCheckService(unreleasedClient).CheckAsync("1.0.0").GetAwaiter().GetResult().Version == "1.1.0",
            "A stable build must use the GitHub-designated stable release, not a higher-numbered prerelease tag.");
    }

    internal static void UnavailableChannel()
    {
        foreach (var (status, body) in new[]
        {
            (HttpStatusCode.NotFound, "{}"), (HttpStatusCode.Forbidden, "{}"),
            (HttpStatusCode.TooManyRequests, "{}"), (HttpStatusCode.OK, "not XML"),
            (HttpStatusCode.OK, "<feed/>"), (HttpStatusCode.OK, "<html/>"),
            (HttpStatusCode.OK, "<!DOCTYPE feed [<!ELEMENT feed ANY>]><feed xmlns=\"http://www.w3.org/2005/Atom\"/>")
        })
        {
            using var client = new HttpClient(new ReleaseResponse(status, body));
            var result = new UpdateCheckService(client).CheckAsync("0.9.0").GetAwaiter().GetResult();
            Require(result.Status == UpdateCheckStatus.Unavailable && result.ReleasePage is null,
                "An unavailable channel must not be reported as up to date or offer a link.");
        }
    }

    internal static HttpClient CreateCheckClient(Action requested) => new(new ReleaseResponse(
        HttpStatusCode.OK, Feed("v9.9.9"), requested));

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

    private const string FeedUrl = "https://github.com/Gh0StCK/kl-corrector/releases.atom";
    private const string ManifestUrl = "https://github.com/Gh0StCK/kl-corrector/releases/download/v9.9.9/KL-Corrector-update.json";
    private const string InstallerUrl = "https://github.com/Gh0StCK/kl-corrector/releases/download/v9.9.9/KL-Corrector-9.9.9-win-x64-setup.exe";

    private static string Feed(params string[] tags) =>
        "<feed xmlns=\"http://www.w3.org/2005/Atom\">" + string.Concat(tags.Select(tag =>
            $"<entry><link rel=\"alternate\" href=\"https://github.com/Gh0StCK/kl-corrector/releases/tag/{tag}\"/></entry>")) + "</feed>";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ReleaseResponse(HttpStatusCode status, string body, Action? requested = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Require(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == FeedUrl,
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
