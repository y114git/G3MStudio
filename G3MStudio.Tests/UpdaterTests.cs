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
    public void FeedPicksTheHighestEligibleZipForThisSystem()
    {
        const string hash = "AB12";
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
        Assert.Equal("?per_page=100", server.Query);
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
            $$"""{"tag_name":"{{version}}","prerelease":{{pre.ToString().ToLowerInvariant()}},"draft":false,"assets":[{"name":"G3MStudio-Windows-x64-{{version}}.zip","browser_download_url":"https://github.com/o/r/releases/download/{{version}}/G3MStudio-Windows-x64-{{version}}.zip","size":10,"digest":"sha256:ab"}]}""";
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
    public void ABundleUpdatesTheFolderThatHoldsTheAppAndStartsTheApp()
    {
        var root = Path.GetFullPath(Path.Combine("apps", "Tools"));
        var exe = Path.Combine(root, "G3MStudio.app", "Contents", "MacOS", "G3MStudio");
        Assert.Equal((root, "G3MStudio.app"), UpdateInstaller.Target(exe));

        var plain = Path.Combine(root, "G3MStudio.exe");
        Assert.Equal((root, "G3MStudio.exe"), UpdateInstaller.Target(plain));
    }

    [Fact]
    public void FinishRemovesTheWorkFolderAndReportsOnlyAFailedUpdate()
    {
        using var temp = new TempDir();
        var work = Path.Combine(temp.Path, UpdateInstaller.WorkFolder);
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "G3MStudio-Windows-x64-1.0.1.zip"), "zip");
        Assert.Null(UpdateInstaller.Finish(temp.Path));
        Assert.True(Directory.Exists(work)); // no script ran, an interrupted download may resume

        File.WriteAllText(UpdateInstaller.ResultFile(temp.Path), "ok\r\n");
        Assert.Null(UpdateInstaller.Finish(temp.Path));
        Assert.False(Directory.Exists(work));

        Directory.CreateDirectory(work);
        File.WriteAllText(UpdateInstaller.ResultFile(temp.Path), "failed\r\n");
        Assert.Equal("failed", UpdateInstaller.Finish(temp.Path));
        Assert.False(Directory.Exists(work));

        Directory.CreateDirectory(work);
        File.WriteAllText(UpdateInstaller.ResultFile(temp.Path), "failed: the app did not exit\r\n");
        Assert.Equal("failed: the app did not exit", UpdateInstaller.Finish(temp.Path));
        Assert.False(Directory.Exists(work));
        Assert.Null(UpdateInstaller.Finish(temp.Path));
    }

    [Fact]
    public void StageExtractsEverythingAndLeavesTheProgramFolderUntouched()
    {
        using var temp = new TempDir();
        var zip = Path.Combine(temp.Path, "u.zip");
        File.WriteAllBytes(zip, MakeZip(("app.cmd", "new"), ("sub/data.txt", "d")));
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "program")).FullName;
        File.WriteAllText(Path.Combine(program, "app.cmd"), "old");

        var staging = UpdateInstaller.Stage(zip, program);
        Assert.Equal("d", File.ReadAllText(Path.Combine(staging, "sub", "data.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(program, "app.cmd")));
    }

    [Fact]
    public void StageOfABrokenZipLeavesNothingBehind()
    {
        using var temp = new TempDir();
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "program")).FullName;
        File.WriteAllText(Path.Combine(program, "app.cmd"), "old");
        var bytes = MakeZip(("app.cmd", new string('x', 5000)), ("b.txt", "b"));
        var zip = Path.Combine(temp.Path, "u.zip");
        File.WriteAllBytes(zip, bytes[..(bytes.Length / 2)]);

        var error = Assert.Throws<UpdateException>(() => UpdateInstaller.Stage(zip, program));
        Assert.Equal(UpdateError.BadArchive, error.Error);
        Assert.False(Directory.Exists(Path.Combine(program, UpdateInstaller.WorkFolder, "new")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(program, "app.cmd")));
    }

    [Fact]
    public void ANonWritableFolderIsReportedAndNothingIsReplaced()
    {
        using var temp = new TempDir();
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "program")).FullName;
        File.WriteAllText(Path.Combine(program, "app.cmd"), "old");
        var zip = Path.Combine(temp.Path, "u.zip");
        File.WriteAllBytes(zip, MakeZip(("app.cmd", "new")));

        using (new ReadOnlyFolder(program))
        {
            Assert.SkipWhen(CanWrite(program), "this account can write to the folder anyway (for example root)");
            var error = Assert.Throws<UpdateException>(() => UpdateInstaller.Stage(zip, program));
            Assert.Equal(UpdateError.NotWritable, error.Error);
            Assert.Equal(program, error.Path);
        }
        Assert.Equal("old", File.ReadAllText(Path.Combine(program, "app.cmd")));
        Assert.False(Directory.Exists(Path.Combine(program, UpdateInstaller.WorkFolder)));
    }

    [Fact]
    public async Task ScriptWaitsForTheAppThenReplacesFilesAndRestarts()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows script");
        using var temp = new TempDir();
        var program = Program(temp, ("app.cmd", Marker), ("data.txt", "old"), ("keep.txt", "keep"));
        var zip = Path.Combine(temp.Path, "u.zip");
        await File.WriteAllBytesAsync(zip, MakeZip(("app.cmd", Marker), ("data.txt", "new"), ("sub/extra.txt", "extra")), TestContext.Current.CancellationToken);
        UpdateInstaller.Stage(zip, program);

        using var stub = Process.Start(new ProcessStartInfo("ping", "-n 4 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        UpdateInstaller.Launch(UpdateInstaller.WriteScript(program, "app.cmd", stub.Id, Path.Combine(temp.Path, "script")));
        await Task.Delay(1000, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("old", (await File.ReadAllTextAsync(Path.Combine(program, "data.txt"), TestContext.Current.CancellationToken)));

        await stub.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        await WaitFor(() => File.Exists(Path.Combine(program, "started.txt")));
        Assert.Equal("ok", await ReadResultAsync(program));
        Assert.Equal("new", (await File.ReadAllTextAsync(Path.Combine(program, "data.txt"), TestContext.Current.CancellationToken)));
        Assert.Equal("extra", (await File.ReadAllTextAsync(Path.Combine(program, "sub", "extra.txt"), TestContext.Current.CancellationToken)));
        Assert.Equal("keep", (await File.ReadAllTextAsync(Path.Combine(program, "keep.txt"), TestContext.Current.CancellationToken)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(program, UpdateInstaller.WorkFolder), "old*"));
        Assert.False(Directory.Exists(Path.Combine(program, UpdateInstaller.WorkFolder, "new")));
    }

    [Fact]
    public async Task ScriptReplacesTheExecutableOfARunningProgramFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows script");
        using var temp = new TempDir();
        var system = Environment.SystemDirectory;
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "Program Files (x86) 100% ü 日本")).FullName;
        var exe = Path.Combine(program, "app.exe");
        File.Copy(Path.Combine(system, "ping.exe"), exe);
        var replacement = await File.ReadAllBytesAsync(Path.Combine(system, "hostname.exe"), TestContext.Current.CancellationToken);
        var staged = Directory.CreateDirectory(Path.Combine(program, UpdateInstaller.WorkFolder, "new")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(staged, "app.exe"), replacement, TestContext.Current.CancellationToken);

        using var running = Process.Start(new ProcessStartInfo(exe, "-n 4 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        Assert.Throws<UnauthorizedAccessException>(() => File.Delete(exe));
        UpdateInstaller.Launch(UpdateInstaller.WriteScript(program, "app.exe", running.Id, Path.Combine(temp.Path, "script")));

        await running.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        await WaitFor(() => File.Exists(UpdateInstaller.ResultFile(program)));
        Assert.Equal("ok", await ReadResultAsync(program));
        Assert.Equal(replacement, (await File.ReadAllBytesAsync(exe, TestContext.Current.CancellationToken)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(program, UpdateInstaller.WorkFolder), "old*"));
    }

    [Fact]
    public async Task AWindowStillRunningFromTheLastUpdateDoesNotBringItsVersionBack()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows script");
        using var temp = new TempDir();
        var program = Program(temp, ("app.exe", "current"));
        var leftover = Path.Combine(Directory.CreateDirectory(Path.Combine(program, UpdateInstaller.WorkFolder, "old")).FullName, "app.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), leftover);
        var next = await File.ReadAllBytesAsync(Path.Combine(Environment.SystemDirectory, "hostname.exe"), TestContext.Current.CancellationToken);
        var staged = Directory.CreateDirectory(Path.Combine(program, UpdateInstaller.WorkFolder, "new")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(staged, "app.exe"), next, TestContext.Current.CancellationToken);
        using var second = Process.Start(new ProcessStartInfo(leftover, "-n 6 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

        UpdateInstaller.Launch(UpdateInstaller.WriteScript(program, "app.exe", 99999999, Path.Combine(temp.Path, "script")));
        await WaitFor(() => File.Exists(UpdateInstaller.ResultFile(program)));

        Assert.Equal("ok", await ReadResultAsync(program));
        Assert.Equal(next, await File.ReadAllBytesAsync(Path.Combine(program, "app.exe"), TestContext.Current.CancellationToken));
        await second.WaitForExitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ScriptRollsBackWhenAFileCannotBeReplaced()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows script");
        using var temp = new TempDir();
        var program = Program(temp, ("app.cmd", Marker), ("a.txt", "old a"), ("b.txt", "old b"));
        var staged = Directory.CreateDirectory(Path.Combine(program, UpdateInstaller.WorkFolder, "new")).FullName;
        foreach (var (name, text) in new[] { ("a.txt", "new a"), ("b.txt", "new b"), ("c.txt", "new c") })
            await File.WriteAllTextAsync(Path.Combine(staged, name), text, TestContext.Current.CancellationToken);

        using (new FileStream(Path.Combine(program, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            using var stub = Process.Start(new ProcessStartInfo("ping", "-n 2 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
            UpdateInstaller.Launch(UpdateInstaller.WriteScript(program, "app.cmd", stub.Id, Path.Combine(temp.Path, "script")));
            await WaitFor(() => File.Exists(Path.Combine(program, "started.txt")));
        }
        Assert.StartsWith("failed", await ReadResultAsync(program), StringComparison.Ordinal);
        Assert.Equal("old a", (await File.ReadAllTextAsync(Path.Combine(program, "a.txt"), TestContext.Current.CancellationToken)));
        Assert.Equal("old b", (await File.ReadAllTextAsync(Path.Combine(program, "b.txt"), TestContext.Current.CancellationToken)));
        Assert.False(File.Exists(Path.Combine(program, "c.txt")));
        Assert.False(Directory.Exists(Path.Combine(program, UpdateInstaller.WorkFolder, "new")));
    }

    [Fact]
    public async Task ShellScriptReplacesFilesAndRestarts()
    {
        var sh = OperatingSystem.IsWindows() ? @"C:\Program Files\Git\usr\bin\sh.exe" : "/bin/sh";
        Assert.SkipUnless(File.Exists(sh), "no sh available");
        using var temp = new TempDir();
        var program = Path.Combine(temp.Path, "program").Replace('\\', '/');
        Directory.CreateDirectory(program);
        await File.WriteAllTextAsync(Path.Combine(program, "app.sh"), "#!/bin/sh\necho old > \"$(dirname \"$0\")/started.txt\"\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(program, "data.txt"), "old", TestContext.Current.CancellationToken);
        var staged = Directory.CreateDirectory(Path.Combine(program, UpdateInstaller.WorkFolder, "new", "sub")).Parent!.FullName;
        await File.WriteAllTextAsync(Path.Combine(staged, "app.sh"), "#!/bin/sh\necho new > \"$(dirname \"$0\")/started.txt\"\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(staged, "data.txt"), "new", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(staged, "app.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await File.WriteAllTextAsync(Path.Combine(staged, "sub", "it's.txt"), "quote", TestContext.Current.CancellationToken);

        // The script waits on a pid that is already gone, then swaps; sh must not use the Windows pid space, so give it an unused one.
        await RunShell(sh, temp, UpdateInstaller.UnixScript(program, "app.sh", 99999999, ["app.sh", "data.txt", Path.Combine("sub", "it's.txt")]));
        await WaitFor(() => File.Exists(Path.Combine(program, "started.txt")));

        Assert.Equal("ok", await ReadResultAsync(program));
        Assert.Equal("new", (await File.ReadAllTextAsync(Path.Combine(program, "data.txt"), TestContext.Current.CancellationToken)));
        Assert.Equal("new", (await File.ReadAllTextAsync(Path.Combine(program, "started.txt"), TestContext.Current.CancellationToken)).Trim());
        Assert.Equal("quote", (await File.ReadAllTextAsync(Path.Combine(program, "sub", "it's.txt"), TestContext.Current.CancellationToken)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(program, UpdateInstaller.WorkFolder), "old*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAppBundleIsSwappedAsAWholeAndRestoredAsAWhole(bool fail)
    {
        var sh = OperatingSystem.IsWindows() ? @"C:\Program Files\Git\usr\bin\sh.exe" : "/bin/sh";
        Assert.SkipUnless(File.Exists(sh), "no sh available");
        using var temp = new TempDir();
        var program = Path.Combine(temp.Path, "program").Replace('\\', '/');
        var staged = program + "/" + UpdateInstaller.WorkFolder + "/new";
        foreach (var (path, text) in new[] { (program + "/G3MStudio.app/Contents/gone.txt", "old"), (program + "/G3MStudio.app/Contents/Info.plist", "old"), (staged + "/G3MStudio.app/Contents/Info.plist", "new") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
        }
        var items = UpdateInstaller.Items(staged);
        if (fail) items.Add("zz-missing"); // its move fails after the bundle was already swapped

        await RunShell(sh, temp, UpdateInstaller.UnixScript(program, "none", 99999999, items));

        Assert.Equal(fail ? "failed" : "ok", await ReadResultAsync(program));
        Assert.Equal(fail ? "old" : "new", await File.ReadAllTextAsync(program + "/G3MStudio.app/Contents/Info.plist", TestContext.Current.CancellationToken));
        Assert.Equal(fail, File.Exists(program + "/G3MStudio.app/Contents/gone.txt"));
        Assert.False(Directory.Exists(program + "/G3MStudio.app/G3MStudio.app"));
    }

    [Fact]
    public void ATranslocatedMacAppIsNamedAsSuch()
    {
        var error = Assert.Throws<UpdateException>(() => UpdateInstaller.EnsureWritable("/private/var/folders/ab/T/AppTranslocation/1F2E/d"));
        Assert.Equal(UpdateError.Translocated, error.Error);
    }

    private static async Task RunShell(string sh, TempDir temp, string text)
    {
        var script = Path.Combine(temp.Path, "update.sh");
        await File.WriteAllTextAsync(script, text.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        var start = new ProcessStartInfo(sh, [script.Replace('\\', '/')]) { UseShellExecute = false, CreateNoWindow = true };
        // The script calls mv, rm, nohup and dirname: on Windows they live next to Git's sh, which a plain PATH may not list.
        if (OperatingSystem.IsWindows()) start.Environment["PATH"] = Path.GetDirectoryName(sh) + ";" + Environment.GetEnvironmentVariable("PATH");
        using var run = Process.Start(start)!;
        await run.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private const string Marker = "@echo off\r\necho started> \"%~dp0started.txt\"\r\nexit\r\n";

    private static string Program(TempDir temp, params (string Name, string Text)[] files)
    {
        var program = Directory.CreateDirectory(Path.Combine(temp.Path, "program")).FullName;
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(program, name), text);
        return program;
    }

    /// <summary>The script's result file; the script may still hold it open for a moment after it appears, so a locked file is tried again.</summary>
    private static async Task<string> ReadResultAsync(string program)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return (await File.ReadAllTextAsync(UpdateInstaller.ResultFile(program), TestContext.Current.CancellationToken)).Trim();
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(100);
        Assert.True(condition(), "timed out");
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
