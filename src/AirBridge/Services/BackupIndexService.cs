using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AirBridge.Services;

/// <summary>
/// Persists a bounded ledger of completed upload file fingerprints (fileKey -> unixMs)
/// so iPhone Incremental Photo Backup automatically skips already-backed-up files even across browsers or restarts.
/// </summary>
public sealed class BackupIndexService
{
    private const int MaxEntries = 10_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly object _lock = new();
    private readonly string _indexPath;
    private readonly Dictionary<string, long> _entries = new(StringComparer.Ordinal);

    public BackupIndexService(string? customIndexPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customIndexPath))
        {
            _indexPath = customIndexPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _indexPath = Path.Combine(appData, "AirBridge", "backup_index.json");
        }
        LoadFromDisk();
    }

    public int Count
    {
        get
        {
            lock (_lock) return _entries.Count;
        }
    }

    public bool Contains(string? fileKey)
    {
        if (string.IsNullOrWhiteSpace(fileKey)) return false;
        lock (_lock) return _entries.ContainsKey(fileKey);
    }

    public List<string> FilterExistingKeys(IEnumerable<string> keys)
    {
        var existing = new List<string>();
        lock (_lock)
        {
            foreach (string key in keys)
            {
                if (!string.IsNullOrWhiteSpace(key) && _entries.ContainsKey(key))
                {
                    existing.Add(key);
                }
            }
        }
        return existing;
    }

    public void RecordBackedUp(string? fileKey)
    {
        if (string.IsNullOrWhiteSpace(fileKey)) return;
        lock (_lock)
        {
            _entries[fileKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_entries.Count > MaxEntries)
            {
                int removeCount = _entries.Count - MaxEntries;
                var oldestKeys = _entries
                    .OrderBy(kv => kv.Value)
                    .Take(removeCount)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (string k in oldestKeys)
                {
                    _entries.Remove(k);
                }
            }
            SaveLocked();
        }
    }

    public int Clear()
    {
        lock (_lock)
        {
            int count = _entries.Count;
            _entries.Clear();
            SaveLocked();
            return count;
        }
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_indexPath)) return;
            string json = File.ReadAllText(_indexPath);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, long>>(json, JsonOptions);
            if (loaded == null) return;

            lock (_lock)
            {
                _entries.Clear();
                foreach (var kv in loaded.Take(MaxEntries))
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        _entries[kv.Key] = kv.Value;
                    }
                }
            }
        }
        catch
        {
            // Ignore corrupted backup index and start cleanly
        }
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_indexPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tempPath = _indexPath + ".tmp";
            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _indexPath, overwrite: true);
        }
        catch
        {
            // Non-fatal persistence error
        }
    }
}
