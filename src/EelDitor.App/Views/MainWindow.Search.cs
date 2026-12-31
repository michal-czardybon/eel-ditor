using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Search;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    private FindWindow? _findWindow;
    private FindBar? _findBar;
    private ResultsPanel? _results;
    private SearchHighlighter? _searchHighlighter;
    private CurrentMatchMark? _currentMatch;

    /// <summary>The selection made by the search itself (a match), not by the user.</summary>
    private (int Start, int Length) _foundSelection;

    /// <summary>The user's selection whose text the bar took as what to search for.</summary>
    private (int Start, int Length) _takenSelection;
    private string _takenText = "";
    private TextView? _searchHighlightedView;
    private TextDocument? _searchScopeDocument;
    private SearchOptions? _lastSearch;
    private CancellationTokenSource? _fileSearchCts;
    /// <summary>The remembered "Selection" scope: one range, or one per line of a block (Alt) selection.</summary>
    private List<(TextAnchor Start, TextAnchor End)>? _scope;
    private int _incrementalFrom;
    /// <summary>The selection the search left: one made since moves the start of the search as you type.</summary>
    private (int Start, int Length) _searchSelection;
    /// <summary>The match behind <see cref="_searchSelection"/>: the editor selects "\r\n" whole when only its "\n" was found.</summary>
    private (int Start, int Length) _searchMatch;
    /// <summary>An expression that took too long: not tried again by itself (each try holds the window for 5 s), only when asked.</summary>
    private SearchOptions? _slowSearch;
    private TextEditor SearchEditor => _diffView?.ActiveEditor ?? Editor;
    private bool CanReplaceInSearchEditor => _diffView is { } diff
        ? !diff.WordMode && !diff.ActiveEditor.IsReadOnly
        : CanEditMain;

    private FindWindow FindDialog
    {
        get
        {
            if (_findWindow is not null) return _findWindow;
            _findWindow = _solutionPath is not { } path || Directory.Exists(path) ? new FindWindow(_settings)
                : SolutionReader.IsSolution(path) ? new FindWindow(_settings, FilesScope.Solution, FilesScope.Project)
                : new FindWindow(_settings, FilesScope.Project);
            // In a window about a folder or a solution, not the folder searched last, maybe in another window.
            if (_treePath is { } tree) _findWindow.Directory = TreeFolder(tree);
            _findWindow.ActionRequested += a => OnFindAction(a).Watch();
            return _findWindow;
        }
    }

    private FindBar Bar
    {
        get
        {
            if (_findBar is not null) return _findBar;
            var bar = _findBar = new FindBar(_settings.FindHistory, _settings.ReplaceHistory) { IsVisible = false, ZIndex = 1 };
            bar.OptionsChanged += () => UpdateFindBar(incremental: true);
            bar.HasSelection = () => SearchEditor.SelectionLength > 0 && CurrentSelection != _foundSelection
                || ReferenceEquals(_searchScopeDocument, SearchEditor.Document) && _scope is { Count: > 0 };
            // Choosing "Selection" by hand takes the editor's selection as the scope (an empty one keeps the remembered scope).
            bar.ScopeChanged += () =>
            {
                if (bar.Scope == SearchScope.Selection && SearchEditor.SelectionLength > 0
                    && (CurrentSelection != _foundSelection || _scope is null)) SetSearchScopeFromSelection();
            };
            bar.NextRequested += forward => FindFromBar(forward);
            bar.ReplaceRequested += ReplaceFromBar;
            bar.ReplaceAllRequested += () => ReplaceAllFromBarAsync().Watch();
            bar.FindAllRequested += FindAllFromBar;
            bar.InFilesRequested += () => ShowFilesDialog(FilesScope.Folder, bar.Options);
            bar.CloseRequested += CloseFindBar;
            EditorHost.Children.Add(bar);
            return bar;
        }
    }

    internal FindBar? FindBarControl => _findBar;

    internal ResultsPanel? ResultsControl => _results;

    private ResultsPanel Results
    {
        get
        {
            if (_results is not null) return _results;
            _results = new ResultsPanel();
            _results.SetFont(Editor.FontFamily, Editor.FontSize);
            _results.ZoomRequested += Zoom;
            _results.ClearedWhileSearching += () => _fileSearchCts?.Cancel();
            _results.HitActivated += hit => GoToHitAsync(hit).Watch();
            _results.CloseRequested += () => SetResultsVisible(false);
            ResultsHost.Child = _results;
            return _results;
        }
    }

    private void SetResultsVisible(bool visible)
    {
        _ = Results;
        ResultsHost.IsVisible = visible;
        ResultsSplitter.IsVisible = visible;
        EditorGrid.RowDefinitions[Grid.GetRow(ResultsHost)].Height =
            visible ? new Avalonia.Controls.GridLength(220) : new Avalonia.Controls.GridLength(0);
        RefreshCommandStates();
        FollowHistory(); // another file may have been shown while it was hidden
    }

    /// <summary>Escape in the bottom panel (search results, a file's history) closes it, as in the find bar.</summary>
    private void InitResultsPanel() => ResultsHost.KeyDown += (_, e) =>
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        SetResultsVisible(false);
        FocusEditor();
        e.Handled = true;
    };

    /// <summary>The bottom panel as shown now; null while it is hidden (tests).</summary>
    internal Avalonia.Controls.Control? BottomPanel => ResultsHost.IsVisible ? ResultsHost.Child : null;

    private void ToggleResults() => SetResultsVisible(!ResultsHost.IsVisible);

    /// <summary>Shows the search results table (the bottom panel may currently hold the git history).</summary>
    private void ShowSearchResults()
    {
        ResultsHost.Child = Results;
        SetResultsVisible(true);
    }

    // ---------------------------------------------------------------- quick find bar (Ctrl+F / Ctrl+H)

    private void ShowFindBar(bool replace)
    {
        var bar = Bar;
        bool wasOpen = bar.IsVisible;
        bar.AllowReplace = CanReplaceInSearchEditor;
        string selected = SearchEditor.SelectedText;
        bool multiLine = selected.Contains('\n') || selected.Contains('\r');
        if (selected.Length > 0 && multiLine)
        {
            // A multi-line selection becomes the search scope, like in Visual Studio.
            SetSearchScopeFromSelection();
            bar.Scope = SearchScope.Selection;
        }
        // Ctrl+H (or Ctrl+F again) at a match found inside the remembered selection keeps it: Replace All after it
        // changed the whole document.
        else if (bar.Scope == SearchScope.Selection && !(wasOpen && SelectionInScope())) bar.Scope = SearchScope.Document;
        // The match found last does not take the place of the pattern that found it (a regex, another case).
        bool ownMatch = wasOpen && bar.FindText.Length > 0 && bar.Options == _lastSearch && CurrentSelection == _searchSelection;
        SearchStartsHere();
        bar.ReplaceVisible = replace && bar.AllowReplace;
        bar.IsVisible = true;
        bar.Notice = null;
        _takenSelection = default;
        if (selected.Length > 0 && !multiLine && !ownMatch)
        {
            bar.FindText = SearchOptions.Literal(selected, bar.Options.Mode);
            (_takenSelection, _takenText) = (CurrentSelection, bar.FindText);
        }
        bar.FocusFind(replace && bar.FindText.Length > 0);
        UpdateFindBar(incremental: false);
    }

    private (int Start, int Length) CurrentSelection => (SearchEditor.SelectionStart, SearchEditor.SelectionLength);

    /// <summary>What Replace takes for the match: the one the search selected, or the user's own selection.</summary>
    private (int Start, int Length) SelectedMatch => CurrentSelection == _searchSelection ? _searchMatch : CurrentSelection;

    /// <summary>The search as you type starts at the editor's selection.</summary>
    private void SearchStartsHere()
    {
        _incrementalFrom = SearchEditor.SelectionStart;
        if (CurrentSelection != _searchSelection) _searchSelection = _searchMatch = CurrentSelection;
    }

    private bool SelectionInScope()
    {
        var (start, length) = SelectedMatch;
        return BarRanges().Any(r => start >= r.Start && start + length <= r.End);
    }

    /// <summary>
    /// The editor's selection becomes the scope. A block (Alt) selection gives one range per line: its
    /// SelectionStart/SelectionLength span everything from the top-left to the bottom-right corner, the text left and
    /// right of the block included, and Replace All changed that text too.
    /// </summary>
    private void SetSearchScopeFromSelection()
    {
        var doc = SearchEditor.Document;
        _searchScopeDocument = doc;
        _scope = [.. SearchEditor.TextArea.Selection.Segments
            .Select(s => (Anchor(s.StartOffset, AnchorMovementType.BeforeInsertion), Anchor(s.EndOffset, AnchorMovementType.AfterInsertion)))];

        TextAnchor Anchor(int offset, AnchorMovementType movement)
        {
            var a = doc.CreateAnchor(Math.Clamp(offset, 0, doc.TextLength));
            a.MovementType = movement;
            a.SurviveDeletion = true;
            return a;
        }
    }

    private void CloseFindBar()
    {
        if (_findBar is null) return;
        RememberBarTexts(replacement: false); // what was found as it was typed, too
        _findBar.IsVisible = false;
        _scope = null;
        _searchScopeDocument = null;
        ShowNoMarks();
        SearchEditor.TextArea.Focus();
    }

    /// <summary>
    /// The text ranges searched by the bar, in text order: the remembered selection (one range per line of a block
    /// selection; none when it is lost), or the whole document.
    /// </summary>
    private List<(int Start, int End)> BarRanges()
    {
        if (_findBar?.Scope != SearchScope.Selection) return [(0, SearchEditor.Document.TextLength)];
        if (!ReferenceEquals(_searchScopeDocument, SearchEditor.Document) || _scope is null) return [];
        return [.. _scope.Where(r => !r.Start.IsDeleted && !r.End.IsDeleted)
            .Select(r => (r.Start.Offset, Math.Max(r.Start.Offset, r.End.Offset)))
            .Where(r => r.Item2 > r.Item1).OrderBy(r => r.Item1)];
    }

    /// <summary>Re-highlights, recounts and (while typing) jumps to the first match after where the search started.</summary>
    private void UpdateFindBar(bool incremental)
    {
        if (_findBar is not { IsVisible: true } bar) return;
        bar.OffersConfidential = bar.Scope == SearchScope.OpenDocuments && _files.Documents.Any(d => d.Confidential);
        var options = bar.Options;
        if (incremental) bar.Notice = null;
        if (options.Pattern.Length == 0)
        {
            bar.SetStatus("");
            if (incremental) DropOldMatch(bar);
            Highlight(options);
            return;
        }
        Regex regex;
        try { regex = options.ToRegex(); }
        catch (ArgumentException)
        {
            if (incremental) DropOldMatch(bar);
            Highlight(options);
            bar.SetStatus(Loc.T("Find.InvalidRegexShort"), error: true);
            return;
        }
        _lastSearch = options;
        if (options == _slowSearch) { ShowTooSlow(options); return; }
        Highlight(options);
        try
        {
            if (incremental && bar.IsFocusWithin)
            {
                // The caret put elsewhere since the last search: from there, not from where the bar was opened.
                if (CurrentSelection != _searchSelection) SearchStartsHere();
                var ranges = BarRanges();
                int from = _incrementalFrom;
                string text = SearchEditor.Document.Text;
                var m = FirstMatch(regex, text, [.. ranges.Where(r => r.End > from).Select(r => (Math.Max(r.Start, from), r.End))])
                    ?? FirstMatch(regex, text, ranges);
                if (m is not null) SelectMatch(m.Index, m.Length);
                else DropOldMatch(bar);
                if (m is not null && m.Index < from) NoteWrapped(forward: true);
            }
            UpdateCount(regex);
        }
        catch (RegexMatchTimeoutException) { ShowTooSlow(options); }
    }

    /// <summary>
    /// Nothing is found for what is typed now: the match of the text typed before is no longer selected (it stayed, and
    /// looked like a result beside "No results"). The caret stays there, and the search goes on from where it started.
    /// A selection the user made is left alone, unless the bar took it as the text to find and that text was changed since
    /// (only another mode: it stays).
    /// </summary>
    private void DropOldMatch(FindBar bar)
    {
        var now = CurrentSelection;
        if (!bar.IsFocusWithin || now.Length == 0 || now != _foundSelection && (now != _takenSelection || bar.FindText == _takenText)) return;
        SearchEditor.Select(now.Start, 0);
        _searchSelection = _searchMatch = CurrentSelection;
    }

    /// <summary>The expression took too long: said once, its matches are not marked (each drawn frame tried it again).</summary>
    private void ShowTooSlow(SearchOptions options)
    {
        _slowSearch = options;
        ShowNoMarks();
        if (_findBar is { IsVisible: true } bar && bar.Options == options) bar.SetStatus(Loc.T("Find.Timeout"), error: true);
        else SetStatusMessage(Loc.T("Find.Timeout"));
    }

    /// <summary>The bar's count follows the text as it is typed, undone or reloaded (it kept the old number).</summary>
    private void RefreshFindCount()
    {
        if (_findBar is not { IsVisible: true } bar || bar.FindText.Length == 0 || bar.Options == _slowSearch) return;
        try { UpdateCount(bar.Options.ToRegex()); }
        catch (ArgumentException) { }
        catch (RegexMatchTimeoutException) { ShowTooSlow(bar.Options); }
    }

    private static Match? FirstMatch(Regex regex, string text, List<(int Start, int End)> ranges) =>
        TextSearch.MatchesIn(regex, text, ranges).FirstOrDefault(m => m.Length > 0);

    private void UpdateCount(Regex regex)
    {
        if (_findBar is null) return;
        var ranges = BarRanges();
        string text = SearchEditor.Document.Text;
        int total = 0, current = 0;
        var (selected, length) = SelectedMatch;
        // Empty matches ("^", "$") count too: Find goes to them and Replace All replaces them.
        foreach (var m in TextSearch.MatchesIn(regex, text, ranges))
        {
            total++;
            if (m.Index == selected && m.Length == length) current = total;
            if (total >= TextSearch.MaxHitsPerFile) break;
        }
        string totalText = CountText(total, total >= TextSearch.MaxHitsPerFile);
        _findBar.SetStatus(total == 0 ? Loc.T("Find.NoResults") : current > 0 ? Loc.T("Find.Position", current, totalText) : totalText, error: total == 0);
    }

    /// <summary>Says that the search went past the end (the beginning) and on from the other one: in the bar, or the status bar without it.</summary>
    private void NoteWrapped(bool forward)
    {
        string text = Loc.T(forward ? "Find.WrappedToStart" : "Find.WrappedToEnd");
        if (_findBar is { IsVisible: true } bar) bar.Notice = text;
        else SetStatusMessage(text);
    }

    /// <summary>"10000+" when the search stopped at its limit: there may be more.</summary>
    private static string CountText(int count, bool more) => more ? count + "+" : count.ToString();

    private void SelectMatch(int index, int length)
    {
        SearchEditor.Select(index, length);
        (_searchSelection, _searchMatch, _foundSelection) = (CurrentSelection, (index, length), CurrentSelection);
        var loc = SearchEditor.Document.GetLocation(index);
        SearchEditor.ScrollTo(loc.Line, loc.Column);
    }

    /// <summary>The bar's texts go into the history (Up and Down in the bar, the suggestions of the files window).</summary>
    private void RememberBarTexts(bool replacement)
    {
        if (_findBar is null) return;
        FindWindow.Push(_settings.FindHistory, _findBar.FindText);
        if (replacement) FindWindow.Push(_settings.ReplaceHistory, _findBar.ReplaceText);
    }

    private void FindFromBar(bool forward)
    {
        if (_findBar is null || _findBar.FindText.Length == 0) return;
        RememberBarTexts(replacement: false);
        Find(_findBar.Options, forward);
        SearchStartsHere();
        UpdateFindBar(incremental: false);
    }

    private void ReplaceFromBar()
    {
        if (!CanReplaceInSearchEditor || _findBar is null || _findBar.FindText.Length == 0) return;
        if (!_findBar.ReplaceVisible) { _findBar.ReplaceVisible = true; _findBar.FocusFind(replace: true); return; }
        RememberBarTexts(replacement: true);
        ReplaceOne(_findBar.Options, _findBar.ReplaceText, forward: true);
        UpdateFindBar(incremental: false);
    }

    private async Task ReplaceAllFromBarAsync()
    {
        if (!CanReplaceInSearchEditor || _findBar is null || _findBar.FindText.Length == 0) return;
        // Never with a replacement out of sight: Alt+A in the bar opened to find deleted every match.
        if (!_findBar.ReplaceVisible) { _findBar.ReplaceVisible = true; _findBar.FocusFind(replace: true); return; }
        var options = _findBar.Options;
        try { options.ToRegex(); } catch (ArgumentException) { return; }
        RememberBarTexts(replacement: true);
        try
        {
            if (_findBar.Scope == SearchScope.OpenDocuments)
            {
                SetStatusMessage(await ReplaceAllInOpenDocumentsAsync(this, options, _findBar.ReplaceText, _findBar.InConfidential));
                UpdateFindBar(incremental: false);
                return;
            }
            int count = _findBar.Scope switch
            {
                SearchScope.Selection => ReplaceInRange(options, _findBar.ReplaceText),
                _ when _diffView is not null => ReplaceInRange(options, _findBar.ReplaceText),
                _ => ReplaceAllIn(_active, options, _findBar.ReplaceText),
            };
            SetStatusMessage(Loc.T("Find.Replaced", count));
            UpdateFindBar(incremental: false);
        }
        catch (RegexMatchTimeoutException) { _findBar.SetStatus(Loc.T("Find.Timeout"), error: true); }
    }

    private int ReplaceInRange(SearchOptions options, string replacement)
    {
        var doc = SearchEditor.Document;
        string all = doc.Text;
        int caret = SearchEditor.CaretOffset;
        // From the last range back, so that the offsets of the ones before stay right; one undo step.
        var changes = BarRanges().Select(r => (r.Start, r.End, Result: TextSearch.ReplaceIn(all, options, replacement, r.Start, r.End)))
            .Where(c => c.Result.Count > 0).Reverse().ToList();
        if (changes.Count == 0) return 0;
        doc.BeginUpdate();
        try
        {
            foreach (var (s, e, (text, _)) in changes) doc.Replace(s, e - s, text);
        }
        finally { doc.EndUpdate(); }
        // The caret stays at its text: a range is replaced whole, which took the caret to its end.
        int moved = 0;
        foreach (var (s, e, _) in Enumerable.Reverse(changes))
        {
            if (s >= caret) break;
            int c = caret;
            TextSearch.ReplaceIn(all, options, replacement, s, e, ref c);
            moved += c - caret;
        }
        SearchEditor.Select(Math.Clamp(caret + moved, 0, doc.TextLength), 0);
        return changes.Sum(c => c.Result.Count);
    }

    private void FindAllFromBar()
    {
        if (_findBar is null || _findBar.FindText.Length == 0) return;
        var options = _findBar.Options;
        try { options.ToRegex(); } catch (ArgumentException) { return; }
        try
        {
            if (_findBar.Scope == SearchScope.OpenDocuments) ShowHitsInOpenDocuments(options, _findBar.InConfidential, inBinary: false);
            else FindAllInView(options, _findBar.Scope == SearchScope.Selection ? BarRanges() : null);
        }
        catch (RegexMatchTimeoutException) { _findBar.SetStatus(Loc.T("Find.Timeout"), error: true); }
    }

    /// <summary>"Find all" in what is shown: the comparison's editor while comparing, else the active document.</summary>
    /// <returns>What was found, for the window that asked.</returns>
    private string FindAllInView(SearchOptions options, IReadOnlyList<(int Start, int End)>? range)
    {
        if (_diffView is { } diff)
        {
            var target = new DiffSearchTarget(new WeakReference<TextEditor>(SearchEditor), diff.ActiveEditorTitle);
            var hits = TextSearch.FindAll(SearchEditor.Document.Text, options, key: target, ranges: range);
            bool more = hits.Count >= TextSearch.MaxHitsPerFile;
            FindWindow.Push(_settings.FindHistory, options.Pattern);
            ShowSearchResults();
            var set = Results.Begin(Loc.T("Results.Header", options.Pattern, target.Title), _active);
            Results.AddHits(set, hits);
            set.Versions.AddOrUpdate(SearchEditor.Document, SearchEditor.Document.Version);
            string summary = Loc.T("Results.Summary", CountText(hits.Count, more), hits.Count > 0 ? 1 : 0);
            Results.Finish(set, summary);
            Highlight(options);
            return hits.Count > 0 ? summary : Loc.T("Find.NotFound", options.Pattern);
        }
        return _active is null ? "" : ShowHitsForDocuments([_active], options, range);
    }

    /// <summary>"Replace all" in what is shown: the comparison's editor while comparing (if it can be edited), else the active document.</summary>
    private int ReplaceAllInView(SearchOptions options, string replacement)
    {
        if (_diffView is null) return ReplaceAllIn(_active, options, replacement);
        if (!CanReplaceInSearchEditor) return 0;
        var doc = SearchEditor.Document;
        int caret = SearchEditor.CaretOffset;
        var (text, count) = TextSearch.ReplaceIn(doc.Text, options, replacement, 0, doc.TextLength, ref caret);
        if (count == 0) return 0;
        doc.Replace(0, doc.TextLength, text);
        SearchEditor.Select(Math.Clamp(caret, 0, doc.TextLength), 0);
        return count;
    }

    /// <summary>Text that can be changed: not a file shown as bytes, not one shown in Cyrillic (its view is read-only).</summary>
    private static bool CanReplaceIn(EditorDocument doc) => !doc.IsHex && doc.CyrillicView is null && doc.Version is null;

    /// <summary>
    /// Replaces in the open documents that can be changed, after the same preview as in files: most of them are out of
    /// sight, and each is undone on its own. Returns what to say about it ("" when called off).
    /// </summary>
    private async Task<string> ReplaceAllInOpenDocumentsAsync(Window owner, SearchOptions options, string replacement, bool inConfidential)
    {
        var docs = new Dictionary<string, EditorDocument>();
        var found = new Dictionary<string, IReadOnlyList<SearchHit>>();
        int skipped = 0, room = FileSearch.MaxHits;
        foreach (var d in _files.Documents)
        {
            if (!CanReplaceIn(d) || d.Confidential && !inConfidential) { skipped++; continue; }
            if (room == 0) continue;
            List<SearchHit> hits;
            try { hits = TextSearch.FindAll(d.Document.Text, options, d.FilePath, d, replacement: replacement); }
            catch (RegexMatchTimeoutException) { skipped++; continue; }
            if (hits.Count == 0) continue;
            if (hits.Count > room) hits = hits.GetRange(0, room);
            room -= hits.Count;
            string name = d.FilePath ?? d.FileName;
            docs[name] = d;
            found[name] = hits;
        }
        bool limited = room == 0;
        if (found.Count == 0) return WithSkipped(Loc.T("Find.NotFound", options.Pattern), skipped);

        var chosen = await new ReplacePreview(found, limited, inFiles: false).ShowDialog<Dictionary<string, IReadOnlySet<int>>?>(owner);
        if (chosen is null) return "";
        int count = 0;
        foreach (var (name, offsets) in chosen)
        {
            var d = docs[name];
            // From the files window the documents can be edited or closed while the preview is shown.
            try
            {
                if (d.IsClosed || !CanReplaceIn(d) || !TextSearch.StillThere(d.Document.Text, options, found[name])) skipped++;
                else count += ReplaceAllIn(d, options, replacement, offsets);
            }
            catch (RegexMatchTimeoutException) { skipped++; }
        }
        return WithLimit(WithSkipped(Loc.T("Find.Replaced", count), skipped), limited);
    }

    /// <summary>
    /// "Find all" in the open documents: the confidential ones only when asked, so that their text does not get into the
    /// results (which stay when it is hidden); those shown as bytes only when binary files are asked for.
    /// </summary>
    private string ShowHitsInOpenDocuments(SearchOptions options, bool inConfidential, bool inBinary)
    {
        var docs = _files.Documents.Where(d => (inConfidential || !d.Confidential) && (inBinary || !d.IsHex)).ToList();
        return ShowHitsForDocuments(docs, options, skipped: _files.Documents.Count(d => d.Confidential && !inConfidential), openDocuments: true);
    }

    private static string WithLimit(string message, bool limited) =>
        limited ? message + " " + Loc.T("Find.LimitReached", FileSearch.MaxHits) : message;

    /// <summary>The files a search in a folder leaves out: confidential documents, and those that cannot be changed.</summary>
    private HashSet<string> LeftOut(bool inConfidential, bool forReplace = false) =>
        _files.Documents.Where(d => d.FilePath is not null && (d.Confidential && !inConfidential || forReplace && !CanReplaceIn(d)))
            .Select(d => d.FilePath!).ToHashSet(FolderFiles.PathComparer);

    private static string WithSkipped(string message, int skipped) =>
        skipped == 0 ? message : message + " " + Loc.T("Find.Skipped", skipped);

    // ---------------------------------------------------------------- find and replace in files (Ctrl+Shift+F / H)

    private void ShowFilesDialog(FilesScope? scope = null, SearchOptions? search = null, string? directory = null, bool replace = false)
    {
        var dlg = FindDialog;
        string selected = SearchEditor.SelectedText;
        if (search is { Pattern.Length: > 0 }) dlg.Take(search);
        else if (selected.Length > 0 && !selected.Contains('\n') && !selected.Contains('\r')) dlg.FindText = SearchOptions.Literal(selected, dlg.Options.Mode);
        if (scope is { } sc) dlg.Scope = sc;
        if (directory is not null) dlg.Directory = directory;
        else if (string.IsNullOrWhiteSpace(dlg.Directory) && _active?.DirectoryPath is { Length: > 0 } dir) dlg.Directory = dir;
        dlg.RefreshHistory();
        if (!dlg.IsVisible) dlg.Show(this);
        dlg.Activate();
        Dispatcher.UIThread.Post(() => dlg.FocusFind(replace), DispatcherPriority.Input);
    }

    internal Task RunFindForTests(FindAction action) => OnFindAction(action);

    private async Task OnFindAction(FindAction action)
    {
        var dlg = FindDialog;
        var options = dlg.Options;
        if (action == FindAction.Cancel) { _fileSearchCts?.Cancel(); return; }
        try { options.ToRegex(); }
        catch (ArgumentException ex)
        {
            dlg.ShowMessage(Loc.T("Find.InvalidRegex", ex.Message));
            return;
        }
        _lastSearch = options;
        dlg.ShowMessage("");
        try { await RunFindActionAsync(action, dlg, options); }
        catch (RegexMatchTimeoutException) { dlg.ShowMessage(Loc.T("Find.Timeout")); }
        catch (OperationCanceledException) { dlg.ShowMessage(Loc.T("Find.Cancelled")); }
    }

    private async Task RunFindActionAsync(FindAction action, FindWindow dlg, SearchOptions options)
    {
        switch (action, dlg.Scope)
        {
            case (FindAction.FindAll, FilesScope.CurrentDocument):
                dlg.ShowMessage(FindAllInView(options, null));
                break;
            case (FindAction.FindAll, FilesScope.OpenDocuments):
                dlg.ShowMessage(ShowHitsInOpenDocuments(options, dlg.InConfidential, dlg.InBinary));
                break;
            case (FindAction.FindAll, _):
                if (await FilesToSearchAsync(dlg) is { } found)
                    await FindInFilesAsync(options, found.Options with { LeaveOut = LeftOut(dlg.InConfidential) }, found.Name);
                break;
            case (FindAction.ReplaceAll, FilesScope.CurrentDocument) when _diffView is null && _active is { CyrillicView: not null }:
                dlg.ShowMessage(Loc.T("Cyrillic.ViewOn")); // read-only, and why
                break;
            case (FindAction.ReplaceAll, FilesScope.CurrentDocument):
                dlg.ShowMessage(Loc.T("Find.Replaced", ReplaceAllInView(options, dlg.ReplaceText)));
                break;
            case (FindAction.ReplaceAll, FilesScope.OpenDocuments):
                dlg.ShowMessage(await ReplaceAllInOpenDocumentsAsync(dlg, options, dlg.ReplaceText, dlg.InConfidential));
                break;
            case (FindAction.ReplaceAll, _):
                if (await FilesToSearchAsync(dlg) is not { } files) break;
                await ReplaceInFilesAsync(options, files.Options with
                {
                    IncludeBinary = false, // never changed by a search
                    LeaveOut = LeftOut(dlg.InConfidential, forReplace: true),
                }, dlg.ReplaceText);
                break;
        }
    }

    /// <summary>
    /// The files of the chosen folder, solution or current project, and what they are called in the results; null (and why, in
    /// the window) when there are none. A solution is read again first: a file made a moment ago is searched too.
    /// </summary>
    private async Task<(FileSearchOptions Options, string Name)?> FilesToSearchAsync(FindWindow dlg)
    {
        var options = dlg.FileOptions;
        var scope = dlg.Scope;
        if (scope == FilesScope.Folder) return (options, options.Directory);
        if (_solutionPanel is not { } panel || _treePath is not { } path) return null;
        await LoadSolutionAsync();
        if (panel.Root is null) { dlg.ShowMessage(Loc.T("Solution.Failed", path, "").TrimEnd('\n', ':')); return null; }
        var node = scope == FilesScope.Solution ? panel.Root.Node : panel.CurrentProject();
        if (node is null) { dlg.ShowMessage(Loc.T("Find.NoProject")); return null; }
        // The project files too, as in Visual Studio.
        var files = node.FilesAndProjects().Distinct(FolderFiles.PathComparer).ToList();
        return (options with { Files = files, Directory = Path.GetDirectoryName(node.Path) ?? TreeFolder(path) }, node.Name);
    }

    // ---------------------------------------------------------------- single document

    private bool Find(SearchOptions options, bool forward)
    {
        var doc = SearchEditor.Document;
        string text = doc.Text;
        // Inside the remembered selection only, if there is one.
        var ranges = _findBar is { IsVisible: true } ? BarRanges() : null;
        if (ranges is [] && _findBar?.Scope == SearchScope.Selection) return false;
        int start = forward ? SearchEditor.SelectionStart + SearchEditor.SelectionLength : SearchEditor.SelectionStart;
        Match? m;
        try
        {
            m = TextSearch.FindNext(text, options, start, forward, ranges);
        }
        catch (RegexMatchTimeoutException) { ShowTooSlow(options); return false; }
        catch (ArgumentException) { return false; }
        if (options == _slowSearch) _slowSearch = null;
        Highlight(options);
        if (_findBar is { } bar) bar.Notice = null;
        if (m is null) return false;
        SelectMatch(m.Index, m.Length);
        if (forward ? m.Index < start : m.Index + m.Length > start) NoteWrapped(forward);
        return true;
    }

    private void FindNext(bool forward)
    {
        if (ActiveHex is not null) { HexFindNext(forward); return; }
        if (_lastSearch is null) { ShowFindBar(replace: false); return; }
        var search = _lastSearch;
        if (!Find(search, forward) && search != _slowSearch) SetStatusMessage(Loc.T("Find.NotFound", search.Pattern));
        // A search from elsewhere (the files window) goes on as it is: the bar's own text took its place at the next F3.
        if (_findBar is { IsVisible: true } bar && bar.Options == search) UpdateFindBar(incremental: false);
    }

    /// <summary>Ctrl+F3: search for the selection (or the word at the caret).</summary>
    private void FindSelected(bool forward)
    {
        string text = SearchEditor.SelectedText;
        if (text.Length == 0)
        {
            var doc = SearchEditor.Document;
            int c = SearchEditor.CaretOffset, s = c, e = c;
            while (s > 0 && IsWordChar(doc.GetCharAt(s - 1))) s--;
            while (e < doc.TextLength && IsWordChar(doc.GetCharAt(e))) e++;
            if (e <= s) return;
            text = doc.GetText(s, e - s);
            SearchEditor.Select(s, e - s);
        }
        _lastSearch = new SearchOptions(text, MatchCase: true);
        // The open bar shows what is searched now (it kept its own text, and the next F3 went on with that).
        if (_findBar is { IsVisible: true } bar && !text.Contains('\n') && !text.Contains('\r'))
        {
            var search = _lastSearch;
            bar.Show(search);
            _lastSearch = search;
        }
        FindNext(forward);
        SearchStartsHere();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void ReplaceOne(SearchOptions options, string replacement, bool forward)
    {
        var editor = SearchEditor;
        var doc = editor.Document;
        var (offset, length) = SelectedMatch;
        if (SelectionInScope())
        {
            // Replace the current selection if it is a match (or the empty match at the caret: "^").
            try
            {
                var regex = options.ToRegex();
                var m = regex.Match(doc.Text, Math.Min(offset, doc.TextLength));
                if (m.Success && m.Index == offset && m.Length == length)
                {
                    string r = m.Result(options.PrepareReplacement(replacement));
                    doc.Replace(offset, length, r);
                    editor.Select(offset + r.Length, 0);
                }
            }
            catch (ArgumentException) { return; }
            catch (RegexMatchTimeoutException) { ShowTooSlow(options); return; }
        }
        if (!Find(options, forward) && options != _slowSearch) SetStatusMessage(Loc.T("Find.NotFound", options.Pattern));
    }

    private int ReplaceAllIn(EditorDocument? target, SearchOptions options, string replacement, IReadOnlySet<int>? only = null)
    {
        if (target is null || !CanReplaceIn(target)) return 0;
        var doc = target.Document;
        bool active = ReferenceEquals(target, _active);
        int caret = active ? Editor.CaretOffset : target.CaretOffset;
        var (text, n) = TextSearch.ReplaceIn(doc.Text, options, replacement, 0, doc.TextLength, ref caret, only);
        if (n > 0)
        {
            // One undo step; a full replace keeps memory low and is fast even for large files.
            doc.Replace(0, doc.TextLength, text);
            // The caret stays at its text, not at its old offset.
            caret = Math.Clamp(caret, 0, doc.TextLength);
            if (active) Editor.Select(caret, 0);
            else (target.CaretOffset, target.SelectionAnchor) = (caret, null);
        }
        return n;
    }

    // ---------------------------------------------------------------- find all / in files

    /// <returns>What was found, for the window that asked.</returns>
    private string ShowHitsForDocuments(IReadOnlyList<EditorDocument> docs, SearchOptions options, IReadOnlyList<(int Start, int End)>? range = null,
        int skipped = 0, bool openDocuments = false)
    {
        FindWindow.Push(_settings.FindHistory, options.Pattern);
        ShowSearchResults();
        var set = Results.Begin(Loc.T("Results.Header", options.Pattern, docs.Count == 1 && !openDocuments ? docs[0].FileName : Loc.T("Results.OpenDocs")), _active);
        bool more = false;
        foreach (var d in docs)
        {
            var hits = d.Bytes is { } bytes ? TextSearch.FindAllBytes(bytes.Span, options, d.FilePath, d)
                : TextSearch.FindAll(d.Document.Text, options, d.FilePath, d, ranges: range);
            int room = FileSearch.MaxHits - set.HitCount;
            more = hits.Count >= room;
            if (more) hits = hits.GetRange(0, room);
            if (hits.Count > 0) set.Versions.AddOrUpdate(d.Document, d.Document.Version);
            if (hits.Count > 0)
                Results.AddHits(set, d.FilePath is null ? hits.Select(h => h with { FilePath = null, DocumentKey = d }).ToList() : hits);
            if (more) break;
        }
        string summary = WithLimit(WithSkipped(Loc.T("Results.Summary", CountText(set.HitCount, more), set.Headers.Count), skipped), more);
        Results.Finish(set, summary);
        Highlight(options);
        return set.HitCount > 0 ? summary : WithSkipped(Loc.T("Find.NotFound", options.Pattern), skipped);
    }

    /// <summary>
    /// The open files' texts by path: they are searched in their current (possibly unsaved) state. One shown as bytes
    /// has no text here: it is searched as it is on disk.
    /// </summary>
    private Dictionary<string, string> OpenTexts() => _files.Documents.Where(d => d.FilePath is not null && !d.IsHex)
        .ToDictionary(d => d.FilePath!, d => d.Document.Text, FolderFiles.PathComparer);

    private async Task FindInFilesAsync(SearchOptions options, FileSearchOptions fileOptions, string where)
    {
        if (!Directory.Exists(fileOptions.Directory))
        {
            FindDialog.ShowMessage(Loc.T("Find.NoDirectory", fileOptions.Directory));
            return;
        }
        _fileSearchCts?.Cancel();
        var cts = _fileSearchCts = new CancellationTokenSource();
        ShowSearchResults();
        var set = Results.Begin(Loc.T("Results.Header", options.Pattern, where), _active);
        FindDialog.ShowMessage(Loc.T("Find.Searching"));

        // Buffer hits from worker threads and push them to the UI in batches.
        var versions = _files.Documents.Where(d => d.FilePath is not null && !d.IsHex)
            .ToDictionary(d => d.FilePath!, d => (d.Document, d.Document.Version), FolderFiles.PathComparer);
        // A file at a time, for a part of a second: hundreds of thousands of hits listed at once held the window for seconds.
        var pending = new Queue<IReadOnlyList<SearchHit>>();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Flush());
        bool Flush()
        {
            long began = Environment.TickCount64;
            while (Environment.TickCount64 - began < 60)
            {
                IReadOnlyList<SearchHit>? file;
                lock (pending) if (!pending.TryDequeue(out file)) return true;
                Results.AddHits(set, file);
                if (versions.TryGetValue(file[0].FilePath!, out var open)) set.Versions.AddOrUpdate(open.Document, open.Version);
            }
            return false;
        }
        async Task FlushAllAsync()
        {
            while (!Flush()) await Task.Delay(10);
        }
        timer.Start();
        var openTexts = OpenTexts();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // The dialog speaks of the latest search: one replaced by a newer search ends without a word.
        void ShowOutcome(string message)
        {
            if (ReferenceEquals(cts, _fileSearchCts)) FindDialog.ShowMessage(message);
        }
        try
        {
            var (files, hits, skipped, limited) = await Task.Run(() => FileSearch.SearchAsync(fileOptions, options,
                p => openTexts.GetValueOrDefault(p),
                found => { lock (pending) pending.Enqueue(found); },
                cts.Token));
            string seconds = sw.Elapsed.TotalSeconds.ToString("N1");
            await FlushAllAsync();
            string summary = WithLimit(WithSkipped(Loc.T("Find.InFilesDone", CountText(hits, limited), set.Headers.Count, files, seconds), skipped), limited);
            Results.Finish(set, summary);
            ShowOutcome(summary);
        }
        catch (OperationCanceledException)
        {
            await FlushAllAsync();
            // The results say that they are not all of them.
            Results.Finish(set, Loc.T("Results.Summary", set.HitCount, set.Headers.Count) + ". " + Loc.T("Find.Cancelled"));
            ShowOutcome(Loc.T("Find.Cancelled"));
        }
        finally
        {
            timer.Stop();
        }
    }

    private async Task ReplaceInFilesAsync(SearchOptions options, FileSearchOptions fileOptions, string replacement)
    {
        if (!Directory.Exists(fileOptions.Directory))
        {
            FindDialog.ShowMessage(Loc.T("Find.NoDirectory", fileOptions.Directory));
            return;
        }
        // Stop, and a newer search, end this one while it looks for the matches (nothing is changed yet).
        _fileSearchCts?.Cancel();
        var cts = _fileSearchCts = new CancellationTokenSource();
        FindDialog.ShowMessage(Loc.T("Find.Searching"));
        var openTexts = OpenTexts();
        var perFile = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<SearchHit>>(FolderFiles.PathComparer);
        int skipped;
        bool limited;
        try
        {
            (_, _, skipped, limited) = await Task.Run(() => FileSearch.SearchAsync(fileOptions, options, p => openTexts.GetValueOrDefault(p),
                found => perFile[found[0].FilePath!] = found, cts.Token, replacement));
            cts.Token.ThrowIfCancellationRequested();
        }
        // One replaced by a newer search ends without a word: the window speaks of the latest.
        catch (OperationCanceledException) when (!ReferenceEquals(cts, _fileSearchCts)) { return; }
        if (perFile.IsEmpty) { FindDialog.ShowMessage(WithSkipped(Loc.T("Find.NotFound", options.Pattern), skipped)); return; }

        // Every match with what it becomes: those the user leaves chosen are replaced.
        FindDialog.ShowMessage("");
        var chosen = await new ReplacePreview(perFile, limited).ShowDialog<Dictionary<string, IReadOnlySet<int>>?>(FindDialog);
        if (chosen is null) return;

        var (replaced, failed) = await ReplaceInEachFileAsync(chosen.Keys.Order().ToList(), options, replacement,
            chosen.ToDictionary(c => c.Key, c => new ReplaceChoice(perFile[c.Key], c.Value)));
        FindDialog.ShowMessage(WithLimit(Loc.T("Find.ReplacedInFiles", replaced, chosen.Count - failed, failed + skipped), limited));
    }

    /// <summary>
    /// Replaces in each file: open ones in their buffer (undoable), the others on disk. A file that fails, a regex
    /// timeout included, is counted and the rest go on: a timeout used to leave the loop, and the message then said
    /// neither which files had already been changed on disk nor which were left. With <paramref name="choices"/> only
    /// the matches chosen in the preview are replaced, and a file whose matches are not those shown there any more
    /// (changed meanwhile) counts as failed.
    /// </summary>
    internal async Task<(int Replaced, int Failed)> ReplaceInEachFileAsync(IReadOnlyList<string> paths, SearchOptions options, string replacement,
        IReadOnlyDictionary<string, ReplaceChoice>? choices = null)
    {
        int replaced = 0, failed = 0;
        foreach (var path in paths)
        {
            var choice = choices?.GetValueOrDefault(path);
            bool Changed(string text) => choice is not null && !TextSearch.StillThere(text, options, choice.Found);
            try
            {
                if (_files.FindByPath(path) is { } open)
                {
                    if (!CanReplaceIn(open) || Changed(open.Document.Text)) { failed++; continue; }
                    replaced += ReplaceAllIn(open, options, replacement, choice?.Offsets);
                    continue;
                }
                var bytes = await File.ReadAllBytesAsync(path);
                var loaded = TextFile.Decode(bytes);
                if (loaded.IsLossy || loaded.LooksBinary || Changed(loaded.Text)) { failed++; continue; }
                int caret = 0;
                var (text, count) = TextSearch.ReplaceIn(loaded.Text, options, replacement, 0, loaded.Text.Length, ref caret, choice?.Offsets);
                if (count == 0) continue;
                await TextFile.SaveAsync(path, text, loaded.Encoding);
                replaced += count;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnencodableCharactersException or RegexMatchTimeoutException) { failed++; }
        }
        return (replaced, failed);
    }

    /// <summary>The matches of a file shown in the preview, and the offsets of those to replace.</summary>
    internal sealed record ReplaceChoice(IReadOnlyList<SearchHit> Found, IReadOnlySet<int> Offsets);

    private sealed record DiffSearchTarget(WeakReference<TextEditor> Editor, string Title)
    {
        public override string ToString() => Title;
    }

    internal async Task GoToHitAsync(SearchHit hit)
    {
        var set = _results?.Current; // the results the hit is chosen in
        if (hit.DocumentKey is DiffSearchTarget diffTarget)
        {
            if (_diffView is { } diff && diffTarget.Editor.TryGetTarget(out var editor)
                && editor.IsVisible && (editor == diff.LeftEditor || editor == diff.RightEditor || editor == diff.WordsEditor))
                SelectHit(editor, hit, set);
            return;
        }
        // A result of a document closed since: its file is opened again.
        var doc = hit.DocumentKey is EditorDocument d ? await StillOpenAsync(d)
            : hit.FilePath is not null ? await OpenFileAsync(hit.FilePath) : null;
        if (doc is null) return;
        Activate(doc);
        // The result is shown in the editor: a comparison still over it (of the same document, of another file) ends.
        CloseDiff();
        if (doc.Bytes is { } bytes)
        {
            var (at, length) = hit.IsBytes ? (hit.Offset, hit.Length) : BytesOf(bytes.ToArray(), hit);
            ActiveHex?.Select(at, length);
            ActiveHex?.FocusBytes();
        }
        else if (!hit.IsBytes) SelectHit(Editor, hit, set);
    }

    /// <summary>Where a match in a text is in its bytes (a text file shown as bytes is searched as text).</summary>
    private static (int Start, int Length) BytesOf(byte[] bytes, SearchHit hit)
    {
        var loaded = TextFile.Decode(bytes);
        int start = Math.Min(hit.Offset, loaded.Text.Length), end = Math.Min(start + hit.Length, loaded.Text.Length);
        var encoding = loaded.Encoding.GetLenientEncoding();
        int at = loaded.Encoding.Preamble.Length + encoding.GetByteCount(loaded.Text.AsSpan(0, start));
        return (at, encoding.GetByteCount(loaded.Text.AsSpan(start, end - start)));
    }

    /// <summary>
    /// Where the hit is after the edits made since the search: its place moved through each of them. Null when that is
    /// not known (the text was read again) or its surroundings were replaced as a whole.
    /// </summary>
    private static (int Start, int Length)? PlaceNow(TextDocument document, SearchHit hit, ResultSet? set)
    {
        if (set is null || !set.Versions.TryGetValue(document, out var searched) || !searched.BelongsToSameDocumentAs(document.Version)) return null;
        int Now(int offset, AnchorMovementType movement) => searched.MoveOffsetTo(document.Version, offset, movement);
        int start = Now(hit.Offset, AnchorMovementType.AfterInsertion), end = Now(hit.Offset + hit.Length, AnchorMovementType.BeforeInsertion);
        if (end - start == hit.Length) return (start, hit.Length);
        // The match itself was edited: what stands in its place.
        (start, end) = (Now(hit.Offset, AnchorMovementType.BeforeInsertion), Now(hit.Offset + hit.Length, AnchorMovementType.AfterInsertion));
        return end - start <= hit.Length + 200 && (start > 0 || end < document.TextLength) ? (start, end - start) : null;
    }

    private static void SelectHit(TextEditor editor, SearchHit hit, ResultSet? set)
    {
        var d = editor.Document;
        var now = PlaceNow(d, hit, set);
        // Offsets may be stale if the document changed since the search; fall back to line/column.
        int offset;
        if (now is { } place) offset = place.Start;
        else if (hit.Line <= d.LineCount)
        {
            var line = d.GetLineByNumber(hit.Line);
            offset = line.Offset + hit.Column - 1;
            // Past the line's text only for a match in its line break ("\n" of "\r\n"), if it is still there.
            if (offset > line.EndOffset && offset != hit.Offset) offset = line.EndOffset;
        }
        else offset = Math.Min(hit.Offset, d.TextLength);
        editor.Select(offset, Math.Min(now?.Length ?? hit.Length, d.TextLength - offset));
        var location = d.GetLocation(offset);
        editor.ScrollTo(location.Line, location.Column);
        editor.TextArea.Focus();
    }

    private void GoToResult(int direction)
    {
        if (_results?.Current is null) return;
        if (!ReferenceEquals(ResultsHost.Child, _results) || !ResultsHost.IsVisible) ShowSearchResults();
        _results.Step(direction);
    }

    // ---------------------------------------------------------------- highlighting

    private void Highlight(SearchOptions options)
    {
        _searchHighlighter ??= new SearchHighlighter(Palette.SearchHighlight, GridRects);
        var view = SearchEditor.TextArea.TextView;
        if (!ReferenceEquals(view, _searchHighlightedView))
        {
            DetachSearchHighlighter();
            _searchHighlightedView = view;
            view.BackgroundRenderers.Add(_searchHighlighter);
            _currentMatch = new CurrentMatchMark(SearchEditor.TextArea, () => SelectedMatch, GridRects);
            ApplyCurrentMatchPalette();
        }
        try { _searchHighlighter.Regex = options.Pattern.Length == 0 ? null : options.ToRegex(); }
        catch (ArgumentException) { _searchHighlighter.Regex = null; }
        _currentMatch!.Regex = _searchHighlighter.Regex;
        view.InvalidateLayer(KnownLayer.Selection);
    }

    private List<Avalonia.Rect>? GridRects(TextView textView, int line, IReadOnlyList<(int Start, int End)> ranges) =>
        _markdown is { } md && md.Editor.TextArea.TextView == textView ? md.GridSelection.SourceRects(textView, line, ranges) : null;

    private void ApplyCurrentMatchPalette()
    {
        if (_currentMatch is null) return;
        (_currentMatch.Fill, _currentMatch.Frame) = (Palette.CurrentMatch, Palette.CurrentMatchFrame);
        _currentMatch.InvalidateVisual();
    }

    private void ShowNoMarks()
    {
        if (_searchHighlighter is not null) _searchHighlighter.Regex = null;
        if (_currentMatch is not null) _currentMatch.Regex = null;
        _searchHighlightedView?.InvalidateLayer(KnownLayer.Selection);
    }

    /// <summary>Where the current match is marked (tests).</summary>
    internal IReadOnlyList<Avalonia.Rect> CurrentMatchRects => _currentMatch?.Rects() ?? [];

    private void DetachSearchHighlighter()
    {
        if (_searchHighlightedView is not { } view || _searchHighlighter is null) return;
        view.BackgroundRenderers.Remove(_searchHighlighter);
        _currentMatch?.Detach();
        _currentMatch = null;
        view.InvalidateLayer(KnownLayer.Selection);
        _searchHighlightedView = null;
    }

    private void OnActiveDocumentChangedForSearch()
    {
        _scope = null;
        _searchScopeDocument = null;
        DetachSearchHighlighter();
        _slowSearch = null;
        _foundSelection = _takenSelection = default;
        _searchSelection = _searchMatch = CurrentSelection;
        _incrementalFrom = SearchEditor.SelectionStart;
        if (_findBar is { } bar) bar.AllowReplace = CanReplaceInSearchEditor;
        if (_findBar?.Scope == SearchScope.Selection) _findBar.Scope = SearchScope.Document;
        else UpdateFindBar(incremental: false);
        SearchEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    /// <summary>Marks all matches in the visible lines only, so it costs nothing for big files.</summary>
    private sealed class SearchHighlighter(IBrush brush, Func<TextView, int, IReadOnlyList<(int Start, int End)>, List<Avalonia.Rect>?> gridRects)
        : IBackgroundRenderer
    {
        private IBrush _brush = brush;

        public Regex? Regex { get; set; }

        public KnownLayer Layer => KnownLayer.Selection;

        public void SetBrush(IBrush brush) => _brush = brush;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Regex is null || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
            var doc = textView.Document;
            int start = textView.VisualLines[0].FirstDocumentLine.Offset;
            int end = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            string text = doc.GetText(start, end - start);
            var builder = new BackgroundGeometryBuilder { CornerRadius = 2 };
            int n = 0;
            // The matches of one line go together: a table row drawn as a grid is one element, and the matches are
            // placed in its cells all at once.
            DocumentLine? line = null;
            var onLine = new List<(int Start, int End)>();
            void Flush()
            {
                if (line is null || onLine.Count == 0) return;
                if (gridRects(textView, line.LineNumber, onLine) is { } rects)
                    foreach (var rect in rects) drawingContext.FillRectangle(_brush, rect);
                else
                    foreach (var (s, e) in onLine)
                    {
                        builder.AddSegment(textView, new TextSegment { StartOffset = line.Offset + s, Length = e - s });
                        builder.CloseFigure();
                    }
                onLine.Clear();
            }
            try
            {
                foreach (Match m in Regex.Matches(text))
                {
                    if (m.Length == 0) continue;
                    int offset = start + m.Index;
                    if (line is null || offset >= line.EndOffset + line.DelimiterLength) { Flush(); line = doc.GetLineByOffset(offset); }
                    onLine.Add((offset - line.Offset, offset - line.Offset + m.Length));
                    if (++n > 2000) break;
                }
            }
            catch (RegexMatchTimeoutException) { Regex = null; return; } // not again in every frame
            Flush();
            if (builder.CreateGeometry() is { } g) drawingContext.DrawGeometry(_brush, null, g);
        }
    }
}
