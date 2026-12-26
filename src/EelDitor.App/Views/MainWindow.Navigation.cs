using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EelDitor.App.Documents;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// Back and Forward between the documents shown (user's request: after a look at another document, the way back to
/// the one being edited was forgotten). The ← → buttons in the document's header, the tabs, Alt+Left / Alt+Right outside a
/// table (in a table those keys move columns), and the mouse's back and forward buttons.
/// </summary>
public partial class MainWindow
{
    private readonly NavigationHistory _history = new();

    /// <summary>A document is being shown by Back or Forward (it is not a new visit).</summary>
    private bool _navigating;

    internal NavigationHistory HistoryForTests => _history;

    private void InitNavigation()
    {
        DocHeader.RecentButton.Click += (_, _) => RecentMenu().ShowAt(DocHeader.RecentButton);
        InitResultsPanel();
        DocTabs.MenuOf = doc => BuildFileContextMenu(() => _files.Documents.Contains(doc) ? doc : null);
        DocTabs.Chosen += GoToDocument;
        DocTabs.CloseRequested += CloseByUser;
        DocHeader.TabsButton.Click += (_, _) => { ToggleDocumentTabs(); FocusEditor(); };
        DocHeader.BackButton.Click += (_, _) => NavigateDocuments(back: true);
        DocHeader.ForwardButton.Click += (_, _) => NavigateDocuments(back: false);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsXButton1Pressed) { NavigateDocuments(back: true); e.Handled = true; }
            else if (props.IsXButton2Pressed) { NavigateDocuments(back: false); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
    }

    private bool CanNavigate(bool back) => (back ? _history.BackTarget : _history.ForwardTarget) is not null && _diffView is null;

    internal void NavigateDocuments(bool back)
    {
        if (_diffView is not null) return;
        DropClosedFromHistory();
        if ((back ? _history.Back() : _history.Forward()) is { } target) GoToDocument(target);
        else UpdateNavigationButtons();
    }

    /// <summary>Documents opened only to compare them leave without being closed by the user.</summary>
    private void DropClosedFromHistory()
    {
        foreach (var gone in _history.Items.Where(d => !_files.Documents.Contains(d)).ToList()) _history.Remove(gone);
    }

    /// <summary>
    /// Every open file is in the row, also one opened without being shown (the order of the row is then the order of
    /// opening). While the session is being read its files wait for <see cref="RestoreHistory"/>.
    /// </summary>
    private void AddOpenedToHistory()
    {
        if (!_sessionRestored) return;
        foreach (var doc in _files.Documents) if (!doc.Temporary) _history.Append(doc);
    }

    /// <summary>
    /// The last session's row comes back: its documents in their order, and after them the ones the user has opened or
    /// shown since the start. <paramref name="shownBySession"/>: the document shown first is the session's active one,
    /// not the user's choice, so it keeps its place too.
    /// </summary>
    private void RestoreHistory(bool shownBySession)
    {
        DropClosedFromHistory();
        if (shownBySession && _history.Items.Count == 1) _history.Remove(_history.Items[0]);
        // A session of an older version has no places: its files are in the order of opening.
        var restored = _files.Documents.Where(d => !d.Temporary).Select((d, i) => (Doc: d, Place: d.RestoredPlace ?? i))
            .OrderBy(x => x.Place).Select(x => x.Doc).ToList();
        _history.InsertFirst(restored);
        if (_active is not null) _history.GoTo(_active);
        // Ctrl+Tab and the document shown after one is closed: not shown since the start, the newest of the row first.
        for (int i = 0; i < restored.Count; i++) if (restored[i].LastActivated <= 0) restored[i].LastActivated = i - restored.Count;
    }

    /// <summary>
    /// Shows a document of the row of Back and Forward, which stays as it is: a step of theirs, or a click on a tab (as many
    /// steps). A tab closes a comparison, as choosing a file in the list does.
    /// </summary>
    private void GoToDocument(EditorDocument target)
    {
        if (!_history.GoTo(target)) return;
        if (_diffView is not null) CloseDiff();
        _navigating = true;
        try { Activate(target); }
        finally { _navigating = false; }
        UpdateNavigationButtons();
        FocusEditor();
    }

    private void ToggleDocumentTabs()
    {
        _settings.ShowDocumentTabs = !_settings.ShowDocumentTabs;
        UpdateNavigationButtons();
        RefreshCommandStates();
    }

    /// <summary>The buttons show where they lead (in their tooltips) and are off when there is nowhere to go.</summary>
    private void UpdateNavigationButtons()
    {
        DropClosedFromHistory();
        AddOpenedToHistory();
        DocTabs.IsVisible = _settings.ShowDocumentTabs && _history.Items.Count > 0;
        if (DocTabs.IsVisible) DocTabs.Show(_history.Items, _active);
        DocHeader.TabsButton.IsVisible = _active is not null;
        ToolTip.SetTip(DocHeader.TabsButton, Loc.T(_settings.ShowDocumentTabs ? "Nav.HideTabs" : "Nav.ShowTabs"));
        void Set(Button button, bool back)
        {
            var target = back ? _history.BackTarget : _history.ForwardTarget;
            button.IsVisible = _active is not null;
            button.IsEnabled = target is not null && _diffView is null;
            string label = Loc.T(back ? "Nav.Back" : "Nav.Forward") + (back ? " (Alt+←)" : " (Alt+→)");
            ToolTip.SetTip(button, target is null ? label : label + ": " + target.FileName);
            ToolTip.SetShowOnDisabled(button, true);
        }
        Set(DocHeader.BackButton, back: true);
        Set(DocHeader.ForwardButton, back: false);
        DocHeader.RecentButton.IsVisible = _active is not null;
        DocHeader.RecentButton.IsEnabled = _diffView is null && _files.Documents.Any(d => !ReferenceEquals(d, _active));
    }

    /// <summary>
    /// The ten documents shown last, the latest first. While search results are shown, the document the search was started
    /// in comes before them: going through the results of many files pushes it far back in Back and in this list.
    /// </summary>
    internal MenuFlyout RecentMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        MenuItem Item(EditorDocument doc, string text)
        {
            // Not a string as the header: its "_" would be taken for an access key.
            var name = new TextBlock { Text = text };
            // The folder's own name tells files of one name apart; the whole path (in the tooltip) was cut by the menu.
            string path = doc.DirectoryPath ?? "";
            var folder = new TextBlock { Text = System.IO.Path.GetFileName(path.TrimEnd('/', '\\')), Margin = new Avalonia.Thickness(12, 0, 0, 0) }
                .Res(TextBlock.ForegroundProperty, "DimTextBrush");
            var item = new MenuItem { Header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { name, folder } }, Tag = doc };
            ToolTip.SetTip(item, doc.FilePath);
            item.Click += (_, _) =>
            {
                if (!_files.Documents.Contains(doc)) return;
                Activate(doc);
                FocusEditor();
            };
            return item;
        }
        EditorDocument? first = null;
        if (ResultsHost.IsVisible && ReferenceEquals(ResultsHost.Child, _results) && _results?.Current?.Origin is { } origin
            && !ReferenceEquals(origin, _active) && _files.Documents.Contains(origin))
        {
            first = origin;
            menu.Items.Add(Item(origin, Loc.T("Nav.SearchOrigin", origin.FileName)));
            menu.Items.Add(new Separator());
        }
        foreach (var doc in _files.MostRecentlyUsed().Where(d => !ReferenceEquals(d, _active) && !ReferenceEquals(d, first)).Take(10)) menu.Items.Add(Item(doc, doc.FileName));
        return menu;
    }
}
