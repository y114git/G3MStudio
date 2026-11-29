using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text.RegularExpressions;

namespace G3MStudio.Tests;

/// <summary>
/// Heap readings for the memory checks: the live bytes, and heap dumps by the dotnet-gcdump tool for a check that fails only on a CI runner, where the
/// types that grew between two dumps name the leak. Dumps are off unless the HEAP_DUMPS variable names a folder and the tool is on the path.
/// </summary>
internal static partial class HeapDump
{
    /// <summary>
    /// The bytes of live objects after a blocking, compacting full collection. GC.GetTotalMemory also counts the free space between objects, which
    /// grew by 8 MB between two readings on the macOS x64 runner while heap dumps taken at the same points showed 22 KB more live objects.
    /// </summary>
    public static long LiveBytes()
    {
        for (var pass = 0; pass < 2; pass++)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        var info = GC.GetGCMemoryInfo();
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    /// <summary>Dumps the heap of this process into the HEAP_DUMPS folder, or returns null when that is off or the tool fails.</summary>
    public static string? Take(string name)
    {
        if (Environment.GetEnvironmentVariable("HEAP_DUMPS") is not { Length: > 0 } folder) return null;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // a diagnostic must not fail the test it explains
        }

        var path = Path.Combine(folder, name + ".gcdump");
        return Tool($"collect -p {Environment.ProcessId} -o \"{path}\"") is not null && File.Exists(path) ? path : null;
    }

    /// <summary>The types whose bytes grew most from <paramref name="before"/> to <paramref name="after"/>, one line each, or an empty text without both dumps.</summary>
    public static string Growth(string? before, string? after, int top = 25)
    {
        if (before is null || after is null || Types(before) is not { } old || Types(after) is not { } now) return "";
        var grown = now.Select(t => (Type: t.Key, Bytes: t.Value.Bytes - old.GetValueOrDefault(t.Key).Bytes, Count: t.Value.Count - old.GetValueOrDefault(t.Key).Count))
            .Where(t => t.Bytes > 0).OrderByDescending(t => t.Bytes).Take(top);
        return string.Join(Environment.NewLine, grown.Select(t => $"{t.Bytes,12:N0} B {t.Count,8:N0} objects  {t.Type}"));
    }

    // The report lists the bytes, the count and the type of each type on the heap; null when the report fails.
    private static Dictionary<string, (long Bytes, long Count)>? Types(string dump)
    {
        if (Tool($"report \"{dump}\"") is not { } report) return null;
        var types = new Dictionary<string, (long Bytes, long Count)>(StringComparer.Ordinal);
        foreach (Match row in ReportRow().Matches(report))
        {
            var (bytes, count) = (long.Parse(row.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture), long.Parse(row.Groups[2].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture));
            var type = row.Groups[3].Value.Trim();
            var (sumBytes, sumCount) = types.GetValueOrDefault(type);
            types[type] = (sumBytes + bytes, sumCount + count);
        }

        return types;
    }

    private static string? Tool(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet-gcdump", arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (process is null) return null;
            var (text, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                return null;
            }

            _ = error.Result;
            return process.ExitCode == 0 ? text.Result : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // the tool is not installed
        }
    }

    [GeneratedRegex(@"^\s*([\d,]+)\s+([\d,]+)\s+(\S.*)$", RegexOptions.Multiline)]
    private static partial Regex ReportRow();
}
