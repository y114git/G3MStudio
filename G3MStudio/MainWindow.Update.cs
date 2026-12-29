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

    /// <summary>Replaces the network check (tests set it). Gets the running version.</summary>
    public Func<SemVer, Task<UpdateOffer?>>? UpdateCheck { get; set; }

    /// <summary>Replaces the download and restart once the user agrees (tests set it).</summary>
    public Func<UpdateOffer, Task>? UpdateRunner { get; set; }

    private static string ApkFolder => Path.Combine(Path.GetTempPath(), "updates"); // Android: the app's cache, shared through its FileProvider

    /// <summary>After a restart by the update script: removes its leftovers and says so when it had to restore the old version.</summary>
    private void ReportUpdateResult()
    {
        if (AppCommands.Mobile)
        {
            foreach (var apk in Directory.Exists(ApkFolder) ? Directory.GetFiles(ApkFolder, "*.apk") : []) File.Delete(apk);
            return;
        }

        if (Environment.ProcessPath is { } self && UpdateInstaller.Finish(UpdateInstaller.Target(self).Folder) is { } failure)
            Notify(NotificationLevel.Error, Loc.Current[failure == UpdateInstaller.NotClosed ? "update.notClosed" : "update.rolledBack"]);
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
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UpdateException or IOException or System.Text.Json.JsonException)
        {
            Telemetry.Log(SentryLogLevel.Warning, "update check", ("result", "failed"), ("error", e.GetType().Name));
            Notify(NotificationLevel.Error, Loc.Current.Format("update.failed", ("reason", Reason(e))));
        }
    }

    private static string Reason(Exception e) => e switch
    {
        UpdateException { Error: UpdateError.NotWritable } => Loc.Current["update.notWritable"],
        UpdateException { Error: UpdateError.Translocated } => Loc.Current["update.translocated"],
        UpdateException { Error: UpdateError.RateLimited, RetryAt: { } retry } => Loc.Current.Format("update.rateLimited", ("time", retry.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))),
        _ => e.Message,
    };

    private async Task InstallAsync(UpdateOffer offer, HttpClient http)
    {
        // Only Android itself may replace an app: the checked apk goes to its installer, which asks the user.
        if (AppCommands.Mobile)
        {
            Notify(NotificationLevel.Info, Loc.Current.Format("update.downloading", ("version", offer.Version)));
            var apk = await UpdateDownloader.DownloadAsync(http, offer, ApkFolder);
            if (!PackageInstaller(apk) && !UrlOpener(offer.Url.AbsoluteUri)) Notify(NotificationLevel.Warning, Loc.Current.Format("help.noBrowser", ("url", offer.Url)));
            return;
        }

        var self = Environment.ProcessPath ?? throw new InvalidOperationException("The running program has no path.");
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateError.NotWritable, "G3MStudio runs through the dotnet host.", Path.GetDirectoryName(self)); // a run from source has no program folder to replace
        var (program, relaunch) = UpdateInstaller.Target(self);
        UpdateInstaller.EnsureWritable(program);
        var work = Path.Combine(program, UpdateInstaller.WorkFolder);
        Directory.CreateDirectory(work);
        Notify(NotificationLevel.Info, Loc.Current.Format("update.downloading", ("version", offer.Version)));
        var zip = await UpdateDownloader.DownloadAsync(http, offer, work);
        UpdateInstaller.Stage(zip, program);
        var script = UpdateInstaller.WriteScript(program, relaunch, Environment.ProcessId, Directory.CreateTempSubdirectory("g3mstudio-update-").FullName);
        await RestartForUpdateAsync(() => UpdateInstaller.Launch(script));
    }

    /// <summary>Asks about unsaved changes, then starts the update script and closes without asking again.</summary>
    internal async Task RestartForUpdateAsync(Action launch)
    {
        if (!await ConfirmCloseAsync()) return;
        launch();
        _closeConfirmed = true; // Do it later and Don't save leave the workspace dirty
        Close();
    }
}
