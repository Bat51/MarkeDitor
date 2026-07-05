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

    private void OnFileTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is TreeView tree && tree.SelectedItem is FileItem item && !item.IsFolder)
        {
            FileActivated?.Invoke(this, item.FullPath);
        }
    }
}
