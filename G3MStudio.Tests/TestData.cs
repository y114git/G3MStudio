using G3MLib.DataFile;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Models;

namespace G3MStudio.Tests;

/// <summary>A temp folder that is removed with the test.</summary>
public sealed class TempDir : IDisposable
{
    // Each folder sits alone in a parent of its own: a search one level up (a lost data file looks in the sibling folders) never reaches the files of a test running beside it.
    private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "g3mstudio-tests", Guid.NewGuid().ToString("N"));

    public string Path => System.IO.Path.Combine(_root, "work");

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        // Git writes its objects read-only, which blocks the delete on Windows.
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                if (new FileInfo(file).IsReadOnly) System.IO.File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a handle still open in a background export must not fail the test */ }
    }
}

/// <summary>Reads a file another handle holds open for writing. Elsewhere than Windows the held journal carries an exclusive lock that no FileStream can share, so plain cat reads around it.</summary>
public static class HeldFile
{
    public static string ReadAllText(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }

        using var cat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cat", file) { RedirectStandardOutput = true })!;
        var text = cat.StandardOutput.ReadToEnd();
        cat.WaitForExit();
        return text;
    }
}

/// <summary>Reports on the calling thread, so a test can cancel from inside a report.</summary>
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

public static class TestData
{
    /// <summary>A generated data file model: <paramref name="objects"/> objects and as many scripts, no game files needed.</summary>
    public static GameMakerData Create(int objects = 3, bool withCode = false)
    {
        var data = GameMakerData.CreateNew2026LTS();
        if (withCode)
        {
            var group = new CodeImportGroup(data);
            group.QueueReplace("gml_Script_probe", "return 1;");
            group.Import();
        }

#pragma warning disable CA2000 // the data model owns what is added to it
        for (var i = 0; i < objects; i++)
        {
            data.GameObjects.Add(new GameMakerGameObject { Name = data.Strings.MakeString($"obj_{i}") });
            data.Scripts.Add(new GameMakerScript { Name = data.Strings.MakeString($"scr_{i}") });
        }
#pragma warning restore CA2000

        return data;
    }

    /// <summary>Adds a blank 128 by 128 texture page, which new sprites need as a template (a generated file has none).</summary>
    public static void AddPage(GameMakerData data)
    {
        using var canvas = new ImageMagick.MagickImage(ImageMagick.MagickColors.Transparent, 128, 128);
#pragma warning disable CA2000 // the data model owns what is added to it
        data.EmbeddedTextures.Add(new GameMakerEmbeddedTexture
        {
            TextureData = new GameMakerEmbeddedTexture.TexData { Image = G3MLib.DataFile.Util.GMImage.FromMagickImage(canvas).ConvertToPng() },
            TextureWidth = 128,
            TextureHeight = 128,
            Name = new GameMakerString("Texture 0"),
        });
#pragma warning restore CA2000
    }

    public static string Write(string path, GameMakerData data)
    {
        using var stream = File.Create(path);
        G3MStudio.Core.Workspace.PagePixels.EncodeAll(data); // as the save does
        GameMakerIO.Write(stream, data);
        return path;
    }

    public static byte[] Bytes(GameMakerData data)
    {
        using var stream = new MemoryStream();
        G3MStudio.Core.Workspace.PagePixels.EncodeAll(data);
        GameMakerIO.Write(stream, data);
        return stream.ToArray();
    }

    public static string WriteSample(TempDir dir, string name = "data.win", int objects = 3, bool withCode = false)
    {
        using var data = Create(objects, withCode);
        return Write(dir.File(name), data);
    }
}
