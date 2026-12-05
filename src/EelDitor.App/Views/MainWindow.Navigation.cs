using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EelDitor.App.Documents;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// Back and Forward between the documents shown (user's request: after a look at another document, the way back to
/// the one being edited was forgotten). The ← → buttons in the document's header, Alt+Left / Alt+Right outside a
/// table (in a table those keys move columns), and the mouse's back and forward buttons.
/// </summary>
public partial class MainWindow
{
    private readonly NavigationHistory _history = new();

    /// <summary>A document is being shown by Back or Forward (it is not a new visit).</summary>
    private bool _navigating;

    internal NavigationHistory HistoryForTests => _history;

    private void InitNavigation()
    {
        DocHeader.BackButton.Click += (_, _) => NavigateDocuments(back: true);
        DocHeader.ForwardButton.Click += (_, _) => NavigateDocuments(back: false);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsXButton1Pressed) { NavigateDocuments(back: true); e.Handled = true; }
            else if (props.IsXButton2Pressed) { NavigateDocuments(back: false); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
    }

    private bool CanNavigate(bool back) => (back ? _history.BackTarget : _history.ForwardTarget) is not null && _diffView is null;

    internal void NavigateDocuments(bool back)
    {
        if (_diffView is not null) return;
        var target = back ? _history.Back(_active) : _history.Forward(_active);
        if (target is null || !_files.Documents.Contains(target)) { UpdateNavigationButtons(); return; }
        _navigating = true;
        try { Activate(target); }
        finally { _navigating = false; }
        UpdateNavigationButtons();
        FocusEditor();
    }

    /// <summary>The buttons show where they lead (in their tooltips) and are off when there is nowhere to go.</summary>
    private void UpdateNavigationButtons()
    {
        void Set(Button button, bool back)
        {
            var target = back ? _history.BackTarget : _history.ForwardTarget;
            button.IsVisible = _active is not null;
            button.IsEnabled = target is not null && _diffView is null;
            string label = Loc.T(back ? "Nav.Back" : "Nav.Forward") + (back ? " (Alt+←)" : " (Alt+→)");
            ToolTip.SetTip(button, target is null ? label : label + ": " + target.FileName);
            ToolTip.SetShowOnDisabled(button, true);
        }
        Set(DocHeader.BackButton, back: true);
        Set(DocHeader.ForwardButton, back: false);
    }
}
