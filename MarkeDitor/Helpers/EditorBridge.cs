using Avalonia;
using AvaloniaEdit;
using AvaloniaEdit.Search;
using AvaloniaEdit.TextMate;
using MarkeDitor.ViewModels;
using TextMateSharp.Grammars;

namespace MarkeDitor.Helpers;

/// <summary>
/// Wraps the shared AvaloniaEdit <see cref="TextEditor"/>: shows one
/// <see cref="DocumentViewModel"/> at a time, and exposes the Markdown
/// editing operations used by the toolbar, menus and shortcuts.
/// </summary>
public class EditorBridge
{
    private readonly TextEditor _editor;
    private readonly RegistryOptions _registryOptions;
    private readonly TextMate.Installation _textMate;
    private readonly SearchPanel _searchPanel;
    private DocumentViewModel? _current;

    /// <summary>The text of the shown document changed (not raised when switching documents).</summary>
    public event EventHandler? TextChanged;

    /// <summary>Caret moved: 1-based line and column.</summary>
    public event EventHandler<(int Line, int Column)>? CaretMoved;

    public EditorBridge(TextEditor editor, ThemeName initialTheme = ThemeName.DarkPlus)
    {
        _editor = editor;
        // Installed once: every Install call adds another panel and another
        // input handler to the text area.
        _searchPanel = SearchPanel.Install(editor);

        _registryOptions = new RegistryOptions(initialTheme);
        _textMate = editor.InstallTextMate(_registryOptions);
        _textMate.SetGrammar(_registryOptions.GetScopeByLanguageId("markdown"));

        editor.TextArea.Caret.PositionChanged += (_, _) => RaiseCaretMoved();
    }

    public DocumentViewModel? Current => _current;

    /// <summary>
    /// Shows <paramref name="doc"/> in the editor. The editor's document is
    /// swapped, not reloaded, so each tab keeps its own undo history; the
    /// caret and scroll position are saved and restored around the swap.
    /// </summary>
    public void Show(DocumentViewModel doc)
    {
        if (_current == doc) return;
        SaveViewState();

        if (_current != null) _current.Document.TextChanged -= OnDocumentTextChanged;
        _current = doc;
        _editor.Document = doc.Document;
        doc.Document.TextChanged += OnDocumentTextChanged;

        _editor.CaretOffset = Math.Clamp(doc.CaretOffset, 0, doc.Document.TextLength);
        // The scroll extent is only known after layout.
        var (x, y) = (doc.ScrollX, doc.ScrollY);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_current == doc) _editor.ScrollToHorizontalOffset(x);
            if (_current == doc) _editor.ScrollToVerticalOffset(y);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        RaiseCaretMoved();
    }

    private void SaveViewState()
    {
        if (_current == null) return;
        _current.CaretOffset = _editor.CaretOffset;
        _current.ScrollX = _editor.HorizontalOffset;
        _current.ScrollY = _editor.VerticalOffset;
    }

    private void OnDocumentTextChanged(object? sender, EventArgs e) =>
        TextChanged?.Invoke(this, EventArgs.Empty);

    private void RaiseCaretMoved()
    {
        var caret = _editor.TextArea.Caret;
        CaretMoved?.Invoke(this, (caret.Line, caret.Column));
    }

    public void Focus() => _editor.TextArea.Focus();

    #region Editing operations

    public void InsertText(string text)
    {
        var doc = _editor.Document;
        if (_editor.SelectionLength > 0)
            doc.Replace(_editor.SelectionStart, _editor.SelectionLength, text);
        else
            doc.Insert(_editor.CaretOffset, text);
        _editor.TextArea.Caret.BringCaretToView();
        Focus();
    }

    public void WrapSelection(string before, string after)
    {
        var doc = _editor.Document;
        var selStart = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
        var selLen = _editor.SelectionLength;
        var selectedText = selLen > 0 ? doc.GetText(selStart, selLen) : string.Empty;
        var placeholder = selLen > 0 ? selectedText : "text";

        doc.Replace(selStart, selLen, before + placeholder + after);

        // Select the wrapped text so it can be typed over (placeholder) or
        // wrapped again.
        _editor.Select(selStart + before.Length, placeholder.Length);
        Focus();
    }

    public void InsertAtLineStart(string prefix)
    {
        var line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        _editor.Document.Insert(line.Offset, prefix);
        Focus();
    }

    public void Bold() => WrapSelection("**", "**");
    public void Italic() => WrapSelection("*", "*");
    public void InlineCode() => WrapSelection("`", "`");
    public void Link() => WrapSelection("[", "](url)");
    public void Image() => WrapSelection("![", "](url)");
    public void CodeBlock() => WrapSelection("```\n", "\n```");
    public void Heading(int level) => InsertAtLineStart(new string('#', level) + " ");
    public void BulletList() => InsertAtLineStart("- ");
    public void NumberedList() => InsertAtLineStart("1. ");
    public void Quote() => InsertAtLineStart("> ");
    public void HorizontalRule() => InsertText("\n---\n");

    public void Undo() => _editor.Undo();
    public void Redo() => _editor.Redo();
    public void OpenFind() => _searchPanel.Open();

    #endregion

    public void ApplyTheme(ThemeName themeName)
    {
        try { _textMate.SetTheme(_registryOptions.LoadTheme(themeName)); }
        catch (Exception ex) { Services.AppLog.Error("apply TextMate theme", ex); }
    }
}
