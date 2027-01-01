using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>How a window of a comparison was started (<see cref="SingleInstance.CompareSwitch"/>).</summary>
internal sealed record CompareStart(string Left, string Right, bool Ask, bool Folders)
{
    public static CompareStart? Of(IReadOnlyList<string> args)
    {
        if (!args.Contains(SingleInstance.CompareSwitch)) return null;
        var paths = args.Where(a => !a.StartsWith('-')).Select(Full).ToList();
        string left = paths.ElementAtOrDefault(0) ?? "", right = paths.ElementAtOrDefault(1) ?? "";
        return new(left, right, args.Contains(SingleInstance.AskSwitch) || right.Length == 0, Directory.Exists(left));

        static string Full(string path)
        {
            try { return CompareDialog.Normal(Path.GetFullPath(path.Trim('"'))); }
            catch (Exception) { return ""; }
        }
    }
}

/// <summary>
/// Comparing any two files (in this window, both sides editable) and two folders with their subfolders (in a window of its
/// own, with the tree of both in place of the open files).
/// </summary>
public partial class MainWindow
{
    private CompareStart? _compareStart;
    private string _compareLeft = "", _compareRight = "";
    private ComparePanel? _comparePanel;
    private Border? _compareNote;
    private CancellationTokenSource? _comparing;

    internal ComparePanel? ComparePanel => _comparePanel;

    /// <summary>What is said in place of a comparison (a binary file, nothing chosen yet), or null (tests).</summary>
    internal string? CompareNote => _compareNote is { IsVisible: true, Child: TextBlock text } ? text.Text : null;

    /// <summary>Documents read for a comparison that is not shown yet: not to be closed as no longer looked at.</summary>
    private readonly HashSet<EditorDocument> _beingCompared = [];

    private string? CompareTitle
    {
        get
        {
            if (_compareLeft.Length == 0 || _compareRight.Length == 0) return _compareStart is null ? null : AppInfo.Name;
            string left = Path.GetFileName(_compareLeft), right = Path.GetFileName(_compareRight);
            // Two copies usually have the same name: then it is the place that tells them apart.
            return FolderFiles.PathComparer.Equals(left, right) || left.Length == 0 || right.Length == 0
                ? $"{_compareLeft} ↔ {_compareRight} — {AppInfo.Name}" : $"{left} ↔ {right} — {AppInfo.Name}";
        }
    }

    private EditorDocument? DocumentOf(TextDocument text) => _files.Documents.FirstOrDefault(d => ReferenceEquals(d.Document, text));

    /// <summary>What Save saves: the side of a comparison the keyboard is in, when it is a file; else the active document.</summary>
    private EditorDocument? DocumentToSave =>
        _diffView is { LeftActive: true, LeftEditable: true } view && DocumentOf(view.LeftEditor.Document) is { } left ? left : _active;

    private void ShowUnsavedSides()
    {
        if (_diffView is { LeftEditable: true, RightEditable: true } view)
            view.ShowUnsaved(DocumentOf(view.LeftEditor.Document)?.IsDirty == true, DocumentOf(view.RightEditor.Document)?.IsDirty == true);
    }

    // ---------------------------------------------------------------- File → Compare files / folders

    private async Task CompareFilesDialogAsync()
    {
        if (await CompareDialog.AskAsync(this, folders: false, _active?.FilePath, null, _settings) is not var (left, right)) return;
        await CompareFilesAsync(left, right, _settings.CompareIgnoreWhitespace);
    }

    /// <summary>In a window of its own (user's decision).</summary>
    private async Task CompareFoldersDialogAsync(string? left = null)
    {
        left ??= _treePath is { } tree ? TreeFolder(tree) : null;
        if (await CompareDialog.AskAsync(this, folders: true, left, null, _settings) is not var (one, two)) return;
        SettingsStore.Save(_settings); // the new window reads the options there
        StartCompareWindow(one, two);
    }

    /// <summary>Starts a window that compares two folders (a process of its own; tests replace it).</summary>
    internal static Action<string, string> StartCompareWindow { get; set; } = (left, right) =>
    {
        if (Environment.ProcessPath is not { } exe) return;
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { SingleInstance.CompareSwitch, left, right }, UseShellExecute = false });
    };

    /// <summary>The window was started to compare: asks first when Explorer started it, or when what it was given cannot be compared.</summary>
    private async Task BeginComparisonAsync(CompareStart start)
    {
        string left = start.Left, right = start.Right;
        if (start.Ask || CompareDialog.ProblemWith(start.Folders, left, right) is not null)
        {
            if (await CompareDialog.AskAsync(this, start.Folders, left, right, _settings) is not var (one, two)) { Close(); return; }
            (left, right) = (one, two);
        }
        (_compareLeft, _compareRight) = (left, right);
        UpdateTitle();
        if (start.Folders) await CompareFoldersAsync();
        else await CompareFilesAsync(left, right, _settings.CompareIgnoreWhitespace);
    }

    // ---------------------------------------------------------------- two files

    /// <summary>
    /// Compares two files, both live documents: each can be edited and saved. Those not open yet are opened for a look
    /// (<see cref="EditorDocument.Temporary"/>), so they go with the comparison unless they were edited.
    /// </summary>
    internal async Task CompareFilesAsync(string left, string right, bool ignoreWhitespace = false, bool atLast = false)
    {
        if (FolderFiles.PathComparer.Equals(left, right)) { SetStatusMessage(Loc.T("Compare.SameFile")); return; }
        int request = ++_gitShowRequest;
        using var busy = Busy();
        var read = new List<EditorDocument>();
        try
        {
            foreach (string path in new[] { left, right })
            {
                if (await OpenFileAsync(path, activate: false, temporary: true) is not { } doc) return; // the reason was shown
                _beingCompared.Add(doc);
                read.Add(doc);
            }
            if (request == _gitShowRequest && !read[0].IsClosed && !read[1].IsClosed)
                await ShowComparisonAsync(read[0], read[1], ignoreWhitespace, atLast);
        }
        finally
        {
            foreach (var doc in read) _beingCompared.Remove(doc);
            ReleaseTemporaryDocuments();
        }
    }

    /// <summary>Another file on the left of a document (Compare → Diff vs another file).</summary>
    private async Task CompareFilesAsync(string left, EditorDocument right)
    {
        if (FolderFiles.PathComparer.Equals(left, right.FilePath)) { SetStatusMessage(Loc.T("Compare.SameFile")); return; }
        int request = ++_gitShowRequest;
        if (await OpenFileAsync(left, activate: false, temporary: true) is not { } other) return;
        if (request == _gitShowRequest && !right.IsClosed) await ShowComparisonAsync(other, right);
        else ReleaseTemporaryDocuments();
    }

    private Task CompareDocumentsAsync(EditorDocument left, EditorDocument right) => ShowComparisonAsync(left, right);

    private async Task ShowComparisonAsync(EditorDocument left, EditorDocument right, bool ignoreWhitespace = false, bool atLast = false)
    {
        if (left.IsHex || right.IsHex)
        {
            await ShowBinaryAsync(left.FilePath, right.FilePath);
            ReleaseTemporaryDocuments();
            return;
        }
        Activate(right);
        OpenDiff(left.FilePath ?? left.FileName, left.Document, true, right.FilePath ?? right.FileName, right.Document, true,
            right.FilePath ?? left.FilePath, ignoreWhitespace: ignoreWhitespace);
        if (_diffView is not { } view) return;
        view.TellsLineEndings = true;
        if (atLast) view.GoToLastChange();
        RefreshCommandStates();
    }

    /// <summary>Binary files are not compared as text: whether they are the same, and where they start to differ.</summary>
    private async Task ShowBinaryAsync(string? left, string? right)
    {
        if (left is null || right is null) { SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
        int request = _gitShowRequest;
        string text = await BinaryTextAsync(left, right);
        if (request != _gitShowRequest) return;
        if (_compareStart is not null) ShowCompareNote(text);
        else await Dialogs.Info(this, Loc.T("Mode.CompareFiles"), text);
    }

    private static async Task<string> BinaryTextAsync(string left, string right)
    {
        try
        {
            var (at, one, two) = await Task.Run(() => (FolderComparison.FirstDifference(left, right), new FileInfo(left).Length, new FileInfo(right).Length));
            return at is null ? Loc.T("Compare.BinarySame") : Loc.T("Compare.BinaryDiffers", at.Value.ToString("N0"), at.Value.ToString("X"), one.ToString("N0"), two.ToString("N0"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    private void ToggleIgnoreWhitespace()
    {
        if (_diffView is not { } view) return;
        view.IgnoreWhitespace = !view.IgnoreWhitespace;
        // In a comparison of folders it is an option of the whole: which files differ depends on it.
        if (_comparePanel is not null)
        {
            _settings.CompareIgnoreWhitespace = view.IgnoreWhitespace;
            CompareFoldersAgain();
        }
        RefreshCommandStates();
    }

    /// <summary>A text over the (empty) editor, in place of a comparison. Any comparison or document takes its place.</summary>
    private void ShowCompareNote(string text)
    {
        CloseDiff();
        Activate(null);
        if (_compareNote is null)
        {
            _compareNote = new Border
            {
                Child = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 520, LineHeight = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    .Res(TextBlock.ForegroundProperty, "DimTextBrush"),
            }.Res(Border.BackgroundProperty, "EditorBrush");
            EditorHost.Children.Insert(EditorHost.Children.IndexOf(ConfidentialCover), _compareNote);
        }
        ((TextBlock)_compareNote.Child!).Text = text;
        _compareNote.IsVisible = true;
    }

    private void HideCompareNote()
    {
        if (_compareNote is not null) _compareNote.IsVisible = false;
    }

    // ---------------------------------------------------------------- two folders

    private FolderCompareOptions CompareOptions => new(_settings.CompareSkipIgnored, _settings.CompareSkipBinary, _settings.CompareIgnoreWhitespace);

    private void SetupFolderComparison()
    {
        var panel = _comparePanel = new ComparePanel();
        panel.FileChosen += file => ShowComparedFileAsync(file, _comparedAtLast).Watch();
        panel.SwapRequested += SwapComparedFolders;
        panel.RefreshRequested += CompareFoldersAgain;
        panel.OptionsRequested += () => ChangeComparisonAsync().Watch();
        SolutionHost.Child = panel;
        SolutionTab.Header = Loc.T("Side.Compare");
        SolutionTab.IsVisible = true;
        FilesTab.IsVisible = false;
        SideTabs.SelectedItem = SolutionTab;
    }

    private async Task ChangeComparisonAsync()
    {
        if (await CompareDialog.AskAsync(this, folders: true, _compareLeft, _compareRight, _settings) is not var (left, right)) return;
        (_compareLeft, _compareRight) = (left, right);
        UpdateTitle();
        await CompareFoldersAsync();
    }

    /// <summary>Reads both folders again (F5, the button, after the options changed). Not by itself: two large folders take seconds.</summary>
    private void CompareFoldersAgain()
    {
        if (_comparePanel is not null && _compareLeft.Length > 0) CompareFoldersAsync(keepView: true).Watch();
    }

    private sealed class CompareProgress : IProgress<(int Done, int Total)>
    {
        private volatile Tuple<int, int>? _last;
        public void Report((int Done, int Total) value) => _last = Tuple.Create(value.Done, value.Total);
        public string Text => _last is { } at ? Loc.T("Compare.Progress", at.Item1.ToString("N0"), at.Item2.ToString("N0")) : Loc.T("Compare.Listing");
    }

    private async Task CompareFoldersAsync(bool keepView = false)
    {
        if (_comparePanel is not { } panel) return;
        _comparing?.Cancel();
        var comparing = _comparing = new CancellationTokenSource();
        var progress = new CompareProgress();
        panel.ShowFolders(_compareLeft, _compareRight);
        panel.ShowMessage(progress.Text);
        if (!keepView) ShowCompareNote(Loc.T("Compare.Listing"));
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => panel.ShowMessage(progress.Text));
        timer.Start();
        try
        {
            string left = _compareLeft, right = _compareRight;
            var options = CompareOptions;
            var result = await Task.Run(() => FolderComparison.CompareAsync(left, right, options, progress, comparing.Token));
            if (comparing.IsCancellationRequested) return;
            timer.Stop();
            panel.Show(result);
            if (!keepView) ShowCompareNote(Loc.T(result.Files.Count == 0 ? "Compare.NoFiles" : result.Files.All(f => f.State == ComparedState.Same) ? "Compare.AllSame" : "Compare.ChooseFile"));
            RefreshCommandStates();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!comparing.IsCancellationRequested) { timer.Stop(); panel.ShowMessage(ex.Message); }
        }
        finally { timer.Stop(); }
    }

    private void SwapComparedFolders()
    {
        if (_comparePanel is not { } panel) return;
        (_compareLeft, _compareRight) = (_compareRight, _compareLeft);
        UpdateTitle();
        // Still being compared: the sides of what is being read would be the old ones.
        if (_comparing is null || panel.Result is not { } result || !FolderFiles.PathComparer.Equals(result.Left, _compareRight)) { CompareFoldersAsync().Watch(); return; }
        panel.Show(result.Swapped());
        if (panel.Current is { } shown && (_diffView is not null || CompareNote is not null)) ShowComparedFileAsync(shown).Watch();
    }

    private async Task ShowComparedFileAsync(ComparedFile file, bool atLast = false)
    {
        int request = ++_gitShowRequest;
        // Deleted or added since the folders were read: as it is now.
        if (file.Left is { } l && !File.Exists(l) || file.Right is { } r && !File.Exists(r))
        {
            ShowCompareNote(Loc.T("Compare.Changed"));
            return;
        }
        if (file.State == ComparedState.Unreadable) { ShowCompareNote(Loc.T("Compare.Unreadable")); return; }
        if (file is { Left: { } left, Right: { } right })
        {
            if (file.IsBinary) await ShowBinaryAsync(left, right);
            else await CompareFilesAsync(left, right, _settings.CompareIgnoreWhitespace, atLast);
            return;
        }
        bool onLeft = file.Left is not null;
        string only = (file.Left ?? file.Right)!;
        string where = Loc.T(onLeft ? "Compare.OnlyLeft" : "Compare.OnlyRight");
        if (file.IsBinary) { ShowCompareNote($"{where}\n{Loc.T("Compare.Binary")}"); return; }
        using var busy = Busy();
        if (await OpenFileAsync(only, activate: false, temporary: true) is not { } doc) return;
        if (request != _gitShowRequest || doc.IsClosed) { ReleaseTemporaryDocuments(); return; }
        if (doc.IsHex) { ShowCompareNote($"{where}\n{Loc.T("Compare.Binary")}"); ReleaseTemporaryDocuments(); return; }
        Activate(doc);
        var nothing = DiffView.ReadOnlyDocument("");
        // To look at: with nothing on the other side, "copy the change" would only empty the file.
        if (onLeft) OpenDiff(only, doc.Document, false, Loc.T("Compare.NoSuchFile"), nothing, false, only);
        else OpenDiff(Loc.T("Compare.NoSuchFile"), nothing, false, only, doc.Document, false, only);
        RefreshCommandStates();
    }

    /// <summary>F7 after the last change, Shift+F7 before the first one: on to the next file. False when there is none.</summary>
    private bool GoToComparedFile(int direction)
    {
        if (_comparePanel is not { } panel) return false;
        _comparedAtLast = direction < 0;
        try { return panel.GoToFile(direction); }
        finally { _comparedAtLast = false; }
    }

    private bool _comparedAtLast;

    /// <summary>A file of the compared folders was saved here: its state in the tree is found anew.</summary>
    private async Task CompareSavedFileAsync(string? path)
    {
        if (_comparePanel is not { Result: { } result } panel || path is null) return;
        string? name = result.Files.FirstOrDefault(f => FolderFiles.PathComparer.Equals(f.Left, path) || FolderFiles.PathComparer.Equals(f.Right, path))?.RelativePath;
        if (name is null) return;
        var options = CompareOptions;
        var file = await Task.Run(() => FolderComparison.CompareAgain(result.Left, result.Right, name, options));
        if (ReferenceEquals(panel.Result?.Left, result.Left)) panel.Update(name, file);
    }
}
