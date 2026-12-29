using System.Diagnostics;
using System.IO.Compression;

namespace G3MStudio.Core.Updates;

/// <summary>
/// Replaces the program, and nothing else beside it, with the one of a verified zip: staged in a folder of its own run, swapped in by one
/// operation, started and watched, and the old one put back when the new one fails at once.
/// Names beside the program: .g3mstudio-update/ (download, staging, result.txt), &lt;program&gt;.old-&lt;id&gt; (the old program until the new one proved itself),
/// &lt;program&gt;.done-&lt;id&gt; (an old program that only waits to be deleted), &lt;program&gt;.update-lock.
/// </summary>
public static class UpdateInstaller
{
    public const string WorkFolder = ".g3mstudio-update";

    /// <summary>How long the new program must keep running before the old one is deleted.</summary>
    public static readonly TimeSpan Watch = TimeSpan.FromSeconds(5);

    public static string ResultFile(string programDir) => Path.Combine(programDir, WorkFolder, "result.txt");

    /// <summary>The program file at the path it really runs from, or the whole app bundle on macOS.</summary>
    public static string Target(string processPath)
    {
        var exeFolder = Path.GetDirectoryName(processPath);
        var contents = Path.GetDirectoryName(exeFolder);
        var bundle = Path.GetDirectoryName(contents);
        return Path.GetFileName(exeFolder) == "MacOS" && Path.GetFileName(contents) == "Contents" && bundle is not null && Path.GetFileName(bundle).Contains(".app", StringComparison.Ordinal) ? bundle : processPath;
    }

    public static string Folder(string path) => Path.GetDirectoryName(path) ?? throw new InvalidOperationException("The program has no folder.");

    /// <summary>The file that starts the program: the target itself, or the executable inside the bundle.</summary>
    public static string Executable(string target) => Directory.Exists(target) ? Path.Combine(target, "Contents", "MacOS", "G3MStudio") : target;

    /// <summary>Tells one installed program from another: size and time of its executable.</summary>
    public static (long Length, DateTime Written) Stamp(string target)
    {
        var file = new FileInfo(Executable(target));
        return file.Exists ? (file.Length, file.LastWriteTimeUtc) : default;
    }

    /// <summary>
    /// Runs at start: deletes old programs that are only waiting for it, and, when an update left result.txt, the work folder with the
    /// downloaded zip. Returns the text of a failed update ("failed ..."), or null. A work folder without result.txt is kept so an
    /// interrupted download can resume. Does nothing while an installation is running.
    /// </summary>
    public static string? Finish(string target)
    {
        if (Path.GetDirectoryName(target) is not { Length: > 0 } folder) return null;
        var result = ResultFile(folder);
        try
        {
            // Most starts have nothing to clean, and then no lock file appears beside the program.
            var done = Directory.GetFileSystemEntries(folder, Path.GetFileName(target) + ".done-*");
            if (done.Length == 0 && !File.Exists(result)) return null;
            using var held = Lock(target);
            foreach (var old in done) TryDelete(old);
            if (!File.Exists(result)) return null;
            var text = File.ReadAllText(result).Trim();
            Workspace.CopyPackage.TryDelete(Path.Combine(folder, WorkFolder));
            return text.StartsWith("failed", StringComparison.Ordinal) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Throws NotWritable naming the folder when a file cannot be created in it.</summary>
    public static void EnsureWritable(string programDir)
    {
        // Gatekeeper runs a downloaded app that was never moved from a read-only mirror of it.
        if (programDir.Contains("/AppTranslocation/", StringComparison.Ordinal))
            throw new UpdateException(UpdateError.Translocated, "macOS runs the app from a temporary read-only copy.", programDir);
        var probe = Path.Combine(programDir, $".write-test-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new UpdateException(UpdateError.NotWritable, $"Cannot write to {programDir}.", programDir);
        }
    }

    /// <summary>
    /// Extracts the program of the zip into a staging folder of this run and returns its path. Other files of the zip are left out, so
    /// files of the user beside the program stay. Nothing outside the work folder changes.
    /// </summary>
    public static string Stage(string zipPath, string target)
    {
        var folder = Folder(target);
        EnsureWritable(folder);
        var bundle = Directory.Exists(target);
        var name = OperatingSystem.IsWindows() ? "G3MStudio.exe" : "G3MStudio";
        var staging = Directory.CreateDirectory(Path.Combine(folder, WorkFolder, Guid.NewGuid().ToString("N"))).FullName;
        var staged = Path.Combine(staging, bundle ? "G3MStudio.app" : name);
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (bundle) zip.ExtractToDirectory(staging);
                else zip.GetEntry(name)?.ExtractToFile(staged);
            }
            var executable = Executable(staged);
            if (!File.Exists(executable)) throw new InvalidDataException("The program is missing.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
            return staged;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Workspace.CopyPackage.TryDelete(staging);
            throw new UpdateException(UpdateError.BadArchive, "The update file could not be unpacked.", zipPath);
        }
    }

    /// <summary>
    /// Swaps the staged program in, starts it and watches it. The old program is deleted only after the new one kept running for the
    /// watch time or ended without an error; otherwise it is put back and StartFailed is thrown, or BackupKept naming the old program
    /// when it could not be put back. Changed when the installed program is no longer the one this process saw.
    /// </summary>
    public static void Install(string staged, string target, (long, DateTime) installed, Func<string, Process> start, TimeSpan watch)
    {
        using var held = Lock(target);
        if (Stamp(target) != installed) throw new UpdateException(UpdateError.Changed, "The installed program changed since it started.", target);
        var id = Guid.NewGuid().ToString("N");
        var backup = target + ".old-" + id;
        Swap(staged, target, backup);
        try
        {
            using var process = start(target);
            if (process.WaitForExit(watch) && process.ExitCode != 0) throw new InvalidOperationException($"The new version ended with code {process.ExitCode}.");
        }
        catch (Exception failure)
        {
            PutBack(backup, target, staged);
            throw new UpdateException(UpdateError.StartFailed, failure.Message, target);
        }

        try { Delete(backup); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows cannot delete the program this process runs from, but it can rename it for the next start to delete.
            try { File.Move(backup, target + ".done-" + id); }
            catch (Exception locked) when (locked is IOException or UnauthorizedAccessException) { } // held by someone else: the old program stays as it is
        }
    }

    public static Process Start(string target) =>
        Process.Start(new ProcessStartInfo(Executable(target)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) }) ?? throw new InvalidOperationException("Could not start G3MStudio.");

    /// <summary>
    /// Runs after the window closed: Install, then result.txt. After a failure the program that is there again (or the kept old one)
    /// is started, so that it can say what happened.
    /// </summary>
    public static void Apply(string staged, string target, (long, DateTime) installed, Func<string, Process> start, TimeSpan watch)
    {
        var result = ResultFile(Folder(target));
        try
        {
            Install(staged, target, installed, start, watch);
            File.WriteAllText(result, "ok");
        }
        catch (Exception failure)
        {
            var kept = failure is UpdateException { Error: UpdateError.BackupKept } lost ? lost.Path : null;
            try { File.WriteAllText(result, kept is null ? "failed" : "failed " + kept); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the program starts without the note
            try { start(kept ?? target).Dispose(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Nothing is left to show it with; the next start reads result.txt.
            }
        }
    }

    // A file is replaced by one operation, so the program is never missing from its path.
    // shortcut: a macOS bundle takes two renames and is missing between them, renamex_np(RENAME_SWAP) would close that gap.
    private static void Swap(string staged, string target, string backup)
    {
        if (Directory.Exists(target))
        {
            Directory.Move(target, backup);
            try { Directory.Move(staged, target); }
            catch
            {
                PutBack(backup, target);
                throw;
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            try { File.Replace(staged, target, backup); }
            catch when (!File.Exists(target) && File.Exists(backup))
            {
                PutBack(backup, target); // Windows can fail between its two renames
                throw;
            }
        }
        else
        {
            try
            {
                File.Copy(target, backup);
                File.Move(staged, target, true);
            }
            catch
            {
                File.Delete(backup); // the program was not touched, and a partial copy is no backup
                throw;
            }
        }
    }

    // aside takes the new bundle out of the way; a file is simply renamed over.
    private static void PutBack(string backup, string target, string? aside = null)
    {
        try
        {
            if (!Directory.Exists(backup)) File.Move(backup, target, true);
            else
            {
                if (aside is not null) Directory.Move(target, aside);
                Directory.Move(backup, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateError.BackupKept, $"The old version could not be put back. It is here: {backup}", backup);
        }
    }

    private static FileStream Lock(string target) => new(target + ".update-lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);

    // Another window may still run from an old program; a later start gets it.
    private static void TryDelete(string path)
    {
        try { Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }
}
