using Avalonia.Controls;
using Avalonia.Interactivity;
using MarkeDitor.Helpers;
using MarkeDitor.Input;
using MarkeDitor.Services;
using MarkeDitor.ViewModels;

namespace MarkeDitor;

// The application's commands: one table serving the menu bar, the toolbar,
// the editor context menu and the keyboard.
public partial class MainWindow
{
    private void RegisterCommands()
    {
        const string saveError = "Enregistrement impossible";
        const string openError = "Ouverture impossible";
        var ed = CommandScope.Editor;
        var c = _commands;

        // File
        c.Add("file.new", () => { _viewModel.NewDocument(); }, "Ctrl+N");
        c.Add("file.open", () => _viewModel.OpenWithPickerAsync(), "Ctrl+O", errorTitle: openError);
        c.Add("file.openFolder", OpenFolderAsync, errorTitle: openError);
        c.Add("file.save", () => WithActiveTab(_viewModel.SaveAsync), "Ctrl+S", errorTitle: saveError);
        c.Add("file.saveAs", () => WithActiveTab(_viewModel.SaveAsAsync), "Ctrl+Shift+S", errorTitle: saveError);
        c.Add("file.close", () => WithActiveTab(_viewModel.CloseAsync), "Ctrl+W", errorTitle: saveError);
        c.Add("file.exportHtml", ExportHtmlAsync, errorTitle: "Export impossible");
        c.Add("app.preferences", ShowPreferencesAsync);
        c.Add("app.about", () => AboutDialog.ShowAsync(this));
        c.Add("app.exit", Close);

        // Edit. The "native" ones are implemented by the text editor: the
        // gesture is listed for the menus, never intercepted.
        c.Add("edit.undo", () => _editor.Undo(), "Ctrl+Z", native: true);
        c.Add("edit.redo", () => _editor.Redo(), "Ctrl+Y", native: true);
        c.Add("edit.cut", () => Editor.Cut(), "Ctrl+X", native: true);
        c.Add("edit.copy", () => Editor.Copy(), "Ctrl+C", native: true);
        c.Add("edit.paste", PasteAsync, "Ctrl+V", errorTitle: "Collage impossible", native: true);
        c.Add("edit.selectAll", () => Editor.SelectAll(), "Ctrl+A", native: true);
        c.Add("edit.find", () => _editor.OpenFind(), "Ctrl+F", native: true);
        c.Add("edit.emoji", InsertEmojiAsync, "Ctrl+E", ed);
        c.Add("edit.complete", () => _completion.ShowManual(), "Ctrl+Space", ed);
        c.Add("edit.copyHtml", () => CopyAsHtmlAsync(selectionOnly: false));
        c.Add("edit.copySelectionHtml", () => CopyAsHtmlAsync(selectionOnly: true));

        // Formatting
        c.Add("format.bold", () => _editor.Bold(), "Ctrl+B", ed);
        c.Add("format.italic", () => _editor.Italic(), "Ctrl+I", ed);
        c.Add("format.link", () => _editor.Link(), "Ctrl+K", ed);
        c.Add("format.image", () => _editor.Image());
        c.Add("format.inlineCode", () => _editor.InlineCode());
        c.Add("format.codeblock", () => _editor.CodeBlock());
        c.Add("format.h1", () => _editor.Heading(1));
        c.Add("format.h2", () => _editor.Heading(2));
        c.Add("format.h3", () => _editor.Heading(3));
        c.Add("format.bullets", () => _editor.BulletList());
        c.Add("format.numbers", () => _editor.NumberedList());
        c.Add("format.quote", () => _editor.Quote());
        c.Add("format.rule", () => _editor.HorizontalRule());

        // View
        c.Add("view.split", () => SetViewMode(ViewMode.Split), "Ctrl+D1");
        c.Add("view.editor", () => SetViewMode(ViewMode.Editor), "Ctrl+D2");
        c.Add("view.preview", () => SetViewMode(ViewMode.Preview), "Ctrl+D3");
        c.Add("view.cycle", CycleViewMode, "F8");
        c.Add("view.fullScreen", () => SetFullScreen(!_fullScreen), "F11");
        c.Add("view.explorer", ToggleFileExplorer, "Ctrl+Shift+E");
        c.Add("view.zoomIn", () => Zoom(+1), "Ctrl+OemPlus|Ctrl+Add");
        c.Add("view.zoomOut", () => Zoom(-1), "Ctrl+OemMinus|Ctrl+Subtract");
        c.Add("view.zoomReset", ResetZoom, "Ctrl+D0|Ctrl+NumPad0");

        // Tabs
        c.Add("tab.next", () => SwitchTab(+1), "Ctrl+Tab");
        c.Add("tab.previous", () => SwitchTab(-1), "Ctrl+Shift+Tab");
    }

    private Task WithActiveTab(Func<DocumentViewModel, Task<bool>> action) =>
        _viewModel.ActiveTab is { } tab ? action(tab) : Task.CompletedTask;

    private void RunCommand(string id)
    {
        var command = _commands.Find(id);
        if (command == null)
        {
            AppLog.Error($"unknown command '{id}'", null);
            return;
        }
        _ = RunSafeAsync(command.Execute, command.ErrorTitle);
    }

    private void OnMenuCommand(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is string id) RunCommand(id);
    }

    // Shows each command's shortcut next to the menu entries that invoke it.
    private void ShowGesturesInMenu(ItemsControl menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is string id && _commands.Find(id) is { Gestures.Count: > 0 } command)
                item.InputGesture = command.Gestures[0];
            ShowGesturesInMenu(item);
        }
    }

    /// <summary>A menu entry bound to a command, for menus built in code.</summary>
    private MenuItem CommandItem(string header, string id)
    {
        var item = new MenuItem { Header = header, Tag = id };
        if (_commands.Find(id) is { Gestures.Count: > 0 } command)
            item.InputGesture = command.Gestures[0];
        item.Click += OnMenuCommand;
        return item;
    }

    #region File commands

    private async Task OpenFolderAsync()
    {
        var folder = await _dialogService.ShowOpenFolderDialogAsync();
        if (folder != null) await FileExplorer.LoadFolderAsync(folder);
    }

    private async Task ExportHtmlAsync()
    {
        var tab = _viewModel.ActiveTab;
        if (tab == null) return;

        var baseName = Path.GetFileNameWithoutExtension(tab.FileName);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "document";
        var path = await _dialogService.ShowSaveHtmlDialogAsync(baseName + ".html");
        if (string.IsNullOrEmpty(path)) return;

        var html = new MarkdownService().ToHtmlDocument(tab.Text, baseName,
            _settings.Settings.CustomExportCss);
        await new TextFileService().WriteAsync(path, html, TextFileFormat.Utf8);
    }

    private async Task CopyAsHtmlAsync(bool selectionOnly)
    {
        var source = selectionOnly ? Editor.SelectedText : _viewModel.ActiveTab?.Text;
        if (string.IsNullOrEmpty(source)) return;

        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;

        var html = new MarkdownService().ToHtml(source);
        var data = new Avalonia.Input.DataObject();
        // text/html for rich-paste targets (LibreOffice, Gmail, Slack...).
        data.Set("text/html", html);
        // Plain-text fallback so paste into a code editor gets the HTML
        // source rather than nothing.
        data.Set(Avalonia.Input.DataFormats.Text, html);
        await clipboard.SetDataObjectAsync(data);
    }

    private async Task InsertEmojiAsync()
    {
        var shortcode = await EmojiPickerDialog.ShowAsync(this);
        if (!string.IsNullOrEmpty(shortcode))
            _editor.InsertText(shortcode + " ");
    }

    private async Task ShowPreferencesAsync()
    {
        if (!await PreferencesDialog.ShowAsync(this, _settings.Settings)) return;
        _settings.Save();
        ApplySettings();
    }

    #endregion
}
