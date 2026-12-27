using EelDitor.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using EelDitor.App.Editor;

namespace EelDitor.App.Views;

public sealed partial class HtmlPreview
{
    private sealed class SectionState(PreviewSection section)
    {
        public PreviewSection Section { get; set; } = section;
        public Border Host { get; } = new();
        public HtmlRenderer? Renderer { get; set; }
        public bool NeedsRender { get; set; } = true;
    }

    private List<SectionState> _sections = [];
    private readonly List<SectionState> _mounted = [];
    private (string? Directory, EditorPalette Palette, double FontSize, FontFamily Font) _sectionSettings;
    private bool _sectionJobPending, _sectionJobRunning;

    internal async Task ShowSectionsAsync(IReadOnlyList<PreviewSection> sections, string? directory,
        EditorPalette palette, double fontSize, FontFamily font, int sourceLine)
    {
        _page++;
        _requestedSourceLine = sourceLine;
        var settings = (directory, palette, fontSize, font);
        var previous = _sections;
        bool sameSettings = _sectionSettings == settings;
        var reusable = sameSettings
            ? previous.GroupBy(section => section.Section.Key).ToDictionary(group => group.Key, group => new Queue<SectionState>(group))
            : [];
        _sectionSettings = settings;
        var next = new List<SectionState>(sections.Count);
        foreach (var section in sections)
        {
            var state = reusable.TryGetValue(section.Key, out var queue) && queue.Count > 0 ? queue.Dequeue() : new SectionState(section);
            state.Section = section;
            next.Add(state);
        }
        // A changed section keeps its controls until its replacement is ready.
        var retained = next.ToHashSet();
        for (int i = 0; i < Math.Min(previous.Count, next.Count); i++)
        {
            var old = previous[i];
            if (!sameSettings || old.Renderer is null || retained.Contains(old)
                || old.Section.FirstLine != next[i].Section.FirstLine) continue;
            old.Section = next[i].Section;
            old.NeedsRender = true;
            retained.Add(old);
            next[i] = old;
        }

        _sections = next;
        Background = palette.ReadOnlyBackground;
        if (_sections.Count == 0)
        {
            ResetSections();
            _content.Children.Clear();
            _sourceBlocks = [];
            _sourceCode = [];
            _anchors.Clear();
            _viewport.InvalidateArrange();
            return;
        }
        await UpdateSectionWindowAsync();
    }

    private void ResetSections()
    {
        _sections = [];
        _mounted.Clear();
    }

    private int FirstSection()
    {
        int lo = 0, hi = _sections.Count;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (_sections[mid].Section.FirstLine <= _requestedSourceLine) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    private int NextSectionToRender()
    {
        if (_sections.Count == 0) return -1;
        int first = FirstSection();
        if (_mounted.Count == 0 || _mounted[0] != _sections[first]) return first;
        for (int i = 0; i < _mounted.Count; i++)
            if (first + i >= _sections.Count || _mounted[i] != _sections[first + i] || _mounted[i].NeedsRender)
                return Math.Min(first + i, _sections.Count - 1);
        int next = first + _mounted.Count;
        return next < _sections.Count && _content.Bounds.Height - _viewport.Offset < _viewport.Bounds.Height + 80
            ? next : -1;
    }

    private void QueueVisibleSections()
    {
        if (!IsVisible || _sectionJobPending || _sectionJobRunning || NextSectionToRender() < 0) return;
        _sectionJobPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sectionJobPending = false;
            UpdateSectionWindowAsync().Watch();
        }, DispatcherPriority.Background);
    }

    private async Task UpdateSectionWindowAsync()
    {
        if (!IsVisible || _sectionJobRunning || NextSectionToRender() is not (>= 0 and var index)) return;
        _sectionJobRunning = true;
        int page = _page;
        int first = FirstSection();
        var state = _sections[index];
        bool applied = false;
        try
        {
            if (state.NeedsRender)
            {
                var (directory, palette, size, font) = _sectionSettings;
                int line = state.Section.FirstLine;
                var renderer = new HtmlRenderer(palette, size, font, directory, Math.Max(200, Bounds.Width - 60), OnLink)
                {
                    FixedTableColumns = state.Section.TableColumns,
                    SourceLine = e => PreviewSection.SourceLine(e) - line,
                };
                var content = new StackPanel();
                await renderer.RenderAsync(state.Section.Root, content, incremental: true, default);
                if (!IsVisible || page != _page) return;
                state.Renderer = renderer;
                state.NeedsRender = false;
                state.Host.Child = content;
            }
            if (first != FirstSection()) return;

            // The first section is selected by source line. Append only enough following sections to fill the viewport.
            if (_mounted.Count == 0 || _mounted[0] != _sections[first])
            {
                _content.Children.Clear();
                _mounted.Clear();
            }
            int local = index - first;
            // Replacing the contents of a mounted host leaves the following hosts in the visual tree.
            // Only a change to the section sequence invalidates the mounted suffix.
            if (local == _mounted.Count || _mounted[local] != state)
            {
                for (int i = _mounted.Count - 1; i >= local; i--)
                {
                    _content.Children.RemoveAt(i);
                    _mounted.RemoveAt(i);
                }
                _content.Children.Add(state.Host);
                _mounted.Add(state);
            }
            UpdateMountedSourceBlocks();
            applied = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Services.ErrorLog.Write(ex); }
        finally
        {
            _sectionJobRunning = false;
            if (page != _page || !applied && _sections.Count > 0 && first != FirstSection()) QueueVisibleSections();
        }
    }

    private void UpdateMountedSourceBlocks()
    {
        _anchors = new(StringComparer.Ordinal);
        var blocks = new List<(int, Control)>();
        var code = new List<(int, TextBlock)>();
        foreach (var state in _mounted)
        {
            if (state.Renderer is not { } renderer) continue;
            foreach (var (line, control) in renderer.SourceBlocks)
                blocks.Add((state.Section.FirstLine + line, control));
            foreach (var (line, text) in renderer.SourceCode)
                code.Add((state.Section.FirstLine + line, text));
            foreach (var (key, control) in renderer.Anchors)
                _anchors.TryAdd(key, control);
        }
        _sourceBlocks = blocks;
        _sourceCode = code;
        _viewport.InvalidateArrange();
    }

    internal bool TryUpdatePlainMarkdownLine(int line, string before, string after, string? directory,
        EditorPalette palette, double fontSize, FontFamily font)
    {
        if (_sectionSettings != (directory, palette, fontSize, font)) return false;
        var state = _sections.LastOrDefault(s => s.Section.FirstLine <= line);
        if (state?.Section.EditPlainLine(line, before, after) is not { } edit) return false;
        if (!state.NeedsRender && state.Renderer is { } renderer)
        {
            foreach (var (first, code) in renderer.SourceCode)
            {
                int row = line - state.Section.FirstLine - first;
                if (row < 0 || code.Text is not { } previous) continue;
                var rows = previous.Split('\n');
                if (row >= rows.Length || rows[row] != before) continue;
                state.Section = edit;
                rows[row] = after;
                code.Text = string.Join('\n', rows);
                _viewport.InvalidateArrange();
                return true;
            }
        }
        state.Section = edit;
        state.NeedsRender = true;
        _page++;
        QueueVisibleSections();
        return true;
    }

    private int? SourceLineOfSectionAnchor(string id)
    {
        foreach (var state in _sections)
        {
            var anchor = state.Section.Root.Descendants().FirstOrDefault(node => node.Attr("id") == id || node.Attr("name") == id);
            if (anchor is null) continue;
            for (var element = anchor; element is not null; element = element.Parent)
                if (PreviewSection.SourceLine(element) is int line) return line;
            return state.Section.FirstLine;
        }
        return null;
    }
}
