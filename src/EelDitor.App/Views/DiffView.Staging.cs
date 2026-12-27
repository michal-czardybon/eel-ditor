using Avalonia.Controls;
using Avalonia.Layout;
using AvaloniaEdit;
using EelDitor.App.Services;
using EelDitor.Core.Diff;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>What a comparison of the Git tab can do with a part of the file: index ↔ file stages, HEAD ↔ index unstages.</summary>
public enum DiffStaging { None, Stage, Unstage }

/// <summary>
/// Staging a part of a file in the comparison. The part is what the user sees marked: the outlined change (the one F7
/// goes to; in the word view one change of words), or, when text is selected, the changed lines of the selection. The button
/// over the index names which of the two it is, so nothing else can be staged by surprise.
/// </summary>
public sealed partial class DiffView
{
    private readonly Button _stagePart = PartButton("DiffStage", "Diff.StageTip"), _unstagePart = PartButton("DiffUnstage", "Diff.UnstageTip");
    private DiffStaging _staging;

    internal DiffStaging Staging
    {
        get => _staging;
        set
        {
            _staging = value;
            UpdatePartButton();
        }
    }

    /// <summary>The user asked to stage (or unstage) the part.</summary>
    internal event Action? PartRequested;

    /// <summary>The button of this comparison (tests).</summary>
    internal Button PartButtonShown => _staging == DiffStaging.Unstage ? _unstagePart : _stagePart;

    private static Button PartButton(string name, string tip)
    {
        var button = new Button
        {
            Name = name, FontSize = 12, Padding = new Avalonia.Thickness(10, 0), Margin = new Avalonia.Thickness(6, 2), MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false, // the side the caret and the selection are on stays the active one
            IsVisible = false,
        };
        ToolTip.SetTip(button, Loc.T(tip) + " (Ctrl+Shift+Enter)");
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private void SetupStaging()
    {
        _stagePart.Click += (_, _) => RequestPart();
        _unstagePart.Click += (_, _) => RequestPart();
        CurrentLineChanged += UpdatePartButton;
        SelectionChanged += () =>
        {
            UpdatePartButton();
            if (_staging == DiffStaging.None || _closed) return;
            foreach (var editor in new[] { _left, _right }) editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
        };
        WordModeChanged += _ => UpdatePartButton();
    }

    private void UpdatePartButton()
    {
        _stagePart.IsVisible = _staging == DiffStaging.Stage;
        _unstagePart.IsVisible = _staging == DiffStaging.Unstage;
        if (_staging == DiffStaging.None || _closed) return;
        PartButtonShown.Content = PartLabel();
        PartButtonShown.IsEnabled = CanTakePart;
    }

    internal bool CanTakePart => _staging != DiffStaging.None && !_closed
        && (_wordMode ? CurrentWordChange >= 0 : SelectedLines() is { } lines ? ChosenLines(lines) > 0 : CurrentBlock >= 0);

    /// <summary>"Stage change", or "Stage selected lines (3)" while text is selected.</summary>
    internal string PartLabel()
    {
        bool stage = _staging != DiffStaging.Unstage;
        return !_wordMode && SelectedLines() is { } lines
            ? Loc.T(stage ? "Diff.StageLines" : "Diff.UnstageLines", ChosenLines(lines))
            : Loc.T(stage ? "Diff.StageChange" : "Diff.UnstageChange");
    }

    internal void RequestPart()
    {
        // Typing is compared after a pause: the part is taken from the texts as they are now.
        if (_recompute.IsEnabled) RecomputeNow();
        if (CanTakePart) PartRequested?.Invoke();
        else UpdatePartButton();
    }

    /// <summary>The part, with the two texts it was chosen in.</summary>
    internal (string Left, string Right, IReadOnlyList<PartialEdit> Edits)? ChosenPart()
    {
        if (!CanTakePart) return null;
        string left = _left.Document.Text, right = _right.Document.Text;
        bool toLeft = _staging == DiffStaging.Stage;
        if (_wordMode)
            return CurrentWordChange is >= 0 and var i && _wordDiff is { } w && i < w.Reverts.Count
                ? (left, right, PartialContent.Edits(left, right, w.Reverts[i], toLeft)) : null;
        var (leftChosen, rightChosen) = SelectedLines() is { } lines ? Chosen(lines) : BlockLines(_diff.Blocks[CurrentBlock]);
        return (left, right, PartialContent.Edits(_diff, leftChosen, rightChosen, toLeft));
    }

    private static (Func<int, bool> Left, Func<int, bool> Right) BlockLines(DiffBlock b) =>
        (l => l >= b.OldStart && l < b.OldStart + b.OldCount, r => r >= b.NewStart && r < b.NewStart + b.NewCount);

    /// <summary>The lines (0-based) of the active side the selection touches, or null without a selection.</summary>
    private (int First, int Last)? SelectedLines()
    {
        var editor = _leftActive ? _left : _right;
        if (editor.TextArea.Selection is not { IsEmpty: false } selection || editor.Document is not { } doc) return null;
        var segment = selection.SurroundingSegment;
        var first = doc.GetLineByOffset(Math.Min(segment.Offset, doc.TextLength));
        var last = doc.GetLineByOffset(Math.Min(segment.EndOffset, doc.TextLength));
        // Whole lines selected: the caret stands at the start of the next one, which is not selected.
        if (last.Offset == segment.EndOffset && last.LineNumber > first.LineNumber) last = last.PreviousLine;
        return (first.LineNumber - 1, last.LineNumber - 1);
    }

    /// <summary>
    /// The chosen lines of both sides. A line of the selected side brings the line it is paired with. What has no line on
    /// that side comes when all around it is selected: the removed lines of a block selected whole, and the lines missing
    /// between two selected ones.
    /// </summary>
    private (Func<int, bool> Left, Func<int, bool> Right) Chosen((int First, int Last) lines)
    {
        bool Selected(int l) => l >= lines.First && l <= lines.Last;
        var other = new HashSet<int>();
        foreach (var b in _diff.Blocks)
        {
            var (start, count, otherStart, otherCount) = _leftActive
                ? (b.OldStart, b.OldCount, b.NewStart, b.NewCount) : (b.NewStart, b.NewCount, b.OldStart, b.OldCount);
            bool whole = count == 0 ? Selected(start - 1) && Selected(start) : Selected(start) && Selected(start + count - 1);
            if (whole) for (int i = 0; i < otherCount; i++) other.Add(otherStart + i);
        }
        return _leftActive ? (Selected, other.Contains) : (other.Contains, Selected);
    }

    /// <summary>The runs of lines of a side that the selection stages (the outline); null: no selection, or nothing is staged here.</summary>
    internal IReadOnlyList<(int Start, int Count)>? SelectedPart(bool onLeft)
    {
        if (_staging == DiffStaging.None || _wordMode || SelectedLines() is not { } lines) return null;
        var (left, right) = Chosen(lines);
        var runs = new List<(int Start, int Count)>();
        foreach (var b in _diff.Blocks)
        {
            var (start, count) = onLeft ? (b.OldStart, b.OldCount) : (b.NewStart, b.NewCount);
            for (int l = start; l < start + count; l++)
            {
                bool chosen = onLeft ? left(l) || (_diff.OldToNewPairs.TryGetValue(l, out int n) && right(n))
                    : right(l) || (_diff.NewToOldPairs.TryGetValue(l, out int o) && left(o));
                if (!chosen) continue;
                if (runs.Count > 0 && runs[^1].Start + runs[^1].Count == l) runs[^1] = (runs[^1].Start, runs[^1].Count + 1);
                else runs.Add((l, 1));
            }
        }
        return runs;
    }

    private int ChosenLines((int First, int Last) lines)
    {
        var (left, right) = Chosen(lines);
        return PartialContent.Edits(_diff, left, right, toLeft: true).Sum(e => Math.Max(e.Count, e.With.Count));
    }

    /// <summary>
    /// After the part was taken: the selection goes (its lines are done), and the caret goes to the next change left, or
    /// stays in what is left of this one.
    /// </summary>
    internal void GoOnAfterPart()
    {
        if (_closed) return;
        foreach (TextEditor editor in new[] { _left, _right, _words }) editor.TextArea.ClearSelection();
        if (!HasCurrentChange && HasChanges && !GoToChange(1)) GoToChange(-1);
        UpdatePartButton();
    }

    /// <summary>How many changes the comparison shows now.</summary>
    internal int ChangeCount => _wordMode ? _wordDiff?.Changes.Count ?? 0 : _diff.Blocks.Count;
}
