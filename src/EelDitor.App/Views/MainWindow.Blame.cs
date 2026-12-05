using Avalonia.Threading;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// Blame (Compare → Blame): who last changed each line of the current file, in a column left of the line numbers,
/// for the text as it is in the editor (lines changed since the last commit show as not committed). It follows the
/// edits after a pause and the document shown; a click on a line opens the repository log at that commit.
/// </summary>
public partial class MainWindow
{
    private BlameMargin? _blameMargin;
    private DispatcherTimer? _blameRefresh;
    private int _blameVersion;

    internal BlameMargin? BlameMarginForTests => _blameMargin;

    private bool BlameOn => _blameMargin is not null;

    private void ToggleBlame()
    {
        if (_blameMargin is { } margin)
        {
            Editor.TextArea.LeftMargins.Remove(margin);
            _blameMargin = null;
            _blameRefresh?.Stop();
            Editor.TextChanged -= OnTextChangedForBlame;
            RefreshCommandStates();
            return;
        }
        margin = _blameMargin = new BlameMargin { UncommittedText = Loc.T("Git.BlameUncommitted") };
        margin.Foreground = Palette.LineNumbers;
        margin.CommitClicked += line =>
        {
            if (_active?.FilePath is { } path && GitService.FindRoot(path) is { } root) _ = ShowGitLog(root).SelectCommitAsync(line.Hash);
        };
        Editor.TextArea.LeftMargins.Insert(0, margin);
        Editor.TextChanged += OnTextChangedForBlame;
        RefreshCommandStates();
        _ = RefreshBlameAsync();
    }

    private void OnTextChangedForBlame(object? sender, EventArgs e)
    {
        _blameRefresh ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (timer, tick) =>
        {
            ((DispatcherTimer)timer!).Stop();
            _ = RefreshBlameAsync();
        });
        _blameRefresh.Stop();
        _blameRefresh.Start();
    }

    /// <summary>The blame of the document shown, for its text as it is now (a stale answer is dropped).</summary>
    internal async Task RefreshBlameAsync()
    {
        if (_blameMargin is not { } margin) return;
        int version = ++_blameVersion;
        var doc = _active;
        string? root = doc?.FilePath is { } path ? GitService.FindRoot(path) : null;
        if (doc?.FilePath is null || root is null)
        {
            margin.Lines = [];
            if (doc is not null) SetStatusMessage(Loc.T("Git.BlameNotInRepo"));
            return;
        }
        var bytes = TextFile.Encode(doc.Document.Text, doc.Encoding);
        var lines = await GitService.BlameAsync(root, GitService.RelativePath(root, doc.FilePath), bytes);
        if (version != _blameVersion || !ReferenceEquals(_blameMargin, margin) || !ReferenceEquals(doc, _active)) return;
        margin.Lines = lines ?? [];
        if (lines is null) SetStatusMessage(Loc.T("Git.BlameNotTracked", doc.FileName));
    }
}
