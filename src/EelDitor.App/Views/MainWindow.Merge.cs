using System.Security.Cryptography;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Diff;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// "Merge" for a file that changed on disk while it has unsaved changes: a three-way merge of the text the edits
/// started from (<see cref="EditorDocument.BaseText"/>), the editor's text and the file's.
/// </summary>
public partial class MainWindow
{
    private sealed record Merged(MergeResult Result, string Base, string Mine, string Theirs, string Hash, ITextSourceVersion Version);

    /// <summary>What the bar says before the button is pressed: how many conflicts the merge would have now.</summary>
    private (EditorDocument Document, ITextSourceVersion Version, string? Hash, int? Conflicts)? _mergePreview;

    private static bool CanMerge(EditorDocument d) =>
        d is { DiskState: DiskState.ChangedOnDisk, IsDirty: true, IsHex: false, BaseText: not null, FilePath: not null };

    /// <summary>The conflicts a merge would have, when already known for this text and file; otherwise it is worked out.</summary>
    private int? PreviewMerge(EditorDocument d)
    {
        var version = d.Document.Version;
        if (_mergePreview is { } p && ReferenceEquals(p.Document, d) && p.Version == version && p.Hash == d.LastKnownHash)
            return p.Conflicts;
        _mergePreview = (d, version, d.LastKnownHash, null);
        WorkOutAsync().Watch();
        return null;

        async Task WorkOutAsync()
        {
            var merged = await ComputeMergeAsync(d);
            if (merged is null || _mergePreview is not { } now || !ReferenceEquals(now.Document, d) || now.Version != version) return;
            _mergePreview = now with { Conflicts = merged.Result.Conflicts };
            if (ReferenceEquals(d, _active)) UpdateInfoBar();
        }
    }

    private async Task<Merged?> ComputeMergeAsync(EditorDocument d)
    {
        if (d.FilePath is not { } path || d.BaseText is not { } baseSource) return null;
        string baseText = baseSource.Text, mine = d.Document.Text;
        var version = d.Document.Version;
        var encoding = d.Encoding.IsUnicode ? (TextEncoding?)null : d.Encoding;
        string mineLabel = Loc.T("Merge.Mine"), theirsLabel = Loc.T("Merge.Theirs");
        try
        {
            return await Task.Run(() =>
            {
                var bytes = File.ReadAllBytes(path);
                var loaded = TextFile.Decode(bytes, encoding);
                if (loaded.LooksBinary || loaded.IsLossy) return null;
                var result = ThreeWayMerge.Merge(baseText, mine, loaded.Text, mineLabel, theirsLabel);
                return new Merged(result, baseText, mine, loaded.Text, Convert.ToHexString(SHA1.HashData(bytes)), version);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Merges the file's changes into the editor's text, as one undoable edit that is not saved. Conflicts are
    /// announced first.
    /// </summary>
    internal async Task MergeWithDiskAsync(EditorDocument d)
    {
        Activate(d);
        CloseCellEditor();
        CloseDiff();
        var merged = await ComputeMergeAsync(d);
        if (merged is null) { SetStatusMessage(Loc.T("Merge.Impossible")); return; }
        if (merged.Result.Conflicts > 0)
        {
            int choice = await Dialogs.Ask(this, Loc.T("Info.Merge"), Loc.T("Merge.ConflictsAsk", merged.Result.Conflicts),
                Loc.T("Merge.WithConflicts"), Loc.T("Info.Compare"), Loc.T("Button.Cancel"));
            if (choice == 1) await CompareWithDiskAsync(d);
            if (choice != 0) return;
        }
        if (!ReferenceEquals(d, _active) || d.Document.Version != merged.Version) return; // edited meanwhile

        ReplaceChangedPart(d.Document, merged.Result.Text);
        d.MergeUndo = (merged.Mine, merged.Base);
        d.BaseText = new StringTextSource(merged.Theirs);
        d.LastKnownHash = merged.Hash;
        d.DiskState = DiskState.Normal;
        d.MergeConflicts = merged.Result.Conflicts > 0;
        if (d.MergeConflicts)
        {
            ScanConflicts();
            if (_conflicts.Count > 0) GoToConflict(1);
            SetStatusMessage(Loc.T("Merge.DoneConflicts", merged.Result.Conflicts));
        }
        else
        {
            d.ReflowNotice = Loc.T("Merge.Done");
            d.ReflowVersion = d.Document.Version;
        }
        UpdateStatus();
        UpdateInfoBar();
        RefreshCommandStates();
    }

    /// <summary>Replaces only what differs, so the caret and the scroll position stay where nothing changed.</summary>
    private static void ReplaceChangedPart(TextDocument document, string text)
    {
        string old = document.Text;
        int prefix = 0, max = Math.Min(old.Length, text.Length);
        while (prefix < max && old[prefix] == text[prefix]) prefix++;
        int suffix = 0;
        while (suffix < max - prefix && old[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
        // Not inside a CR LF pair.
        if (prefix > 0 && old[prefix - 1] == '\r') prefix--;
        if (suffix > 0 && old[^suffix] == '\n') suffix--;
        document.Replace(prefix, old.Length - prefix - suffix, text[prefix..^suffix]);
    }

    /// <summary>
    /// Ctrl+Z of a merge gives the old text back: the file's changes are then not in it, so the "changed on disk" bar
    /// returns (saving would silently throw them away).
    /// </summary>
    private void NoticeUndoneMerge()
    {
        if (_active is not { MergeUndo: { } undo } d || d.Document.TextLength != undo.Mine.Length || d.Document.Text != undo.Mine) return;
        d.MergeUndo = null;
        d.MergeConflicts = false;
        d.ReflowNotice = null;
        d.BaseText = new StringTextSource(undo.Base);
        d.DiskState = DiskState.ChangedOnDisk;
        UpdateInfoBar();
    }

    /// <summary>
    /// "Discard the changes on disk": asked first, as the next save overwrites what the other program wrote.
    /// </summary>
    internal async Task DiscardDiskChangesAsync(EditorDocument d)
    {
        int choice = await Dialogs.Ask(this, Loc.T("Info.DiscardDisk"), Loc.T("Info.DiscardDiskAsk", d.FileName),
            Loc.T("Info.DiscardDisk"), Loc.T("Button.Cancel"));
        if (choice != 0 || d.IsClosed || d.DiskState != DiskState.ChangedOnDisk) return;
        KeepMine(d);
    }

    /// <summary>"Keep mine": the file's version is set aside; a later change on disk is merged from it.</summary>
    private void KeepMine(EditorDocument d)
    {
        if (d is { IsHex: false, FilePath: { } path })
        {
            try { d.BaseText = new StringTextSource(DecodeFor(d, File.ReadAllBytes(path))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { d.BaseText = null; }
        }
        d.DiskState = DiskState.Normal;
        d.MetadataDirty = true;
        UpdateInfoBar();
    }

    /// <summary>Saving a merge whose conflicts are not resolved writes the markers into the file: asked about first.</summary>
    private async Task<bool> ConfirmSavingConflictsAsync(EditorDocument d)
    {
        if (!d.MergeConflicts) return true;
        int left = Conflicts.Find(LineDiff.SplitLines(d.Document.Text)).Count;
        if (left == 0) return true;
        return await Dialogs.Ask(this, AppInfo.Name, Loc.T("Merge.SaveMarkers", d.FileName, left),
            Loc.T("Merge.SaveAnyway"), Loc.T("Button.Cancel")) == 0;
    }

    /// <summary>The time the file was last written, for a comparison's heading: today's without the date.</summary>
    private static string DiskTime(string path)
    {
        var written = File.GetLastWriteTime(path);
        return written.Date == DateTime.Today ? written.ToString("HH:mm:ss") : written.ToString("g");
    }
}
