using System.Reflection;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Updates;
using G3MStudio.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

/// <summary>Check for a newer release on GitHub, download it, and hand over to the update script.</summary>
public sealed partial class MainWindow
{
    private const string Repository = "y114git/G3MStudio";

    /// <summary>Where Help > Report a Problem leads.</summary>
    public const string IssuesUrl = "https://github.com/" + Repository + "/issues";

    /// <summary>Android's installer for a downloaded apk (the Android head sets it); false when there is none.</summary>
    public static Func<string, bool> PackageInstaller { get; set; } = _ => false;

    /// <summary>Android's installer for the parts of a split package, installed together; the action runs when Android refuses the installation.</summary>
    public static Func<IReadOnlyList<string>, Action, Task<bool>> SplitInstaller { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Replaces the network check (tests set it). Gets the running version.</summary>
    public Func<SemVer, Task<UpdateOffer?>>? UpdateCheck { get; set; }

    /// <summary>Replaces the download and restart once the user agrees (tests set it).</summary>
    public Func<UpdateOffer, Task>? UpdateRunner { get; set; }

    private static string ApkFolder => Path.Combine(Path.GetTempPath(), "updates"); // Android: the app's cache, shared through its FileProvider

    // Read at start: when it differs later, another window or process installed something in between.
    private static readonly (long, DateTime) InstalledProgram = Environment.ProcessPath is { } self ? UpdateInstaller.Stamp(UpdateInstaller.Target(self)) : default;

    /// <summary>The installation that waits for the program to end (Program.Main runs it).</summary>
    public static Action? AfterExit { get; private set; }

    /// <summary>After a restart by the updater: removes its leftovers and says so when it had to restore the old version.</summary>
    private void ReportUpdateResult()
    {
        if (AppCommands.Mobile)
        {
            try
            {
                foreach (var apk in Directory.Exists(ApkFolder) ? Directory.GetFiles(ApkFolder, "*.apk") : []) File.Delete(apk);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the next start tries again
            }

            return;
        }

        _ = InstalledProgram; // read now, before anything else can replace the program
        if (Environment.ProcessPath is { } self && UpdateInstaller.Finish(UpdateInstaller.Target(self)) is { } failure)
            Notify(NotificationLevel.Error, failure.StartsWith("failed ", StringComparison.Ordinal) ? Loc.Current.Format("update.backupKept", ("path", failure["failed ".Length..])) : Loc.Current["update.rolledBack"]);
    }

    public void CheckForUpdates() => CheckForUpdatesAsync().Forget();

    private Task? _updateCheck;

    /// <summary>One check at a time: a second call while the question or the download is open waits for the first instead of asking again.</summary>
    public Task CheckForUpdatesAsync() => _updateCheck is { IsCompleted: false } running ? running : _updateCheck = CheckAsync();

    private async Task CheckAsync()
    {
        var info = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        if (!SemVer.TryParse(info, out var current)) return;
        try
        {
            using var http = UpdateFeed.Client();
            var offer = await (UpdateCheck?.Invoke(current) ?? UpdateFeed.GitHub(Repository).CheckAsync(http, current, Workspaces.Settings.Current.UpdatePrereleases, UpdateFeed.CurrentOs, UpdateFeed.CurrentArch));
            Telemetry.Log(SentryLogLevel.Info, "update check", ("result", offer is null ? "current" : "available"));
            if (offer is null)
            {
                Notify(NotificationLevel.Info, Loc.Current.Format("update.none", ("version", current)));
                return;
            }

            if (!await Confirm(Loc.Current["update.title"], Loc.Current.Format(AppCommands.Mobile ? "update.askMobile" : "update.ask", ("version", offer.Version), ("current", current)))) return;
            await (UpdateRunner?.Invoke(offer) ?? InstallAsync(offer, http));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or TimeoutException or UpdateException or IOException or System.Text.Json.JsonException)
        {
            Telemetry.Log(SentryLogLevel.Warning, "update check", ("result", "failed"), ("error", e.GetType().Name));
            Notify(NotificationLevel.Error, Loc.Current.Format("update.failed", ("reason", Reason(e))));
        }
    }

    private static string Reason(Exception e) => e switch
    {
        TimeoutException => Loc.Current["update.timeout"],
        UpdateException { Error: UpdateError.Unverified } => Loc.Current.Format("update.unverified", ("url", "https://github.com/" + Repository + "/releases")),
        UpdateException { Error: UpdateError.NotWritable } => Loc.Current["update.notWritable"],
        UpdateException { Error: UpdateError.Changed } => Loc.Current["update.changed"],
        UpdateException { Error: UpdateError.Translocated } => Loc.Current["update.translocated"],
        UpdateException { Error: UpdateError.RateLimited, RetryAt: { } retry } => Loc.Current.Format("update.rateLimited", ("time", retry.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))),
        _ => e.Message,
    };

    private async Task<string?> DownloadAsync(HttpClient http, UpdateOffer offer, string folder)
    {
        var text = Loc.Current.Format("update.downloading", ("version", offer.Version));
        if (_exporting is not null) // the progress bar and its Cancel belong to the running task
        {
            Notify(NotificationLevel.Info, text);
            return await UpdateDownloader.DownloadAsync(http, offer, folder);
        }

        string? file = null;
        await WithProgressAsync(text, async (_, token) =>
        {
            try { file = await UpdateDownloader.DownloadAsync(http, offer, folder, token); }
            catch (OperationCanceledException e) when (!token.IsCancellationRequested) { throw new TimeoutException(e.Message, e); }
        });
        return file;
    }

    private async Task InstallAsync(UpdateOffer offer, HttpClient http)
    {
        // Only Android itself may replace an app: the checked apk goes to its installer, which asks the user.
        if (AppCommands.Mobile)
        {
            if (await DownloadAsync(http, offer, ApkFolder) is not { } apk) return;
            if (!PackageInstaller(apk) && !UrlOpener(offer.Url.AbsoluteUri)) Notify(NotificationLevel.Warning, Loc.Current.Format("help.noBrowser", ("url", offer.Url)));
            return;
        }

        var self = Environment.ProcessPath ?? throw new InvalidOperationException("The running program has no path.");
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateError.NotWritable, "G3MStudio runs through the dotnet host.", Path.GetDirectoryName(self)); // a run from source has no program folder to replace
        var target = UpdateInstaller.Target(self);
        var folder = UpdateInstaller.Folder(target);
        UpdateInstaller.EnsureWritable(folder);
        if (await DownloadAsync(http, offer, Path.Combine(folder, UpdateInstaller.WorkFolder)) is not { } zip) return;
        if (UpdateInstaller.Stamp(target) != InstalledProgram) throw new UpdateException(UpdateError.Changed, "The installed program changed since it started.", target);
        var staged = UpdateInstaller.Stage(zip, target);
        var scheduled = false;
        await RestartForUpdateAsync(() =>
        {
            scheduled = true;
            AfterExit = () => UpdateInstaller.Apply(staged, target, InstalledProgram, UpdateInstaller.Start, UpdateInstaller.Watch);
        });
        if (scheduled) return;
        CopyPackage.TryDelete(UpdateInstaller.Folder(staged));
        File.Delete(zip);
    }

    /// <summary>Asks about unsaved changes, then schedules the installation and closes without asking again.</summary>
    internal async Task RestartForUpdateAsync(Action launch)
    {
        if (!await ConfirmCloseAsync()) return;
        launch();
        _closeConfirmed = true; // Do it later and Don't save leave the workspace dirty
        Close();
    }
}
