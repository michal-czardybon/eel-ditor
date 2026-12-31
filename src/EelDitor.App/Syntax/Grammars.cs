using System.Diagnostics;
using EelDitor.App.Services;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace EelDitor.App.Syntax;

/// <summary>
/// The grammars of the languages, one of each for all editors. Each editor had its own: a comparison read the grammar of its
/// language twice, and its rules were prepared again twice (up to a second for C++).
/// </summary>
internal static class Grammars
{
    private static readonly Dictionary<string, IGrammar?> Loaded = [];
    private static readonly Dictionary<string, Task> Prepared = [];

    /// <summary>Null when the scope has no grammar.</summary>
    public static IGrammar? Of(string scope)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(scope, out var known)) return known;
            // A registry of its own: one language being prepared does not keep the window waiting for another.
            return Loaded[scope] = new Registry(Warmup.TextMateRegistry()).LoadGrammar(scope) is { } grammar ? new OneAtATime(grammar) : null;
        }
    }

    /// <summary>
    /// Beside the window's thread, before a file is shown: its language's rules are prepared on the file's first lines, as
    /// they are when first used. Once for each language: Markdown with the languages of its code blocks takes over a second.
    /// </summary>
    public static Task Prepare(string scope, string text)
    {
        lock (Prepared)
            return Prepared.TryGetValue(scope, out var known) ? known : Prepared[scope] = Task.Run(() => PrepareNow(scope, text));
    }

    /// <summary>A language not needed for the view (Markdown is drawn without it), but for a comparison: when the window has settled.</summary>
    public static async Task PrepareLaterAsync(string scope, string text)
    {
        await Task.Delay(1000).ConfigureAwait(false);
        await Prepare(scope, text).ConfigureAwait(false);
    }

    private static void PrepareNow(string scope, string text)
    {
        if (Of(scope) is not { } grammar) return;
        var clock = Stopwatch.StartNew();
        IStateStack? state = null;
        int count = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (++count > 100 || line.Length > 1000 || clock.ElapsedMilliseconds > 400) break;
            state = grammar.TokenizeLine(line.ToString() + "\n", state, TimeSpan.FromSeconds(1)).RuleStack;
        }
    }

    private static int _first;

    /// <summary>
    /// On the window's thread while it goes first. Not asked of the dispatcher: a language is prepared before Avalonia starts, and
    /// the first to ask for the dispatcher makes it.
    /// </summary>
    [ThreadStatic] private static int _goesFirst;

    /// <summary>The window's thread tokenizes what it is about to draw: the workers let it go first.</summary>
    public static IDisposable First()
    {
        Interlocked.Increment(ref _first);
        _goesFirst++;
        return new Turn();
    }

    private sealed class Turn : IDisposable
    {
        public void Dispose()
        {
            _goesFirst--;
            Interlocked.Decrement(ref _first);
        }
    }

    /// <summary>
    /// A grammar prepares its rules as it uses them and writes into the states it is given, so one thread uses it at a time.
    /// </summary>
    private sealed class OneAtATime(IGrammar grammar) : IGrammar
    {
        private readonly Lock _gate = new();

        /// <summary>Never: who asks waits for the rules here. TextMate's model passes over lines met meanwhile.</summary>
        public bool IsCompiling => false;

        public string GetName() => grammar.GetName();
        public string GetScopeName() => grammar.GetScopeName();
        public ICollection<string> GetFileTypes() => grammar.GetFileTypes();

        public ITokenizeLineResult TokenizeLine(LineText line) => Alone(() => grammar.TokenizeLine(line));
        public ITokenizeLineResult TokenizeLine(LineText line, IStateStack? state, TimeSpan limit) => Alone(() => grammar.TokenizeLine(line, state, limit));
        public ITokenizeLineResult2 TokenizeLine2(LineText line) => Alone(() => grammar.TokenizeLine2(line));
        public ITokenizeLineResult2 TokenizeLine2(LineText line, IStateStack? state, TimeSpan limit) => Alone(() => grammar.TokenizeLine2(line, state, limit));

        private T Alone<T>(Func<T> use)
        {
            if (_goesFirst == 0)
                while (Volatile.Read(ref _first) > 0) Thread.Sleep(1);
            lock (_gate) return use();
        }
    }
}
