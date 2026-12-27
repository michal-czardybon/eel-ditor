using Avalonia.Input;
using Avalonia.Interactivity;
using EelDitor.App.Documents;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// Confidential documents (user's request): marked in the Open files menu, their text is hidden after a minute
/// without input and when a Teams call starts, so that a screen seen by others (shared in a call, or left unlocked)
/// does not show it. A cover with one link, "Show confidential content", takes the place of the text in the editor,
/// and of the secondary pane or the preview when they show it; the document map is hidden too. The link, or choosing
/// the document in Open files, shows it again.
/// </summary>
public partial class MainWindow
{
    private ConfidentialGuard? _confidentialGuard;

    internal ConfidentialGuard ConfidentialGuardForTests => _confidentialGuard ??= CreateConfidentialGuard();

    private void InitConfidential()
    {
        ConfidentialShow.Click += (_, _) => { if (_active is { } doc) RevealConfidential(doc); };
        PreviewConfidentialShow.Click += (_, _) =>
        {
            if (_secondaryEditor is not null && _secondaryDocument is { } secondary) RevealConfidential(secondary);
            else if (_active is { } doc) RevealConfidential(doc);
        };
        // The program's own input, for the idle time where the system's is not available.
        AddHandler(KeyDownEvent, (_, _) => ConfidentialGuard.NoteInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, _) => ConfidentialGuard.NoteInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private ConfidentialGuard CreateConfidentialGuard()
    {
        var guard = new ConfidentialGuard();
        guard.HideRequested += HideConfidential;
        return guard;
    }

    /// <summary>Marks or unmarks a document as confidential (it stays shown until the next reason to hide it).</summary>
    internal void SetConfidential(EditorDocument doc, bool confidential)
    {
        doc.Confidential = confidential;
        if (!confidential) doc.ConfidentialHidden = false;
        ScheduleSessionSave();
        UpdateConfidentialWatch();
        UpdateConfidentialCover();
        // Hidden on screen is not hidden on disk: where backups are not encrypted (macOS, Linux) the user is told so
        // when marking one (user's decision, after a macOS user's report).
        if (confidential && !(BackupsEncryptedForTests ?? EelDitor.Core.Files.BackupFile.Encrypted))
            Dialogs.Ask(this, Loc.T("Panel.Confidential"), Loc.T("Panel.ConfidentialNotEncrypted"), Loc.T("Button.Ok")).Watch();
    }

    /// <summary>Whether backups are encrypted, as the tests pretend (null: as on this system).</summary>
    internal static bool? BackupsEncryptedForTests { get; set; }

    /// <summary>Watching for idle time and calls only while some document is confidential.</summary>
    private void UpdateConfidentialWatch()
    {
        bool any = _files.Documents.Any(d => d.Confidential);
        if (!any && _confidentialGuard is null) return;
        (_confidentialGuard ??= CreateConfidentialGuard()).Enabled = any;
    }

    /// <summary>Hides every confidential document (a minute without input, a call starting).</summary>
    internal void HideConfidential()
    {
        bool any = false;
        foreach (var doc in _files.Documents.Where(d => d.Confidential))
        {
            doc.ConfidentialHidden = true;
            any = true;
        }
        if (!any) return;
        // A cell being edited shows the text too.
        if (_active is { ConfidentialHidden: true }) CloseCellEditor();
        UpdateConfidentialCover();
    }

    internal void RevealConfidential(EditorDocument doc)
    {
        if (!doc.ConfidentialHidden) return;
        doc.ConfidentialHidden = false;
        UpdateConfidentialCover();
        if (ReferenceEquals(doc, _active)) FocusEditor();
    }

    /// <summary>
    /// Covers what shows a hidden document: the editor or a comparison over it (with the comparison's line panel), the
    /// secondary pane or preview, the map.
    /// </summary>
    internal void UpdateConfidentialCover()
    {
        bool mainHidden = _active is { ConfidentialHidden: true };
        ConfidentialCover.IsVisible = mainHidden;
        // The editor and a comparison under the cover must not take typing.
        Editor.IsHitTestVisible = !mainHidden;
        if (_diffView is { } diff) diff.IsHitTestVisible = !mainHidden;
        if (mainHidden && (Editor.TextArea.IsKeyboardFocusWithin || _diffView?.IsKeyboardFocusWithin == true)) ConfidentialShow.Focus();
        DiffLineHost.IsVisible = _diffView is { WordMode: false } && !mainHidden;
        bool secondaryHidden = _secondaryEditor is not null && _secondaryDocument is { ConfidentialHidden: true };
        bool previewHidden = _secondaryEditor is null && PreviewVisible && mainHidden;
        PreviewConfidentialCover.IsVisible = PreviewHost.Child is not null && (secondaryHidden || previewHidden);
        MapHost.IsVisible = OutlineHost.IsVisible = !mainHidden;
    }
}
