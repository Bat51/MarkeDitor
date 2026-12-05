using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MarkeDitor.Helpers;

namespace MarkeDitor.Services;

public class AppSettings
{
    public string FontFamily { get; set; } = "Cascadia Code,Consolas,Menlo,Monospace";
    public double FontSize { get; set; } = 14;
    public string Theme { get; set; } = "Dark";          // "Dark" | "Light" | "System"
    public bool ReopenLastTabs { get; set; } = true;
    public List<string> RecentFiles { get; set; } = new();
    public List<string> LastOpenTabs { get; set; } = new();
    public int MaxRecent { get; set; } = 10;

    // Auto-completion
    public bool AutoCompleteEnabled { get; set; } = true;
    public int AutoCompleteMinChars { get; set; } = 4;

    // Spell check
    public bool SpellCheckEnabled { get; set; } = true;
    public List<string> SpellCheckLanguages { get; set; } = new() { "fr_FR", "en_US" };
    public List<string> CustomDictionary { get; set; } = new();

    // Custom CSS used by File -> Export as HTML. Empty / null means use
    // MarkdownService.DefaultCss.
    public string? CustomExportCss { get; set; }

    // "Split" | "Editor" | "Preview"
    public string ViewMode { get; set; } = "Split";
}

public class SettingsService
{
    private readonly string _dir;
    private readonly string _file;
    private readonly DebounceHelper _saveSoon = new(600);

    // What the lists looked like the last time this instance read or wrote
    // the file: the baseline to tell another instance's additions apart.
    private HashSet<string> _seenRecent = new();
    private HashSet<string> _seenDictionary = new();

    public SettingsService(string? directory = null)
    {
        _dir = directory ?? AppPaths.DataDir;
        _file = Path.Combine(_dir, "settings.json");
    }

    public AppSettings Settings { get; private set; } = new();

    public void Load()
    {
        Settings = ReadFromDisk(quarantineOnError: true) ?? new AppSettings();
        RememberDiskState(Settings);
    }

    private AppSettings? ReadFromDisk(bool quarantineOnError)
    {
        try
        {
            if (!File.Exists(_file)) return null;
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file));
            return loaded == null ? null : Normalize(loaded);
        }
        catch (Exception ex)
        {
            AppLog.Error("read settings.json", ex);
            if (quarantineOnError)
            {
                // Keep the unreadable file: the next Save would otherwise
                // overwrite the recent files and custom dictionary for good.
                try { File.Move(_file, _file + ".bak", overwrite: true); } catch { }
            }
            return null;
        }
    }

    // A hand-edited or older file may carry explicit nulls.
    private static AppSettings Normalize(AppSettings s)
    {
        s.RecentFiles ??= new();
        s.LastOpenTabs ??= new();
        s.SpellCheckLanguages ??= new();
        s.CustomDictionary ??= new();
        s.FontFamily ??= new AppSettings().FontFamily;
        s.Theme ??= "Dark";
        s.ViewMode ??= "Split";
        if (s.FontSize < 6 || s.FontSize > 96) s.FontSize = 14;
        if (s.MaxRecent < 1) s.MaxRecent = 10;
        return s;
    }

    private void RememberDiskState(AppSettings s)
    {
        _seenRecent = new HashSet<string>(s.RecentFiles);
        _seenDictionary = new HashSet<string>(s.CustomDictionary);
    }

    public void Save()
    {
        _saveSoon.Cancel();
        try
        {
            Directory.CreateDirectory(_dir);
            MergeOtherInstanceAdditions();
            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            // Write-then-rename so a crash mid-write can't leave a truncated
            // settings.json behind (rename is atomic on the same filesystem).
            // The temporary name is per-process: two instances saving at
            // once must not share it.
            var tmp = $"{_file}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _file, overwrite: true);
            RememberDiskState(Settings);
        }
        catch (Exception ex)
        {
            // Don't break the app on disk errors, but leave a trace.
            AppLog.Error("write settings.json", ex);
        }
    }

    /// <summary>Coalesces bursts of changes (zoom steps) into one write.</summary>
    public void SaveSoon() => _saveSoon.Debounce(Save);

    // Each double-clicked file starts its own process, all sharing this
    // file. Entries another instance added since we last looked are folded
    // in, so the last writer no longer erases the others' recent files and
    // dictionary words.
    private void MergeOtherInstanceAdditions()
    {
        var disk = ReadFromDisk(quarantineOnError: false);
        if (disk == null) return;

        foreach (var word in disk.CustomDictionary)
            if (!_seenDictionary.Contains(word) && !Settings.CustomDictionary.Contains(word))
                Settings.CustomDictionary.Add(word);

        foreach (var path in disk.RecentFiles)
            if (!_seenRecent.Contains(path) && !Settings.RecentFiles.Contains(path))
                Settings.RecentFiles.Add(path);
        TrimRecent();
    }

    private void TrimRecent()
    {
        var list = Settings.RecentFiles;
        if (list.Count > Settings.MaxRecent)
            list.RemoveRange(Settings.MaxRecent, list.Count - Settings.MaxRecent);
    }

    public void RegisterRecent(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        var list = Settings.RecentFiles;
        list.RemoveAll(p => TextFileService.SamePath(p, path));
        list.Insert(0, path);
        TrimRecent();
        Save();
    }

    public void ClearRecent()
    {
        Settings.RecentFiles.Clear();
        Save();
    }

    public void SaveLastOpenTabs(IEnumerable<string?> filePaths)
    {
        Settings.LastOpenTabs = filePaths.Where(p => !string.IsNullOrEmpty(p))
                                          .Select(p => p!)
                                          .Distinct()
                                          .ToList();
        Save();
    }

    public void AddToCustomDictionary(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        if (Settings.CustomDictionary.Contains(word)) return;
        Settings.CustomDictionary.Add(word);
        Save();
    }
}
