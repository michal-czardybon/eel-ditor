using Avalonia.Controls;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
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

    /// <summary>Blame from a menu of a file: the file shown (opened for a look when it is not open), with the column on.</summary>
    internal async Task BlameFileAsync(string path)
    {
        int request = ++_gitShowRequest;
        if (await OpenFileAsync(path, temporary: true) is null) return;
        if (request == _gitShowRequest) CloseDiff();
        if (!BlameOn) ToggleBlame();
    }

    /// <summary>The same two commands in the git and the svn menu of an open file.</summary>
    private void AddLogAndBlame(MenuItem menu, EditorDocument doc, string root, bool tracked)
    {
        var log = new MenuItem { Header = Loc.T("Git.FileRepoLog"), IsEnabled = tracked };
        log.Click += (_, _) => ShowLog(root, GitService.RelativePath(root, doc.FilePath!));
        var blame = new MenuItem { Header = Loc.T("Git.Blame"), IsEnabled = tracked && !doc.IsHex };
        blame.Click += (_, _) => BlameFileAsync(doc.FilePath!).Watch();
        menu.Items.Add(log);
        menu.Items.Add(blame);
    }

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
            if (_active?.FilePath is { } path && Repositories.FindRoot(path) is { } root)
                (Repositories.IsSvn(root) ? ShowSvnLog(root).SelectAsync(long.Parse(line.Hash.TrimStart('r'))) : ShowGitLog(root).SelectCommitAsync(line.Hash)).Watch();
        };
        Editor.TextArea.LeftMargins.Insert(0, margin);
        Editor.TextChanged += OnTextChangedForBlame;
        RefreshCommandStates();
        RefreshBlameAsync().Watch();
    }

    private void OnTextChangedForBlame(object? sender, EventArgs e)
    {
        _blameRefresh ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (timer, tick) =>
        {
            ((DispatcherTimer)timer!).Stop();
            RefreshBlameAsync().Watch();
        });
        _blameRefresh.Stop();
        _blameRefresh.Start();
    }

    private EditorDocument? _blameOf;

    /// <summary>The blame of the document shown, for its text as it is now (a stale answer is dropped).</summary>
    internal async Task RefreshBlameAsync()
    {
        if (_blameMargin is not { } margin) return;
        int version = ++_blameVersion;
        var doc = _active;
        // Not another file's commits beside this text until its own are read.
        if (!ReferenceEquals(_blameOf, doc)) margin.Lines = [];
        _blameOf = doc;
        using var busy = Busy();
        string? root = doc?.FilePath is { } path ? Repositories.FindRoot(path) : null;
        if (doc?.FilePath is null || root is null)
        {
            margin.Lines = [];
            if (doc is not null) SetStatusMessage(Loc.T("Git.BlameNotInRepo"));
            return;
        }
        var lines = Repositories.IsSvn(root) ? await SvnBlameAsync(root, doc)
            : await GitService.BlameAsync(root, GitService.RelativePath(root, doc.FilePath), TextFile.Encode(doc.Document.Text, doc.Encoding));
        if (version != _blameVersion || !ReferenceEquals(_blameMargin, margin) || !ReferenceEquals(doc, _active)) return;
        margin.Lines = lines ?? [];
        if (lines is null) SetStatusMessage(Loc.T("Git.BlameNotTracked", doc.FileName));
    }
}
