using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using MarkeDitor.Helpers;
using MarkeDitor.Services;
using TextMateSharp.Grammars;

namespace MarkeDitor;

public enum ViewMode
{
    /// <summary>Editor and preview side by side.</summary>
    Split,
    /// <summary>The editor takes the whole document area.</summary>
    Editor,
    /// <summary>The preview takes the whole document area.</summary>
    Preview,
}

// What is shown and how: preview rendering, view modes, full screen,
// explorer panel, zoom, theme and settings.
public partial class MainWindow
{
    private const double DefaultFontSize = 14;
    private const int LargeDocumentChars = 200_000;

    // Coalesces typing into one refresh of everything derived from the
    // text (preview, word count).
    private readonly DebounceHelper _settleDebounce = new(300);
    private bool _previewStale;

    private ViewMode _viewMode = ViewMode.Split;
    private GridLength _splitEditorWidth = new(1, GridUnitType.Star);
    private GridLength _splitPreviewWidth = new(1, GridUnitType.Star);

    private bool _fullScreen;
    private WindowState _stateBeforeFullScreen;
    private bool _explorerVisibleBeforeFullScreen;
    private GridLength _explorerWidth = new(250);

    #region Preview and word count

    private void OnEditorTextChanged()
    {
        // A full preview rebuild per pause is costly on a large document.
        var length = _viewModel.ActiveTab?.Document.TextLength ?? 0;
        _settleDebounce.DelayMs = length > LargeDocumentChars ? 900 : 300;
        _settleDebounce.Debounce(RefreshDerivedViews);
        ScheduleSpellRescan();
    }

    // Always reads the *active* document at the time it runs: a refresh
    // armed while typing in one tab must not paint that tab's text after
    // the user switched to another.
    private void RefreshDerivedViews()
    {
        _settleDebounce.Cancel();
        var tab = _viewModel.ActiveTab;
        if (tab == null) return;

        var text = tab.Text;
        var words = TextStats.CountWords(text);
        StatusWordCount.Text = words == 1 ? "1 word" : $"{words} words";

        if (_viewMode == ViewMode.Editor)
        {
            _previewStale = true; // nobody is looking: render when shown
            return;
        }
        RenderPreview(text);
    }

    private void RenderPreview(string text)
    {
        _previewStale = false;
        try
        {
            var processed = MarkdownPreprocessor.Process(text);
            _previewLinks.AnchorTargets = processed.AnchorTargets;
            Preview.Markdown = processed.Markdown;
        }
        catch (Exception ex)
        {
            // A rendering bug in a plugin or in Markdown.Avalonia must not
            // cost the user their editing session.
            AppLog.Error("render preview", ex);
        }
    }

    private void InitPreviewContextMenu()
    {
        var copy = new MenuItem { Header = "_Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        // Markdown.Avalonia keeps its selection private and copies it on
        // Ctrl+C: the menu entry sends it that key.
        copy.Click += (_, _) => Preview.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = KeyDownEvent,
            Key = Key.C,
            KeyModifiers = KeyModifiers.Control,
            Source = Preview,
        });
        Preview.ContextMenu = new ContextMenu { Items = { copy } };
    }

    #endregion

    #region View modes

    private static ViewMode ParseViewMode(string? value) =>
        Enum.TryParse<ViewMode>(value, ignoreCase: true, out var mode) ? mode : ViewMode.Split;

    private void CycleViewMode() => SetViewMode(_viewMode switch
    {
        ViewMode.Split => ViewMode.Editor,
        ViewMode.Editor => ViewMode.Preview,
        _ => ViewMode.Split,
    });

    private void SetViewMode(ViewMode mode, bool persist = true)
    {
        var columns = EditorPreviewGrid.ColumnDefinitions;
        if (_viewMode == ViewMode.Split && mode != ViewMode.Split)
        {
            // Remember where the user left the splitter.
            _splitEditorWidth = columns[0].Width;
            _splitPreviewWidth = columns[2].Width;
        }
        _viewMode = mode;

        var star = new GridLength(1, GridUnitType.Star);
        var hidden = new GridLength(0);
        Editor.IsVisible = mode != ViewMode.Preview;
        PreviewHost.IsVisible = mode != ViewMode.Editor;
        PreviewSplitter.IsVisible = mode == ViewMode.Split;
        columns[0].Width = mode switch
        {
            ViewMode.Split => _splitEditorWidth,
            ViewMode.Editor => star,
            _ => hidden,
        };
        columns[2].Width = mode switch
        {
            ViewMode.Split => _splitPreviewWidth,
            ViewMode.Preview => star,
            _ => hidden,
        };

        if (mode != ViewMode.Editor && _previewStale) RefreshDerivedViews();
        FocusActivePane();

        if (persist)
        {
            _settings.Settings.ViewMode = mode.ToString();
            _settings.SaveSoon();
        }
    }

    private void FocusActivePane()
    {
        if (_viewMode == ViewMode.Preview) Preview.Focus();
        else _editor.Focus();
    }

    // Full screen is for the document: the window covers the screen and
    // everything but the tabs and the editor/preview area steps aside.
    // It combines with any view mode. F11 or Escape leaves it.
    private void SetFullScreen(bool on)
    {
        if (_fullScreen == on) return;
        _fullScreen = on;

        if (on)
        {
            _stateBeforeFullScreen = WindowState;
            _explorerVisibleBeforeFullScreen = FileExplorer.IsVisible;
            SetExplorerVisible(false);
            WindowState = WindowState.FullScreen;
        }
        else
        {
            WindowState = _stateBeforeFullScreen == WindowState.FullScreen
                ? WindowState.Normal
                : _stateBeforeFullScreen;
            SetExplorerVisible(_explorerVisibleBeforeFullScreen);
        }

        MenuBar.IsVisible = !on;
        Toolbar.IsVisible = !on;
        StatusBar.IsVisible = !on;
        FocusActivePane();
    }

    private void ToggleFileExplorer() => SetExplorerVisible(!FileExplorer.IsVisible);

    private void SetExplorerVisible(bool visible)
    {
        if (FileExplorer.IsVisible == visible) return;
        var column = MainContentGrid.ColumnDefinitions[0];
        if (!visible) _explorerWidth = column.Width;
        FileExplorer.IsVisible = visible;
        ExplorerSplitter.IsVisible = visible;
        column.Width = visible ? _explorerWidth : new GridLength(0);
    }

    #endregion

    #region Zoom, settings, theme

    private void Zoom(int delta) => SetFontSize(Math.Clamp(Editor.FontSize + delta, 8, 48));

    private void ResetZoom() => SetFontSize(DefaultFontSize);

    private void SetFontSize(double size)
    {
        Editor.FontSize = size;
        _settings.Settings.FontSize = size;
        _settings.SaveSoon(); // holding Ctrl++ must not write the file per step
    }

    private void ApplySettings()
    {
        var s = _settings.Settings;
        try
        {
            Editor.FontFamily = new FontFamily(s.FontFamily);
            Editor.FontSize = s.FontSize;
        }
        catch (Exception ex)
        {
            AppLog.Error("apply editor font", ex);
        }

        ApplyThemeVariant();
        ApplyTextMateTheme();

        _completion.Enabled = s.AutoCompleteEnabled;
        _completion.MinChars = s.AutoCompleteMinChars;

        ReloadSpellDictionaries();
    }

    private void ApplyThemeVariant()
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = _settings.Settings.Theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default, // follow the OS
        };
    }

    // Also called when the OS switches between light and dark while the
    // "System" theme is selected.
    private void ApplyTextMateTheme()
    {
        var theme = CurrentTextMateTheme();
        _editor.ApplyTheme(theme);
        TextMateCodeBlockPlugin.SetTheme(theme);
    }

    private static ThemeName CurrentTextMateTheme() =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Light
            ? ThemeName.LightPlus
            : ThemeName.DarkPlus;

    #endregion
}
