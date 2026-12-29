using G3MLib.DataFile.Util;
using G3MLib.Modding.XDelta;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>The xdelta and BPS patch commands of the Mods menu. They work on files on disk and always write a new file; the open data file is never overwritten.</summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan XDeltaTimeout = TimeSpan.FromMinutes(30);

    public void ApplyXDelta() => ApplyXDeltaAsync().Forget();

    public void CreateXDelta() => CreateXDeltaAsync().Forget();

    public void ApplyBps() => ApplyBpsAsync().Forget();

    /// <summary>The xdelta3 program to start (Settings > Mods, else the PATH). Without one the user is told where to set it and null comes back.</summary>
    private string? XDeltaProgram()
    {
        if (Core.Commands.AppCommands.Mobile) return ""; // G3MLib patches in process there
        var configured = ModsSettings.XDeltaPath;
        if (XDeltaTool.Find(configured) is { } found) return found;
        Notify(NotificationLevel.Warning, configured.Length > 0 ? Loc.Current.Format("mods.xdelta.missingAt", ("path", configured)) : Loc.Current["mods.xdelta.missing"]);
        return null;
    }

    /// <summary>Applies an xdelta patch to the open data file (or one picked) and saves the result as a new file.</summary>
    public async Task ApplyXDeltaAsync()
    {
        using var files = new ArchiveInputs();
        if (XDeltaProgram() is not { } program) return;
        var data = Workspaces.Current?.Path ?? await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickData"], false));
        if (data is null || await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.xdelta.pickPatch"], false, ".xdelta"), ".xdelta") is not { } patch
            || await PickPatchFile(Loc.Current["mods.pickDataOut"], true, Path.GetExtension(data)) is not { } output) return;
        if (PickedCopies.SameFile(output, data) || PickedCopies.SameFile(output, patch))
        {
            Notify(NotificationLevel.Warning, Loc.Current["mods.sameFile"]);
            return;
        }

        await RunXDeltaAsync("mods.xdelta.applying", "mods.xdelta.applied", output, (service, target, token) => service.ApplyPatchAsync(data, patch, target, token), program, openResult: true);
    }

    /// <summary>Makes an xdelta patch from the original data file to the open (saved) data file, or to a file picked when none is open.</summary>
    public async Task CreateXDeltaAsync()
    {
        using var files = new ArchiveInputs();
        if (XDeltaProgram() is not { } program) return;
        string? original, modified, temp = null;
        try
        {
            if (Workspaces.Current is { } workspace)
            {
                if (!await UnsavedOkAsync(workspace, "risky.unsavedExport", "mods.needsSave")) return;
                if (await ResolveModBaseAsync(workspace, files) is not var (path, folder)) return;
                (original, modified, temp) = (path, workspace.Path, folder);
            }
            else
            {
                original = await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickOriginal"], false));
                modified = original is null ? null : await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.xdelta.pickModified"], false));
            }

            if (original is null || modified is null || await PickPatchFile(Loc.Current["mods.xdelta.pickPatchOut"], true, ".xdelta") is not { } output) return;
            if (PickedCopies.SameFile(output, original) || PickedCopies.SameFile(output, modified))
            {
                Notify(NotificationLevel.Warning, Loc.Current["mods.sameFile"]);
                return;
            }

            await RunXDeltaAsync("mods.xdelta.creating", "mods.xdelta.created", output, (service, target, token) => service.CreatePatchAsync(original, modified, target, token), program, openResult: false);
        }
        finally
        {
            if (temp is not null) CopyPackage.TryDelete(temp);
        }
    }

    /// <summary>
    /// Runs the program into a temporary file next to <paramref name="output"/> and moves it over the output when it worked: xdelta3 refuses to write onto a file that exists,
    /// and a failed or cancelled run leaves no half file.
    /// </summary>
    private Task RunXDeltaAsync(string titleKey, string doneKey, string output, Func<XDeltaService, string, CancellationToken, Task<XDeltaResult>> run, string program, bool openResult) =>
        RunPatchOutputAsync(titleKey, output, async (destination, token) =>
        {
            using var temp = new TempOutput(destination);
            var result = await run(new XDeltaService(program, XDeltaTimeout), temp.Path, token);
            token.ThrowIfCancellationRequested();
            if (!result.Success) return (false, result.Error);
            temp.MoveOverOutput();
            return (true, Loc.Current.Format(doneKey, ("path", output)));
        }, openResult);

    /// <summary>Applies a BPS patch (the format of many game and ROM patches) to the open data file or one picked, into a new file. The library checks the sizes and CRC32 of the source, the patch and the result.</summary>
    public async Task ApplyBpsAsync()
    {
        using var files = new ArchiveInputs();
        var data = Workspaces.Current?.Path ?? await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickData"], false));
        if (data is null || await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.bps.pickPatch"], false, ".bps"), ".bps") is not { } patch
            || await PickPatchFile(Loc.Current["mods.pickDataOut"], true, Path.GetExtension(data)) is not { } output) return;
        if (PickedCopies.SameFile(output, data) || PickedCopies.SameFile(output, patch))
        {
            Notify(NotificationLevel.Warning, Loc.Current["mods.sameFile"]);
            return;
        }

        await RunPatchOutputAsync("mods.bps.applying", output, async (destination, token) =>
        {
            await Task.Run(() => ApplyBpsFile(data, patch, destination), token);
            return (true, Loc.Current.Format("mods.bps.applied", ("path", output)));
        }, open: true);
    }

    /// <summary>Applies the BPS patch into a temporary file and moves it over the output when it worked; a bad patch or source leaves no output.</summary>
    internal static void ApplyBpsFile(string data, string patch, string output)
    {
        using var temp = new TempOutput(output);
        using (var source = File.OpenRead(data))
        using (var patchStream = File.OpenRead(patch))
        using (var target = new FileStream(temp.Path, FileMode.CreateNew, FileAccess.ReadWrite))
            BPS.ApplyPatch(source, patchStream, target);
        temp.MoveOverOutput();
    }

    /// <summary>A temporary file beside an output: moved over it when the work worked, and removed on dispose either way.</summary>
    private sealed class TempOutput(string output) : IDisposable
    {
        public string Path { get; } = output + ".tmp-" + Guid.NewGuid().ToString("N");

        public void MoveOverOutput() => File.Move(Path, output, true);

        public void Dispose()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a temporary file that stays is only clutter
            }
        }
    }
}
