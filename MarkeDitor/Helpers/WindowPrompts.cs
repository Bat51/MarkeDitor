using Avalonia.Controls;
using MarkeDitor.Services;

namespace MarkeDitor.Helpers;

/// <summary>The real <see cref="IUserPrompts"/>: modal dialogs over the main window.</summary>
public sealed class WindowPrompts : IUserPrompts
{
    private readonly Window _owner;
    private readonly DialogService _dialogs;

    public WindowPrompts(Window owner, DialogService dialogs)
    {
        _owner = owner;
        _dialogs = dialogs;
    }

    private static SaveChoice ToSaveChoice(DialogResult result) => result switch
    {
        DialogResult.Primary => SaveChoice.Save,
        DialogResult.Secondary => SaveChoice.Discard,
        _ => SaveChoice.Cancel, // Cancel, or dismissed without choosing
    };

    public async Task<SaveChoice> AskSaveChangesAsync(string fileName) =>
        ToSaveChoice(await DialogHelper.ShowYesNoCancelAsync(_owner,
            "Modifications non enregistrées",
            $"Enregistrer les modifications de « {fileName} » ?",
            "Enregistrer", "Ne pas enregistrer", "Annuler"));

    public async Task<SaveChoice> AskSaveAllAsync(IReadOnlyList<string> fileNames)
    {
        var names = string.Join("\n", fileNames.Select(n => $"• {n}"));
        var plural = fileNames.Count > 1 ? "s" : string.Empty;
        return ToSaveChoice(await DialogHelper.ShowYesNoCancelAsync(_owner,
            $"{fileNames.Count} document{plural} non sauvegardé{plural}",
            $"Les documents suivants ont des modifications non enregistrées :\n\n{names}\n\nQue souhaitez-vous faire ?",
            "Tout enregistrer", "Ignorer les modifications", "Annuler"));
    }

    public async Task<RecoveryChoice> AskRestoreAsync(IReadOnlyList<RecoveryData> snapshots)
    {
        var list = string.Join("\n", snapshots.Select(r => $"- {r.FileName} ({r.SavedAt:g})"));
        var result = await DialogHelper.ShowYesNoAsync(_owner,
            "Fichiers non sauvegardés trouvés",
            $"Des fichiers ont été récupérés après une fermeture inattendue :\n\n{list}\n\nVoulez-vous les restaurer ?",
            "Restaurer", "Ignorer");
        return result switch
        {
            DialogResult.Primary => RecoveryChoice.Restore,
            DialogResult.Secondary => RecoveryChoice.Discard,
            _ => RecoveryChoice.Later,
        };
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText) =>
        await DialogHelper.ShowYesNoCancelAsync(_owner, title, message, confirmText, "", cancelText)
            == DialogResult.Primary;

    public Task ShowErrorAsync(string title, string message) =>
        DialogHelper.ShowMessageAsync(_owner, title, message);

    public Task<string?> PickOpenFileAsync() => _dialogs.ShowOpenFileDialogAsync();

    public Task<string?> PickSaveFileAsync(string suggestedFileName) =>
        _dialogs.ShowSaveFileDialogAsync(suggestedFileName);
}
