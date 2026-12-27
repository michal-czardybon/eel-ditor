using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>
/// The panel for a Subversion working copy. Svn has no staging area: there is one list, as in TortoiseSVN's commit window,
/// and the boxes choose what is committed. The changed files come first and are ticked, the new ones follow and are not (a
/// build's output must not get into the repository by itself). What the user ticked or unticked stays so while files change.
/// </summary>
public sealed partial class GitPanel
{
    private bool _svn;
    private double _gitListsSplit = 0.5;

    /// <summary>Full paths the user unticked (changed files) and ticked (new ones, and those left out by default).</summary>
    private readonly HashSet<string> _unticked = new(StringComparer.OrdinalIgnoreCase), _ticked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The conflicts of these files are settled.</summary>
    public event Action<IReadOnlyList<GitRow>>? ResolveRequested;

    /// <summary>What the next svn commit takes.</summary>
    public IReadOnlyList<GitEntry> Chosen => _shownStatus is { IsSvn: true } s ? s.Entries.Where(IsChosen).ToList() : [];

    /// <summary>A file in conflict cannot be committed (svn refuses the whole commit).</summary>
    private bool IsChosen(GitEntry e) => !e.IsConflict && (e.IsUntracked || e.LeftOut ? _ticked.Contains(e.FullPath) : !_unticked.Contains(e.FullPath));

    /// <summary>After a commit: what was chosen for it is not a choice for the next one.</summary>
    public void ForgetChoice(IEnumerable<GitEntry> committed)
    {
        foreach (var e in committed) { _ticked.Remove(e.FullPath); _unticked.Remove(e.FullPath); }
    }

    private void SetupSvnList()
    {
        _unstaged.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not CheckBox { Tag: { } item } box) return;
            e.Handled = true;
            Choose(Under(item), box.IsChecked == true);
        });
        // Space ticks the selected files, as in other lists with boxes.
        _unstaged.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_svn || e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || Rows(_unstaged) is not { Count: > 0 } rows) return;
            e.Handled = true;
            Choose(rows.Select(r => r.Entry), !rows.Where(r => !r.Entry.IsConflict).All(r => IsChosen(r.Entry)));
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Ticks or unticks files.</summary>
    internal void Choose(IEnumerable<GitEntry> entries, bool chosen)
    {
        foreach (var e in entries)
        {
            if (e.IsUntracked || e.LeftOut) { if (chosen) _ticked.Add(e.FullPath); else _ticked.Remove(e.FullPath); }
            else if (chosen) _unticked.Remove(e.FullPath);
            else _unticked.Add(e.FullPath);
        }
        // The rows stay (a list filled anew would jump to its beginning): only their boxes change.
        foreach (var box in _unstaged.GetVisualDescendants().OfType<CheckBox>()) if (box.Tag is { } item) box.IsChecked = StateOf(item);
        ShowChosen();
    }

    /// <summary>The files a row stands for: itself, those of a folder, or of a part of the list.</summary>
    private IEnumerable<GitEntry> Under(object item)
    {
        if (item is GitRow row) return [row.Entry];
        var all = _shownStatus?.Entries ?? [];
        return item switch
        {
            SvnGroupRow g => all.Where(e => e.IsUntracked == (g.Group == "n")),
            GitFolderRow f => all.Where(e => e.IsUntracked == (f.Group == "n") && e.RelativePath.StartsWith(f.Path + "/", StringComparison.OrdinalIgnoreCase)),
            _ => [],
        };
    }

    /// <summary>Ticked, not ticked, or null: a part of the files under it is.</summary>
    private bool? StateOf(object item)
    {
        bool some = false, all = true;
        foreach (var e in Under(item).Where(e => !e.IsConflict)) { if (IsChosen(e)) some = true; else all = false; }
        return some && all ? true : some ? null : false;
    }

    /// <summary>The box of a row, at its beginning.</summary>
    private void AddBox(DockPanel row, object item)
    {
        var box = new CheckBox
        {
            Tag = item, IsChecked = StateOf(item), IsEnabled = Under(item).Any(e => !e.IsConflict),
            MinWidth = 0, MinHeight = 0, Padding = default, Focusable = false,
        };
        // The theme's box is as high as a row.
        var small = new Viewbox { Child = box, Height = 15, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        SetDock(small, Dock.Left);
        row.Children.Add(small);
    }

    private void FillSvn(GitStatus status)
    {
        var items = new List<object>();
        void Part(string group, string title, List<GitRow> rows)
        {
            if (rows.Count == 0) return;
            items.Add(new SvnGroupRow(group, Loc.T(title, rows.Count)));
            items.AddRange(Items(rows, group));
        }
        Part("c", "Git.FilterChanged", status.Entries.Where(e => !e.IsUntracked).Select(e => new GitRow(e, false)).ToList());
        Part("n", "Git.FilterNew", status.Entries.Where(e => e.IsUntracked).Select(e => new GitRow(e, false)).ToList());
        double scrolled = _unstaged.Scroll?.Offset.Y ?? 0;
        _refilling = true;
        try { _unstaged.ItemsSource = items; }
        finally { _refilling = false; }
        if (scrolled > 0)
        {
            _unstaged.UpdateLayout();
            if (_unstaged.Scroll is { } scroll) scroll.Offset = new Vector(0, scrolled);
        }
        ShowChosen();
        UpdateStageButtons();
    }

    private void ShowChosen()
    {
        _unstagedHeader.Text = Loc.T("Svn.Chosen", Chosen.Count, _shownStatus?.Entries.Count ?? 0);
        UpdateCommitButton();
    }

    /// <summary>What git has and svn does not (staging, push, amend, the filter that the parts of the list make needless) is not shown.</summary>
    private void ShowAsSvn(bool svn)
    {
        if (svn && _shownStatus is { } status) ToolTip.SetTip(_tracking, status.Url);
        _filterRow.IsVisible = _shownStatus is { IsSvn: false };
        if (_svn == svn) return;
        if (svn) _gitListsSplit = ListsSplit;
        _svn = svn;
        foreach (Control c in new Control[] { _stage, _unstage, _push, _amend, _stageAll, _staged, ListsSplitter, (Control)_stagedHeader.Parent! }) c.IsVisible = !svn;
        if (svn)
        {
            Amend = false;
            _unstaged.ItemsSource = null;
            _body.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
            _body.RowDefinitions[5].Height = new GridLength(0);
        }
        else
        {
            ListsSplit = _gitListsSplit;
            ToolTip.SetTip(_tracking, null);
        }
        _branch.IsHitTestVisible = !svn; // its menu changes git's branches
        _pull.Content = svn ? "Update" : Loc.T("Git.Pull");
        ToolTip.SetTip(_pull, Loc.T(svn ? "Svn.UpdateTip" : "Git.PullTip"));
        ToolTip.SetTip(_log, Loc.T(svn ? "Svn.LogTip" : "Git.LogTip"));
        ToolTip.SetTip(_more, Loc.T(svn ? "Svn.MoreTip" : "Git.MoreTip"));
        ToolTip.SetTip(_commit, svn ? Loc.T("Svn.CommitTip") : "Ctrl+Enter");
        _message.Watermark = Loc.T(svn ? "Svn.MessageWatermark" : "Git.MessageWatermark");
    }
}
