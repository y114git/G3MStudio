using G3MStudio.Core.Workspace;

namespace G3MStudio;

internal static partial class PickedCopies
{
    /// <summary>Lets go of the picked files that are not open: those that matter later open again from their bookmarks.</summary>
    internal static void Trim(string open)
    {
        lock (Handles)
            foreach (var copy in Handles.Keys.ToList())
                if (copy != open && (Read(copy) is not { } info || info.Bookmark is not null || !Changed(info)))
                    Handles.Remove(copy);
    }

    /// <summary>Deletes copies of earlier days that hold nothing of their own: a data file can be hundreds of megabytes. <paramref name="used"/> are the files in use.</summary>
    internal static async Task CleanAsync(UserData userData, params string?[] used)
    {
        if (!Directory.Exists(Root)) return;
        await Gate.WaitAsync();
        try
        {
            var all = await Task.Run(() => All().ToList());
            var kept = await Task.Run(() => ArchiveDocument.Undelivered(userData).Concat(used).ToList());
            foreach (var info in all)
            {
                var folder = Folder(info);
                if (info.Settled > DateTime.UtcNow.AddDays(-2) || info.Writing is not null || kept.Any(u => u?.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true)) continue;
                lock (Handles) if (Handles.ContainsKey(info.Copy)) continue;
                try
                {
                    if (await Task.Run(() => Changed(info) || Journal.HasRecords(userData, info.Copy))) continue;
                    if (Directory.Exists(folder)) await Task.Run(() => Directory.Delete(folder, true));
                    File.Delete(folder + ".json");
                    // The system keeps only so many permissions; one shared with another copy of the same file stays.
                    if (info.Bookmark is { } bookmark && OpenBookmark is { } open && !all.Any(i => i != info && i.Bookmark == bookmark) && await open(bookmark) is { } file)
                        await file.Release();
                }
                catch (Exception e) when (Refused(e))
                {
                    Telemetry.Log(SentryLogLevel.Warning, "picked copy cleanup failed", ("error", e.GetType().Name));
                }
            }

            // A pick that failed half way left a folder that no record knows.
            foreach (var folder in Directory.GetDirectories(Root).Where(f => !File.Exists(f + ".json") && Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
            {
                try
                {
                    await Task.Run(() => Directory.Delete(folder, true));
                }
                catch (Exception e) when (Refused(e))
                {
                    Telemetry.Log(SentryLogLevel.Warning, "picked copy cleanup failed", ("error", e.GetType().Name));
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }
}
