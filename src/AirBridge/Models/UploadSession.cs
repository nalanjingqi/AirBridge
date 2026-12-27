using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AirBridge.Models;

public sealed class UploadSessionMetadata
{
    public string UploadId { get; set; } = string.Empty;
    public string? FileKey { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string SafeFileName { get; set; } = string.Empty;
    public string RelativeSubdir { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public int ChunkSize { get; set; }
    public int TotalChunks { get; set; }
    public List<int> CompletedChunks { get; set; } = new();
    public string Source { get; set; } = "iPhone";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class UploadSession : IDisposable
{
    public const int StreamBufferSize = 1024 * 1024; // 1 MB sequential/parallel buffer

    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string UploadId { get; init; } = Guid.NewGuid().ToString("N");
    public string? FileKey { get; init; }
    public string OriginalFileName { get; init; } = string.Empty;
    public string SafeFileName { get; init; } = string.Empty;
    public string RelativeSubdir { get; init; } = string.Empty;
    public string TempFilePath { get; init; } = string.Empty;
    public string MetaFilePath => TempFilePath + ".meta.json";
    public string TargetDirectory { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public int ChunkSize { get; init; } = 8 * 1024 * 1024;
    public int TotalChunks { get; init; }
    public string Source { get; init; } = "iPhone";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;

    private readonly object _metaLock = new();
    private readonly HashSet<int> _completedChunks = new();
    private readonly ConcurrentDictionary<int, long> _inFlightBytes = new();
    private long _sequentialBytes;
    private long _sessionStartTick = Environment.TickCount64;
    private long _sessionTransferredBytes;
    private SafeFileHandle? _fileHandle;
    private bool _disposed;

    public bool IsChunkIndexed => TotalChunks > 0 && ChunkSize > 0;

    public void RestoreCompletedChunks(IEnumerable<int> chunks)
    {
        lock (_metaLock)
        {
            _completedChunks.Clear();
            foreach (int idx in chunks)
            {
                if (idx >= 0 && idx < TotalChunks)
                {
                    _completedChunks.Add(idx);
                }
            }
        }
    }

    public SafeFileHandle GetOrOpenHandle()
    {
        lock (_metaLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UploadSession));
            if (_fileHandle == null || _fileHandle.IsClosed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TempFilePath)!);
                _fileHandle = File.OpenHandle(
                    TempFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite,
                    FileOptions.Asynchronous | FileOptions.RandomAccess);
            }
            return _fileHandle;
        }
    }

    public void CloseHandle()
    {
        lock (_metaLock)
        {
            if (_fileHandle != null)
            {
                if (!_fileHandle.IsClosed)
                {
                    RandomAccess.FlushToDisk(_fileHandle);
                }
                _fileHandle.Dispose();
                _fileHandle = null;
            }
        }
    }

    public long GetExpectedChunkLength(int chunkIndex)
    {
        if (chunkIndex < 0 || chunkIndex >= TotalChunks) return 0;
        long start = (long)chunkIndex * ChunkSize;
        return Math.Min(ChunkSize, Math.Max(0, TotalBytes - start));
    }

    public void UpdateInFlightProgress(int key, long bytesWrittenSoFar, long deltaBytes)
    {
        _inFlightBytes[key] = bytesWrittenSoFar;
        if (deltaBytes > 0)
        {
            System.Threading.Interlocked.Add(ref _sessionTransferredBytes, deltaBytes);
        }
        LastActivityAt = DateTimeOffset.UtcNow;
    }

    public void ClearInFlight(int key)
    {
        _inFlightBytes.TryRemove(key, out _);
    }

    public void MarkChunkCompleted(int chunkIndex)
    {
        lock (_metaLock)
        {
            _completedChunks.Add(chunkIndex);
            LastActivityAt = DateTimeOffset.UtcNow;
            PersistMetadataLocked();
        }
    }

    public void UpdateSequentialBytes(long endOffset)
    {
        lock (_metaLock)
        {
            if (endOffset > _sequentialBytes)
            {
                _sequentialBytes = endOffset;
            }
            LastActivityAt = DateTimeOffset.UtcNow;
        }
    }

    public int[] GetCompletedChunksSnapshot()
    {
        lock (_metaLock)
        {
            return _completedChunks.OrderBy(x => x).ToArray();
        }
    }

    public bool HasCompletedChunks()
    {
        lock (_metaLock)
        {
            return _completedChunks.Count > 0;
        }
    }

    public int[] GetMissingChunks()
    {
        lock (_metaLock)
        {
            if (TotalChunks <= 0) return Array.Empty<int>();
            var missing = new List<int>();
            for (int i = 0; i < TotalChunks; i++)
            {
                if (!_completedChunks.Contains(i)) missing.Add(i);
            }
            return missing.ToArray();
        }
    }

    public long GetConfirmedBytes()
    {
        lock (_metaLock)
        {
            if (_completedChunks.Count > 0)
            {
                long sum = 0;
                foreach (int idx in _completedChunks)
                {
                    sum += GetExpectedChunkLength(idx);
                }
                return Math.Min(TotalBytes, sum);
            }
            return _sequentialBytes;
        }
    }

    public long GetDisplayReceivedBytes()
    {
        long confirmed = GetConfirmedBytes();
        long inFlight = 0;
        foreach (var kv in _inFlightBytes)
        {
            inFlight += kv.Value;
        }
        long combined = confirmed + inFlight;
        return TotalBytes > 0 ? Math.Min(TotalBytes, combined) : combined;
    }

    public double GetAverageSpeedBytesPerSecond()
    {
        long transferred = System.Threading.Interlocked.Read(ref _sessionTransferredBytes);
        double elapsedSec = Math.Max(0.05, (Environment.TickCount64 - _sessionStartTick) / 1000.0);
        return transferred / elapsedSec;
    }

    public void ResetSpeedWindow()
    {
        _sessionStartTick = Environment.TickCount64;
        System.Threading.Interlocked.Exchange(ref _sessionTransferredBytes, 0);
    }

    public void PersistMetadata()
    {
        lock (_metaLock)
        {
            PersistMetadataLocked();
        }
    }

    public void DeleteMetadataFile()
    {
        try
        {
            if (File.Exists(MetaFilePath)) File.Delete(MetaFilePath);
        }
        catch { }
    }

    private void PersistMetadataLocked()
    {
        if (string.IsNullOrWhiteSpace(FileKey)) return;
        try
        {
            var meta = new UploadSessionMetadata
            {
                UploadId = UploadId,
                FileKey = FileKey,
                OriginalFileName = OriginalFileName,
                SafeFileName = SafeFileName,
                RelativeSubdir = RelativeSubdir,
                TotalBytes = TotalBytes,
                ChunkSize = ChunkSize,
                TotalChunks = TotalChunks,
                CompletedChunks = _completedChunks.OrderBy(x => x).ToList(),
                Source = Source,
                CreatedAt = CreatedAt,
                LastActivityAt = LastActivityAt
            };
            string json = JsonSerializer.Serialize(meta, MetaJsonOptions);
            File.WriteAllText(MetaFilePath, json);
        }
        catch
        {
            // Ignore non-fatal metadata write issues
        }
    }

    public static UploadSessionMetadata? TryReadMetadata(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath)) return null;
            string json = File.ReadAllText(metaPath);
            return JsonSerializer.Deserialize<UploadSessionMetadata>(json, MetaJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseHandle();
    }
}
