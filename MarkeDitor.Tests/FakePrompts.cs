using MarkeDitor.Services;

namespace MarkeDitor.Tests;

/// <summary>Scripted answers; records what was asked.</summary>
public sealed class FakePrompts : IUserPrompts
{
    public SaveChoice SaveChanges { get; set; } = SaveChoice.Cancel;
    public SaveChoice SaveAll { get; set; } = SaveChoice.Cancel;
    public RecoveryChoice Restore { get; set; } = RecoveryChoice.Later;
    public bool Confirm { get; set; }
    public string? OpenPath { get; set; }
    public string? SavePath { get; set; }

    public List<string> Asked { get; } = new();
    public List<string> Errors { get; } = new();

    public Task<SaveChoice> AskSaveChangesAsync(string fileName)
    {
        Asked.Add($"save:{fileName}");
        return Task.FromResult(SaveChanges);
    }

    public Task<SaveChoice> AskSaveAllAsync(IReadOnlyList<string> fileNames)
    {
        Asked.Add("saveAll");
        return Task.FromResult(SaveAll);
    }

    public Task<RecoveryChoice> AskRestoreAsync(IReadOnlyList<RecoveryData> snapshots)
    {
        Asked.Add("restore");
        return Task.FromResult(Restore);
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText)
    {
        Asked.Add($"confirm:{title}");
        return Task.FromResult(Confirm);
    }

    public Task ShowErrorAsync(string title, string message)
    {
        Errors.Add(title);
        return Task.CompletedTask;
    }

    public Task<string?> PickOpenFileAsync() => Task.FromResult(OpenPath);
    public Task<string?> PickSaveFileAsync(string suggestedFileName) => Task.FromResult(SavePath);
}

/// <summary>A scratch directory and a view model wired to it.</summary>
public sealed class Workspace : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "markeditor-tests-" + Guid.NewGuid().ToString("N"));
    public FakePrompts Prompts { get; } = new();
    public SettingsService Settings { get; }
    public RecoveryService Recovery { get; }
    public MarkeDitor.ViewModels.MainViewModel ViewModel { get; }

    public Workspace()
    {
        Directory.CreateDirectory(Dir);
        Settings = new SettingsService(Path.Combine(Dir, "data"));
        Recovery = new RecoveryService(RecoveryDir);
        ViewModel = NewViewModel();
    }

    public string RecoveryDir => Path.Combine(Dir, "data", "Recovery");

    public MarkeDitor.ViewModels.MainViewModel NewViewModel() =>
        new(new TextFileService(), Recovery, Settings, Prompts, recoveryDelayMs: 60_000);

    public string PathOf(string name) => Path.Combine(Dir, name);

    public string Write(string name, string text)
    {
        var path = PathOf(name);
        File.WriteAllText(path, text);
        return path;
    }

    public int RecoveryCount =>
        Directory.Exists(RecoveryDir) ? Directory.GetFiles(RecoveryDir, "*.recovery").Length : 0;

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); } catch { }
    }
}
