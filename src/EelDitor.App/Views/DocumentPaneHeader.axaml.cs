using Avalonia.Controls;
using EelDitor.App.Documents;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

public partial class DocumentPaneHeader : UserControl
{
    public DocumentPaneHeader() => InitializeComponent();

    internal void ShowReadOnlyIndicator()
    {
        ReadOnlyIndicator.IsVisible = true;
        ToolTip.SetTip(CloseButton, Loc.T("Button.Close"));
    }

    internal void ShowDocument(EditorDocument? document)
    {
        IsVisible = document is not null;
        FileNameLabel.Text = document?.Title;
        string directory = document?.Version is { } old ? Path.GetDirectoryName(old.FullPath) ?? "" : document?.DirectoryPath ?? "";
        FolderLabel.FullPath = directory.Length > 0 ? OpenFilesModel.HomeRelative(directory) : "";
        ToolTip.SetTip(FolderLabel, directory);
        ToolTip.SetTip(FileNameLabel, document is null ? null : Loc.T(document.IsDirty ? "Doc.DirtyTip" : "Doc.CleanTip"));
    }
}
