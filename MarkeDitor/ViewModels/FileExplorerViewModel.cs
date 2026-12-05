using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MarkeDitor.Models;

namespace MarkeDitor.ViewModels;

public partial class FileExplorerViewModel : ObservableObject
{
    // Caps recursion. Anything deeper than this would be either a typo (user
    // opened "/" by mistake) or a symlink loop (e.g. ~/.wine/dosdevices/z: → /).
    private const int MaxDepth = 8;

    [ObservableProperty]
    private string? _rootPath;

    public ObservableCollection<FileItem> Items { get; } = new();

    public async Task LoadFolderAsync(string folderPath)
    {
        RootPath = folderPath;
        Items.Clear();

        // The recursive walk does blocking directory I/O (slow on NFS or big
        // trees), so it runs off the UI thread against a detached list that
        // is only attached to the bound collection once complete.
        var items = await Task.Run(() =>
        {
            var list = new List<FileItem>();
            LoadDirectory(folderPath, list, depth: 0);
            return list;
        });

        if (RootPath != folderPath) return; // superseded by a newer load
        foreach (var item in items) Items.Add(item);
    }

    private void LoadDirectory(string path, IList<FileItem> target, int depth)
    {
        if (depth >= MaxDepth)
        {
            return;
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(path).OrderBy(d => Path.GetFileName(d)))
            {
                // Don't follow symlinks — they can produce arbitrarily deep loops
                // (e.g. ~/.wine/dosdevices/z: → /), and they often cross into
                // unstable kernel paths like /dev/fd/<n> that vanish mid-walk.
                if (IsReparsePoint(dir))
                {
                    continue;
                }

                var dirItem = new FileItem
                {
                    Name = Path.GetFileName(dir),
                    FullPath = dir,
                    IsFolder = true
                };
                LoadDirectory(dir, dirItem.Children, depth + 1);
                if (dirItem.Children.Count > 0)
                {
                    target.Add(dirItem);
                }
            }

            foreach (var file in Directory.GetFiles(path)
                         .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".markdown")
                         .OrderBy(f => Path.GetFileName(f)))
            {
                target.Add(new FileItem
                {
                    Name = Path.GetFileName(file),
                    FullPath = file,
                    IsFolder = false
                });
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip directories we can't access.
        }
        catch (IOException)
        {
            // Skip directories that vanish mid-walk (transient FDs under /proc, /dev/fd, etc.)
            // or that we otherwise can't enumerate.
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }
}
