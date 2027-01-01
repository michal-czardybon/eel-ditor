using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>Staging and unstaging parts of a file from the comparisons of the Git tab (see <see cref="DiffView.Staging"/>).</summary>
public partial class MainWindow
{
    private bool _takingPart;

    private void StartPartialStaging(DiffView view, DiffStaging staging)
    {
        view.IgnoreWhitespace = false;
        view.Staging = staging;
        view.PartRequested += () => TakePartAsync(view).Watch();
    }

    private async Task TakePartAsync(DiffView view)
    {
        if (_takingPart || !ReferenceEquals(view, _diffView) || _headComparison is not { } comparison) return;
        _takingPart = true;
        try { await TakePartCoreAsync(view, comparison); }
        finally { _takingPart = false; }
    }

    private async Task TakePartCoreAsync(DiffView view, HeadComparison comparison)
    {
        bool stage = view.Staging == DiffStaging.Stage;
        string root = comparison.Root, path = comparison.Path;
        // What would be committed must be in the file: git (and the next look at the changes) knows only the saved one.
        if (stage && comparison.Document is { IsDirty: true } unsaved)
        {
            if (await Dialogs.Ask(this, "git", Loc.T("Git.PartUnsaved", unsaved.FileName), Loc.T("Git.PartSave"), Loc.T("Button.Cancel")) != 0) return;
            if (!await SaveAsync(unsaved) || unsaved.IsDirty) return;
        }
        if (!ReferenceEquals(view, _diffView) || view.ChosenPart() is not { } part) return;
        TextEncoding? encoding = comparison.Document is { Encoding: { IsUnicode: false } own } ? own : null;
        var outcome = stage
            ? await GitService.StagePartAsync(root, path, part.Left, part.Right, part.Edits, encoding)
            : await GitService.UnstagePartAsync(root, path, comparison.OriginalPath ?? path, part.Left, part.Right, part.Edits, encoding);
        // A new file has an entry in the index now: that is what the rest is compared with.
        if (ReferenceEquals(view, _diffView) && ReferenceEquals(comparison, _headComparison)
            && outcome == PartialOutcome.Done && comparison.Base is null)
            _headComparison = comparison with { Base = ":" };

        await Task.WhenAll(RefreshGitAsync(root), RefreshHeadDiffAsync(root));
        // Without this the next change was looked for in the old comparison: none was current then, and the button was off.
        await HeadDiffRefreshedAsync();
        if (!ReferenceEquals(view, _diffView)) return;
        if (outcome == PartialOutcome.Done) view.GoOnAfterPart();
        SetStatusMessage(outcome switch
        {
            PartialOutcome.Changed => Loc.T("Git.PartChanged"),
            PartialOutcome.Unsupported => Loc.T("Git.PartUnsupported"),
            PartialOutcome.Failed => Loc.T("Git.Failed"),
            _ when view.HasChanges => Loc.T(stage ? "Git.PartStaged" : "Git.PartUnstaged", view.ChangeCount),
            // Line endings are not shown in the comparison; without a word the file would stay in the list for no visible reason.
            _ when stage && StillUnstaged(root, path) => Loc.T("Git.PartOnlyEnds"),
            _ => Loc.T(stage ? "Git.PartAllStaged" : "Git.PartAllUnstaged"),
        });
    }

    private bool StillUnstaged(string root, string path) =>
        _gitStatus.GetValueOrDefault(root)?.Entries.Any(e => e.RelativePath == path && e.HasUnstaged) == true;
}
