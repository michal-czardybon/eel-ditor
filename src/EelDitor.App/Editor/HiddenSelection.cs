using AvaloniaEdit;

namespace EelDitor.App.Editor;

/// <summary>
/// A hidden editor must hold no selection: AvaloniaEdit draws it from visual lines without checking that they exist,
/// and a hidden editor never builds them again, so the renderer threw and the program closed. Hiding is not the only
/// way to get there: Ctrl+Z gives a selection back to the editor the text was typed in, seen or not. So every selection
/// a hidden editor gets is dropped at once.
/// </summary>
internal static class HiddenSelection
{
    public static void Refuse(TextEditor editor) =>
        editor.TextArea.SelectionChanged += (_, _) =>
        {
            if (!editor.IsVisible && !editor.TextArea.Selection.IsEmpty) editor.TextArea.ClearSelection();
        };
}
