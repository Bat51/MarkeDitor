namespace MarkeDitor.Services;

public enum SaveChoice { Save, Discard, Cancel }

public enum RecoveryChoice { Restore, Discard, Later }

/// <summary>
/// Everything the document workflows need to ask the user. Dismissing a
/// prompt without choosing must map to the non-destructive answer
/// (<see cref="SaveChoice.Cancel"/>, <see cref="RecoveryChoice.Later"/>,
/// <c>false</c>, <c>null</c>).
/// </summary>
public interface IUserPrompts
{
    Task<SaveChoice> AskSaveChangesAsync(string fileName);
    Task<SaveChoice> AskSaveAllAsync(IReadOnlyList<string> fileNames);
    Task<RecoveryChoice> AskRestoreAsync(IReadOnlyList<RecoveryData> snapshots);
    Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText);
    Task ShowErrorAsync(string title, string message);
    Task<string?> PickOpenFileAsync();
    Task<string?> PickSaveFileAsync(string suggestedFileName);
}
