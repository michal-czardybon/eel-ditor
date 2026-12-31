using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>How searching looks and is left (user's requests of 2026-12-25): the current match, the results panel, the files window.</summary>
public class SearchLookTests
{
    private static MainWindow Open(AppSettings? settings = null)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(settings ?? new AppSettings(), []);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!w.StartupCompleted && DateTime.UtcNow < until) Jobs();
        Assert.True(w.StartupCompleted);
        return w;
    }

    private static void Jobs() { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); }

    private static OpenFilesModel Files(MainWindow w) => (OpenFilesModel)w.DataContext!;

    private static EditorDocument New(MainWindow w, string text)
    {
        w.NewDocument();
        var doc = Files(w).Documents.Last();
        w.Activate(doc);
        doc.Document.Text = text;
        w.Editor.CaretOffset = 0;
        w.UpdateLayout();
        Jobs();
        return doc;
    }

    private static FindBar Bar(MainWindow w, string find)
    {
        w.RunCommand("search.find");
        Jobs();
        w.FindBarControl!.FindText = find;
        Jobs();
        w.UpdateLayout();
        return w.FindBarControl!;
    }

    private static void Press(Window w, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, PhysicalKey.None, null);
        w.KeyRelease(key, mods, PhysicalKey.None, null);
        Jobs();
    }

    private static ResultsPanel FindAll(MainWindow w, string find)
    {
        var bar = Bar(w, find);
        Assert.True(bar.HandleKey(new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Alt }));
        w.UpdateLayout();
        Jobs();
        return w.ResultsControl!;
    }

    [AvaloniaFact]
    public void TheCurrentMatch_HasAMarkOfItsOwn_WhichF3Moves()
    {
        var w = Open();
        New(w, "cat cat cat\ndog");
        Bar(w, "cat");
        var first = Assert.Single(w.CurrentMatchRects);
        w.RunCommand("search.next");
        w.UpdateLayout();
        var second = Assert.Single(w.CurrentMatchRects);
        Assert.Equal(first.Y, second.Y, 0.5);
        Assert.True(second.X > first.Right);

        w.Editor.Select(w.Editor.Document.Text.IndexOf("dog", StringComparison.Ordinal), 3); // the user's selection, no match
        w.UpdateLayout();
        Assert.Empty(w.CurrentMatchRects);
        w.Editor.Select(0, 3); // a match, whoever selected it
        w.UpdateLayout();
        Assert.Single(w.CurrentMatchRects);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // drawing it throws nothing
        w.FindBarControl!.Focus();
        w.FindBarControl!.HandleKey(new KeyEventArgs { Key = Key.Escape });
        Assert.Empty(w.CurrentMatchRects);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("niedo")]
    [InlineData("")]
    public void TheMatchOfTheTextTypedBefore_DoesNotStaySelected_WhenNothingIsFound(string typed)
    {
        var w = Open();
        New(w, "one\nNie wiem\nnie");
        var bar = Bar(w, "nie");
        Assert.Equal((4, 3), (w.Editor.SelectionStart, w.Editor.SelectionLength));
        bar.FindText = typed;
        Jobs();
        Assert.Equal(0, w.Editor.SelectionLength);
        bar.FindText = "nie"; // a letter taken back: the same match again
        Jobs();
        Assert.Equal((4, 3), (w.Editor.SelectionStart, w.Editor.SelectionLength));

        // The same when the user's own selection was taken as the text to find.
        w.FindBarControl!.HandleKey(new KeyEventArgs { Key = Key.Escape });
        w.Editor.Select(13, 3);
        w.RunCommand("search.find");
        Jobs();
        Assert.Equal("nie", bar.FindText);
        bar.FindText = typed;
        Jobs();
        Assert.Equal(0, w.Editor.SelectionLength);
        w.Close();
    }

    [AvaloniaFact]
    public void ASelectionTheUserMade_Stays_WhenNothingIsFound()
    {
        var w = Open();
        New(w, "one\ntwo\nthree");
        w.Editor.Select(0, 7); // several lines: the scope, not the text to find
        var bar = Bar(w, "xyz");
        Assert.Equal(SearchScope.Selection, bar.Scope);
        Assert.Equal(7, w.Editor.SelectionLength);
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceAll_WithItsFieldHidden_ShowsTheField_AndChangesNothing()
    {
        // Alt+A in the bar opened with Ctrl+F replaced every match with the hidden (empty) text: it deleted them.
        var w = Open();
        var doc = New(w, "cat and cat");
        var bar = Bar(w, "cat");
        Press(w, Key.A, RawInputModifiers.Alt);
        Assert.Equal("cat and cat", doc.Document.Text);
        Assert.True(bar.ReplaceVisible);
        bar.ReplaceText = "dog";
        Press(w, Key.A, RawInputModifiers.Alt);
        Assert.Equal("dog and dog", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void AltGrLetters_InTheFindBar_AreText_NotItsShortcuts()
    {
        // AltGr is Ctrl+Alt on Windows: "ą" typed in the bar ran Replace all, "ć", "ę" and "ź" flipped the options.
        var w = Open();
        var doc = New(w, "cat and cat");
        var bar = Bar(w, "cat");
        bar.ReplaceVisible = true;
        bar.ReplaceText = "dog";
        bar.FocusFind();
        var options = bar.Options;
        foreach (var (key, letter) in new[] { (Key.A, "ą"), (Key.C, "ć"), (Key.E, "ę"), (Key.X, "ź") })
        {
            var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt, KeySymbol = letter };
            ((InputElement)w.FocusManager!.GetFocusedElement()!).RaiseEvent(e);
            Jobs();
            Assert.False(e.Handled, letter);
        }
        Assert.Equal("cat and cat", doc.Document.Text);
        Assert.Equal(options, bar.Options);
        w.Close();
    }

    [AvaloniaFact]
    public void TheFilesWindow_HasTheAltKeysOfTheFindBar()
    {
        var w = Open();
        var doc = New(w, "cat and cat");
        w.RunCommand("search.findInFiles");
        Jobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        dlg.Scope = FilesScope.CurrentDocument;
        dlg.FindText = "cat";
        dlg.GetVisualDescendants().OfType<AutoCompleteBox>().Last().Text = "dog";
        Press(dlg, Key.C, RawInputModifiers.Alt);
        Press(dlg, Key.W, RawInputModifiers.Alt);
        Press(dlg, Key.E, RawInputModifiers.Alt);
        Assert.Equal(new EelDitor.Core.Search.SearchOptions("cat", true, true, EelDitor.Core.Search.SearchMode.Regex), dlg.Options);
        Press(dlg, Key.X, RawInputModifiers.Alt);
        Assert.Equal(EelDitor.Core.Search.SearchMode.Extended, dlg.Options.Mode);
        Press(dlg, Key.X, RawInputModifiers.Alt);
        Assert.Equal(EelDitor.Core.Search.SearchMode.Normal, dlg.Options.Mode);
        Press(dlg, Key.Enter, RawInputModifiers.Alt);
        Assert.Equal(2, w.ResultsControl!.Current!.HitCount);
        Press(dlg, Key.A, RawInputModifiers.Alt | RawInputModifiers.Control); // AltGr
        Assert.Equal("cat and cat", doc.Document.Text);
        Press(dlg, Key.A, RawInputModifiers.Alt);
        Assert.Equal("dog and dog", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TheFoldArrow_HasOneSize_FoldedAndUnfolded()
    {
        var w = Open();
        New(w, "cat");
        var bar = Bar(w, "cat");
        w.UpdateLayout();
        var arrow = bar.GetVisualDescendants().OfType<ToggleButton>().First(t => t.Content is Avalonia.Controls.Shapes.Path)
            .GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First();
        var (size, folded) = (arrow.Bounds.Size, arrow.Data);
        bar.ReplaceVisible = true;
        w.UpdateLayout();
        Assert.Equal(new Size(12, 12), size);
        Assert.Equal(size, arrow.Bounds.Size);
        Assert.NotSame(folded, arrow.Data);
        w.Close();
    }

    [AvaloniaFact]
    public void LookInSelection_IsOffWithoutASelection_AndTheMatchFoundIsNotOne()
    {
        var w = Open();
        New(w, "cat one\ncat two\ncat three");
        var bar = Bar(w, "cat");
        Assert.Equal("cat", w.Editor.SelectedText); // selected by the search
        Assert.False(bar.OffersSelection);
        w.Editor.Select(0, 0);
        Assert.False(bar.OffersSelection);
        w.Editor.Select(8, 7);
        Assert.True(bar.OffersSelection);
        bar.Scope = SearchScope.Selection;
        Jobs();
        w.RunCommand("search.next"); // the remembered selection is still the scope
        Assert.True(bar.OffersSelection);
        bar.Scope = SearchScope.Document;
        Assert.True(bar.OffersSelection);
        w.Close();
    }

    [AvaloniaFact]
    public void TheArrowKeys_PassOverSelection_WhenItIsOff()
    {
        var w = Open();
        New(w, "cat");
        var bar = Bar(w, "cat");
        bar.GetVisualDescendants().OfType<ComboBox>().Single().Focus();
        Press(w, Key.Down);
        Assert.NotEqual(SearchScope.Selection, bar.Scope);
        w.Close();
    }

    [AvaloniaFact]
    public void EscapeInTheResults_ClosesThem_AndGoesBackToTheText()
    {
        var w = Open();
        New(w, "cat\ncat");
        var results = FindAll(w, "cat");
        results.GetVisualDescendants().OfType<ListBox>().First().Focus();
        Assert.True(results.IsKeyboardFocusWithin);
        Press(w, Key.Escape);
        Assert.False(results.IsEffectivelyVisible);
        Assert.True(w.Editor.TextArea.IsFocused);
        w.Close();
    }

    [AvaloniaFact]
    public void ClearAll_ForgetsEverySearch()
    {
        var w = Open();
        New(w, "cat\ndog");
        FindAll(w, "cat");
        var results = FindAll(w, "dog");
        Assert.NotNull(results.Current);
        results.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == Loc.T("Results.Clear"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Jobs();
        Assert.Null(results.Current);
        Assert.Empty(results.GetVisualDescendants().OfType<ComboBox>().Single().Items);
        Assert.Equal("", results.SummaryText);
        FindAll(w, "cat"); // and a new search is shown
        Assert.Equal(1, results.Current!.HitCount);
        w.Close();
    }

    [AvaloniaFact]
    public void TheResults_ShareTheEditorsFont_AndItsSize()
    {
        var settings = new AppSettings { FontSize = 15 };
        var w = Open(settings);
        New(w, "cat\ncat");
        var results = FindAll(w, "cat");
        var list = results.GetVisualDescendants().OfType<ListBox>().First();
        Assert.Equal((15d, w.Editor.FontFamily), (list.FontSize, list.FontFamily));
        w.MouseWheel(list.TranslatePoint(new Point(20, 10), w)!.Value, new Vector(0, 1), RawInputModifiers.Control);
        Jobs();
        Assert.Equal((16d, 16d, 16d), (list.FontSize, w.Editor.FontSize, settings.FontSize));
        w.RunCommand("view.zoomReset");
        Assert.Equal((AppSettings.DefaultFontSize, AppSettings.DefaultFontSize), (list.FontSize, w.Editor.FontSize));
        w.Close();
    }

    [AvaloniaFact]
    public void TheRecentDocuments_AreListed_WithTheOneTheSearchStartedInFirst()
    {
        var w = Open();
        var docs = Enumerable.Range(0, 13).Select(i => New(w, $"cat {i}")).ToList();
        var start = docs[0];
        w.Activate(start);
        FindAll(w, "cat");
        foreach (var d in docs.Skip(1)) { Thread.Sleep(2); w.Activate(d); }
        Jobs();
        Assert.True(w.DocHeader.RecentButton.IsVisible && w.DocHeader.RecentButton.IsEnabled);

        var items = w.RecentMenu().Items.ToList();
        var origin = Assert.IsType<MenuItem>(items[0]);
        Assert.Same(start, origin.Tag);
        Assert.IsType<Separator>(items[1]);
        Assert.Equal(docs.Skip(2).Take(10).Reverse(), items.Skip(2).Select(i => (EditorDocument)((MenuItem)i!).Tag!));
        origin.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Contains(start.FileName, w.DocHeader.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Aggregate((a, b) => a + "|" + b));
        Assert.DoesNotContain(w.RecentMenu().Items, i => i is MenuItem m && ReferenceEquals(m.Tag, start)); // it is shown now
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("pl")]
    [InlineData("en")]
    [InlineData("isv")]
    [InlineData("neolatino")]
    [InlineData("folkspraak")]
    public void TheFilesWindow_ShowsItsChoicesWhole_AndItsMessageUnderTheButtons(string language)
    {
        string before = Loc.Language;
        Loc.Load(language);
        try
        {
            var w = Open(new AppSettings { Language = language });
            w.RunCommand("search.findInFiles");
            Jobs();
            var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
            dlg.UpdateLayout();
            Jobs();
            dlg.UpdateLayout();
            double Y(Visual v) => v.TranslatePoint(default, dlg)!.Value.Y;
            double Right(Visual v) => v.TranslatePoint(new Point(v.Bounds.Width, 0), dlg)!.Value.X;

            var boxes = dlg.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.Equal(6, boxes.Count);
            Assert.Equal(2, boxes.Select(b => Math.Round(Y(b))).Distinct().Count());
            var radios = dlg.GetVisualDescendants().OfType<RadioButton>().ToList();
            Assert.Equal(6, radios.Count);
            Assert.All(boxes.Concat<Control>(radios), c => Assert.True(Right(c) <= dlg.ClientSize.Width, $"{((ContentControl)c).Content} is cut"));
            Assert.True(Y(radios[0]) < Y(dlg.GetVisualDescendants().OfType<AutoCompleteBox>().First()));

            const string message = "said";
            double height = dlg.Bounds.Height;
            dlg.ShowMessage(message);
            dlg.UpdateLayout();
            var said = dlg.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == message);
            Assert.All(dlg.GetVisualDescendants().OfType<Button>().Where(b => b is not ToggleButton && b.Content is string), b => Assert.True(Y(b) < Y(said)));
            Assert.Equal(height, dlg.Bounds.Height);
            w.Close();
        }
        finally { Loc.Load(before); }
    }

    [AvaloniaFact]
    public void FindAll_InTheFilesWindow_SaysWhatItFound_InEveryPlace()
    {
        // User's report: with "Current document" the box at the bottom stayed empty.
        var w = Open();
        New(w, "cat and cat");
        w.RunCommand("search.findInFiles");
        Jobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        string Message() => dlg.GetVisualDescendants().OfType<ScrollViewer>().Select(s => s.Content).OfType<SelectableTextBlock>().Single().Text ?? "";
        foreach (var scope in new[] { FilesScope.CurrentDocument, FilesScope.OpenDocuments })
        {
            dlg.Scope = scope;
            dlg.FindText = "cat";
            Press(dlg, Key.Enter, RawInputModifiers.Alt);
            Assert.Equal(Loc.T("Results.Summary", 2, 1), Message());
            dlg.FindText = "dog";
            Press(dlg, Key.Enter, RawInputModifiers.Alt);
            Assert.Equal(Loc.T("Find.NotFound", "dog"), Message());
        }
        w.Close();
    }

    [AvaloniaFact]
    public void Tab_GoesFromFindToReplace_ThenToTheButtons()
    {
        // Found by a simulated user: Tab went from "Find" to "Replace all".
        var w = Open();
        New(w, "cat and cat");
        w.RunCommand("search.replace");
        Jobs();
        var bar = w.GetVisualDescendants().OfType<FindBar>().Single();
        var boxes = bar.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToList();
        boxes[0].Focus();
        object? Focused(TopLevel top) => top.FocusManager!.GetFocusedElement();
        Press(w, Key.Tab);
        Assert.Same(boxes[1], Focused(w));
        Press(w, Key.Tab);
        Assert.Equal(Loc.T("Find.Replace"), (Focused(w) as Button)?.Content);
        Press(w, Key.Tab);
        Assert.Equal(Loc.T("Find.ReplaceAll"), (Focused(w) as Button)?.Content);

        w.RunCommand("search.findInFiles");
        Jobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        dlg.GetVisualDescendants().OfType<TextBox>().ElementAt(1).Focus(); // "Replace with"
        Press(dlg, Key.Tab);
        Assert.Equal(dlg.Directory, (Focused(dlg) as TextBox)?.Text);
        Press(dlg, Key.Tab);
        Assert.Equal(Loc.T("Find.Browse"), (Focused(dlg) as Button)?.Content);
        w.Close();
    }

    [AvaloniaFact]
    public void TheChoicesOfTheFilesWindow_ExcludeOneAnother_AndGoByArrowKeys()
    {
        var w = Open();
        w.RunCommand("search.findInFiles");
        Jobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        Assert.Equal(FilesScope.Folder, dlg.Scope);
        foreach (var scope in dlg.Scopes)
        {
            dlg.Scope = scope;
            Assert.Equal(scope, dlg.Scope);
            Assert.Equal(2, dlg.GetVisualDescendants().OfType<RadioButton>().Count(r => r.IsChecked == true)); // one of each row
        }
        dlg.Scope = FilesScope.Folder; // the first
        dlg.GetVisualDescendants().OfType<RadioButton>().First().Focus();
        Press(dlg, Key.Right);
        Assert.Equal(FilesScope.OpenDocuments, dlg.Scope);
        w.Close();
    }
}
