using Avalonia.Input;

namespace MarkeDitor.Input;

/// <summary>Where the keyboard focus must be for a shortcut to fire.</summary>
public enum CommandScope
{
    /// <summary>Anywhere in the window.</summary>
    Window,
    /// <summary>Only while typing in the document (not in the search box, the explorer or the preview).</summary>
    Editor,
}

public sealed class AppCommand
{
    public required string Id { get; init; }
    public required Func<Task> Execute { get; init; }
    public IReadOnlyList<KeyGesture> Gestures { get; init; } = Array.Empty<KeyGesture>();
    public CommandScope Scope { get; init; } = CommandScope.Window;
    public string ErrorTitle { get; init; } = "Erreur";

    /// <summary>
    /// The gesture is implemented by the focused control itself (undo,
    /// copy, find... in the text editor). It is listed for display next to
    /// menu entries but never intercepted at window level.
    /// </summary>
    public bool Native { get; init; }
}

/// <summary>
/// The single list of application commands. Menus, the toolbar, the editor
/// context menu and keyboard shortcuts all resolve a command id here, so a
/// shortcut shown next to a menu entry is by construction one that works.
/// </summary>
public sealed class CommandTable
{
    private readonly Dictionary<string, AppCommand> _byId = new(StringComparer.Ordinal);

    public void Add(string id, Action execute, string? gestures = null,
        CommandScope scope = CommandScope.Window, bool native = false) =>
        Add(id, () => { execute(); return Task.CompletedTask; }, gestures, scope, native: native);

    public void Add(string id, Func<Task> execute, string? gestures = null,
        CommandScope scope = CommandScope.Window, string errorTitle = "Erreur", bool native = false)
    {
        _byId.Add(id, new AppCommand
        {
            Id = id,
            Execute = execute,
            Scope = scope,
            ErrorTitle = errorTitle,
            Native = native,
            // Several gestures may trigger one command ("Ctrl+OemPlus|Ctrl+Add").
            Gestures = string.IsNullOrEmpty(gestures)
                ? Array.Empty<KeyGesture>()
                : gestures.Split('|').Select(KeyGesture.Parse).ToArray(),
        });
    }

    public AppCommand? Find(string? id) =>
        id != null && _byId.TryGetValue(id, out var command) ? command : null;

    /// <summary>
    /// The command bound to this key event, if any. Modifiers must match
    /// exactly: AltGr reaches the app as Ctrl+Alt on Windows, and
    /// "AltGr+0" (the @ of an AZERTY keyboard) must not trigger "Ctrl+0".
    /// </summary>
    public AppCommand? Match(KeyEventArgs e)
    {
        foreach (var command in _byId.Values)
        {
            if (command.Native) continue;
            foreach (var gesture in command.Gestures)
                if (gesture.Key == e.Key && gesture.KeyModifiers == e.KeyModifiers)
                    return command;
        }
        return null;
    }
}
