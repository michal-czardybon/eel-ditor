using System.Buffers.Binary;
using System.Security.Cryptography;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// Binary files and the hex view (<see cref="HexView"/>). A document is either text or bytes
/// (<see cref="EditorDocument.Bytes"/>); switching reads the file again, so nothing is converted behind the user's back.
/// </summary>
public partial class MainWindow
{
    /// <summary>The whole file is held in memory; larger ones are not shown in hex.</summary>
    internal const long HexSizeLimit = 256L * 1024 * 1024;

    private HexView? _hex;
    private string? _hexSearch;

    /// <summary>The hex view while it shows the active document.</summary>
    internal HexView? ActiveHex => _active is { IsHex: true } && _diffView is null ? _hex : null;

    /// <summary>The commands that make sense on bytes; the others (editing text, Markdown, comparing) are off.</summary>
    private static bool AllowedInHex(string id)
    {
        if (id.StartsWith("md.", StringComparison.Ordinal) || id.StartsWith("wrap.", StringComparison.Ordinal)
            || id.StartsWith("csv.", StringComparison.Ordinal) || id.StartsWith("conflict.", StringComparison.Ordinal)
            || id.StartsWith("diff.", StringComparison.Ordinal) || id.StartsWith("view.cyr", StringComparison.Ordinal)) return false;
        if (id.StartsWith("edit.", StringComparison.Ordinal))
            return id is "edit.undo" or "edit.redo" or "edit.cut" or "edit.copy" or "edit.paste" or "edit.selectAll";
        if (id.StartsWith("search.", StringComparison.Ordinal))
            return id is "search.find" or "search.next" or "search.prev" or "search.gotoLine" or "search.findInFiles"
                or "search.replaceInFiles" or "search.nextResult" or "search.prevResult";
        return id is not ("file.exportPdf" or "file.exportHtml" or "file.print" or "view.wrap" or "view.whitespace"
            or "view.eol" or "view.allChars" or "view.lineNumbers" or "view.currentLine" or "view.secondary" or "git.blame");
    }

    /// <summary>Brings a document without unsaved changes to the view it should have (a session's "Display as").</summary>
    private void SyncViewMode(EditorDocument doc)
    {
        if (doc.WantsHex != doc.IsHex && !doc.IsDirty) ConvertView(doc, doc.WantsHex);
    }

    /// <summary>Reads the file again as bytes or as text. Unsaved changes are lost: the caller has asked.</summary>
    private bool ConvertView(EditorDocument doc, bool toHex)
    {
        if (doc.FilePath is not { } path || !File.Exists(path)) return false;
        byte[] bytes;
        try
        {
            if (toHex && new FileInfo(path).Length > HexSizeLimit)
            {
                SetStatusMessage(Loc.T("Hex.TooLarge", HexSizeLimit / (1024 * 1024)));
                return false;
            }
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatusMessage(Loc.T("Error.Open", path, ex.Message));
            return false;
        }

        if (ReferenceEquals(doc, _secondaryDocument))
        {
            CloseSecondaryPane();
            _secondaryDocument = null;
        }
        LoadedText? loaded = toHex ? null : TextFile.Decode(bytes);
        doc.SetBytes(toHex ? new ByteBuffer(bytes) : null);
        doc.Document.Text = loaded?.Text ?? "";
        doc.Document.UndoStack.ClearAll();
        doc.BaseText = loaded is null ? null : doc.Document.CreateSnapshot();
        doc.MergeUndo = null;
        doc.MergeConflicts = false;
        if (loaded is not null)
        {
            doc.Encoding = loaded.Encoding;
            doc.Eol = loaded.Eol.Dominant(NewLineEndings);
            doc.EolMixed = loaded.Eol.IsMixed;
            doc.IsLossyDecode = loaded.IsLossy;
            doc.LooksBinary = loaded.LooksBinary;
            // Shown as text on purpose: it must not turn back into hex by itself.
            if (doc.SyntaxOverride is null && loaded.LooksBinary) doc.SyntaxOverride = EditorDocument.PlainTextSyntax;
        }
        doc.CaretOffset = doc.TopLine = 0;
        doc.SelectionAnchor = null;
        doc.VerticalOffset = doc.HorizontalOffset = 0;
        doc.LastKnownHash = Convert.ToHexString(SHA1.HashData(bytes));
        doc.LastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        doc.FileSize = bytes.LongLength;
        doc.DiskState = DiskState.Normal;
        doc.MarkSaved();
        return true;
    }

    /// <summary>"Hex view", or a "Display as" that changes between bytes and text: unsaved changes are asked about.</summary>
    private async Task SwitchViewAsync(EditorDocument doc, string? syntax)
    {
        bool toHex = syntax == EditorDocument.HexSyntax || syntax is null && doc.LooksBinary;
        if (doc.FilePath is null || !File.Exists(doc.FilePath))
        {
            SetStatusMessage(Loc.T("Hex.SaveFirst"));
            return;
        }
        Activate(doc);
        CloseCellEditor();
        if (doc.IsDirty)
        {
            int choice = await Dialogs.Ask(this, AppInfo.Name, Loc.T("Close.SaveChanges", doc.FileName),
                Loc.T("Button.Save"), Loc.T("Button.DontSave"), Loc.T("Button.Cancel"));
            if (choice is not (0 or 1) || choice == 0 && !await SaveAsync(doc)) return;
        }
        CloseDiff();
        _markdown?.Dispose();
        _markdown = null;
        var previous = doc.SyntaxOverride;
        doc.SyntaxOverride = syntax;
        if (toHex != doc.IsHex && !ConvertView(doc, toHex)) doc.SyntaxOverride = previous;
        RefreshView(doc);
        if (ActiveHex is { } hex) hex.FocusBytes();
        else Editor.Focus();
    }

    /// <summary>Shows or hides the hex view for the active document.</summary>
    private void UpdateHexView()
    {
        if (_active is { IsHex: true } doc)
        {
            if (_hex is null) CreateHexView();
            bool appearing = !_hex!.IsVisible || !ReferenceEquals(_hex.Buffer, doc.Bytes);
            _hex.IsVisible = true;
            Editor.IsVisible = false;
            Editor.IsReadOnly = true;
            _findBar?.IsVisible = false;
            if (!ReferenceEquals(_hex.Buffer, doc.Bytes)) _hex.Show(doc.Bytes, doc.CaretOffset, doc.TopLine);
            // The keyboard follows from the editor; elsewhere (the files list, the filter) it stays.
            if (appearing && (FocusManager?.GetFocusedElement() is null || Editor.IsKeyboardFocusWithin || Editor.TextArea.IsFocused))
                Dispatcher.UIThread.Post(() => ActiveHex?.FocusBytes());
        }
        else if (_hex is { IsVisible: true })
        {
            bool focused = _hex.HasFocus;
            _hex.IsVisible = false;
            _hex.Show(null);
            Editor.IsVisible = true;
            Editor.IsReadOnly = _active is null || _active.CyrillicView is not null || _active.Version is not null;
            if (focused) Dispatcher.UIThread.Post(() => Editor.TextArea.Focus());
        }
    }

    private void CreateHexView()
    {
        _hex = new HexView { IsVisible = false };
        // Above the editor, below the cover of a hidden confidential document.
        EditorHost.Children.Insert(EditorHost.Children.IndexOf(ConfidentialCover), _hex);
        StyleHexView();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == AvaloniaEdit.TextEditor.FontSizeProperty || e.Property == AvaloniaEdit.TextEditor.FontFamilyProperty) StyleHexView();
        };
        _hex.CaretChanged += () =>
        {
            if (ActiveHex is null) return;
            UpdateHexStatus();
            RefreshToolbarStates();
        };
    }

    private void StyleHexView() => _hex?.SetStyle(Editor.FontFamily, Editor.FontSize, Palette);

    /// <summary>Keeps the hex view's place with the document (before another one is shown, and in the session).</summary>
    private void RememberHexPosition(EditorDocument doc)
    {
        if (!doc.IsHex || _hex is null || !ReferenceEquals(_hex.Buffer, doc.Bytes)) return;
        doc.CaretOffset = _hex.Caret;
        doc.SelectionAnchor = null;
        doc.TopLine = _hex.FirstVisibleRow;
    }

    /// <summary>The status bar of a binary file: size, offset, the selection, and the number at the caret.</summary>
    private void UpdateHexStatus()
    {
        if (_active is not { Bytes: { } bytes } || _hex is null) return;
        StatusType.Content = _active.SyntaxName;
        StatusMdView.IsVisible = StatusMdSep.IsVisible = false;
        StatusLength.Text = Loc.T("Hex.Size", bytes.Length.ToString("N0"));
        StatusLongest.IsVisible = StatusLongestSep.IsVisible = StatusCsvSize.IsVisible = StatusCsvSizeSep.IsVisible = false;
        StatusTextFile.IsVisible = false;
        int at = _hex.SelectionStart;
        StatusPosition.Text = Loc.T("Hex.Position", at.ToString("X"), at.ToString("N0"), _hex.SelectionLength.ToString("N0"));
        StatusInsert.Text = _hex.Overwrite ? "OVR" : "INS";
        string number = Inspect(bytes.Span[Math.Min(at, bytes.Length)..]);
        StatusHeading.IsVisible = StatusHeadingSep.IsVisible = number.Length > 0;
        StatusHeading.Text = number;
    }

    /// <summary>The bytes at the caret read as little-endian numbers.</summary>
    internal static string Inspect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return "";
        var parts = new List<string> { $"Int8: {(sbyte)bytes[0]} / {bytes[0]}" };
        if (bytes.Length >= 2) parts.Add($"Int16: {BinaryPrimitives.ReadInt16LittleEndian(bytes)}");
        if (bytes.Length >= 4) parts.Add($"Int32: {BinaryPrimitives.ReadInt32LittleEndian(bytes)}");
        return string.Join("   ", parts);
    }

    private async Task<bool> SaveBytesAsync(EditorDocument doc, string path)
    {
        var buffer = doc.Bytes!;
        EditorDocument.SavedState state;
        string? knownHash = doc.LastKnownHash;
        try
        {
            if (doc.FilePath is not null) _monitor.Unwatch(doc.FilePath);
            var bytes = buffer.ToArray();
            state = doc.State;
            doc.LastKnownHash = Convert.ToHexString(SHA1.HashData(bytes));
            doc.LastWriteTimeUtc = await TextFile.SaveBytesAsync(path, bytes);
            ResortByDate();
            doc.FileSize = bytes.LongLength;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            doc.LastKnownHash = knownHash; // the disk still holds what it held
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Error.Save", path, SaveErrorText(ex)));
            if (doc.FilePath is not null) _monitor.Watch(doc.FilePath);
            return false;
        }

        bool renamed = !FolderFiles.PathComparer.Equals(doc.FilePath, Path.GetFullPath(path)); // case counts where the file system tells it
        doc.FilePath = Path.GetFullPath(path);
        doc.Document.FileName = doc.FilePath;
        _monitor.Watch(doc.FilePath);
        doc.DiskState = DiskState.Normal;
        doc.MarkSaved(state);
        doc.RaiseDirtyChanged();
        if (renamed) AddRecent(doc.FilePath);
        if (ReferenceEquals(doc, _active)) { UpdateStatus(); UpdateInfoBar(); UpdateTitle(); RefreshCommandStates(); }
        SetStatusMessage(Loc.T("Status.Saved", doc.FileName));
        RequestGitRefresh(doc);
        return true;
    }

    private async Task HexFindAsync()
    {
        if (ActiveHex is null) return;
        var input = await Dialogs.Input(this, Loc.T("Menu.Search.Find").TrimEnd('…'), Loc.T("Hex.FindPrompt"), _hexSearch ?? "");
        if (string.IsNullOrEmpty(input)) return;
        _hexSearch = input;
        HexFindNext(forward: true);
    }

    private void HexFindNext(bool forward)
    {
        if (ActiveHex is not { } hex) return;
        if (_hexSearch is null) { HexFindAsync().Watch(); return; }
        HexFind(_hexSearch, forward);
        hex.FocusBytes();
    }

    internal bool HexFind(string input, bool forward = true)
    {
        _hexSearch = input;
        var (pattern, isText) = HexView.SearchPattern(input);
        bool found = ActiveHex?.Find(pattern, forward, ignoreAsciiCase: isText) == true;
        if (!found) SetStatusMessage(Loc.T("Find.NotFound", input));
        return found;
    }

    private async Task HexGoToAsync()
    {
        if (ActiveHex is not { Buffer: { } bytes } hex) return;
        var input = await Dialogs.Input(this, Loc.T("Menu.Search.GotoLine").TrimEnd('…'),
            Loc.T("Hex.GotoPrompt", bytes.Length.ToString("X")), "0x" + hex.Caret.ToString("X"));
        if (input is null || !HexView.TryParseOffset(input, hex.Caret, out int offset)) return;
        hex.MoveTo(offset);
        hex.FocusBytes();
    }
}
