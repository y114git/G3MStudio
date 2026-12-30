using System.Security.Cryptography;
using System.Text;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;

// Android may end the app while it is in the background, and text reaches the model only on Apply: a phone keeps it in a file until then.
public sealed partial class CodeEditorTab
{
    private readonly string? _drafts;
    private bool _drafted;

    private string? DraftFile(CodeMode mode) => _drafts is null ? null
        : Path.Combine(_drafts, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Entry)))[..16] + (mode == CodeMode.Assembly ? ".asm" : ".gml"));

    private bool HasDraft(CodeMode mode) => DraftFile(mode) is { } file && File.Exists(file);

    /// <summary>Writes the text that is not applied yet, also text that does not compile.</summary>
    internal void KeepDraft()
    {
        if (_loading || DraftFile(Mode) is not { } file) return;
        if (!HasPending)
        {
            if (_drafted) DropDraft();
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file) ?? "");
            File.WriteAllText(file + ".new", Editor.Text);
            File.Move(file + ".new", file, overwrite: true);
            _drafted = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Telemetry.Log(SentryLogLevel.Warning, "code draft not written", ("error", e.GetType().Name));
        }
    }

    private void DropDraft()
    {
        _drafted = false;
        try
        {
            if (DraftFile(Mode) is { } file) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Telemetry.Log(SentryLogLevel.Warning, "code draft not removed", ("error", e.GetType().Name));
        }
    }

    // The kept text comes back as one edit over the code of the model, so it is pending again and Undo or Revert leads back.
    private void RestoreDraft()
    {
        try
        {
            if (DraftFile(Mode) is not { } file || !File.Exists(file)) return;
            ReplaceChangedPart(File.ReadAllText(file));
            _drafted = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Telemetry.Log(SentryLogLevel.Warning, "code draft not read", ("error", e.GetType().Name));
        }
    }
}
