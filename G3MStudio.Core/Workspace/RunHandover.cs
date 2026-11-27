using System.ComponentModel;
using System.Diagnostics;

namespace G3MStudio.Core.Workspace;

/// <summary>What a run does when the game it started ends at once and another process may carry on (Steam starts the game again through its client).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum HandoverMode
{
    Wait,
    DoNotWait,
}

/// <summary>The running processes, so the hand-over check can be tested without real ones.</summary>
public interface IProcessList
{
    /// <summary>Is a process of this program running?</summary>
    bool IsRunning(string exePath);
}

/// <summary>Looks for a running program by the file name of its path, and by the full path where the system lets Studio read it.</summary>
public sealed class SystemProcesses : IProcessList
{
    public static readonly SystemProcesses Instance = new();

    public bool IsRunning(string exePath)
    {
        var full = Path.GetFullPath(exePath);
        // shortcut: under Wine or Proton the process name is the system's, so a Windows game there is found only when its name shows; upgrade when a report needs it.
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited) continue;
                    var path = process.MainModule?.FileName;
                    if (path is null || string.Equals(path, full, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return true;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    return true; // the path is not readable: the same name counts
                }
            }
        }

        return false;
    }
}

/// <summary>How long a game counts as ended at once, how long a follow-up process may take to show, and how often to look.</summary>
public sealed record HandoverTiming(TimeSpan Quick, TimeSpan Grace, TimeSpan Poll)
{
    public static readonly HandoverTiming Default = new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(500));
}

public static class RunHandover
{
    /// <summary>True when the game ended quickly and a process of the same program is running now or shows up within the grace time.</summary>
    public static async Task<bool> RelaunchedAsync(IProcessList processes, string exe, TimeSpan ranFor, HandoverTiming timing, CancellationToken ct = default)
    {
        if (ranFor > timing.Quick) return false;
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            if (processes.IsRunning(exe)) return true;
            if (Stopwatch.GetElapsedTime(start) >= timing.Grace) return false;
            await Task.Delay(timing.Poll, ct);
        }
    }

    /// <summary>Completes when no process of the program runs any more.</summary>
    public static async Task WaitEndAsync(IProcessList processes, string exe, HandoverTiming timing, CancellationToken ct = default)
    {
        while (processes.IsRunning(exe)) await Task.Delay(timing.Poll, ct);
    }

    /// <summary>Does the game folder hold the Steam client library (steam_api*.dll, Steamworks*.dll, libsteam_api.so)?</summary>
    public static bool UsesSteam(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Select(Path.GetFileName).Any(n => n is not null
                && (n.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase) || n.StartsWith("libsteam_api", StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
