using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit.Document;
using MarkeDitor.Helpers;
using MarkeDitor.Services;

namespace MarkeDitor;

// Editor extras: image paste, context menu, spell check.
public partial class MainWindow
{
    private readonly DebounceHelper _spellDebounce = new(500);
    private SpellCheckService? _spell;
    private SpellCheckRenderer? _spellRenderer;

    #region Paste

    // An image on the clipboard is saved next to the document and inserted
    // as a Markdown image; text is pasted the way AvaloniaEdit does it
    // (line endings normalized to the document's, rectangular selections
    // honoured, caret kept in view).
    private async Task PasteAsync()
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
        {
            string[]? formats = null;
            try { formats = await clipboard.GetFormatsAsync(); }
            catch (Exception ex) { AppLog.Error("read clipboard formats", ex); }

            var imageFormat = formats?.FirstOrDefault(f =>
                f != null && f.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
            if (imageFormat != null)
            {
                object? data = null;
                try { data = await clipboard.GetDataAsync(imageFormat); }
                catch (Exception ex) { AppLog.Error("read clipboard image", ex); }

                var bytes = data switch
                {
                    byte[] b => b,
                    MemoryStream ms => ms.ToArray(),
                    _ => null,
                };
                if (bytes is { Length: > 0 })
                {
                    await PasteImageAsync(bytes, imageFormat);
                    return;
                }
            }
        }

        var text = clipboard == null ? null : await clipboard.GetTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        PasteText(text);
    }

    // What AvaloniaEdit's own paste does once it has the text. Its command
    // is not used: it opens an undo group *before* awaiting the clipboard
    // and leaves it open when the clipboard holds no text, after which the
    // next Undo throws ("No undo group should be open").
    private void PasteText(string text)
    {
        var area = Editor.TextArea;
        var newLine = TextUtilities.GetNewLineFromDocument(area.Document, area.Caret.Line);
        area.Selection.ReplaceSelectionWithText(TextUtilities.NormalizeNewLines(text, newLine));
        area.Caret.BringCaretToView();
    }

    private async Task PasteImageAsync(byte[] bytes, string mimeType)
    {
        var tab = _viewModel.ActiveTab;
        var docDir = !string.IsNullOrEmpty(tab?.FilePath) ? Path.GetDirectoryName(tab.FilePath) : null;
        var folder = !string.IsNullOrEmpty(docDir) ? docDir : FileExplorer.CurrentFolder;
        if (string.IsNullOrEmpty(folder))
        {
            await DialogHelper.ShowMessageAsync(this, "Collage de l'image impossible",
                "Aucun dossier cible. Enregistrez d'abord le document, ou ouvrez un dossier dans l'explorateur.");
            return;
        }

        var ext = mimeType.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => "jpg",
            "image/gif" => "gif",
            "image/bmp" or "image/x-bmp" => "bmp",
            "image/webp" => "webp",
            _ => "png",
        };

        Directory.CreateDirectory(folder);
        var baseName = ImageBaseName(tab?.FilePath ?? tab?.FileName);
        var fileName = $"{baseName}-image{NextImageIndex(folder, baseName)}.{ext}";
        var fullPath = Path.Combine(folder, fileName);
        await File.WriteAllBytesAsync(fullPath, bytes);

        // Relative to the document when it has a location; absolute otherwise.
        var reference = !string.IsNullOrEmpty(docDir)
            ? Path.GetRelativePath(docDir, fullPath)
            : fullPath;
        _editor.InsertText($"![]({reference.Replace('\\', '/')})");
    }

    // The image name derives from the document name. Whitespace is replaced:
    // CommonMark does not accept a bare space in a link destination, so
    // "Mon doc-image0.png" would not render.
    private static string ImageBaseName(string? documentName)
    {
        var name = string.IsNullOrEmpty(documentName)
            ? null
            : Path.GetFileNameWithoutExtension(documentName);
        if (string.IsNullOrWhiteSpace(name)) return "Untitled";
        return string.Join("-", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int NextImageIndex(string folder, string baseName)
    {
        var prefix = baseName + "-image";
        var max = -1;
        foreach (var path in Directory.EnumerateFiles(folder, prefix + "*"))
        {
            var stem = Path.GetFileNameWithoutExtension(path).Substring(prefix.Length);
            if (int.TryParse(stem, out var n) && n > max) max = n;
        }
        return max + 1;
    }

    #endregion

    #region Spell check

    private void InitSpellCheck()
    {
        _spell = new SpellCheckService();
        _spellRenderer = new SpellCheckRenderer(Editor, _spell);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_spellRenderer);

        Editor.AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Tunnel);
        Editor.TextArea.KeyDown += OnEditorMenuKey;
    }

    // Hunspell parses the whole .dic/.aff files synchronously — several
    // hundred ms per language — so the load runs off the UI thread. Check()
    // keeps answering against the previous dictionaries until Load swaps in
    // the new ones, then we rescan.
    private void ReloadSpellDictionaries()
    {
        var spell = _spell;
        if (spell == null) return;
        var langs = _settings.Settings.SpellCheckLanguages.ToList();
        var custom = _settings.Settings.CustomDictionary.ToList();
        _ = RunSafeAsync(async () =>
        {
            await Task.Run(() => spell.Load(langs, custom));
            ScheduleSpellRescan(immediate: true);
        }, "Correcteur orthographique");
    }

    private void ScheduleSpellRescan(bool immediate = false)
    {
        var renderer = _spellRenderer;
        if (renderer == null) return;
        if (!_settings.Settings.SpellCheckEnabled)
        {
            _spellDebounce.Cancel();
            renderer.Clear();
            return;
        }

        if (immediate)
        {
            _spellDebounce.Cancel();
            _ = RunSafeAsync(renderer.RescanAsync, "Correcteur orthographique");
        }
        else
        {
            _spellDebounce.Debounce(renderer.RescanAsync);
        }
    }

    #endregion

    #region Context menu

    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Editor).Properties.IsRightButtonPressed) return;
        e.Handled = true;

        // Like every editor: a right-click outside the selection moves the
        // caret there, so "Paste" and the spelling suggestions act on the
        // place that was clicked.
        var offset = OffsetAt(e);
        if (offset is { } clicked &&
            (Editor.SelectionLength == 0
             || clicked < Editor.SelectionStart
             || clicked > Editor.SelectionStart + Editor.SelectionLength))
        {
            Editor.TextArea.ClearSelection();
            Editor.CaretOffset = clicked;
        }

        OpenEditorContextMenu(offset);
    }

    // Menu key / Shift+F10: the context menu for the caret position.
    private void OnEditorMenuKey(object? sender, KeyEventArgs e)
    {
        var isMenuKey = e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift);
        if (!isMenuKey) return;
        e.Handled = true;
        OpenEditorContextMenu(Editor.CaretOffset);
    }

    private int? OffsetAt(PointerEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        var position = textView.GetPosition(e.GetPosition(textView) + textView.ScrollOffset);
        return position == null ? null : Editor.Document.GetOffset(position.Value.Location);
    }

    private void OpenEditorContextMenu(int? offset)
    {
        var menu = new ContextMenu();
        if (offset is { } o) AppendSpellSuggestions(menu, o);

        menu.Items.Add(CommandItem("Cu_t", "edit.cut"));
        menu.Items.Add(CommandItem("_Copy", "edit.copy"));
        menu.Items.Add(CommandItem("_Paste", "edit.paste"));
        menu.Items.Add(new Separator());
        menu.Items.Add(CommandItem("_Undo", "edit.undo"));
        menu.Items.Add(CommandItem("_Redo", "edit.redo"));
        menu.Items.Add(new Separator());
        menu.Items.Add(CommandItem("_Bold", "format.bold"));
        menu.Items.Add(CommandItem("_Italic", "format.italic"));
        menu.Items.Add(CommandItem("Inline Cod_e", "format.inlineCode"));

        var insert = new MenuItem { Header = "_Insert" };
        insert.Items.Add(CommandItem("Heading _1", "format.h1"));
        insert.Items.Add(CommandItem("Heading _2", "format.h2"));
        insert.Items.Add(CommandItem("Heading _3", "format.h3"));
        insert.Items.Add(new Separator());
        insert.Items.Add(CommandItem("_Link", "format.link"));
        insert.Items.Add(CommandItem("I_mage", "format.image"));
        insert.Items.Add(new Separator());
        insert.Items.Add(CommandItem("_Code block", "format.codeblock"));
        insert.Items.Add(CommandItem("_Quote", "format.quote"));
        insert.Items.Add(new Separator());
        insert.Items.Add(CommandItem("_Bullet list", "format.bullets"));
        insert.Items.Add(CommandItem("_Numbered list", "format.numbers"));
        insert.Items.Add(CommandItem("_Horizontal rule", "format.rule"));
        insert.Items.Add(new Separator());
        insert.Items.Add(CommandItem("_Emoji...", "edit.emoji"));
        menu.Items.Add(insert);

        menu.Items.Add(new Separator());
        menu.Items.Add(CommandItem("Select _All", "edit.selectAll"));
        menu.Items.Add(CommandItem("_Find", "edit.find"));

        menu.PlacementTarget = Editor;
        menu.Open(Editor);
    }

    private void AppendSpellSuggestions(ContextMenu menu, int offset)
    {
        var spell = _spell;
        var renderer = _spellRenderer;
        if (spell == null || renderer == null || !_settings.Settings.SpellCheckEnabled) return;

        var word = renderer.AtOffset(offset);
        if (word == null) return;

        // Hunspell suggestions can take a noticeable moment (French
        // especially): the menu opens at once with a placeholder that is
        // replaced when they arrive.
        var placeholder = new MenuItem { Header = "Suggestions…", IsEnabled = false };
        menu.Items.Add(placeholder);

        var add = new MenuItem { Header = $"Add \"{word.Text}\" to dictionary" };
        add.Click += (_, _) =>
        {
            _settings.AddToCustomDictionary(word.Text);
            spell.AddToCustom(word.Text);
            ScheduleSpellRescan(immediate: true);
        };
        menu.Items.Add(add);
        menu.Items.Add(new Separator());

        var document = Editor.Document;
        var version = document.Version;
        _ = RunSafeAsync(async () =>
        {
            var suggestions = await Task.Run(() => spell.Suggest(word.Text).ToList());
            var index = menu.Items.IndexOf(placeholder);
            if (index < 0) return;
            menu.Items.RemoveAt(index);

            if (suggestions.Count == 0)
            {
                menu.Items.Insert(index, new MenuItem { Header = "(no suggestions)", IsEnabled = false });
                return;
            }

            foreach (var suggestion in suggestions)
            {
                var item = new MenuItem { Header = suggestion.Replace("_", "__") };
                item.Click += (_, _) =>
                {
                    // The offsets are only valid for the text they were computed on.
                    if (Editor.Document != document || document.Version.CompareAge(version) != 0) return;
                    document.Replace(word.Offset, word.Length, suggestion);
                };
                menu.Items.Insert(index++, item);
            }
        }, "Correcteur orthographique");
    }

    #endregion
}
