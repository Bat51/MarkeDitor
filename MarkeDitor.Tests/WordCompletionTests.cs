using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using MarkeDitor.Helpers;
using Xunit;

namespace MarkeDitor.Tests;

public class WordCompletionTests
{
    private static (Window window, TextEditor editor) ShowEditor(string text)
    {
        var editor = new TextEditor { Text = text };
        var window = new Window { Width = 600, Height = 400, Content = editor };
        window.Show();
        editor.TextArea.Focus();
        editor.CaretOffset = editor.Document.TextLength;
        _ = new WordCompletionProvider(editor);
        return (window, editor);
    }

    private static void Type(Window window, string text)
    {
        foreach (var ch in text)
            window.KeyTextInput(ch.ToString());
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None);
        window.KeyRelease(key, RawInputModifiers.None);
    }

    [AvaloniaFact]
    public void ArrowUp_MovesCaret_AfterCompletionRunsOutOfMatches()
    {
        // "bonj" opens the popup (it matches "bonjour"); "xy" leaves it with
        // no candidate. The caret must then be free to move again.
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonjxy");
        Assert.Equal(2, editor.TextArea.Caret.Line);

        Press(window, Key.Up);

        Assert.Equal(1, editor.TextArea.Caret.Line);
    }

    [AvaloniaFact]
    public void ArrowUp_MovesCaret_AfterTypingPastTheCompletedWord()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonjxy et puis");

        Press(window, Key.Up);

        Assert.Equal(1, editor.TextArea.Caret.Line);
    }

    [AvaloniaFact]
    public void Tab_InsertsTheSuggestion()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonj");

        Press(window, Key.Tab);

        Assert.Equal("bonjour\nbonjour", editor.Text);
    }

    [AvaloniaFact]
    public void Completion_ReopensForANewWord_AfterRunningOutOfMatches()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonjxy bonj");

        Press(window, Key.Tab);

        Assert.Equal("bonjour\nbonjxy bonjour", editor.Text);
    }

    // The popup opened by typing must not hijack the keys used to write
    // and move around: only Tab accepts a suggestion.
    [AvaloniaFact]
    public void Enter_InsertsANewLine_WhileTheAutomaticPopupIsOpen()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonj");

        Press(window, Key.Enter);

        Assert.StartsWith("bonjour\nbonj", editor.Text);
        Assert.DoesNotContain("bonjour\nbonjour", editor.Text);
        Assert.Equal(3, editor.TextArea.Caret.Line);
    }

    [AvaloniaFact]
    public void ArrowUp_MovesCaret_WhileTheAutomaticPopupIsOpen()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonj");

        Press(window, Key.Up);

        Assert.Equal(1, editor.TextArea.Caret.Line);
    }

    [AvaloniaFact]
    public void Space_DoesNotInsertTheSuggestion()
    {
        var (window, editor) = ShowEditor("bonjour\n");
        Type(window, "bonj et");

        Assert.Equal("bonjour\nbonj et", editor.Text);
    }
}
