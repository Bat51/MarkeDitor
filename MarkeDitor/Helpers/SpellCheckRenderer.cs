using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using MarkeDitor.Services;

namespace MarkeDitor.Helpers;

public record MisspelledWord(int Offset, int Length, string Text);

/// <summary>
/// Draws red wavy underlines under misspelled words. The document is
/// re-scanned on text changes (debounced by the caller), off the UI thread.
/// </summary>
public class SpellCheckRenderer : IBackgroundRenderer
{
    private static readonly IPen WavyPen =
        new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xff, 0x55, 0x55)), 1);

    private readonly TextEditor _editor;
    private readonly SpellCheckService _spell;
    private List<MisspelledWord> _misspelled = new();
    // The document state the markers were computed for. They are only
    // drawn while the editor still shows exactly that state.
    private ITextSourceVersion? _scanVersion;
    private CancellationTokenSource? _scanCts;

    public SpellCheckRenderer(TextEditor editor, SpellCheckService spell)
    {
        _editor = editor;
        _spell = spell;
    }

    // Background instead of Selection: different invalidation cycle, and the
    // Selection layer interacts with caret rendering which has triggered
    // re-entrant text-bounds loops in Avalonia 11.0.x.
    public KnownLayer Layer => KnownLayer.Background;

    public void Clear()
    {
        _scanCts?.Cancel();
        _misspelled = new List<MisspelledWord>();
        _scanVersion = null;
        _editor.TextArea?.TextView?.InvalidateLayer(Layer);
    }

    /// <summary>
    /// Re-scans the whole document off the UI thread (tokenizing and
    /// Hunspell lookups take hundreds of ms on a large document) and applies
    /// the result only if the document has not changed in the meantime.
    /// A newer call supersedes one still running.
    /// </summary>
    public async Task RescanAsync()
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        var token = cts.Token;

        var doc = _editor.Document;
        if (doc == null) return;
        var version = doc.Version;
        var text = doc.Text;
        var spell = _spell;

        List<MisspelledWord> found;
        try
        {
            found = await Task.Run(() =>
            {
                var list = new List<MisspelledWord>();
                if (!spell.IsReady) return list;
                foreach (var word in WordTokenizer.EnumerateProseWords(text))
                {
                    token.ThrowIfCancellationRequested();
                    if (!spell.Check(word.Text)) list.Add(word);
                }
                return list;
            }, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || !IsCurrent(version)) return;
        _scanVersion = version;
        _misspelled = found;
        _editor.TextArea?.TextView?.InvalidateLayer(Layer);
    }

    private bool IsCurrent(ITextSourceVersion? version)
    {
        var now = _editor.Document?.Version;
        return version != null && now != null
            && version.BelongsToSameDocumentAs(now)
            && version.CompareAge(now) == 0;
    }

    /// <summary>Find the misspelled word at a given document offset, if any.</summary>
    public MisspelledWord? AtOffset(int offset)
    {
        if (!IsCurrent(_scanVersion)) return null;
        foreach (var w in _misspelled)
            if (offset >= w.Offset && offset <= w.Offset + w.Length)
                return w;
        return null;
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || _misspelled.Count == 0) return;

        var doc = _editor.Document;
        if (doc == null) return;
        var docLength = doc.TextLength;
        if (docLength == 0) return;

        // Only draw when the markers match the current document state.
        // Between keystrokes (and after a tab switch) the offsets refer to
        // an older snapshot; feeding stale offsets to AvaloniaEdit's
        // BackgroundGeometryBuilder can send
        // TextLineImpl.GetTextBoundsLeftToRight into an infinite loop on
        // 11.0.x. Wavy lines flicker briefly during typing — acceptable.
        if (!IsCurrent(_scanVersion)) return;

        // Iterate visible lines ourselves and intersect each misspelled word
        // with each line. This bounds the segments we hand to
        // BackgroundGeometryBuilder to a single visual line, and lets us cap
        // total work as a defence against pathological inputs.
        // Both VisualLines and _misspelled are sorted by document offset, so
        // a single monotonically advancing index skips words above the
        // viewport once instead of re-scanning them for every visible line.
        const int maxDraws = 200;
        int drawn = 0;
        int wordIndex = 0;

        foreach (var visualLine in textView.VisualLines)
        {
            var lineStart = visualLine.FirstDocumentLine.Offset;
            var lineEnd = visualLine.LastDocumentLine.EndOffset;

            while (wordIndex < _misspelled.Count &&
                   _misspelled[wordIndex].Offset + _misspelled[wordIndex].Length <= lineStart)
                wordIndex++;

            for (var wi = wordIndex; wi < _misspelled.Count; wi++)
            {
                if (drawn >= maxDraws) return;
                var word = _misspelled[wi];
                if (word.Offset > lineEnd) break;

                var wEnd = word.Offset + word.Length;
                var segStart = Math.Max(word.Offset, lineStart);
                var segEnd = Math.Min(wEnd, lineEnd);
                if (segEnd <= segStart) continue;

                var segment = new TextSegment { StartOffset = segStart, Length = segEnd - segStart };
                try
                {
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    {
                        DrawWavy(drawingContext, WavyPen, rect.Left, rect.Bottom - 1, rect.Right);
                    }
                    drawn++;
                }
                catch
                {
                    // Skip a single pathological segment rather than tearing
                    // the whole render loop down.
                }
            }
        }
    }

    private static void DrawWavy(DrawingContext ctx, IPen pen, double x0, double y, double x1)
    {
        // Tiny zig-zag: 2px tall, 4px period.
        const double period = 4;
        const double amp = 2;
        bool up = true;
        for (var x = x0; x < x1; x += period)
        {
            var nx = Math.Min(x + period, x1);
            var y1 = up ? y - amp : y;
            var y2 = up ? y : y - amp;
            ctx.DrawLine(pen, new Point(x, y1), new Point(nx, y2));
            up = !up;
        }
    }
}

/// <summary>Letters/digits + apostrophe inside word.</summary>
public static class WordTokenizer
{
    public static IEnumerable<MisspelledWord> EnumerateWords(string text) =>
        Scan(text, markdownAware: false);

    /// <summary>
    /// Words of the prose only: fenced code blocks, inline code, URLs, link
    /// targets and HTML tags are skipped, since flagging identifiers and
    /// addresses as misspellings is pure noise.
    /// </summary>
    public static IEnumerable<MisspelledWord> EnumerateProseWords(string text) =>
        Scan(text, markdownAware: true);

    private static IEnumerable<MisspelledWord> Scan(string text, bool markdownAware)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var i = 0;
        var atLineStart = true;
        var inFence = false;
        while (i < text.Length)
        {
            var c = text[i];

            if (markdownAware && atLineStart)
            {
                atLineStart = false;
                var j = i;
                while (j < text.Length && j - i < 3 && text[j] == ' ') j++;
                var isFence = StartsWith(text, j, "```") || StartsWith(text, j, "~~~");
                if (isFence) inFence = !inFence;
                if (isFence || inFence)
                {
                    i = SkipToLineEnd(text, i);
                    continue;
                }
            }

            if (c == '\n')
            {
                atLineStart = true;
                i++;
                continue;
            }

            if (markdownAware)
            {
                if (c == '`')
                {
                    var close = IndexOnLine(text, i + 1, '`');
                    i = close < 0 ? i + 1 : close + 1;
                    continue;
                }
                if (c == ']' && i + 1 < text.Length && text[i + 1] == '(')
                {
                    var close = IndexOnLine(text, i + 2, ')');
                    i = close < 0 ? i + 2 : close + 1;
                    continue;
                }
                if (c == '<' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '/'))
                {
                    var close = IndexOnLine(text, i + 1, '>');
                    if (close >= 0) { i = close + 1; continue; }
                }
                if (StartsWith(text, i, "http://") || StartsWith(text, i, "https://") || StartsWith(text, i, "www."))
                {
                    while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != ')' && text[i] != '>') i++;
                    continue;
                }
            }

            if (!char.IsLetter(c)) { i++; continue; }
            var start = i;
            while (i < text.Length && IsWordChar(text[i], i, text)) i++;
            var len = i - start;
            if (len >= 2)
                yield return new MisspelledWord(start, len, text.Substring(start, len));
        }
    }

    private static bool StartsWith(string text, int index, string value) =>
        string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static int SkipToLineEnd(string text, int index)
    {
        var nl = text.IndexOf('\n', index);
        return nl < 0 ? text.Length : nl;
    }

    private static int IndexOnLine(string text, int index, char target)
    {
        for (var i = index; i < text.Length; i++)
        {
            if (text[i] == target) return i;
            if (text[i] == '\n') return -1;
        }
        return -1;
    }

    private static bool IsWordChar(char c, int idx, string text)
    {
        if (char.IsLetter(c) || char.IsDigit(c)) return true;
        // Allow apostrophe inside word (e.g. "l'arbre").
        if ((c == '\'' || c == '’') && idx + 1 < text.Length && char.IsLetter(text[idx + 1]))
            return true;
        return false;
    }
}
