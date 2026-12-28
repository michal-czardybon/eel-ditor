using System.Runtime.CompilerServices;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using EelDitor.App.Syntax;
using TextMateSharp.Grammars;
using TextMateSharp.Model;
using TextMateSharp.Themes;

namespace EelDitor.App.Editor;

/// <summary>
/// TextMate's colours of one editor. TextMate's own installation colours a text only after it was shown: it works beside
/// the window's thread in slices of 5 ms, and after each slice has the lines in view laid out again. A file was seen
/// without colours for a moment, and a file of 1400 lines kept the window busy for half a second (user's report). Here:
/// <list type="bullet">
/// <item>The lines being drawn are tokenized before they are drawn, within <see cref="Patience"/>; only what takes longer
/// is shown plain first. The rest of the file is still done beside the window's thread.</item>
/// <item>A line is drawn again only when its colours differ from those it was drawn with.</item>
/// <item>A document shown again in the middle does not wait for all the lines above: the state of the tokenizer at the
/// line that was first in view is remembered.</item>
/// <item>The grammars are common to all editors (<see cref="Grammars"/>).</item>
/// </list>
/// </summary>
internal sealed class SyntaxColouring : IDisposable
{
    /// <summary>The longest wait for the colours of the lines in view.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(200);

    /// <summary>Lines tokenized at once, from the first one drawn without its tokens.</summary>
    private const int Screenful = 60;

    private sealed record Place(ITextSourceVersion Version, string Scope, int Line, TMState State);

    private static readonly ConditionalWeakTable<TextDocument, Place> Places = [];

    private readonly TextEditor _editor;
    private readonly Colours _colours;
    private readonly TextMate.Installation _installation;
    private string? _scope;

    public SyntaxColouring(TextEditor editor, EelRegistryOptions registry)
    {
        _editor = editor;
        // The installation uses the colouring transformer it finds in the view, so this one is put there first.
        _colours = new Colours(editor.TextArea.TextView);
        editor.TextArea.TextView.LineTransformers.Add(_colours);
        _installation = editor.InstallTextMate(registry);
    }

    /// <summary>The grammar of the document in the editor; null: no colours.</summary>
    public void SetGrammar(string? scope)
    {
        if (scope is null) RememberPlace();
        _scope = scope;
        // Past the installation, which would load a grammar of its own.
        _colours.SetGrammar(scope is null ? null : Grammars.Of(scope));
        if (scope is not null) ReturnToPlace(scope);
        _editor.TextArea.TextView.Redraw();
    }

    public void SetTheme(IRawTheme theme)
    {
        _installation.SetTheme(theme);
        _editor.TextArea.TextView.Redraw(); // the tokens are the same: nothing else would draw them in the new colours
    }

    public void Dispose() => _installation.Dispose();

    /// <summary>The tokens of a line (from 0) as they are now; null: not known yet (tests).</summary>
    internal IReadOnlyList<TMToken>? TokensOf(int line) => _colours.Model?.GetLineTokens(line);

    private void RememberPlace()
    {
        var view = _editor.TextArea.TextView;
        if (_scope is null || _editor.Document is not { } document || _colours.Model is not { } model) return;
        if (!view.VisualLinesValid || view.VisualLines.Count == 0) return;
        int line = view.VisualLines[0].FirstDocumentLine.LineNumber - 1;
        if (line > 0 && model.GetLines().Get(line)?.State is { } state) Places.AddOrUpdate(document, new(document.Version, _scope, line, state));
        else Places.Remove(document);
    }

    private void ReturnToPlace(string scope)
    {
        if (_editor.Document is not { } document || !Places.TryGetValue(document, out var place)) return;
        if (place.Version == document.Version && place.Scope == scope) StartAt(place.Line, place.State);
    }

    /// <summary>
    /// The lines from <paramref name="line"/> (from 0) on are not to wait for those above: the text before it is the same as in
    /// <paramref name="other"/>, which knows it already (a comparison far from the start of a long file).
    /// </summary>
    public void StartAsIn(SyntaxColouring other, int line)
    {
        if (line > 0 && _scope is not null && _scope == other._scope && other._colours.Model?.GetLines().Get(line)?.State is { } state)
            StartAt(line, state);
    }

    private void StartAt(int index, TMState state)
    {
        if (_colours.Model is not { } model || model.GetLines().Get(index) is not { } line) return;
        line.State ??= state;
        model.InvalidateLine(index); // the worker goes on from here too: it leaves lines whose state is known
    }

    private sealed class Colours(TextView view) : TextMateColoringTransformer(view, null), IModelTokensChangedListener
    {
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_model")]
        private static extern ref TMModel? ModelOf(TextMateColoringTransformer transformer);

        internal TMModel? Model => ModelOf(this);

        /// <summary>The tokens each line in view was drawn with.</summary>
        private Dictionary<DocumentLine, List<TMToken>?> _drawn = [];
        private TMModel? _drawnOf;
        private bool _tokenizing;
        private long _pausedUntil;
        private int _posted;

        protected override void TransformLine(DocumentLine line, ITextRunConstructionContext context)
        {
            if (line.Length > LongLines.LineColouringLimit || Model is not { } model || model.GetGrammar() is null) return;
            if (!ReferenceEquals(model, _drawnOf)) (_drawnOf, _pausedUntil, _drawn) = (model, 0, []);
            int index = line.LineNumber - 1;
            if (model.GetLineTokens(index) is null) TokenizeNow(model, index);
            _drawn[line] = model.GetLineTokens(index);
            base.TransformLine(line, context);
        }

        /// <summary>The lines from <paramref name="index"/> on, and before them those above that the tokenizer has not reached.</summary>
        private void TokenizeNow(TMModel model, int index)
        {
            long now = Environment.TickCount64;
            if (now < _pausedUntil) return;
            // The first use of a language prepares its rules, which cannot be stopped half way: not on this thread.
            if (!Grammars.Prepare(model.GetGrammar().GetScopeName(), FirstLines()).Wait(Patience))
            {
                _pausedUntil = Environment.TickCount64 + 300;
                return;
            }
            var lines = model.GetLines();
            int count = lines.GetNumberOfLines(), next = index;
            while (next > 0 && lines.Get(next)?.State is null) next--;
            _tokenizing = true;
            try
            {
                using (Grammars.First())
                    for (int last = Math.Min(index + Screenful, count) - 1; next <= last; next++)
                    {
                        if (Environment.TickCount64 - now > Patience.TotalMilliseconds)
                        {
                            // The rest comes from the worker; the window is not held up again right away.
                            _pausedUntil = Environment.TickCount64 + 1000;
                            break;
                        }
                        model.ForceTokenization(next);
                    }
            }
            finally { _tokenizing = false; }
            // The worker leaves a line it finds done, and with it all lines after: it is told where to go on.
            if (next < count) model.InvalidateLine(next);
        }

        private string FirstLines()
        {
            var document = view.Document;
            return document.GetText(0, document.GetLineByNumber(Math.Min(document.LineCount, 100)).EndOffset);
        }

        /// <summary>
        /// Said by the worker after each of its slices: one look at the lines in view for all slices since the last one.
        /// </summary>
        void IModelTokensChangedListener.ModelTokensChanged(ModelTokensChangedEvent e)
        {
            if (_tokenizing && Dispatcher.UIThread.CheckAccess()) return;
            if (Interlocked.Exchange(ref _posted, 1) == 0) Dispatcher.UIThread.Post(DrawChanged);
        }

        private void DrawChanged()
        {
            Interlocked.Exchange(ref _posted, 0);
            if (Model is not { } model) return;
            // Not laid out (hidden, or about to be): the lines it still holds may be of the old colours.
            if (!view.VisualLinesValid || !ReferenceEquals(model, _drawnOf)) { view.Redraw(); return; }
            var drawn = new Dictionary<DocumentLine, List<TMToken>?>();
            var changed = new List<DocumentLine>();
            foreach (var visual in view.VisualLines)
            {
                var line = visual.FirstDocumentLine;
                if (line.IsDeleted || line.Length > LongLines.LineColouringLimit) continue;
                if (_drawn.TryGetValue(line, out var tokens) && Same(tokens, model.GetLineTokens(line.LineNumber - 1))) drawn[line] = tokens;
                else changed.Add(line);
            }
            _drawn = drawn;
            foreach (var line in changed) view.Redraw(line);
        }

        private static bool Same(List<TMToken>? a, List<TMToken>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].StartIndex != b[i].StartIndex || !a[i].Scopes.SequenceEqual(b[i].Scopes)) return false;
            return true;
        }
    }
}
