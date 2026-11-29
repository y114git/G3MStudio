using Avalonia.Controls;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Audio;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

#pragma warning disable CA2000 // the data model owns what is added to it
/// <summary>Sounds whose audio is outside the data file: found beside it, read from an audio group file or a streamed file, and played by the same player. The files are generated, no game data.</summary>
public sealed class ExternalAudioTests
{
    private static readonly byte[] Streamed = AudioCodec.Encode(new PcmAudio([.. Enumerable.Repeat(0.25f, 8000)], 1, 8000), "wav");

    // An audiogroupN.dat made by hand: FORM, one AUDO chunk, a pointer table and the entries (size, bytes, padded to four).
    internal static void WriteGroup(string path, params byte[][] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var chunk = 4 + (4 * entries.Length) + entries.Sum(e => 4 + ((e.Length + 3) & ~3));
        writer.Write("FORM"u8);
        writer.Write(8 + chunk);
        writer.Write("AUDO"u8);
        writer.Write(chunk);
        writer.Write(entries.Length);
        var at = 16 + 4 + (4 * entries.Length);
        foreach (var entry in entries)
        {
            writer.Write(at);
            at += 4 + ((entry.Length + 3) & ~3);
        }

        foreach (var entry in entries)
        {
            writer.Write(entry.Length);
            writer.Write(entry);
            writer.Write(new byte[((entry.Length + 3) & ~3) - entry.Length]);
        }

        File.WriteAllBytes(path, stream.ToArray());
    }

    private sealed record Fixture(WorkspaceService Service, Workspace Workspace, string Folder, GameMakerSound Group, GameMakerSound Stream, GameMakerSound Inside);

    private static async Task<Fixture> Make(TempDir dir, bool groupFile = true, bool streamFile = true, bool storedPath = true)
    {
        using (var data = TestData.Create(0))
        {
            data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("audiogroup_default"), Path = data.Strings.MakeString("") }); // group 0 is the data file itself
            var group = new GameMakerAudioGroup { Name = data.Strings.MakeString("ag_music"), Path = data.Strings.MakeString(storedPath ? "audiogroup1.dat" : "") }; // before GameMaker 2024 the data file names no group file
            data.AudioGroups.Add(group);
            var id = data.AudioGroups.Count - 1;
            var inside = new GameMakerEmbeddedAudio { Data = Streamed };
            data.EmbeddedAudio.Add(inside);
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_group"), AudioGroup = group, AudioID = 0, AudioLength = 1 });
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_stream"), File = data.Strings.MakeString("mus_stream.wav"), AudioID = -1, Flags = GameMakerSound.AudioEntryFlags.Regular, AudioLength = 1 });
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_inside"), AudioFile = inside, AudioID = 0, AudioLength = 1 });
            TestData.Write(dir.File("data.win"), data);
            Assert.True(id > 0, "the group must not be the default one");
        }

        if (groupFile) WriteGroup(dir.File("audiogroup1.dat"), Streamed);
        if (streamFile) await File.WriteAllBytesAsync(dir.File("mus_stream.wav"), Streamed, TestContext.Current.CancellationToken);
        var service = new WorkspaceService(new UserData(dir.File("user")), RecentFiles.Load(new UserData(dir.File("user"))));
        await service.OpenAsync(dir.File("data.win"), cancellationToken: TestContext.Current.CancellationToken);
        var workspace = Assert.IsType<Workspace>(service.Current);
        GameMakerSound Sound(string name) => workspace.Data.Sounds.Single(s => s.Name.Content == name);
        return new Fixture(service, workspace, dir.Path, Sound("snd_group"), Sound("snd_stream"), Sound("snd_inside"));
    }

    [Fact]
    public async Task AnAudioGroupEntryAndAStreamedFileAreFoundBesideTheDataFileAndRead()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var external = f.Workspace.ExternalAudio;

        var group = external.Locate(f.Group)!;
        Assert.Equal((ExternalKind.Group, true), (group.Kind, group.Exists));
        Assert.Equal(dir.File("audiogroup1.dat"), group.Path);
        Assert.Equal(Streamed, external.Load(f.Group)); // the entry, not the whole file

        var stream = external.Locate(f.Stream)!;
        Assert.Equal((ExternalKind.Streamed, true), (stream.Kind, stream.Exists));
        Assert.Equal(dir.File("mus_stream.wav"), stream.Path);
        Assert.Equal(Streamed, external.Load(f.Stream));

        Assert.Null(external.Locate(f.Inside)); // its audio is in the data file
        Assert.Null(external.Load(f.Inside));
    }

    [Fact]
    public async Task AMissingFileKeepsTheExpectedPathAndLoadsNothing()
    {
        using var dir = new TempDir();
        var f = await Make(dir, groupFile: false, streamFile: false);
        var external = f.Workspace.ExternalAudio;
        Assert.Equal((dir.File("audiogroup1.dat"), false), (external.Locate(f.Group)!.Path, external.Locate(f.Group)!.Exists));
        Assert.Equal((dir.File("mus_stream.wav"), false), (external.Locate(f.Stream)!.Path, external.Locate(f.Stream)!.Exists));
        Assert.Null(external.Load(f.Group));
        Assert.Null(external.Load(f.Stream));
    }

    [Fact]
    public async Task ANameThatLeavesTheFolderOfTheDataFileIsNotLookedUpAndAnEndingIsAddedWhenTheNameHasNone()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var external = f.Workspace.ExternalAudio;
        f.Stream.File = new GameMakerString("../outside.ogg");
        Assert.Null(external.Locate(f.Stream));
        f.Stream.File = new GameMakerString("mus_bare");
        File.WriteAllBytes(dir.File("mus_bare.ogg"), [(byte)'O', (byte)'g', (byte)'g', (byte)'S']);
        Assert.Equal(dir.File("mus_bare.ogg"), external.Locate(f.Stream)!.Path);
    }

    [Fact]
    public async Task TheGroupFileIsClosedWhenTheCacheIsLetGo()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        Assert.NotNull(f.Workspace.ExternalAudio.Load(f.Group));
        f.Workspace.ExternalAudio.Dispose();
        File.WriteAllBytes(dir.File("audiogroup1.dat"), [1]);
        Assert.Null(f.Workspace.ExternalAudio.Load(f.Group)); // and what is in the file now is not an audio group file: nothing, no exception
    }

    private static readonly byte[] Replacement = AudioCodec.Encode(new PcmAudio([.. Enumerable.Repeat(-0.5f, 4000)], 1, 8000), "wav");

    private static byte[] Entry(string groupFile)
    {
        using var file = G3MLib.Modding.Resources.AudioGroupFile.Open(groupFile);
        return file.GetEntry(0).ToArray();
    }

    [Fact]
    public async Task ReplacingAGroupSoundWritesTheGroupFileOnlyWhenTheDataFileIsSaved()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var group = dir.File("audiogroup1.dat");
        var before = await File.ReadAllBytesAsync(group, TestContext.Current.CancellationToken);
        var pipeline = new SavePipeline(new UserData(dir.File("user")));

        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));
        Assert.Equal(Replacement, f.Workspace.ExternalAudio.Load(f.Group)); // the player sees it at once
        Assert.Equal(before, await File.ReadAllBytesAsync(group, TestContext.Current.CancellationToken)); // the file is not touched yet
        Assert.True(f.Workspace.ExternalAudio.HasPending);

        f.Workspace.History.Undo();
        Assert.Equal(Streamed, f.Workspace.ExternalAudio.Load(f.Group));
        Assert.False(f.Workspace.ExternalAudio.HasPending);
        Assert.Equal(before, await File.ReadAllBytesAsync(group, TestContext.Current.CancellationToken));

        f.Workspace.History.Redo();
        var saved = await f.Workspace.SaveAsync(pipeline, null, TestContext.Current.CancellationToken);
        Assert.True(saved.Saved, saved.Message);
        Assert.Equal(Replacement, Entry(group));
        Assert.False(f.Workspace.ExternalAudio.HasPending);
        Assert.Equal(before, await File.ReadAllBytesAsync(pipeline.BackupSlot(group, 1), TestContext.Current.CancellationToken)); // the old file is kept like the data file's

        await f.Service.OpenAsync(dir.File("data.win"), cancellationToken: TestContext.Current.CancellationToken);
        var reopened = Assert.IsType<Workspace>(f.Service.Current);
        Assert.Equal(Replacement, reopened.ExternalAudio.Load(reopened.Data.Sounds.Single(s => s.Name.Content == "snd_group")));
    }

    [Fact]
    public async Task UndoingAReplaceAfterItWasSavedPutsTheOriginalEntryBackOnTheNextSave()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var group = dir.File("audiogroup1.dat");
        var pipeline = new SavePipeline(new UserData(dir.File("user")));

        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));
        Assert.True((await f.Workspace.SaveAsync(pipeline, null, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(Replacement, Entry(group));

        f.Workspace.History.Undo();
        Assert.True(f.Workspace.ExternalAudio.HasPending);
        Assert.Equal(Streamed, f.Workspace.ExternalAudio.Load(f.Group));
        Assert.True((await f.Workspace.SaveAsync(pipeline, null, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(Streamed, Entry(group));
    }

    [Fact]
    public async Task UndoingTheSecondOfTwoReplacesBeforeTheSaveWritesTheFirst()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var group = dir.File("audiogroup1.dat");
        var second = AudioCodec.Encode(new PcmAudio([.. Enumerable.Repeat(0.75f, 2000)], 1, 8000), "wav");

        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", second)));
        f.Workspace.History.Undo();
        Assert.Equal(Replacement, f.Workspace.ExternalAudio.Load(f.Group));
        Assert.True((await f.Workspace.SaveAsync(new SavePipeline(new UserData(dir.File("user"))), null, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(Replacement, Entry(group));
    }

    [Fact]
    public async Task SaveAsIntoAnotherFolderWritesTheReplacedAudioBesideTheCopyAndKeepsTheOriginalPending()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        var pipeline = new SavePipeline(new UserData(dir.File("user")));
        var groupBefore = await File.ReadAllBytesAsync(dir.File("audiogroup1.dat"), TestContext.Current.CancellationToken);
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));

        Directory.CreateDirectory(dir.File("copy"));
        var saved = await f.Workspace.SaveCopyAsync(pipeline, dir.File("copy/data.win"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(saved.Saved, saved.Message);
        Assert.Equal(Replacement, Entry(dir.File("copy/audiogroup1.dat")));
        Assert.Equal(groupBefore, await File.ReadAllBytesAsync(dir.File("audiogroup1.dat"), TestContext.Current.CancellationToken)); // the open file keeps its own files
        Assert.True(f.Workspace.ExternalAudio.HasPending);
        await f.Service.OpenAsync(dir.File("copy/data.win"), cancellationToken: TestContext.Current.CancellationToken);
        var reopened = Assert.IsType<Workspace>(f.Service.Current);
        Assert.Equal(Replacement, reopened.ExternalAudio.Load(reopened.Data.Sounds.Single(s => s.Name.Content == "snd_group")));
    }

    [Fact]
    public async Task SaveAsIntoTheSameFolderIsRefusedWhileGroupAudioIsPendingAndWritesNothing()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));

        var result = await f.Workspace.SaveCopyAsync(new SavePipeline(new UserData(dir.File("user"))), dir.File("other.win"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((false, SaveFailure.GroupAudioPending), (result.Saved, result.Failure));
        Assert.False(File.Exists(dir.File("other.win")));
        Assert.Equal(Streamed, Entry(dir.File("audiogroup1.dat")));
        Assert.True(f.Workspace.ExternalAudio.HasPending);
    }

    [Fact]
    public async Task TheRunCopyGetsTheReplacedAudioInThrowawayGroupFilesAndTheModelKeepsItsGroupName()
    {
        using var dir = new TempDir();
        var f = await Make(dir);
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));

        var result = await f.Workspace.SaveCopyAsync(new SavePipeline(new UserData(dir.File("user"))), dir.File("g3mstudio_run.tmp"), runCopy: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Saved, result.Message);
        Assert.Equal(Replacement, Entry(dir.File(ExternalAudio.RunPrefix + "audiogroup1.dat")));
        Assert.Equal(Streamed, Entry(dir.File("audiogroup1.dat")));
        Assert.Equal("audiogroup1.dat", f.Workspace.Data.AudioGroups[1].Path.Content); // only the copy points at the throwaway file
        using var copy = await GameMakerIO.ReadAsync(dir.File("g3mstudio_run.tmp"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(ExternalAudio.RunPrefix + "audiogroup1.dat", copy.AudioGroups[1].Path.Content);
        Assert.True(f.Workspace.ExternalAudio.HasPending);
    }

    [Fact]
    public async Task AGameThatNamesNoGroupFileStillCopiesItsReplacedAudioAndItsRunSaysItPlaysTheSavedAudio()
    {
        using var dir = new TempDir();
        var f = await Make(dir, storedPath: false);
        var pipeline = new SavePipeline(new UserData(dir.File("user")));
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));
        Assert.True(f.Workspace.ExternalAudio.RunPlaysSavedAudio);

        Directory.CreateDirectory(dir.File("copy"));
        var saved = await f.Workspace.SaveCopyAsync(pipeline, dir.File("copy/data.win"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(saved.Saved, saved.Message);
        Assert.Equal(Replacement, Entry(dir.File("copy/audiogroup1.dat")));

        var run = await f.Workspace.SaveCopyAsync(pipeline, dir.File("g3mstudio_run.tmp"), runCopy: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(run.Saved, run.Message);
        Assert.False(File.Exists(dir.File(ExternalAudio.RunPrefix + "audiogroup1.dat"))); // the game would never load it
        Assert.True(f.Workspace.ExternalAudio.HasPending);
    }

    [Fact]
    public void AnAudioEditOnAModelWithoutAWorkspaceThrowsAClearError()
    {
        using var data = TestData.Create(0);
        var error = Assert.Throws<InvalidOperationException>(() => ExternalAudio.Require(data));
        Assert.Contains("no workspace", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedSaveLeavesTheDataFileAndTheGroupFileAsTheyWereAndTheEditPending()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix rename ignores the read-only flag of the target, so the save would not fail.
        using var dir = new TempDir();
        var f = await Make(dir);
        var (data, group) = (dir.File("data.win"), dir.File("audiogroup1.dat"));
        var (dataBefore, groupBefore) = (await File.ReadAllBytesAsync(data, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(group, TestContext.Current.CancellationToken));
        Assert.True(f.Workspace.Edit(new ReplaceAudioCommand("snd_group", Replacement)));
        File.SetAttributes(data, FileAttributes.ReadOnly); // the data file is replaced after the group file, so this fails the save late
        try
        {
            var result = await f.Workspace.SaveAsync(new SavePipeline(new UserData(dir.File("user"))), null, TestContext.Current.CancellationToken);
            Assert.False(result.Saved);
        }
        finally
        {
            File.SetAttributes(data, FileAttributes.Normal);
        }

        Assert.Equal(dataBefore, await File.ReadAllBytesAsync(data, TestContext.Current.CancellationToken));
        Assert.Equal(groupBefore, await File.ReadAllBytesAsync(group, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.g3mnew"));
        Assert.True(f.Workspace.ExternalAudio.HasPending);
        Assert.Equal(Replacement, f.Workspace.ExternalAudio.Load(f.Group));
    }

    [Fact]
    public async Task TheSoundTabPlaysAGroupEntryAndAStreamedFileAndANoteNamesAMissingOne()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var output = AudioPlaybackTests.UseNullDevice();
            var f = await Make(dir);
            try
            {
                foreach (var sound in new[] { f.Group, f.Stream })
                {
                    var view = new SoundPlayerView(sound, _ => throw new InvalidOperationException("the system player must not open"), () => new AudioOptions(), f.Workspace.ExternalAudio);
                    var window = new Window { Width = 600, Height = 500, Content = view };
                    window.Show();
                    try
                    {
                        var play = AudioPlaybackTests.Find<Button>(view, "PlaySound");
                        Assert.True(play.IsEnabled);
                        Assert.Contains(f.Folder, view.Status, StringComparison.Ordinal);
                        await view.Transport!.PlayPauseAsync(); // read and decoded on a pool thread
                        Assert.True(output.IsPlaying);
                        Assert.Contains("0:01.0", view.Transport.TimeText, StringComparison.Ordinal);
                        view.StopPlayback();
                    }
                    finally
                    {
                        window.Close();
                    }
                }

                File.Delete(dir.File("mus_stream.wav"));
                var missing = new SoundPlayerView(f.Stream, _ => true, () => new AudioOptions(), f.Workspace.ExternalAudio);
                Assert.Null(missing.Transport);
                Assert.False(AudioPlaybackTests.Find<Button>(missing, "PlaySound").IsEnabled);
                Assert.Equal(Loc.Current.Format("sounds.outside", ("file", dir.File("mus_stream.wav"))), missing.Status); // the note keeps the expected path
                var without = new SoundPlayerView(f.Group, _ => true); // no reader given: as before
                Assert.Null(without.Transport);
            }
            finally
            {
                AudioDevices.Shutdown();
            }
        });
    }
}
