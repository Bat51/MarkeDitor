using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace MarkeDitor.Helpers;

public class WordCompletionData : ICompletionData
{
    public WordCompletionData(string text) { Text = text; }
    public IImage? Image => null;
    public string Text { get; }
    public object Content => Text;
    public object? Description => null;
    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        textArea.Document.Replace(completionSegment, Text);
    }
}

/// <summary>
/// The completion popup in two flavours. Opened by typing it is
/// <em>passive</em>: this is a prose editor, so the popup must not get in
/// the way of writing. Only Tab accepts the suggestion; arrows, Enter,
/// Page Up/Down, Home and End keep their normal meaning and dismiss it.
/// Opened on request (Ctrl+Space) it is fully interactive.
/// </summary>
public sealed class WordCompletionWindow : CompletionWindow
{
    public WordCompletionWindow(TextArea textArea) : base(textArea) { }

    // Styled as the stock CompletionWindow.
    protected override Type StyleKeyOverride => typeof(CompletionWindow);

    public bool Passive { get; set; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Passive && e.Key is not (Key.Tab or Key.Escape))
        {
            // Left unhandled: the key goes on to the editor.
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown
                or Key.Home or Key.End or Key.Enter)
                Hide();
            return;
        }
        base.OnKeyDown(e);
    }
}

/// <summary>
/// Suggests words already present in the document once the user has typed
/// a configurable minimum number of characters of a word.
/// </summary>
public class WordCompletionProvider
{
    private const int CacheLifetimeMs = 3000;

    private readonly TextEditor _editor;
    private WordCompletionWindow? _window;

    // Distinct words of the document, rebuilt at most every few seconds:
    // reading and tokenizing the whole text on every keystroke does not
    // scale with the document.
    private List<string> _words = new();
    private TextDocument? _wordsDocument;
    private long _wordsBuiltAt;

    public bool Enabled { get; set; } = true;
    public int MinChars { get; set; } = 4;

    public WordCompletionProvider(TextEditor editor)
    {
        _editor = editor;
        _editor.TextArea.TextEntered += OnTextEntered;
        // A popup must not survive a switch to another tab's document.
        _editor.DocumentChanged += (_, _) => _window?.Hide();
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (!Enabled) return;
        if (_window != null) return;                          // already showing
        var ch = e.Text;
        if (string.IsNullOrEmpty(ch) || !char.IsLetter(ch[0])) return;
        TryShow(triggeredManually: false);
    }

    public void ShowManual()
    {
        if (_window != null)
        {
            _window.Passive = false; // promote the passive popup
            return;
        }
        TryShow(triggeredManually: true);
    }

    private void TryShow(bool triggeredManually)
    {
        var (start, prefix) = GetWordPrefixBeforeCaret();
        if (prefix.Length == 0) return;
        if (!triggeredManually && prefix.Length < MinChars) return;

        var suggestions = Suggest(prefix, start).Take(50).ToList();
        if (suggestions.Count == 0) return;

        var win = new WordCompletionWindow(_editor.TextArea)
        {
            Passive = !triggeredManually,
            CloseAutomatically = true,
            CloseWhenCaretAtBeginning = true,
            StartOffset = start,
            EndOffset = _editor.CaretOffset,
        };
        var data = win.CompletionList.CompletionData;
        foreach (var w in suggestions)
            data.Add(new WordCompletionData(w));

        // Pre-select the best match so Tab inserts it straight away.
        win.CompletionList.SelectItem(prefix);

        // AvaloniaEdit only *hides* a completion window whose list has run
        // out of matches (IsVisible = false): it stays open, keeps its
        // stacked input handler and swallows Up/Down/PageUp/Home... until
        // Escape is pressed, with nothing on screen to explain why. Close it
        // for real instead. Subscribed after the window's own caret handler
        // (wired in its constructor), so the list is already re-filtered.
        void CloseWhenEmpty(object? sender, EventArgs e)
        {
            if (win.CompletionList.ListBox is { ItemCount: 0 })
                win.Hide();
        }

        var caret = _editor.TextArea.Caret;
        caret.PositionChanged += CloseWhenEmpty;
        win.Closed += (_, _) =>
        {
            caret.PositionChanged -= CloseWhenEmpty;
            if (_window == win) _window = null;
        };
        _window = win;
        win.Show();
    }

    private (int start, string prefix) GetWordPrefixBeforeCaret()
    {
        var doc = _editor.Document;
        var caret = _editor.CaretOffset;
        var start = caret;
        while (start > 0 && IsWordChar(doc.GetCharAt(start - 1)))
            start--;
        return (start, doc.GetText(start, caret - start));
    }

    private IEnumerable<string> Suggest(string prefix, int prefixOffset)
    {
        var doc = _editor.Document;
        var now = Environment.TickCount64;
        if (_wordsDocument != doc || now - _wordsBuiltAt > CacheLifetimeMs)
        {
            _words = ExtractWords(doc.Text, skipWordAt: prefixOffset);
            _wordsDocument = doc;
            _wordsBuiltAt = now;
        }

        foreach (var word in _words)
            if (word.Length > prefix.Length
                && word.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                yield return word;
    }

    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || c == '\'' || c == '’' || c == '-' || c == '_';

    // Distinct words in order of first appearance, case preserved. The word
    // being typed (at skipWordAt) is left out: it is not a suggestion yet.
    private static List<string> ExtractWords(string text, int skipWordAt)
    {
        var words = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i])) { i++; continue; }
            var s = i;
            while (i < text.Length && IsWordChar(text[i])) i++;
            if (s == skipWordAt || i - s < 2) continue;
            var word = text.Substring(s, i - s);
            if (seen.Add(word)) words.Add(word);
        }
        return words;
    }
}
