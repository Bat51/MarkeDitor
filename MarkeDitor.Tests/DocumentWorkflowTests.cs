using System.Text;
using Avalonia.Headless.XUnit;
using MarkeDitor.Services;
using Xunit;

namespace MarkeDitor.Tests;

// AvaloniaFact: TextDocument is bound to the thread that created it, and
// the headless dispatcher brings awaits back to that thread.
public class DocumentWorkflowTests
{
    [AvaloniaFact]
    public async Task Close_DirtyTab_DismissedPrompt_KeepsTheTabAndItsText()
    {
        using var ws = new Workspace();
        var doc = ws.ViewModel.NewDocument();
        doc.Document.Insert(0, "travail en cours");
        ws.Prompts.SaveChanges = SaveChoice.Cancel; // closing the dialog maps to Cancel

        var closed = await ws.ViewModel.CloseAsync(doc);

        Assert.False(closed);
        Assert.Contains(doc, ws.ViewModel.Tabs);
        Assert.Equal("travail en cours", doc.Text);
    }

    [AvaloniaFact]
    public async Task Close_DirtyTab_Discard_RemovesTabAndSnapshot()
    {
        using var ws = new Workspace();
        var doc = ws.ViewModel.NewDocument();
        doc.Document.Insert(0, "brouillon");
        await ws.ViewModel.FlushRecoveryAsync();
        Assert.Equal(1, ws.RecoveryCount);
        ws.Prompts.SaveChanges = SaveChoice.Discard;

        Assert.True(await ws.ViewModel.CloseAsync(doc));

        Assert.DoesNotContain(doc, ws.ViewModel.Tabs);
        Assert.Equal(0, ws.RecoveryCount);
        Assert.Single(ws.ViewModel.Tabs); // a fresh empty tab replaces the last one
    }

    [AvaloniaFact]
    public async Task Close_DirtyTab_Save_WritesTheFile()
    {
        using var ws = new Workspace();
        var doc = await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "un"));
        doc.Document.Insert(doc.Document.TextLength, " deux");
        ws.Prompts.SaveChanges = SaveChoice.Save;

        Assert.True(await ws.ViewModel.CloseAsync(doc));

        Assert.Equal("un deux", File.ReadAllText(ws.PathOf("a.md")));
    }

    [AvaloniaFact]
    public async Task Open_SameFileTwice_ActivatesTheExistingTab()
    {
        using var ws = new Workspace();
        var path = ws.Write("a.md", "x");
        var first = await ws.ViewModel.OpenOrActivateAsync(path);
        ws.ViewModel.NewDocument();

        var second = await ws.ViewModel.OpenOrActivateAsync(Path.Combine(ws.Dir, ".", "a.md"));

        Assert.Same(first, second);
        Assert.Same(first, ws.ViewModel.ActiveTab);
        Assert.Equal(2, ws.ViewModel.Tabs.Count);
    }

    [AvaloniaFact]
    public async Task Open_ReplacesThePristineUntitledTab()
    {
        using var ws = new Workspace();
        ws.ViewModel.NewDocument();

        var doc = await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "x"));

        Assert.Equal(new[] { doc }, ws.ViewModel.Tabs);
    }

    [AvaloniaFact]
    public async Task Save_ClearsDirty_AndUndoBackToSavedStateStaysClean()
    {
        using var ws = new Workspace();
        var doc = await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "un"));
        doc.Document.Insert(2, " deux");
        Assert.True(doc.IsDirty);

        Assert.True(await ws.ViewModel.SaveAsync(doc));
        Assert.False(doc.IsDirty);

        doc.Document.Insert(0, "x");
        Assert.True(doc.IsDirty);
        doc.Document.UndoStack.Undo();
        Assert.False(doc.IsDirty);
    }

    [AvaloniaFact]
    public async Task Save_DoesNotResurrectTheRecoverySnapshot()
    {
        using var ws = new Workspace();
        var doc = await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "un"));
        doc.Document.Insert(2, " deux");

        await ws.ViewModel.SaveAsync(doc);
        await ws.ViewModel.FlushRecoveryAsync(); // the timer armed by the edit

        Assert.Equal(0, ws.RecoveryCount);
    }

    [AvaloniaFact]
    public async Task Recovery_EachTabKeepsItsOwnSnapshot()
    {
        using var ws = new Workspace();
        var a = ws.ViewModel.NewDocument();
        a.Document.Insert(0, "A");
        var b = ws.ViewModel.NewDocument();
        b.Document.Insert(0, "B");

        await ws.ViewModel.FlushRecoveryAsync();

        Assert.Equal(2, ws.RecoveryCount);
    }

    [AvaloniaFact]
    public async Task Save_FileChangedOnDisk_AsksBeforeOverwriting()
    {
        using var ws = new Workspace();
        var path = ws.Write("a.md", "version 1");
        var doc = await ws.ViewModel.OpenOrActivateAsync(path);
        doc.Document.Insert(0, "local ");
        File.WriteAllText(path, "version 2, written by another program");
        ws.Prompts.Confirm = false;

        Assert.False(await ws.ViewModel.SaveAsync(doc));

        Assert.Equal("version 2, written by another program", File.ReadAllText(path));
        Assert.True(doc.IsDirty);
        Assert.Contains(ws.Prompts.Asked, a => a.StartsWith("confirm:"));
    }

    [AvaloniaFact]
    public async Task SaveAs_OverAFileOpenInAnotherTab_IsRefused()
    {
        using var ws = new Workspace();
        await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "A"));
        var b = ws.ViewModel.NewDocument();
        b.Document.Insert(0, "B");
        ws.Prompts.SavePath = ws.PathOf("a.md");

        Assert.False(await ws.ViewModel.SaveAsAsync(b));

        Assert.Equal("A", File.ReadAllText(ws.PathOf("a.md")));
        Assert.Single(ws.Prompts.Errors);
    }

    [AvaloniaFact]
    public async Task Save_KeepsALegacyEncoding()
    {
        using var ws = new Workspace();
        var path = ws.PathOf("latin.md");
        var original = new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n' }; // "café" in Windows-1252
        File.WriteAllBytes(path, original);

        var doc = await ws.ViewModel.OpenOrActivateAsync(path);
        Assert.Equal("café\n", doc.Text);
        Assert.Equal("Windows-1252", doc.Format.DisplayName);

        doc.Document.Insert(doc.Document.TextLength, "été\n");
        await ws.ViewModel.SaveAsync(doc);

        Assert.Equal(
            original.Concat(new byte[] { 0xE9, (byte)'t', 0xE9, (byte)'\n' }).ToArray(),
            File.ReadAllBytes(path));
    }

    [AvaloniaFact]
    public async Task Save_KeepsTheUtf8Bom_AndCrLf()
    {
        using var ws = new Workspace();
        var path = ws.PathOf("bom.md");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("é\r\nb\r\n")).ToArray();
        File.WriteAllBytes(path, bytes);

        var doc = await ws.ViewModel.OpenOrActivateAsync(path);
        Assert.Equal("é\r\nb\r\n", doc.Text);
        doc.Document.Insert(0, "x");
        doc.Document.Remove(0, 1);
        doc.MarkDirty();
        await ws.ViewModel.SaveAsync(doc);

        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [AvaloniaFact]
    public async Task Save_TextTheEncodingCannotHold_OffersUtf8()
    {
        using var ws = new Workspace();
        var path = ws.PathOf("latin.md");
        File.WriteAllBytes(path, new byte[] { 0xE9 });
        var doc = await ws.ViewModel.OpenOrActivateAsync(path);
        doc.Document.Insert(0, "😀");
        ws.Prompts.Confirm = true;

        Assert.True(await ws.ViewModel.SaveAsync(doc));

        Assert.Equal("😀é", File.ReadAllText(path, Encoding.UTF8));
        Assert.Equal("UTF-8", doc.Format.DisplayName);
    }

    [AvaloniaFact]
    public async Task CloseAll_DismissedPrompt_DoesNotClose()
    {
        using var ws = new Workspace();
        ws.ViewModel.NewDocument().Document.Insert(0, "x");
        ws.Prompts.SaveAll = SaveChoice.Cancel;

        Assert.False(await ws.ViewModel.ConfirmCloseAllAsync());
    }

    [AvaloniaFact]
    public async Task Startup_RecoveryPromptDismissed_KeepsTheSnapshots()
    {
        using var ws = new Workspace();
        var doc = ws.ViewModel.NewDocument();
        doc.Document.Insert(0, "non enregistré");
        await ws.ViewModel.FlushRecoveryAsync();

        // Next launch: the user closes the recovery dialog without choosing.
        ws.Prompts.Restore = RecoveryChoice.Later;
        var next = ws.NewViewModel();
        await next.StartupAsync(null);
        Assert.Equal(1, ws.RecoveryCount);

        // The launch after that: they restore.
        ws.Prompts.Restore = RecoveryChoice.Restore;
        var third = ws.NewViewModel();
        await third.StartupAsync(null);
        var restored = Assert.Single(third.Tabs);
        Assert.Equal("non enregistré", restored.Text);
        Assert.True(restored.IsDirty);
    }

    [AvaloniaFact]
    public async Task Startup_RecoveryDiscarded_DeletesTheSnapshots()
    {
        using var ws = new Workspace();
        ws.ViewModel.NewDocument().Document.Insert(0, "x");
        await ws.ViewModel.FlushRecoveryAsync();

        ws.Prompts.Restore = RecoveryChoice.Discard;
        await ws.NewViewModel().StartupAsync(null);

        Assert.Equal(0, ws.RecoveryCount);
    }

    [AvaloniaFact]
    public async Task Startup_UnreadableInitialFile_ReportsIt()
    {
        using var ws = new Workspace();

        await ws.ViewModel.StartupAsync(ws.PathOf("missing.md"));

        Assert.Single(ws.Prompts.Errors);
        Assert.Single(ws.ViewModel.Tabs);
    }

    [AvaloniaFact]
    public async Task Startup_ReopensLastSessionTabs()
    {
        using var ws = new Workspace();
        await ws.ViewModel.OpenOrActivateAsync(ws.Write("a.md", "A"));
        await ws.ViewModel.OpenOrActivateAsync(ws.Write("b.md", "B"));
        ws.ViewModel.SaveSession();

        var next = ws.NewViewModel();
        await next.StartupAsync(null);

        Assert.Equal(new[] { "a.md", "b.md" }, next.Tabs.Select(t => t.FileName));
    }
}
