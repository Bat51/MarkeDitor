using MarkeDitor.Helpers;
using MarkeDitor.Services;
using Xunit;

namespace MarkeDitor.Tests;

public class SettingsServiceTests
{
    [Fact]
    public void CorruptFile_IsKeptAsBackup_AndDefaultsAreUsed()
    {
        using var ws = new Workspace();
        var dir = Path.Combine(ws.Dir, "s");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{ not json");

        var service = new SettingsService(dir);
        service.Load();
        service.Save();

        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(dir, "settings.json.bak")));
        Assert.Equal(14, service.Settings.FontSize);
    }

    [Fact]
    public void ExplicitNullLists_AreNormalized()
    {
        using var ws = new Workspace();
        var dir = Path.Combine(ws.Dir, "s");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"RecentFiles\":null,\"CustomDictionary\":null}");

        var service = new SettingsService(dir);
        service.Load();

        Assert.Empty(service.Settings.RecentFiles);
        Assert.Empty(service.Settings.CustomDictionary);
    }

    [Fact]
    public void TwoInstances_DoNotEraseEachOthersAdditions()
    {
        using var ws = new Workspace();
        var dir = Path.Combine(ws.Dir, "s");
        var a = new SettingsService(dir);
        var b = new SettingsService(dir);
        a.Load();
        b.Load();

        a.AddToCustomDictionary("MarkeDitor");
        b.Settings.FontSize = 20;
        b.Save();

        var fresh = new SettingsService(dir);
        fresh.Load();
        Assert.Contains("MarkeDitor", fresh.Settings.CustomDictionary);
        Assert.Equal(20, fresh.Settings.FontSize);
    }

    [Fact]
    public void ClearRecent_IsNotUndoneByTheMerge()
    {
        using var ws = new Workspace();
        var dir = Path.Combine(ws.Dir, "s");
        var a = new SettingsService(dir);
        a.Load();
        a.RegisterRecent("/tmp/x.md");

        a.ClearRecent();

        var fresh = new SettingsService(dir);
        fresh.Load();
        Assert.Empty(fresh.Settings.RecentFiles);
    }
}

public class MarkdownPreprocessorTests
{
    [Fact]
    public void FootnoteSyntaxInsideAFence_IsLeftAlone()
    {
        var source = "Texte[^1].\n\n```\n[^1]: pas une note\n# titre {#id}\n```\n\n[^1]: la note\n";

        var result = MarkdownPreprocessor.Process(source).Markdown;

        Assert.Contains("```\n[^1]: pas une note\n# titre {#id}\n```", result);
        Assert.Contains("1. la note", result);
    }

    [Fact]
    public void InlineCode_IsLeftAlone()
    {
        var result = MarkdownPreprocessor.Process("Écrire `[^1]` pour une note.\n").Markdown;

        Assert.Equal("Écrire `[^1]` pour une note.\n", result);
    }

    [Fact]
    public void HeadingId_IsStrippedAndRemembered()
    {
        var result = MarkdownPreprocessor.Process("# Titre {#mon-id}\n");

        Assert.Equal("# Titre\n", result.Markdown);
        Assert.Equal("Titre", result.AnchorTargets["mon-id"]);
    }
}

public class TextTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("un deux  trois\n", 3)]
    [InlineData("# Titre\n\n- un\n- deux\n\n---\n", 3)]
    [InlineData("l'été 2026", 2)]
    public void CountWords(string text, int expected) =>
        Assert.Equal(expected, TextStats.CountWords(text));

    [Fact]
    public void ProseWords_SkipCodeUrlsAndLinkTargets()
    {
        var text = "Voir `fooBar` et [le site](https://exemple.org/xyzzy) ou http://abc.def/ghi\n" +
                   "```python\nimport qwertz\n```\nfin <br/> texte\n";

        var words = WordTokenizer.EnumerateProseWords(text).Select(w => w.Text).ToList();

        Assert.Equal(new[] { "Voir", "et", "le", "site", "ou", "fin", "texte" }, words);
    }

    [Fact]
    public void ProseWords_OffsetsPointIntoTheText()
    {
        var text = "`x` mot";
        var word = Assert.Single(WordTokenizer.EnumerateProseWords(text));
        Assert.Equal("mot", text.Substring(word.Offset, word.Length));
    }

    [Fact]
    public void Decode_Utf16WithBom_RoundTrips()
    {
        var bytes = System.Text.Encoding.Unicode.GetPreamble()
            .Concat(System.Text.Encoding.Unicode.GetBytes("héllo")).ToArray();

        var (text, format) = TextFileService.Decode(bytes);

        Assert.Equal("héllo", text);
        Assert.Equal(bytes, TextFileService.Encode(text, format));
    }
}
