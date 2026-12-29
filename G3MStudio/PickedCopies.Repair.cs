namespace G3MStudio;

/// <summary>What becomes of a write into a picked file that did not end.</summary>
internal static partial class PickedCopies
{
    /// <summary>
    /// Finishes the writes that the end of the app cut short: a half-written picked file gets its old content back.
    /// Returns the names of those files, each with the key of the message that says where the changes are.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Name, string Key)>> RecoverAsync()
    {
        var report = new List<(string, string)>();
        await Gate.WaitAsync();
        try
        {
            foreach (var info in All().Where(i => i.Writing is not null))
            {
                var name = Path.GetFileName(info.Copy);
                try
                {
                    if (await HandleAsync(info) is not { } original)
                    {
                        report.Add((name, "app.pickDamaged"));
                        continue;
                    }

                    var repaired = await RepairAsync(info, original);
                    if (repaired.Writing is not null) report.Add((name, "app.pickDamaged"));
                    else if (repaired.Original != info.Writing) report.Add((name, "app.pickRestored"));
                }
                catch (Exception e) when (Refused(e))
                {
                    report.Add((name, "app.pickDamaged"));
                }
            }
        }
        finally
        {
            Gate.Release();
        }

        return report;
    }

    // The picked file after a write that did not end: whole with the new content, whole with the old, half of each (the old content then goes back), or changed by someone else (left alone).
    private static async Task<Info> RepairAsync(Info info, Picked original)
    {
        var backup = Backup(info);
        var found = Folder(info) + ".found";
        try
        {
            var hash = await FetchAsync(original, found);
            if (hash == info.Writing)
                info = info with { Original = hash, Writing = null, Settled = File.Exists(info.Copy) && await HashAsync(info.Copy) == hash ? DateTime.UtcNow : info.Settled };
            else if (hash == info.Original)
                info = info with { Writing = null };
            else if (File.Exists(backup) && File.Exists(info.Copy) && await HashAsync(info.Copy) == info.Writing && await Task.Run(() => Torn(found, info.Copy, backup)))
            {
                await CopyToAsync(backup, original.OpenWrite);
                var old = await HashAsync(backup);
                if (await HashAsync(original) != old) return info;
                info = info with { Original = old, Writing = null };
            }
            else
                return info;

            Store(info);
            File.Delete(backup);
            return info;
        }
        finally
        {
            File.Delete(found);
        }
    }

    // A write cut short leaves the start of the new content, then nothing or, where the provider does not cut the file first, the rest of the old one.
    private static bool Torn(string found, string written, string before)
    {
        using var f = File.OpenRead(found);
        using var w = File.OpenRead(written);
        using var b = File.OpenRead(before);
        byte[] fb = new byte[81920], wb = new byte[81920], bb = new byte[81920];
        var old = false;
        int n;
        while ((n = f.ReadAtLeast(fb, fb.Length, false)) > 0)
        {
            var m = w.ReadAtLeast(wb, wb.Length, false);
            var o = b.ReadAtLeast(bb, bb.Length, false);
            var from = old ? 0 : fb.AsSpan(0, n).CommonPrefixLength(wb.AsSpan(0, m));
            if (from == n) continue;
            old = true;
            if (o < n || !fb.AsSpan(from, n - from).SequenceEqual(bb.AsSpan(from, n - from))) return false;
        }

        return !old || f.Length == b.Length;
    }
}
