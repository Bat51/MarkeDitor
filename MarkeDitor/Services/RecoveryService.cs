using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MarkeDitor.Services;

/// <summary>Crash-recovery snapshots of unsaved documents, one file each.</summary>
public class RecoveryService
{
    private readonly string _dir;

    public RecoveryService(string? directory = null)
    {
        _dir = directory ?? AppPaths.RecoveryDir;
    }

    private string PathOf(string recoveryId) => Path.Combine(_dir, $"{recoveryId}.recovery");

    public async Task SaveAsync(RecoveryData data)
    {
        Directory.CreateDirectory(_dir);
        data.OwnerPid = Environment.ProcessId;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        await TextFileService.WriteAtomicAsync(PathOf(data.Id), bytes).ConfigureAwait(false);
    }

    public void Delete(string recoveryId)
    {
        try
        {
            var file = PathOf(recoveryId);
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception ex)
        {
            AppLog.Error("delete recovery snapshot", ex);
        }
    }

    /// <summary>
    /// Snapshots left behind by a previous run. Those written by another
    /// instance that is still running are that instance's live documents,
    /// not crash leftovers, and are skipped.
    /// </summary>
    public async Task<List<RecoveryData>> GetPendingAsync()
    {
        var results = new List<RecoveryData>();
        if (!Directory.Exists(_dir)) return results;

        foreach (var file in Directory.GetFiles(_dir, "*.recovery"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file).ConfigureAwait(false);
                var data = JsonSerializer.Deserialize<RecoveryData>(json);
                if (data == null || string.IsNullOrEmpty(data.Content)) continue;
                if (IsOwnedByAnotherLiveInstance(data.OwnerPid)) continue;
                results.Add(data);
            }
            catch (Exception ex)
            {
                AppLog.Error($"read recovery snapshot {file}", ex);
            }
        }

        return results;
    }

    private static bool IsOwnedByAnotherLiveInstance(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var other = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            return !other.HasExited && other.ProcessName == self.ProcessName;
        }
        catch
        {
            return false; // no such process
        }
    }
}

public class RecoveryData
{
    public string Id { get; set; } = string.Empty;
    public string? OriginalPath { get; set; }
    public string FileName { get; set; } = "Untitled";
    public string Content { get; set; } = string.Empty;
    public DateTime SavedAt { get; set; }
    public int OwnerPid { get; set; }
}
