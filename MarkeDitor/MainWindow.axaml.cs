using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MarkeDitor.Helpers;
using MarkeDitor.Input;
using MarkeDitor.Services;
using MarkeDitor.ViewModels;

namespace MarkeDitor;

/// <summary>
/// Layout and wiring only. Document workflows live in
/// <see cref="MainViewModel"/>; commands in MainWindow.Commands.cs; editor
/// extras (paste, context menu, spell check) in MainWindow.Editing.cs;
/// preview, view modes, zoom and theme in MainWindow.View.cs.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DialogService _dialogService;
    private readonly SettingsService _settings;
    private readonly CommandTable _commands = new();
    private readonly EditorBridge _editor;
    private readonly PreviewLinkCommand _previewLinks;
    private readonly WordCompletionProvider _completion;
    private readonly string? _initialFilePath;

    // TabControl raises SelectionChanged while the XAML is being loaded,
    // before the fields above exist.
    private readonly bool _ready;
    private DocumentViewModel? _shownTab;
    private bool _closeConfirmed;
    private bool _closePromptOpen;

    public MainWindow() : this(null) { }

    public MainWindow(string? initialFilePath)
    {
        _initialFilePath = initialFilePath;
        InitializeComponent();

        _settings = new SettingsService();
        _settings.Load();
        _dialogService = new DialogService(this);
        _viewModel = new MainViewModel(new TextFileService(), new RecoveryService(),
            _settings, new WindowPrompts(this, _dialogService));
        TabBar.ItemsSource = _viewModel.Tabs;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RecentFilesChanged += (_, _) => RefreshRecentMenu();

        // The theme variant is resolved first so the editor gets the
        // matching TextMate theme from the start.
        ApplyThemeVariant();
        _editor = new EditorBridge(Editor, CurrentTextMateTheme());
        _editor.TextChanged += (_, _) => OnEditorTextChanged();
        _editor.CaretMoved += (_, pos) =>
            StatusPosition.Text = $"Ln {pos.Line}, Col {pos.Column}";

        _ = new ScrollSyncHelper(Editor, Preview);
        _previewLinks = new PreviewLinkCommand(Preview);
        _previewLinks.OpenDocumentRequested += (_, path) =>
            _ = RunSafeAsync(() => _viewModel.OpenOrActivateAsync(path), "Ouverture impossible");
        Preview.Plugins.HyperlinkCommand = _previewLinks;
        InitPreviewContextMenu();

        InitSpellCheck();
        _completion = new WordCompletionProvider(Editor);

        RegisterCommands();
        ShowGesturesInMenu(MenuBar);
        Toolbar.CommandRequested += (_, id) => RunCommand(id);
        FileExplorer.FileActivated += (_, path) =>
            _ = RunSafeAsync(() => _viewModel.OpenOrActivateAsync(path), "Ouverture impossible");

        ApplySettings();
        SetViewMode(ParseViewMode(_settings.Settings.ViewMode), persist: false);
        RefreshRecentMenu();

        Closing += OnWindowClosing;
        Opened += (_, _) =>
            _ = RunSafeAsync(() => _viewModel.StartupAsync(_initialFilePath), "Démarrage");

        // AvaloniaEdit handles keys before a menu InputGesture can fire, so
        // shortcuts are intercepted at window level while tunnelling.
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
        // Escape leaves full screen, but only if nothing else wanted it
        // (completion popup, search panel): hence the bubbling phase.
        AddHandler(KeyDownEvent, OnUnhandledKeyDown, RoutingStrategies.Bubble);

        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) => ApplyTextMateTheme();

        _ready = true;
    }

    // Every UI entry point that awaits goes through this wrapper: an
    // exception escaping an async void handler takes the whole process
    // down, so failures surface as a dialog instead.
    private async Task RunSafeAsync(Func<Task> action, string errorTitle)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            AppLog.Error(errorTitle, ex);
            try { await DialogHelper.ShowMessageAsync(this, errorTitle, ex.Message); }
            catch (Exception dialogEx) { AppLog.Error("show error dialog", dialogEx); }
        }
    }

    #region Keyboard

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        var typingInDocument = Editor.TextArea.IsFocused;

        // Paste is intercepted only to support images: plain text goes
        // back to AvaloniaEdit's own paste. Not while the focus is in the
        // search box, which lives inside the text area.
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && typingInDocument)
        {
            e.Handled = true;
            _ = RunSafeAsync(PasteAsync, "Collage impossible");
            return;
        }

        var command = _commands.Match(e);
        if (command == null) return;
        if (command.Scope == CommandScope.Editor && !typingInDocument) return;

        e.Handled = true;
        _ = RunSafeAsync(command.Execute, command.ErrorTitle);
    }

    private void OnUnhandledKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _fullScreen)
        {
            e.Handled = true;
            SetFullScreen(false);
        }
    }

    #endregion

    #region Tabs

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (TabBar.SelectedItem is DocumentViewModel tab && _viewModel.ActiveTab != tab)
            _viewModel.ActiveTab = tab;
    }

    private void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DocumentViewModel tab)
            _ = RunSafeAsync(() => _viewModel.CloseAsync(tab), "Enregistrement impossible");
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTab)) ShowActiveTab();
    }

    private void ShowActiveTab()
    {
        var tab = _viewModel.ActiveTab;
        if (tab == null || tab == _shownTab) return;

        if (_shownTab != null) _shownTab.PropertyChanged -= OnShownTabPropertyChanged;
        _shownTab = tab;
        tab.PropertyChanged += OnShownTabPropertyChanged;

        if (!ReferenceEquals(TabBar.SelectedItem, tab)) TabBar.SelectedItem = tab;
        _editor.Show(tab);
        UpdateDocumentChrome();
        RefreshDerivedViews();
        ScheduleSpellRescan(immediate: true);

        // Clicking a tab header leaves the focus on the header.
        Dispatcher.UIThread.Post(FocusActivePane, DispatcherPriority.Input);
    }

    private void OnShownTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentViewModel.FilePath) or nameof(DocumentViewModel.Format))
            UpdateDocumentChrome();
    }

    // What depends on the document's file rather than on its text.
    private void UpdateDocumentChrome()
    {
        var tab = _viewModel.ActiveTab;
        if (tab == null) return;
        StatusEncoding.Text = tab.Format.DisplayName;

        // Tell Markdown.Avalonia where to resolve relative asset paths
        // (images, SVG...): by default it uses the process CWD.
        var dir = !string.IsNullOrEmpty(tab.FilePath) ? Path.GetDirectoryName(tab.FilePath) : null;
        Preview.AssetPathRoot = string.IsNullOrEmpty(dir) ? AppContext.BaseDirectory : dir;
        _previewLinks.DocumentDirectory = dir;
    }

    private void SwitchTab(int delta)
    {
        var count = _viewModel.Tabs.Count;
        if (count <= 1) return;
        var index = Math.Max(0, TabBar.SelectedIndex);
        _viewModel.ActiveTab = _viewModel.Tabs[((index + delta) % count + count) % count];
    }

    #endregion

    #region Window close

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _viewModel.SaveSession();

        if (_closeConfirmed) return;
        if (!_viewModel.Tabs.Any(t => t.IsDirty)) return;

        e.Cancel = true;
        if (_closePromptOpen) return;
        _closePromptOpen = true;
        _ = RunSafeAsync(async () =>
        {
            try
            {
                if (await _viewModel.ConfirmCloseAllAsync())
                {
                    _closeConfirmed = true;
                    Close();
                }
            }
            finally
            {
                _closePromptOpen = false;
            }
        }, "Enregistrement impossible");
    }

    #endregion

    #region Recent files

    private void RefreshRecentMenu()
    {
        var menu = MnuRecent;
        menu.Items.Clear();

        var list = _viewModel.RecentFiles;
        if (list.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
            return;
        }

        foreach (var path in list)
        {
            // An underscore in a header is an access-key marker.
            var item = new MenuItem { Header = path.Replace("_", "__") };
            item.Click += (_, _) =>
                _ = RunSafeAsync(() => _viewModel.OpenOrActivateAsync(path), "Ouverture impossible");
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear list" };
        clear.Click += (_, _) => _viewModel.ClearRecent();
        menu.Items.Add(clear);
    }

    #endregion
}
