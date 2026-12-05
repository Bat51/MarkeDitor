namespace MarkeDitor.Helpers;

public static class TextStats
{
    /// <summary>
    /// Counts words without allocating: a word is a whitespace-delimited
    /// run holding at least one letter or digit, so Markdown markers on
    /// their own ("#", "-", "```", "---") are not counted.
    /// </summary>
    public static int CountWords(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var count = 0;
        var inRun = false;
        var runHasWordChar = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (inRun && runHasWordChar) count++;
                inRun = false;
                runHasWordChar = false;
            }
            else
            {
                inRun = true;
                if (char.IsLetterOrDigit(c)) runHasWordChar = true;
            }
        }
        if (inRun && runHasWordChar) count++;
        return count;
    }
}
