using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using G3MStudio.Core.Updates;

namespace G3MStudio.Tests;

public sealed class UpdaterTests
{
    private static readonly SemVer Current = new(1, 0, 0, "");

    [Fact]
    public async Task AnUnverifiedReleaseIsNotReportedAsCurrent()
    {
        using var handler = new Replies(_ => new HttpResponseMessage
        {
            Content = new StringContent("""[{"tag_name":"2.0.0","assets":[{"name":"G3MStudio-Windows-x64-2.0.0.zip","size":10,"browser_download_url":"https://github.com/y114git/G3MStudio/releases/download/2.0.0/asset.zip"}]}]""")
        });
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<UpdateException>(() => UpdateFeed.GitHub("y114git/G3MStudio").CheckAsync(http, Current, false, "Windows", "x64", TestContext.Current.CancellationToken));
        Assert.Equal(UpdateError.Unverified, error.Error);
        Assert.Contains("/releases", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".zip")]
    [InlineData(".apk")]
    public async Task ANewDownloadPrunesOnlyObsoleteParts(string extension)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var name = "G3MStudio-Android-arm64-2.0.0" + extension;
            var offer = new UpdateOffer(Current, name, new Uri("https://example.org/update"), 2, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("ab"u8)));
            var obsolete = Path.Combine(folder.FullName, "G3MStudio-Android-arm64-1.1.0" + extension + ".part");
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(obsolete, "x", token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, name + ".part"), "a", token);
            using var handler = new Replies(request =>
            {
                Assert.Equal("bytes=1-", request.Headers.Range?.ToString());
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StringContent("b") };
            });
            using var http = new HttpClient(handler);
            await UpdateDownloader.DownloadAsync(http, offer, folder.FullName, token);
            Assert.False(File.Exists(obsolete));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private sealed class Replies(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }

    [Fact]
    public async Task AStableBuildCanBeOnPageTwo()
    {
        using var handler = new Replies(request =>
        {
            var first = request.RequestUri!.Query.EndsWith("&page=1", StringComparison.Ordinal);
            var response = new HttpResponseMessage
            {
                Content = new StringContent(first ? "[]" : $$"""[{"tag_name":"2.0.0","assets":[{"name":"G3MStudio-Windows-x64-2.0.0.zip","size":10,"digest":"sha256:{{new string('a', 64)}}","browser_download_url":"https://github.com/o/r/releases/download/2.0.0/asset.zip"}]}]""")
            };
            if (first) response.Headers.Add("Link", "<https://api.github.com/>; rel=\"next\"");
            return response;
        });
        using var http = new HttpClient(handler);
        var offer = await UpdateFeed.GitHub("o/r").CheckAsync(http, Current, false, "Windows", "x64", TestContext.Current.CancellationToken);
        Assert.Equal("2.0.0", offer?.Version.ToString());
    }

    [Fact]
    public async Task ARejectedRangeRestartsOnlyOnce()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed([1, 2], "1.1.0");
        var count = 0;
        using var handler = new Replies(_ => new HttpResponseMessage(++count > 2 ? HttpStatusCode.BadRequest : HttpStatusCode.RequestedRangeNotSatisfiable));
        using var http = new HttpClient(handler);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, server.Offer.AssetName + ".part"), [1], token);
        await Assert.ThrowsAsync<HttpRequestException>(() => UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, token));
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task AStalledBodyTimesOutAfterHeaders()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed([1], "1.1.0");
        using var handler = new Replies(_ => new HttpResponseMessage { Content = new StreamContent(new StalledBody()) });
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        await Assert.ThrowsAsync<TimeoutException>(() => UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, TestContext.Current.CancellationToken));
    }

    private sealed class StalledBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(3000, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public void FeedPicksTheHighestEligibleZipForThisSystem()
    {
        const string hash = "AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12AB12";
        static string Extension(string os) => os == "Android" ? "apk" : "zip";
        string Asset(string version, string os = "Windows", string arch = "x64", string? digest = "sha256:" + hash, string host = "https://github.com/o/r/releases/download/") =>
            $$"""{"name":"G3MStudio-{{os}}-{{arch}}-{{version}}.{{Extension(os)}}","browser_download_url":"{{host}}v{{version}}/G3MStudio-{{os}}-{{arch}}-{{version}}.{{Extension(os)}}","size":10{{(digest is null ? "" : $",\"digest\":\"{digest}\"")}}}""";
        string Release(string version, string asset, bool pre = false, bool draft = false) =>
            $$"""{"tag_name":"{{version}}","prerelease":{{pre.ToString().ToLowerInvariant()}},"draft":{{draft.ToString().ToLowerInvariant()}},"assets":[{{asset}}]}""";
        var feed = UpdateFeed.GitHub("o/r");
        var json = "[" + string.Join(",",
            Release("1.0.0", Asset("1.0.0")),
            Release("1.1.0", Asset("1.1.0") + "," + Asset("1.1.0", os: "Android", arch: "arm64")),
            Release("1.2.0", Asset("1.2.0", digest: null)),
            Release("1.3.0", Asset("1.3.0", arch: "arm64")),
            Release("1.4.0", Asset("1.4.0", host: "https://evil.example/")),
            Release("1.5.0", Asset("1.5.0"), draft: true),
            Release("2.0.0-beta.1", Asset("2.0.0-beta.1"), pre: true)) + "]";

        Assert.Null(feed.Pick(json, Current, false, "macOS", "x64")); // a newer release without a file for this system
        var stable = feed.Pick(json, Current, false, "Windows", "x64");
        Assert.Equal("1.1.0", stable?.Version.ToString());
        Assert.Equal(hash.ToLowerInvariant(), stable?.Sha256);
        Assert.Equal("G3MStudio-Android-arm64-1.1.0.apk", feed.Pick(json, Current, false, "Android", "arm64")?.AssetName);
        Assert.Equal("2.0.0-beta.1", feed.Pick(json, Current, true, "Windows", "x64")?.Version.ToString());
        Assert.Null(feed.Pick(json, new SemVer(1, 1, 0, ""), false, "Windows", "x64"));
        Assert.Null(feed.Pick(json, new SemVer(3, 0, 0, ""), true, "Windows", "x64"));
        Assert.True(new SemVer(1, 0, 0, "rc.2") < new SemVer(1, 0, 0, ""));
        Assert.True(new SemVer(1, 0, 0, "beta.2") < new SemVer(1, 0, 0, "beta.10"));
    }

    [Theory]
    [InlineData("{\"message\":\"API rate limit exceeded\"}")]
    [InlineData("[{\"prerelease\":false,\"draft\":null,\"assets\":[]}]")]
    [InlineData("[{\"tag_name\":\"v9.0.0\"}]")]
    [InlineData("[\"v9.0.0\"]")]
    public void AMalformedFeedIsACleanUpdateException(string json)
    {
        var error = Assert.Throws<UpdateException>(() => UpdateFeed.GitHub("o/r").Pick(json, Current, false, "Windows", "x64"));
        Assert.Equal(UpdateError.BadFeed, error.Error);
    }

    [Fact]
    public void ASingleFileBuildFindsItsFolderFromTheProcessPathNotTheExtractionFolder()
    {
        var extracted = Path.Combine(Path.GetTempPath(), ".net", "G3MStudio", "abc") + Path.DirectorySeparatorChar;
        var program = Path.Combine(Path.GetTempPath(), "apps", "G3MStudio.exe");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "apps") + Path.DirectorySeparatorChar, G3MStudio.Core.ProgramFolder.Resolve(extracted, program));
        Assert.Equal(extracted, G3MStudio.Core.ProgramFolder.Resolve(extracted, Path.Combine(Path.GetTempPath(), "dotnet", "dotnet.exe"))); // a run through the dotnet host
        Assert.Equal(extracted, G3MStudio.Core.ProgramFolder.Resolve(extracted, Path.Combine(Path.GetTempPath(), "dotnet", "dotnet"))); // the same on Linux and macOS
        Assert.Equal(extracted, G3MStudio.Core.ProgramFolder.Resolve(extracted, null));
    }

    [Fact]
    public void OnAndroidTheProgramFolderIsInTheSharedDocumentsFolder()
    {
        Assert.Equal("/storage/emulated/0/Documents/G3MStudio/", G3MStudio.Core.ProgramFolder.OnAndroid("/storage/emulated/0"));
        Assert.Equal("/sdcard/Documents/G3MStudio/", G3MStudio.Core.ProgramFolder.OnAndroid(null));
    }

    [Fact]
    public async Task CheckReadsTheFeedOverHttp()
    {
        using var temp = new TempDir();
        var zip = MakeZip(("a.txt", "new"));
        using var server = new FakeFeed(zip, "1.1.0");
        using var http = new HttpClient();
        var offer = await server.Feed.CheckAsync(http, Current, false, "Windows", "x64", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(server.Offer.Url, offer?.Url);
        Assert.Equal(zip.Length, offer?.Size);
    }

    [Fact]
    public async Task TheCheckReadsAFullPageOfReleases()
    {
        using var server = new FakeFeed([1], "1.1.0");
        using var http = UpdateFeed.Client();
        await server.Feed.CheckAsync(http, Current, false, "Windows", "x64", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("?per_page=100&page=1", server.Query);
    }

    [Theory]
    [InlineData(403, "x-ratelimit-remaining", "0", "x-ratelimit-reset", "4102444800")]
    [InlineData(429, "Retry-After", "120", null, null)]
    [InlineData(429, null, null, null, null)]
    public async Task ARateLimitSaysWhenToTryAgain(int status, string? header, string? value, string? header2, string? value2)
    {
        using var server = new FakeFeed([1], "1.1.0") { Status = status };
        if (header is not null) server.Headers[header] = value!;
        if (header2 is not null) server.Headers[header2] = value2!;
        using var http = UpdateFeed.Client();
        var error = await Assert.ThrowsAsync<UpdateException>(() => server.Feed.CheckAsync(http, Current, false, "Windows", "x64", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(UpdateError.RateLimited, error.Error);
        Assert.True(error.RetryAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ARefusalThatIsNoRateLimitAndALostNetworkAreHttpErrors()
    {
        using var http = UpdateFeed.Client();
        var server = new FakeFeed([1], "1.1.0") { Status = 403 };
        await Assert.ThrowsAsync<HttpRequestException>(() => server.Feed.CheckAsync(http, Current, false, "Windows", "x64", cancellationToken: TestContext.Current.CancellationToken));
        server.Dispose(); // nothing listens on the port any more
        await Assert.ThrowsAsync<HttpRequestException>(() => server.Feed.CheckAsync(http, Current, false, "Windows", "x64", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AnAuthenticatingProxyGetsTheAccountOfTheUser()
    {
        using var http = UpdateFeed.Client();
        Assert.Same(CredentialCache.DefaultCredentials, HttpClient.DefaultProxy.Credentials);
    }

    [Fact]
    public async Task ACancelledDownloadKeepsItsPartForTheNextTry()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed(Random(200_000), "1.1.0");
        using var http = new HttpClient();
        using var cancel = new CancellationTokenSource();
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, server.Offer.AssetName + ".part"), Random(10), TestContext.Current.CancellationToken);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancel.Token));
        Assert.Equal(10, new FileInfo(Path.Combine(temp.Path, server.Offer.AssetName + ".part")).Length);
    }

    [Fact]
    public async Task DownloadVerifiesTheDigestAndLeavesOnlyTheZip()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed(Random(200_000), "1.1.0");
        using var http = new HttpClient();
        var zip = await UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(server.Offer.Sha256, await UpdateDownloader.Sha256Async(zip, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal([Path.GetFileName(zip)], Directory.GetFiles(temp.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task InterruptedDownloadResumesWithARangeRequest()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed(Random(200_000), "1.1.0") { CutFirstAfter = 70_000 };
        using var http = new HttpClient();
        await Assert.ThrowsAnyAsync<Exception>(() => UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken));
        var part = Directory.GetFiles(temp.Path, "*.part").Single();
        Assert.InRange(new FileInfo(part).Length, 1, 199_999);

        var zip = await UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(server.Offer.Sha256, await UpdateDownloader.Sha256Async(zip, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(server.Ranges, r => r is not null && r.StartsWith("bytes=", StringComparison.Ordinal) && r.EndsWith('-'));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
    }

    [Fact]
    public async Task InterruptedDownloadRestartsWhenTheServerIgnoresRange()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed(Random(200_000), "1.1.0") { CutFirstAfter = 50_000, IgnoreRange = true };
        using var http = new HttpClient();
        await Assert.ThrowsAnyAsync<Exception>(() => UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken));
        var zip = await UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(server.Offer.Sha256, await UpdateDownloader.Sha256Async(zip, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DigestMismatchDeletesTheFileAndRefusesTheUpdate()
    {
        using var temp = new TempDir();
        var good = Random(10_000);
        using var server = new FakeFeed(good, "1.1.0") { ServedBytes = Random(10_000) };
        var error = await Assert.ThrowsAsync<UpdateException>(() => UpdateDownloader.DownloadAsync(new HttpClient(), server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(UpdateError.DigestMismatch, error.Error);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task ABadResumedPartRestartsOnceAndSucceeds()
    {
        using var temp = new TempDir();
        using var server = new FakeFeed(Random(50_000), "1.1.0");
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, server.Offer.AssetName + ".part"), Random(20_000), TestContext.Current.CancellationToken);
        using var http = new HttpClient();
        var zip = await UpdateDownloader.DownloadAsync(http, server.Offer, temp.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(server.Offer.Sha256, await UpdateDownloader.Sha256Async(zip, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PreReleasesAreOptInAndNeverBeatAHigherVersion()
    {
        static string Release(string version, bool pre) =>
            $$"""{"tag_name":"{{version}}","prerelease":{{pre.ToString().ToLowerInvariant()}},"draft":false,"assets":[{"name":"G3MStudio-Windows-x64-{{version}}.zip","browser_download_url":"https://github.com/o/r/releases/download/{{version}}/G3MStudio-Windows-x64-{{version}}.zip","size":10,"digest":"sha256:abababababababababababababababababababababababababababababababab"}]}""";
        var feed = UpdateFeed.GitHub("o/r");
        var json = "[" + string.Join(",", Release("1.0.0-beta.rc6", true), Release("1.0.1", false), Release("1.1.0-beta.1", true)) + "]";

        Assert.False(new G3MStudio.Core.Settings.AppSettings().UpdatePrereleases);
        Assert.Equal("1.0.1", feed.Pick(json, new SemVer(1, 0, 0, ""), false, "Windows", "x64")?.Version.ToString());
        Assert.Equal("1.1.0-beta.1", feed.Pick(json, new SemVer(1, 0, 0, ""), true, "Windows", "x64")?.Version.ToString());
        Assert.Equal("1.1.0-beta.1", feed.Pick(json, new SemVer(1, 0, 1, ""), true, "Windows", "x64")?.Version.ToString());
        Assert.Null(feed.Pick(json, new SemVer(1, 1, 0, "beta.1"), true, "Windows", "x64"));
        Assert.Null(feed.Pick(json, new SemVer(1, 0, 1, ""), false, "Windows", "x64"));
        Assert.Equal("1.0.1", feed.Pick(json, new SemVer(1, 0, 0, "beta.rc3"), false, "Windows", "x64")?.Version.ToString()); // a pre-release user gets the stable release
        Assert.Null(feed.Pick("[" + Release("1.0.0-beta.rc6", true) + "]", new SemVer(1, 0, 1, ""), true, "Windows", "x64"));
    }

    [Fact]
    public void TheTargetIsTheProgramThatRunsWhateverItsName()
    {
        var root = Path.GetFullPath(Path.Combine("apps", "Tools"));
        var bundle = Path.Combine(root, "Renamed.app");
        Assert.Equal(bundle, UpdateInstaller.Target(Path.Combine(bundle, "Contents", "MacOS", "G3MStudio")));
        Assert.Equal(bundle + ".old-1", UpdateInstaller.Target(Path.Combine(bundle + ".old-1", "Contents", "MacOS", "G3MStudio")));
        var plain = Path.Combine(root, "Editor.exe");
        Assert.Equal(plain, UpdateInstaller.Target(plain));
    }

    [Fact]
    public void FinishReportsOnlyAFailedUpdateAndDeletesOnlyProvenBackups()
    {
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "current");
        var work = Path.Combine(temp.Path, UpdateInstaller.WorkFolder);
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "u.zip.part"), "x");
        File.WriteAllText(target + ".done-1", "x");
        File.WriteAllText(target + ".old-1", "the only working copy");

        using (new FileStream(target + ".update-lock", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            File.WriteAllText(UpdateInstaller.ResultFile(temp.Path), "failed");
            Assert.Null(UpdateInstaller.Finish(target)); // an installation is running: nothing is touched
            Assert.True(Directory.Exists(work));
            Assert.True(File.Exists(target + ".done-1"));
        }

        Assert.Equal("failed", UpdateInstaller.Finish(target));
        Assert.False(Directory.Exists(work));
        Assert.False(File.Exists(target + ".done-1"));
        Assert.True(File.Exists(target + ".old-1"));

        Directory.CreateDirectory(work);
        Assert.Null(UpdateInstaller.Finish(target)); // an interrupted download stays
        Assert.True(Directory.Exists(work));
        File.WriteAllText(UpdateInstaller.ResultFile(temp.Path), "ok\r\n");
        Assert.Null(UpdateInstaller.Finish(target));
        Assert.False(Directory.Exists(work));
    }

    [Theory]
    [InlineData("Editor.exe")]
    [InlineData("G3MStudio.exe")]
    public void StageTakesOnlyTheProgramAndKeepsTheFilesOfTheUser(string name)
    {
        using var temp = new TempDir();
        var target = Program(temp, name, "old");
        var license = Program(temp, "LICENSE", "of the user");
        var zip = Path.Combine(temp.Path, "u.zip");
        var entry = OperatingSystem.IsWindows() ? "G3MStudio.exe" : "G3MStudio";
        File.WriteAllBytes(zip, MakeZip((entry, "new"), ("LICENSE", "of the release")));

        var staged = UpdateInstaller.Stage(zip, target);
        var second = UpdateInstaller.Stage(zip, target);

        Assert.NotEqual(staged, second); // each run has its own folder
        Assert.Equal("new", File.ReadAllText(staged));
        Assert.Equal([staged], Directory.GetFiles(Path.GetDirectoryName(staged)!));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal("of the user", File.ReadAllText(license));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StageOfAnUnusableZipLeavesNothingBehind(bool cutShort)
    {
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "old");
        var bytes = cutShort ? MakeZip(("G3MStudio.exe", new string('x', 5000))) : MakeZip(("other.txt", "b"));
        var zip = Path.Combine(temp.Path, "u.zip");
        File.WriteAllBytes(zip, cutShort ? bytes[..(bytes.Length / 2)] : bytes);

        var error = Assert.Throws<UpdateException>(() => UpdateInstaller.Stage(zip, target));
        Assert.Equal(UpdateError.BadArchive, error.Error);
        Assert.Empty(Directory.GetDirectories(Path.Combine(temp.Path, UpdateInstaller.WorkFolder)));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void ANonWritableFolderIsReportedAndNothingIsReplaced()
    {
        using var temp = new TempDir();
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "program")).FullName;
        var target = Path.Combine(program, "app.exe");
        File.WriteAllText(target, "old");
        var zip = Path.Combine(temp.Path, "u.zip");
        File.WriteAllBytes(zip, MakeZip(("G3MStudio.exe", "new")));

        using (new ReadOnlyFolder(program))
        {
            Assert.SkipWhen(CanWrite(program), "this account can write to the folder anyway (for example root)");
            var error = Assert.Throws<UpdateException>(() => UpdateInstaller.Stage(zip, target));
            Assert.Equal(UpdateError.NotWritable, error.Error);
            Assert.Equal(program, error.Path);
        }
        Assert.Equal("old", File.ReadAllText(target));
        Assert.False(Directory.Exists(Path.Combine(program, UpdateInstaller.WorkFolder)));
    }

    // Real programs, started for real: the running one is replaced, the new one is watched.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunningProgramIsReplacedAndRestoredWhenTheNewOneFails(bool fails)
    {
        using var temp = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "it's 100% & (x86) ü 日本")).FullName;
        var target = Path.Combine(folder, "app.exe");
        var staged = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, UpdateInstaller.WorkFolder, "run")).FullName, "app.exe");
        Dummy(target, Kind.Waits);
        Dummy(staged, fails ? Kind.Fails : Kind.Works);
        var old = await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken);
        var next = await File.ReadAllBytesAsync(staged, TestContext.Current.CancellationToken);
        using var running = Process.Start(new ProcessStartInfo(target, OperatingSystem.IsWindows() ? "-n 30 127.0.0.1" : "") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            void Install() => UpdateInstaller.Install(staged, target, UpdateInstaller.Stamp(target), UpdateInstaller.Start, TimeSpan.FromSeconds(30));
            if (fails) Assert.Equal(UpdateError.StartFailed, Assert.Throws<UpdateException>(Install).Error);
            else Install();

            Assert.Equal(fails ? old : next, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(folder, "*.old-*"));
        }
        finally
        {
            running.Kill();
            await running.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
        // Windows may hold the file of an ended program for a moment.
        for (var i = 0; i < 50 && Directory.GetFiles(folder).Length > 1; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Null(UpdateInstaller.Finish(target));
        }
        Assert.Equal([target], Directory.GetFiles(folder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALockedBackupIsKeptAndNamed(bool fails)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Unix does not lock an open file");
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "old");
        var staged = Program(temp, "new.exe", "new");
        FileStream? held = null;
        Process Start(string _)
        {
            held = new FileStream(Directory.GetFiles(temp.Path, "app.exe.old-*").Single(), FileMode.Open, FileAccess.Read, FileShare.Read);
            return Exit(fails ? 1 : 0);
        }
        try
        {
            void Install() => UpdateInstaller.Install(staged, target, UpdateInstaller.Stamp(target), Start, TimeSpan.FromSeconds(30));
            if (fails)
            {
                var error = Assert.Throws<UpdateException>(Install);
                Assert.Equal(UpdateError.BackupKept, error.Error);
                Assert.Equal(held!.Name, error.Path);
            }
            else Install(); // the update worked: only the old file cannot be removed
        }
        finally { held?.Dispose(); }
        Assert.Equal("old", File.ReadAllText(Directory.GetFiles(temp.Path, "app.exe.old-*").Single()));
        Assert.Equal("new", File.ReadAllText(target));
    }

    [Fact]
    public void AnInstallationRefusesAChangedProgramAndASecondOneAtTheSameTime()
    {
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "old");
        var seen = UpdateInstaller.Stamp(target);
        var staged = Program(temp, "new.exe", "older than what is there now");
        File.WriteAllText(target, "installed meanwhile");
        void Install((long, DateTime) installed) => UpdateInstaller.Install(staged, target, installed, _ => Exit(0), TimeSpan.FromSeconds(30));

        Assert.Equal(UpdateError.Changed, Assert.Throws<UpdateException>(() => Install(seen)).Error);
        using (new FileStream(target + ".update-lock", FileMode.Create, FileAccess.Write, FileShare.None))
            Assert.Throws<IOException>(() => Install(UpdateInstaller.Stamp(target)));
        Assert.Equal("installed meanwhile", File.ReadAllText(target));
        Assert.True(File.Exists(staged));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.old-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMacBundleIsSwappedAndRestoredAsAWhole(bool fails)
    {
        using var temp = new TempDir();
        var target = Path.Combine(temp.Path, "Renamed.app");
        var staged = Path.Combine(temp.Path, "run", "G3MStudio.app");
        foreach (var (app, text) in new[] { (target, "old"), (staged, "newer") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateInstaller.Executable(Directory.CreateDirectory(app).FullName))!);
            File.WriteAllText(UpdateInstaller.Executable(app), text);
        }
        File.WriteAllText(Path.Combine(target, "Contents", "gone.txt"), "old");

        var error = Record.Exception(() => UpdateInstaller.Install(staged, target, UpdateInstaller.Stamp(target), _ => Exit(fails ? 1 : 0), TimeSpan.FromSeconds(30)));

        if (fails) Assert.Equal(UpdateError.StartFailed, Assert.IsType<UpdateException>(error).Error);
        else Assert.Null(error);
        Assert.Equal(fails ? "old" : "newer", File.ReadAllText(UpdateInstaller.Executable(target)));
        Assert.Equal(fails, File.Exists(Path.Combine(target, "Contents", "gone.txt")));
        Assert.Empty(Directory.GetDirectories(temp.Path, "*.old-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyWritesTheResultAndStartsTheOldProgramAfterAFailure(bool fails)
    {
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "old");
        var staged = Program(temp, "new.exe", "new");
        Directory.CreateDirectory(Path.Combine(temp.Path, UpdateInstaller.WorkFolder));
        var started = new List<string>();

        UpdateInstaller.Apply(staged, target, UpdateInstaller.Stamp(target), t =>
        {
            started.Add(File.ReadAllText(t));
            return Exit(fails && started.Count == 1 ? 1 : 0);
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(fails ? "new,old" : "new", string.Join(',', started));
        Assert.Equal(fails ? "failed" : "ok", File.ReadAllText(UpdateInstaller.ResultFile(temp.Path)));
    }

    [Fact]
    public void ATranslocatedMacAppIsNamedAsSuch()
    {
        var error = Assert.Throws<UpdateException>(() => UpdateInstaller.EnsureWritable("/private/var/folders/ab/T/AppTranslocation/1F2E/d"));
        Assert.Equal(UpdateError.Translocated, error.Error);
    }

    [Fact]
    public void AFailedResultNoteDoesNotStopTheProgramFromStartingAgain()
    {
        using var temp = new TempDir();
        var target = Program(temp, "app.exe", "old");
        var staged = Program(temp, "new.exe", "new");
        var started = 0;

        // Without the work folder the note cannot be written.
        UpdateInstaller.Apply(staged, target, UpdateInstaller.Stamp(target), _ => Exit(++started == 1 ? 1 : 0), TimeSpan.FromSeconds(30));

        Assert.Equal(2, started);
    }

    private enum Kind { Works, Fails, Waits }

    // A program of the system on Windows, a script elsewhere: ends well, ends with an error, or keeps running.
    private static void Dummy(string path, Kind kind)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, kind switch { Kind.Works => "hostname.exe", Kind.Fails => "findstr.exe", _ => "ping.exe" }), path);
            return;
        }
        File.WriteAllText(path, "#!/bin/sh\n" + kind switch { Kind.Works => "exit 0\n", Kind.Fails => "exit 1\n", _ => "sleep 30\n" });
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static Process Exit(int code) => Process.Start(OperatingSystem.IsWindows()
        ? new ProcessStartInfo("cmd", ["/d", "/c", "exit " + code]) { CreateNoWindow = true, UseShellExecute = false }
        : new ProcessStartInfo("/bin/sh", ["-c", "exit " + code]) { UseShellExecute = false })!;

    private static string Program(TempDir temp, string name, string text)
    {
        var path = Path.Combine(temp.Path, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static byte[] Random(int size) => RandomNumberGenerator.GetBytes(size);

    private static byte[] MakeZip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) writer.Write(text);
        return stream.ToArray();
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, "probe");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "g3ms-upd-" + Guid.NewGuid().ToString("N")[..8])).FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Removes the right to create files for everyone (ACL on Windows, mode on Unix) until disposed.</summary>
    private sealed class ReadOnlyFolder : IDisposable
    {
        private readonly string _folder;

        public ReadOnlyFolder(string folder)
        {
            _folder = folder;
            if (OperatingSystem.IsWindows()) Icacls("/deny", "*S-1-1-0:(OI)(CI)(WD,AD)");
            else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows()) Icacls("/remove:d", "*S-1-1-0");
            else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        private void Icacls(params string[] args) =>
            Process.Start(new ProcessStartInfo("icacls", [_folder, .. args]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!.WaitForExit();
    }

    /// <summary>Local stand-in for the GitHub releases feed and the asset host, with Range support and fault switches.</summary>
    internal sealed class FakeFeed : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly byte[] _zip;
        private readonly string _json;
        private int _requests;

        public FakeFeed(byte[] zip, string version)
        {
            _zip = zip;
            var port = ((IPEndPoint)Probe()).Port;
            Base = $"http://127.0.0.1:{port}/";
            var name = $"G3MStudio-Windows-x64-{version}.zip";
            Offer = new UpdateOffer(new SemVer(1, 1, 0, ""), name, new Uri(Base + "dl/" + name), zip.Length, Convert.ToHexStringLower(SHA256.HashData(zip)));
            _json = $$"""[{"tag_name":"{{version}}","prerelease":false,"draft":false,"assets":[{"name":"{{name}}","browser_download_url":"{{Offer.Url}}","size":{{zip.Length}},"digest":"sha256:{{Offer.Sha256}}"}]}]""";
            Feed = new UpdateFeed(new Uri(Base + "releases"), Base + "dl/");
            _listener.Prefixes.Add(Base);
            _listener.Start();
            _ = Task.Run(Loop);
        }

        public string Base { get; }

        public UpdateOffer Offer { get; }

        public UpdateFeed Feed { get; }

        public int CutFirstAfter { get; set; } = -1;

        public bool IgnoreRange { get; set; }

        public byte[]? ServedBytes { get; set; }

        public List<string?> Ranges { get; } = [];

        public int Status { get; set; } = 200;

        public Dictionary<string, string> Headers { get; } = [];

        public string? Query { get; private set; }

        private static EndPoint Probe()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var endpoint = l.LocalEndpoint;
            l.Stop();
            return endpoint;
        }

        private async Task Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                Handle(context);
            }
        }

        private void Handle(HttpListenerContext context)
        {
            var response = context.Response;
            if (context.Request.Url!.AbsolutePath == "/releases")
            {
                Query = context.Request.Url.Query;
                response.StatusCode = Status;
                foreach (var (name, value) in Headers) response.AddHeader(name, value);
                var json = Encoding.UTF8.GetBytes(Status == 200 ? _json : "{}");
                response.ContentType = "application/json";
                response.OutputStream.Write(json);
                response.Close();
                return;
            }
            var range = context.Request.Headers["Range"];
            Ranges.Add(range);
            var body = ServedBytes ?? _zip;
            var start = !IgnoreRange && range is not null && range.StartsWith("bytes=", StringComparison.Ordinal) ? long.Parse(range[6..^1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (start > 0)
            {
                response.StatusCode = 206;
                response.AddHeader("Content-Range", $"bytes {start}-{body.Length - 1}/{body.Length}");
            }
            response.ContentLength64 = body.Length - start;
            var cut = Interlocked.Increment(ref _requests) == 1 && CutFirstAfter >= 0;
            response.OutputStream.Write(body, (int)start, cut ? CutFirstAfter : body.Length - (int)start);
            if (cut) response.Abort();
            else response.Close();
        }

        public void Dispose() => _listener.Close();
    }
}
