using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using MarkeDitor.Models;
using MarkeDitor.ViewModels;

namespace MarkeDitor.Views;

public partial class FileExplorerView : UserControl
{
    private readonly FileExplorerViewModel _viewModel = new();

    public event EventHandler<string>? FileActivated;

    public string? CurrentFolder => _viewModel.RootPath;

    public FileExplorerView()
    {
        DataContext = _viewModel;
        InitializeComponent();
    }

    public async Task LoadFolderAsync(string folderPath)
    {
        var header = this.FindControl<TextBlock>("FolderHeader");
        if (header != null) header.Text = Path.GetFileName(folderPath);
        await _viewModel.LoadFolderAsync(folderPath);
    }

    private void OnFileTreeDoubleTapped(object? sender, TappedEventArgs e) => ActivateSelection();

    private void OnFileTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (ActivateSelection()) e.Handled = true;
    }

    private bool ActivateSelection()
    {
        var tree = this.FindControl<TreeView>("FileTree");
        if (tree?.SelectedItem is not FileItem { IsFolder: false } item) return false;
        FileActivated?.Invoke(this, item.FullPath);
        return true;
    }
}
