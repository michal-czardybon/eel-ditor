using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>Binary files in the hex view.</summary>
public class HexViewTests
{
    private static readonly byte[] Sample = [0x4D, 0x5A, 0x00, 0x00, 0x10, 0x20, 0x30, 0x40, .. "hello hex"u8];

    private static string TempFile(string name, byte[] data)
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Dispatcher.UIThread.RunJobs();
    }

    private static MainWindow Start(params string[] args)
    {
        var w = new MainWindow(new AppSettings(), args);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump(100);
        return w;
    }

    private static (MainWindow W, EditorDocument Doc, HexView Hex, string Path) Open(byte[]? data = null, string name = "data.bin")
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string path = TempFile(name, data ?? Sample);
        var w = Start(path);
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        var hex = w.ActiveHex!;
        hex.FocusBytes();
        Pump(50);
        return (w, doc, hex, path);
    }

    private static void Type(MainWindow w, string text)
    {
        w.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(MainWindow w, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        w.KeyPress(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void ABinaryFile_OpensInTheHexView_AndTextCommandsAreOff()
    {
        var (w, doc, hex, _) = Open();
        Assert.True(doc.IsHex);
        Assert.False(w.Editor.IsVisible);
        Assert.Equal(Sample.Length, hex.Buffer!.Length);
        Assert.Equal("Hex", doc.SyntaxName);
        Assert.False(doc.IsDirty);
        Assert.False(w.CommandCanExecute("edit.duplicate"));
        Assert.False(w.CommandCanExecute("diff.head"));
        Assert.True(w.CommandCanExecute("search.find"));
    }

    [AvaloniaFact]
    public void TypingDigits_OverwritesBytes_SaveWritesThem_AndNothingElse()
    {
        var (w, doc, hex, path) = Open();
        Type(w, "ab");
        Type(w, "c");
        Assert.True(doc.IsDirty);
        Assert.Equal(2 - 1, hex.Caret);
        Assert.Equal(0xAB, hex.Buffer![0]);
        Assert.Equal(0xCA, hex.Buffer[1]);
        Press(w, Key.Z, RawInputModifiers.Control);
        Assert.Equal(0x5A, hex.Buffer[1]);
        Press(w, Key.S, RawInputModifiers.Control);
        Pump(500);
        Assert.False(doc.IsDirty);
        byte[] expected = [.. Sample];
        expected[0] = 0xAB;
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [AvaloniaFact]
    public void InsertMode_DeleteAndTheCharacterColumn()
    {
        var (w, _, hex, _) = Open();
        Press(w, Key.Insert);
        Assert.False(hex.Overwrite);
        Type(w, "FF");
        Assert.Equal(Sample.Length + 1, hex.Buffer!.Length);
        Press(w, Key.Delete);
        Press(w, Key.Back);
        Assert.Equal(Sample.Length - 1, hex.Buffer.Length);
        Press(w, Key.Tab);
        Assert.True(hex.InText);
        Type(w, "Q");
        Assert.Equal((byte)'Q', hex.Buffer[0]);
        Assert.Equal(Sample.Length, hex.Buffer.Length);
    }

    [AvaloniaFact]
    public void SelectionCopyAndFind()
    {
        var (w, _, hex, _) = Open();
        Press(w, Key.Right, RawInputModifiers.Shift);
        Press(w, Key.Right, RawInputModifiers.Shift);
        Assert.Equal(2, hex.SelectionLength);
        Assert.Equal("4D 5A", hex.CopyText());
        Assert.True(w.HexFind("HELLO"));
        Assert.Equal((8, 5), (hex.SelectionStart, hex.SelectionLength));
        Assert.True(w.HexFind("10 20 30"));
        Assert.Equal(4, hex.SelectionStart);
        Assert.False(w.HexFind("DE AD"));
    }

    [AvaloniaFact]
    public void HexViewCommand_ShowsATextFileAsBytes_AndBack()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string path = TempFile("note.md", "# Title\n"u8.ToArray());
        var w = Start(path);
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        Assert.False(doc.IsHex);

        w.RunCommand("view.hex");
        Pump(100);
        Assert.True(doc.IsHex);
        Assert.False(doc.IsDirty);
        Assert.Equal(8, w.ActiveHex!.Buffer!.Length);

        w.RunCommand("view.hex");
        Pump(100);
        Assert.False(doc.IsHex);
        Assert.True(w.Editor.IsVisible);
        Assert.False(w.Editor.IsReadOnly);
        Assert.Equal("# Title\n", w.Editor.Text);
        Assert.False(doc.IsDirty);
        Assert.Equal("# Title\n"u8.ToArray(), File.ReadAllBytes(path));
    }

    [AvaloniaFact]
    public void TextNotices_AreNotShownOverBytes()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string path = TempFile("mixed.txt", "one\r\ntwo\nthree\r\n"u8.ToArray());
        var w = Start(path);
        Assert.True(w.InfoBar.IsVisible); // mixed line endings

        w.RunCommand("view.hex");
        Pump(100);
        Assert.False(w.InfoBar.IsVisible);

        w.RunCommand("view.hex");
        Pump(100);
        Assert.True(w.InfoBar.IsVisible);
    }

    [AvaloniaFact]
    public void SwitchingFiles_KeepsThePlace_AndTheTextEditorComesBack()
    {
        var (w, doc, hex, _) = Open(new byte[4000]);
        hex.MoveTo(3000);
        w.NewDocument();
        Pump(100);
        Assert.Null(w.ActiveHex);
        Assert.True(w.Editor.IsVisible);
        Assert.False(w.Editor.IsReadOnly);
        w.Activate(doc);
        Pump(100);
        Assert.Equal(3000, w.ActiveHex!.Caret);
        Assert.False(doc.IsDirty);
    }

    [AvaloniaFact]
    public void UnsavedBytes_ComeBackAfterACrash()
    {
        var (w1, _, _, path) = Open();
        Type(w1, "EE");
        var documents = ((OpenFilesModel)w1.DataContext!).Documents.ToList();
        Assert.Empty(w1.BackupsForTests!.WriteAllNow(documents));
        Pump(1500); // the session's 1 s autosave
        w1.SimulateCrashForTests();
        w1.Close();

        var w2 = Start();
        var doc = ((OpenFilesModel)w2.DataContext!).Documents.Single(d => d.FilePath == path);
        Assert.True(doc.IsHex);
        Assert.True(doc.IsDirty);
        Assert.Equal(0xEE, doc.Bytes![0]);
        Assert.Equal(Sample, File.ReadAllBytes(path));
        doc.Bytes.Undo();
        Assert.False(doc.IsDirty);
        w2.SimulateCrashForTests();
        w2.Close();
    }

    [Theory]
    [InlineData("31", 31)]
    [InlineData("0x1F", 31)]
    [InlineData("1Fh", 31)]
    [InlineData("+2", 102)]
    [InlineData("-0x10", 84)]
    public void Offsets(string input, int expected)
    {
        Assert.True(HexView.TryParseOffset(input, 100, out int offset));
        Assert.Equal(expected, offset);
    }
}
