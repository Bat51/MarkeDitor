using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MarkeDitor.Helpers;
using MarkeDitor.Services;

namespace MarkeDitor.ViewModels;

/// <summary>
/// Owns the open documents and every workflow that can lose data: open,
/// save, close, quit, session restore and crash recovery. It talks to the
/// user only through <see cref="IUserPrompts"/>, so these flows are tested
/// without a window.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly TextFileService _files;
    private readonly RecoveryService _recovery;
    private readonly SettingsService _settings;
    private readonly IUserPrompts _prompts;
    private readonly int _recoveryDelayMs;
    private readonly Dictionary<DocumentViewModel, DebounceHelper> _recoveryTimers = new();

    [ObservableProperty]
    private DocumentViewModel? _activeTab;

    public ObservableCollection<DocumentViewModel> Tabs { get; } = new();

    /// <summary>Raised when the recent-files list changed.</summary>
    public event EventHandler? RecentFilesChanged;

    public MainViewModel(TextFileService files, RecoveryService recovery,
        SettingsService settings, IUserPrompts prompts, int recoveryDelayMs = 5000)
    {
        _files = files;
        _recovery = recovery;
        _settings = settings;
        _prompts = prompts;
        _recoveryDelayMs = recoveryDelayMs;
    }

    #region Tabs

    public DocumentViewModel NewDocument() => AddTab(new DocumentViewModel());

    private DocumentViewModel AddTab(DocumentViewModel doc, bool activate = true)
    {
        doc.Document.TextChanged += (_, _) => OnDocumentTextChanged(doc);
        Tabs.Add(doc);
        if (activate) ActiveTab = doc;
        return doc;
    }

    public DocumentViewModel? FindByPath(string path) =>
        Tabs.FirstOrDefault(t => TextFileService.SamePath(t.FilePath, path));

    #endregion

    #region Open

    /// <summary>
    /// Single entry point for opening a file: a file that is already open is
    /// activated instead of getting a second, competing tab.
    /// </summary>
    public async Task<DocumentViewModel> OpenOrActivateAsync(string path)
    {
        path = TextFileService.NormalizePath(path);
        var existing = FindByPath(path);
        if (existing != null)
        {
            ActiveTab = existing;
            return existing;
        }

        var loaded = await _files.ReadAsync(path);
        var doc = new DocumentViewModel(loaded.Text, path, loaded.Format, loaded.Stamp);

        // Opening a file over the pristine "Untitled" tab replaces it.
        if (Tabs.Count == 1 && Tabs[0] is { FilePath: null, IsDirty: false } blank
            && blank.Document.TextLength == 0)
        {
            DropTab(blank);
        }

        AddTab(doc);
        RegisterRecent(path);
        return doc;
    }

    public async Task OpenWithPickerAsync()
    {
        var path = await _prompts.PickOpenFileAsync();
        if (path != null) await OpenOrActivateAsync(path);
    }

    #endregion

    #region Save

    public Task<bool> SaveAsync(DocumentViewModel doc) =>
        doc.FilePath == null ? SaveAsAsync(doc) : WriteAsync(doc, doc.FilePath);

    public async Task<bool> SaveAsAsync(DocumentViewModel doc)
    {
        var path = await _prompts.PickSaveFileAsync(doc.FileName);
        if (path == null) return false;
        path = TextFileService.NormalizePath(path);

        var other = FindByPath(path);
        if (other != null && other != doc)
        {
            await _prompts.ShowErrorAsync("Enregistrement impossible",
                $"« {other.FileName} » est déjà ouvert dans un autre onglet. Fermez-le ou choisissez un autre nom.");
            return false;
        }

        return await WriteAsync(doc, path);
    }

    private async Task<bool> WriteAsync(DocumentViewModel doc, string path)
    {
        // The file changed on disk since we read it (sync client, another
        // editor): overwriting silently would destroy that version.
        if (TextFileService.SamePath(path, doc.FilePath) && doc.Stamp is { } known
            && FileStamp.Of(path) is { } current && current != known)
        {
            var overwrite = await _prompts.ConfirmAsync("Fichier modifié sur le disque",
                $"« {doc.FileName} » a été modifié en dehors de MarkeDitor depuis son ouverture.\n\n" +
                "Écraser la version du disque avec le contenu de l'éditeur ?",
                "Écraser", "Annuler");
            if (!overwrite) return false;
        }

        var text = doc.Text;
        var format = doc.Format;
        if (!TextFileService.CanEncode(text, format))
        {
            var convert = await _prompts.ConfirmAsync("Encodage insuffisant",
                $"« {doc.FileName} » est encodé en {format.DisplayName}, qui ne peut pas représenter " +
                "certains caractères du document.\n\nEnregistrer en UTF-8 ?",
                "Enregistrer en UTF-8", "Annuler");
            if (!convert) return false;
            format = TextFileFormat.Utf8;
        }

        // Marked as saved *before* the write: a keystroke landing while the
        // write is in flight then shows up as a new change instead of being
        // flagged clean once the await returns.
        doc.MarkSaved();
        FileStamp? stamp;
        try
        {
            stamp = await _files.WriteAsync(path, text, format);
        }
        catch
        {
            doc.MarkDirty();
            throw;
        }

        doc.FilePath = path;
        doc.Format = format;
        doc.Stamp = stamp;
        DropRecovery(doc);
        RegisterRecent(path);
        return true;
    }

    #endregion

    #region Close

    /// <summary>Closes a tab, asking about unsaved changes. False if the user backed out.</summary>
    public async Task<bool> CloseAsync(DocumentViewModel doc)
    {
        if (doc.IsDirty)
        {
            switch (await _prompts.AskSaveChangesAsync(doc.FileName))
            {
                case SaveChoice.Save:
                    if (!await SaveAsync(doc)) return false;
                    break;
                case SaveChoice.Discard:
                    break;
                default:
                    return false;
            }
        }

        DropTab(doc);
        if (Tabs.Count == 0) NewDocument();
        return true;
    }

    private void DropTab(DocumentViewModel doc)
    {
        DropRecovery(doc);
        var index = Tabs.IndexOf(doc);
        if (index < 0) return;
        var wasActive = ActiveTab == doc;
        Tabs.RemoveAt(index);
        if (wasActive)
            ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
    }

    /// <summary>
    /// Called before the window closes. True when it may close: nothing was
    /// dirty, everything was saved, or the user chose to discard.
    /// </summary>
    public async Task<bool> ConfirmCloseAllAsync()
    {
        var dirty = Tabs.Where(t => t.IsDirty).ToList();
        if (dirty.Count > 0)
        {
            switch (await _prompts.AskSaveAllAsync(dirty.Select(t => t.FileName).ToList()))
            {
                case SaveChoice.Save:
                    foreach (var doc in dirty)
                    {
                        ActiveTab = doc;
                        if (!await SaveAsync(doc)) return false;
                    }
                    break;
                case SaveChoice.Discard:
                    break;
                default:
                    return false;
            }
        }

        foreach (var doc in Tabs) DropRecovery(doc);
        return true;
    }

    /// <summary>Remembers the open files for the next launch.</summary>
    public void SaveSession() => _settings.SaveLastOpenTabs(Tabs.Select(t => t.FilePath));

    #endregion

    #region Startup

    public async Task StartupAsync(string? initialFilePath)
    {
        if (!string.IsNullOrEmpty(initialFilePath))
        {
            try
            {
                await OpenOrActivateAsync(initialFilePath);
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error($"open {initialFilePath}", ex);
                await _prompts.ShowErrorAsync("Ouverture impossible",
                    $"{initialFilePath}\n\n{ex.Message}");
            }
        }

        if (await TryRestoreRecoveriesAsync()) return;

        if (_settings.Settings.ReopenLastTabs)
        {
            foreach (var path in _settings.Settings.LastOpenTabs.ToList())
            {
                if (!File.Exists(path)) continue;
                try { await OpenOrActivateAsync(path); }
                catch (Exception ex) { AppLog.Error($"reopen {path}", ex); }
            }
            if (Tabs.Count > 0) ActiveTab = Tabs[0];
        }

        if (Tabs.Count == 0) NewDocument();
    }

    private async Task<bool> TryRestoreRecoveriesAsync()
    {
        var snapshots = await _recovery.GetPendingAsync();
        if (snapshots.Count == 0) return false;

        switch (await _prompts.AskRestoreAsync(snapshots))
        {
            case RecoveryChoice.Restore:
                foreach (var snapshot in snapshots)
                {
                    var doc = new DocumentViewModel(snapshot.Content, snapshot.OriginalPath)
                    {
                        RecoveryId = snapshot.Id,
                    };
                    if (snapshot.OriginalPath == null) doc.FileName = snapshot.FileName;
                    // The snapshot is newer than the file: dirty until saved,
                    // and its recovery file stays until then.
                    doc.MarkDirty();
                    AddTab(doc, activate: false);
                }
                ActiveTab = Tabs[0];
                return true;

            case RecoveryChoice.Discard:
                foreach (var snapshot in snapshots) _recovery.Delete(snapshot.Id);
                return false;

            default:
                // Dismissed without choosing: keep the snapshots, they are
                // offered again on the next launch.
                return false;
        }
    }

    #endregion

    #region Recovery snapshots

    // One timer per document: typing in tab B must not postpone or cancel
    // the pending snapshot of tab A.
    private void OnDocumentTextChanged(DocumentViewModel doc)
    {
        if (!_recoveryTimers.TryGetValue(doc, out var timer))
            _recoveryTimers[doc] = timer = new DebounceHelper(_recoveryDelayMs);
        timer.Debounce(() => WriteRecoveryAsync(doc));
    }

    private async Task WriteRecoveryAsync(DocumentViewModel doc)
    {
        if (!Tabs.Contains(doc)) return;
        if (!doc.IsDirty)
        {
            _recovery.Delete(doc.RecoveryId); // undone back to the saved state
            return;
        }

        await _recovery.SaveAsync(new RecoveryData
        {
            Id = doc.RecoveryId,
            OriginalPath = doc.FilePath,
            FileName = doc.FileName,
            Content = doc.Text,
            SavedAt = DateTime.Now,
        });

        // Saved or closed while the snapshot was being written.
        if (!Tabs.Contains(doc) || !doc.IsDirty) _recovery.Delete(doc.RecoveryId);
    }

    /// <summary>Writes pending snapshots now (tests, and before a risky operation).</summary>
    public async Task FlushRecoveryAsync()
    {
        foreach (var (doc, timer) in _recoveryTimers.ToList())
        {
            if (!timer.IsPending) continue;
            timer.Cancel();
            await WriteRecoveryAsync(doc);
        }
    }

    // Cancelled on save and close: a timer firing afterwards would
    // resurrect the snapshot of a document that is saved or abandoned.
    private void DropRecovery(DocumentViewModel doc)
    {
        if (_recoveryTimers.Remove(doc, out var timer)) timer.Cancel();
        _recovery.Delete(doc.RecoveryId);
    }

    #endregion

    #region Recent files

    public IReadOnlyList<string> RecentFiles => _settings.Settings.RecentFiles;

    private void RegisterRecent(string path)
    {
        _settings.RegisterRecent(path);
        RecentFilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearRecent()
    {
        _settings.ClearRecent();
        RecentFilesChanged?.Invoke(this, EventArgs.Empty);
    }

    #endregion
}
