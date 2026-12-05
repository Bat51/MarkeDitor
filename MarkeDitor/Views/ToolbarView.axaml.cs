using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MarkeDitor.Views;

/// <summary>
/// Formatting buttons. Each button carries a command id in its Tag; the
/// window resolves it in the command table, like menus and shortcuts.
/// </summary>
public partial class ToolbarView : UserControl
{
    public event EventHandler<string>? CommandRequested;

    public ToolbarView()
    {
        InitializeComponent();
    }

    private void OnCommand(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string id)
            CommandRequested?.Invoke(this, id);
    }
}
