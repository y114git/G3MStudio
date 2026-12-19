using System.Buffers.Binary;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ModsToolsTests
{
    private static readonly string[] PatchNames = ["first.g3mpatch", "second.g3mpatch"];

    [Theory]
    [InlineData("/games/data.win", ".g3mpatch", "data.g3mpatch")]
    [InlineData("/games/data.win", ".WIN", null)]
    [InlineData(null, ".xdelta", null)]
    public void SaveSuggestsTheOpenFileNameButNeverTheOpenFileItself(string? open, string extension, string? expected) =>
        Assert.Equal(expected, MainWindow.SuggestedName(open, extension));

    [Fact]
    public async Task CreatePatchReportsProgressToOneHundredAndFillsTheCacheFolder()
    {
        using var dir = new TempDir();
        var original = TestData.WriteSample(dir, "original.win", 2, true);
        var modified = TestData.WriteSample(dir, "modified.win", 3, true);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(x => x with { ModBaseEnabled = false });
                var reports = new System.Collections.Concurrent.ConcurrentQueue<(int Done, int Total)>();
                window.PatchProgressProbe = (done, total) => reports.Enqueue((done, total));
                await window.OpenAsync(modified);
                var cache = window.Workspaces.Settings.UserData.Combine("g3mcache");
                Assert.False(Directory.Exists(cache));

                foreach (var name in PatchNames)
                {
                    var patch = dir.File(name);
                    var answers = new Queue<string>([original, patch]);
                    window.FilePicker = (_, _) => Task.FromResult<string?>(answers.Dequeue());
                    await window.CreatePatchAsync();
                    Assert.True(File.Exists(patch), string.Join("; ", window.Notifications.Active.Select(n => n.Text)));
                    Assert.NotEmpty(Directory.GetFiles(cache, "*.g3mcache")); // the first run wrote it, the second one read it
                }

                for (var i = 0; i < 100 && !reports.Contains((100, 100)); i++) await Task.Delay(50, TestContext.Current.CancellationToken);
                Assert.Contains((100, 100), reports);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ABpsPatchOfOneFileGivesTheExpectedBytes()
    {
        using var dir = new TempDir();
        var source = "ABCD"u8.ToArray();
        var target = "ABXD"u8.ToArray();
        // source read 2, target read 'X', source read 1.
        var body = new List<byte> { (byte)'B', (byte)'P', (byte)'S', (byte)'1' };
        body.AddRange(Number(source.Length));
        body.AddRange(Number(target.Length));
        body.AddRange(Number(0));
        body.AddRange(Number(((2 - 1) << 2) | 0));
        body.AddRange(Number(((1 - 1) << 2) | 1));
        body.Add((byte)'X');
        body.AddRange(Number(((1 - 1) << 2) | 0));
        body.AddRange(Crc(source));
        body.AddRange(Crc(target));
        body.AddRange(Crc([.. body]));
        var data = dir.File("data.bin");
        var patch = dir.File("p.bps");
        var output = dir.File("out.bin");
        File.WriteAllBytes(data, source);
        File.WriteAllBytes(patch, [.. body]);

        MainWindow.ApplyBpsFile(data, patch, output);
        Assert.Equal(target, File.ReadAllBytes(output));

        // A source that is not the one the patch was made for leaves no output.
        File.WriteAllBytes(data, "ABCE"u8.ToArray());
        File.Delete(output);
        Assert.Throws<IOException>(() => MainWindow.ApplyBpsFile(data, patch, output));
        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task AMissingXDeltaToolIsExplainedAndNothingIsWritten()
    {
        using var dir = new TempDir();
        var data = TestData.WriteSample(dir, "data.win", 2, true);
        var output = dir.File("out.win");
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(x => x with { Mods = x.Mods with { XDeltaPath = dir.File("no-such-xdelta3.exe") } });
                var answers = new Queue<string>([data, dir.File("p.xdelta"), output]);
                window.FilePicker = (_, _) => Task.FromResult<string?>(answers.Dequeue());
                await window.ApplyXDeltaAsync();
                Assert.Contains(window.Notifications.Active, n => n.Text.Contains("xdelta3 was not found at", StringComparison.Ordinal));
                Assert.Equal(3, answers.Count); // it stopped before any file was asked for
                Assert.False(File.Exists(output));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ApplyXDeltaRunsTheConfiguredProgramAndWritesTheOutputOnSuccess()
    {
        using var dir = new TempDir();
        var data = TestData.WriteSample(dir, "data.win", 2, true);
        var patch = dir.File("p.xdelta");
        await File.WriteAllTextAsync(patch, "patch", TestContext.Current.CancellationToken);
        var output = dir.File("out.win");
        // A stand-in for xdelta3 that writes a marker to its last argument, the output file.
        var tool = dir.File(OperatingSystem.IsWindows() ? "fake-xdelta3.cmd" : "fake-xdelta3");
        await File.WriteAllTextAsync(tool, OperatingSystem.IsWindows()
            ? "@echo off\r\n:next\r\nif \"%~2\"==\"\" goto done\r\nshift\r\ngoto next\r\n:done\r\necho patched>\"%~1\"\r\nexit /b 0\r\n"
            : "#!/bin/sh\nfor last; do :; done\necho patched > \"$last\"\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(x => x with { Mods = x.Mods with { XDeltaPath = tool } });
                var answers = new Queue<string>([data, patch, output]);
                window.FilePicker = (_, _) => Task.FromResult<string?>(answers.Dequeue());
                await window.ApplyXDeltaAsync();
                Assert.Contains(window.Notifications.Active, n => n.Text.Contains(output, StringComparison.Ordinal));
                Assert.Equal("patched", (await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken)).Trim());
                Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp-*"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void XDeltaToolFindsTheConfiguredFileOrOneOnThePath()
    {
        using var dir = new TempDir();
        var tool = dir.File(OperatingSystem.IsWindows() ? "xdelta3.exe" : "xdelta3");
        File.WriteAllText(tool, "");
        Assert.Equal(tool, XDeltaTool.Find(tool));
        Assert.Null(XDeltaTool.Find(dir.File("missing")));
        Assert.Equal(tool, XDeltaTool.Find("", dir.Path));
        Assert.Null(XDeltaTool.Find("", dir.File("empty-folder")));
    }

    // BPS variable length number.
    private static byte[] Number(long n)
    {
        var bytes = new List<byte>();
        while (true)
        {
            var x = (byte)(n & 0x7f);
            n >>= 7;
            if (n == 0)
            {
                bytes.Add((byte)(x | 0x80));
                return [.. bytes];
            }

            bytes.Add(x);
            n--;
        }
    }

    private static byte[] Crc(byte[] data)
    {
        var crc = 0xffffffffu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
        }

        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, ~crc);
        return bytes;
    }
}
