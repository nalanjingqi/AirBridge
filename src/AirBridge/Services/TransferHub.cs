using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AirBridge.Models;

namespace AirBridge.Services;

public enum ApprovalDecision
{
    AllowOnce,
    TrustDevice,
    Deny
}

public sealed class PendingTransferApproval
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string FileName { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public string Source { get; init; } = "iPhone";
    public string RemoteIp { get; init; } = string.Empty;
    public DateTimeOffset RequestedAt { get; init; } = DateTimeOffset.Now;
    internal TaskCompletionSource<ApprovalDecision> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsCompleted => Tcs.Task.IsCompleted;
    public Task CompletedTask => Tcs.Task;
}

public sealed class ConnectedClientInfo
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string DeviceLabel { get; init; } = "移动设备";
    public string RemoteIp { get; init; } = string.Empty;
    public DateTimeOffset ConnectedAt { get; init; } = DateTimeOffset.Now;
    internal WebSocket Socket { get; init; } = null!;
    internal SemaphoreSlim SendLock { get; } = new(1, 1);
}

public sealed class IntegrityMismatchException : Exception
{
    public IntegrityMismatchException(string message) : base(message) { }
}

public sealed class TransferHub : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _stateLock = new();
    private readonly List<SharedItem> _sharedItems = new();
    private readonly List<ReceivedFileItem> _receivedFiles = new();
    private readonly List<TextMessageItem> _textMessages = new();
    private readonly ConcurrentDictionary<string, UploadSession> _uploadSessions = new();
    private readonly ConcurrentDictionary<string, ReceivedFileItem> _completedUploadsCache = new();
    private readonly ConcurrentQueue<string> _completedUploadsOrder = new();
    private readonly ConcurrentDictionary<string, ConnectedClientInfo> _clients = new();
    private readonly ConcurrentDictionary<string, PendingTransferApproval> _pendingApprovals = new();
    private readonly HashSet<string> _trustedIps = new(StringComparer.OrdinalIgnoreCase);

    private long _intervalTransferredBytes;
    private long _totalSessionTransferredBytes;
    private double _peakBytesPerSecond;

    public AppSettings Settings { get; }
    public BackupIndexService BackupIndex { get; }
    private readonly HistoryStoreService _historyStore;

    public event Action? SharedItemsChanged;
    public event Action? ReceivedFilesChanged;
    public event Action? TextMessagesChanged;
    public event Action? ClientsChanged;
    public event Action? LibraryRootsChanged;
    public event Action<TextMessageItem>? IncomingTextFromPhone;
    public event Action<ReceivedFileItem>? FileReceivedFromPhone;
    public event Action<ReceivedFileItem>? ClipboardImageReceivedFromPhone;
    public event Action<PendingTransferApproval>? TransferApprovalRequested;
    public event Action<string>? StatusNotification;

    private static readonly HashSet<string> SkippedLibraryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN",
        "System Volume Information",
        "desktop.ini",
        "Thumbs.db",
        ".DS_Store",
        ".git"
    };

    public TransferHub(AppSettings settings, string? customBackupIndexPath = null, string? customHistoryPath = null)
    {
        Settings = settings;
        BackupIndex = new BackupIndexService(customBackupIndexPath);
        _historyStore = new HistoryStoreService(customHistoryPath);

        var (savedReceived, savedTexts) = _historyStore.Load();
        lock (_stateLock)
        {
            _receivedFiles.AddRange(savedReceived);
            _textMessages.AddRange(savedTexts);
        }

        LoadPersistedIncompleteSessions();
    }

    public void LoadPersistedIncompleteSessions()
    {
        try
        {
            string saveDir = Settings.SaveDirectory;
            if (!Directory.Exists(saveDir)) return;

            DateTimeOffset expireBefore = DateTimeOffset.UtcNow.AddDays(-7);
            foreach (string metaPath in Directory.EnumerateFiles(saveDir, ".airbridge_*.part.meta.json"))
            {
                var meta = UploadSession.TryReadMetadata(metaPath);
                string partPath = metaPath[..^".meta.json".Length];

                if (meta == null ||
                    string.IsNullOrWhiteSpace(meta.UploadId) ||
                    !File.Exists(partPath) ||
                    meta.LastActivityAt < expireBefore)
                {
                    TryDeleteFile(metaPath);
                    TryDeleteFile(partPath);
                    continue;
                }

                if (_uploadSessions.ContainsKey(meta.UploadId)) continue;

                var session = new UploadSession
                {
                    UploadId = meta.UploadId,
                    FileKey = meta.FileKey,
                    OriginalFileName = meta.OriginalFileName,
                    SafeFileName = meta.SafeFileName,
                    RelativeSubdir = MimeTypeHelper.SanitizeRelativeDirectory(meta.RelativeSubdir, extractDirectoryPart: false),
                    TempFilePath = partPath,
                    TargetDirectory = saveDir,
                    TotalBytes = meta.TotalBytes,
                    ChunkSize = meta.ChunkSize > 0 ? meta.ChunkSize : 8 * 1024 * 1024,
                    TotalChunks = meta.TotalChunks,
                    Source = string.IsNullOrWhiteSpace(meta.Source) ? "iPhone" : meta.Source,
                    CreatedAt = meta.CreatedAt,
                    LastActivityAt = meta.LastActivityAt
                };
                session.RestoreCompletedChunks(meta.CompletedChunks);
                _uploadSessions[session.UploadId] = session;
            }
        }
        catch
        {
            // Non-fatal startup scan failure
        }
    }

    public int GetPendingResumeCount() => _uploadSessions.Count;

    public bool HasResumableSessionFor(string? fileKey, long totalBytes)
    {
        if (string.IsNullOrWhiteSpace(fileKey)) return false;
        long normalized = Math.Max(0, totalBytes);
        string saveDir = Settings.SaveDirectory;
        return _uploadSessions.Values.Any(s =>
            string.Equals(s.FileKey, fileKey, StringComparison.Ordinal) &&
            s.TotalBytes == normalized &&
            string.Equals(s.TargetDirectory, saveDir, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(s.TempFilePath));
    }

    public int ClearPendingResumeCache()
    {
        int removed = 0;
        foreach (var kv in _uploadSessions.ToArray())
        {
            if (CancelUploadSession(kv.Key)) removed++;
        }
        return removed;
    }

    public IReadOnlyList<SharedItem> GetSharedItems()
    {
        lock (_stateLock)
        {
            return _sharedItems.ToList();
        }
    }

    public IReadOnlyList<ReceivedFileItem> GetReceivedFiles()
    {
        lock (_stateLock)
        {
            return _receivedFiles.ToList();
        }
    }

    public IReadOnlyList<TextMessageItem> GetTextMessages()
    {
        lock (_stateLock)
        {
            return _textMessages.ToList();
        }
    }

    public IReadOnlyList<ConnectedClientInfo> GetConnectedClients()
    {
        return _clients.Values.OrderBy(c => c.ConnectedAt).ToList();
    }

    // ---------- Throughput Telemetry (Live Sparkline) ----------

    public void RecordTransferBytes(long bytes)
    {
        if (bytes <= 0) return;
        Interlocked.Add(ref _intervalTransferredBytes, bytes);
        Interlocked.Add(ref _totalSessionTransferredBytes, bytes);
    }

    public (double CurrentBytesPerSecond, double PeakBytesPerSecond, long TotalSessionBytes) SampleThroughput(double intervalSeconds)
    {
        long bytes = Interlocked.Exchange(ref _intervalTransferredBytes, 0);
        double bps = intervalSeconds > 0 ? bytes / intervalSeconds : 0;
        if (bps > _peakBytesPerSecond)
        {
            _peakBytesPerSecond = bps;
        }
        return (bps, _peakBytesPerSecond, Interlocked.Read(ref _totalSessionTransferredBytes));
    }

    // ---------- Receive Confirmation & Trusted Device Management ----------

    public bool IsDeviceTrusted(string? remoteIp)
    {
        if (string.IsNullOrWhiteSpace(remoteIp)) return false;
        lock (_stateLock)
        {
            return _trustedIps.Contains(remoteIp);
        }
    }

    public void TrustDeviceIp(string remoteIp)
    {
        if (string.IsNullOrWhiteSpace(remoteIp)) return;
        lock (_stateLock)
        {
            _trustedIps.Add(remoteIp);
        }
        ClientsChanged?.Invoke();
    }

    public void RevokeDeviceTrust(string remoteIp)
    {
        if (string.IsNullOrWhiteSpace(remoteIp)) return;
        lock (_stateLock)
        {
            _trustedIps.Remove(remoteIp);
        }
        ClientsChanged?.Invoke();
    }

    public async Task<bool> RequestReceiveApprovalAsync(
        string fileName,
        long totalBytes,
        string source,
        string remoteIp,
        CancellationToken ct,
        TimeSpan? timeout = null)
    {
        if (!Settings.RequireConfirmBeforeReceive) return true;
        if (IsDeviceTrusted(remoteIp)) return true;

        var pending = new PendingTransferApproval
        {
            FileName = fileName,
            TotalBytes = totalBytes,
            Source = source,
            RemoteIp = remoteIp
        };
        _pendingApprovals[pending.Id] = pending;

        try
        {
            var handler = TransferApprovalRequested;
            if (handler == null)
            {
                return false;
            }
            handler.Invoke(pending);

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linkedCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
            using var reg = linkedCts.Token.Register(() => pending.Tcs.TrySetResult(ApprovalDecision.Deny));

            ApprovalDecision decision = await pending.Tcs.Task;
            if (decision == ApprovalDecision.TrustDevice && !string.IsNullOrWhiteSpace(remoteIp))
            {
                TrustDeviceIp(remoteIp);
                return true;
            }
            return decision == ApprovalDecision.AllowOnce;
        }
        finally
        {
            _pendingApprovals.TryRemove(pending.Id, out _);
        }
    }

    public bool ResolveApproval(string approvalId, ApprovalDecision decision)
    {
        if (_pendingApprovals.TryRemove(approvalId, out var pending))
        {
            if (decision == ApprovalDecision.TrustDevice && !string.IsNullOrWhiteSpace(pending.RemoteIp))
            {
                TrustDeviceIp(pending.RemoteIp);
                // Auto-approve any other concurrently queued transfer requests from the newly trusted device IP
                foreach (var kv in _pendingApprovals.ToArray())
                {
                    if (string.Equals(kv.Value.RemoteIp, pending.RemoteIp, StringComparison.OrdinalIgnoreCase) &&
                        _pendingApprovals.TryRemove(kv.Key, out var peerPending))
                    {
                        peerPending.Tcs.TrySetResult(ApprovalDecision.AllowOnce);
                    }
                }
            }
            return pending.Tcs.TrySetResult(decision);
        }
        return false;
    }

    public async Task<bool> DisconnectClientAsync(string clientId, bool revokeTrust = false)
    {
        if (!_clients.TryGetValue(clientId, out var client))
        {
            return false;
        }

        if (revokeTrust && !string.IsNullOrWhiteSpace(client.RemoteIp))
        {
            RevokeDeviceTrust(client.RemoteIp);
        }

        try
        {
            byte[] notice = Encoding.UTF8.GetBytes("{\"type\":\"kicked\"}");
            await client.SendLock.WaitAsync(TimeSpan.FromSeconds(2));
            try
            {
                if (client.Socket.State == WebSocketState.Open)
                {
                    await client.Socket.SendAsync(notice, WebSocketMessageType.Text, true, CancellationToken.None);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    // Use CloseOutputAsync (not CloseAsync) so we don't race with the server's active ReceiveAsync loop
                    await client.Socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Disconnected by host", cts.Token);
                }
            }
            finally
            {
                client.SendLock.Release();
            }
        }
        catch
        {
            try { client.Socket.Abort(); } catch { }
        }

        UnregisterClient(clientId);
        return true;
    }

    public List<SharedItem> AddSharedPaths(IEnumerable<string> paths)
    {
        var added = new List<SharedItem>();
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(raw);
            }
            catch
            {
                continue;
            }

            bool isFile = File.Exists(fullPath);
            bool isDir = !isFile && Directory.Exists(fullPath);
            if (!isFile && !isDir) continue;

            lock (_stateLock)
            {
                if (_sharedItems.Any(x => string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            SharedItem item;
            if (isFile)
            {
                var fi = new FileInfo(fullPath);
                item = new SharedItem
                {
                    Name = fi.Name,
                    FullPath = fullPath,
                    IsDirectory = false,
                    SizeBytes = fi.Length,
                    FileCount = 1,
                    MimeType = MimeTypeHelper.GetMimeType(fi.Name)
                };
            }
            else
            {
                var di = new DirectoryInfo(fullPath);
                (long totalSize, int count) = ComputeDirectoryStats(di);
                item = new SharedItem
                {
                    Name = di.Name,
                    FullPath = fullPath,
                    IsDirectory = true,
                    SizeBytes = totalSize,
                    FileCount = count,
                    MimeType = "application/zip"
                };
            }

            lock (_stateLock)
            {
                _sharedItems.Insert(0, item);
            }
            added.Add(item);
        }

        if (added.Count > 0)
        {
            SharedItemsChanged?.Invoke();
            BroadcastEventFireAndForget("shared_updated");
        }
        return added;
    }

    public bool RemoveSharedItem(string id)
    {
        bool removed;
        lock (_stateLock)
        {
            removed = _sharedItems.RemoveAll(x => x.Id == id) > 0;
        }
        if (removed)
        {
            SharedItemsChanged?.Invoke();
            BroadcastEventFireAndForget("shared_updated");
        }
        return removed;
    }

    public void ClearSharedItems()
    {
        bool hadItems;
        lock (_stateLock)
        {
            hadItems = _sharedItems.Count > 0;
            _sharedItems.Clear();
        }
        if (hadItems)
        {
            SharedItemsChanged?.Invoke();
            BroadcastEventFireAndForget("shared_updated");
        }
    }

    public SharedItem? FindSharedItem(string id)
    {
        lock (_stateLock)
        {
            return _sharedItems.FirstOrDefault(x => x.Id == id);
        }
    }

    public void IncrementDownloadCount(string id)
    {
        IncrementDownloadCounts(new[] { id });
    }

    public void IncrementDownloadCounts(IEnumerable<string> ids)
    {
        var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
        if (idSet.Count == 0) return;

        bool changed = false;
        lock (_stateLock)
        {
            foreach (var item in _sharedItems)
            {
                if (idSet.Contains(item.Id))
                {
                    item.DownloadCount++;
                    changed = true;
                }
            }
        }
        if (changed)
        {
            SharedItemsChanged?.Invoke();
            BroadcastEventFireAndForget("shared_updated");
        }
    }

    public FolderListingDto? GetFolderListing(string id)
    {
        var item = FindSharedItem(id);
        if (item == null || !item.IsDirectory || !Directory.Exists(item.FullPath))
        {
            return null;
        }

        var entries = new List<FolderEntryDto>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(item.FullPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(file);
                    string rel = Path.GetRelativePath(item.FullPath, file).Replace('\\', '/');
                    entries.Add(new FolderEntryDto
                    {
                        RelativePath = rel,
                        Name = fi.Name,
                        SizeBytes = fi.Length,
                        MimeType = MimeTypeHelper.GetMimeType(fi.Name)
                    });
                }
                catch
                {
                    // Skip unreadable file
                }
            }
        }
        catch
        {
            // Ignore directory enumeration errors
        }

        return new FolderListingDto
        {
            Id = item.Id,
            Name = item.Name,
            Files = entries
        };
    }

    public string? ResolveSafeFolderEntryPath(string sharedId, string relativePath)
    {
        var item = FindSharedItem(sharedId);
        if (item == null || !item.IsDirectory || !Directory.Exists(item.FullPath))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        string rootFull = Path.GetFullPath(item.FullPath);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
        {
            rootFull += Path.DirectorySeparatorChar;
        }

        string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(rootFull, normalizedRel));
        }
        catch
        {
            return null;
        }

        if (!candidate.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return File.Exists(candidate) ? candidate : null;
    }

    public sealed record DiskSpaceStatus(long AvailableFreeBytes, long TotalBytes, string DriveFormat, string DriveName);

    public DiskSpaceStatus? GetSaveDriveStatus()
    {
        try
        {
            string fullPath = Path.GetFullPath(Settings.SaveDirectory);
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return null;
            return new DiskSpaceStatus(drive.AvailableFreeSpace, drive.TotalSize, drive.DriveFormat, drive.Name);
        }
        catch
        {
            return null;
        }
    }

    public int GetRecommendedChunkSize(long totalBytes)
    {
        string mode = (Settings.ChunkMode ?? "auto").ToLowerInvariant();
        if (mode == "turbo") return 32 * 1024 * 1024;  // 32 MB
        if (mode == "stable") return 8 * 1024 * 1024;  // 8 MB

        // Adaptive sizing balanced for 3-way parallel uploads without exceeding iOS Safari RAM
        if (totalBytes >= 1024L * 1024L * 1024L) return 16 * 1024 * 1024; // >= 1 GB -> 16 MB x 3 parallel = 48 MB in flight
        if (totalBytes >= 64L * 1024L * 1024L) return 8 * 1024 * 1024;    // 64 MB - 1 GB -> 8 MB x 3 parallel
        return 4 * 1024 * 1024;                                           // < 64 MB -> 4 MB chunks
    }

    public void ValidateStorageForUpload(long totalBytes, long alreadySavedBytes = 0)
    {
        if (totalBytes <= 0) return;

        var disk = GetSaveDriveStatus();
        if (disk == null) return;

        // Guard FAT32 4 GiB single-file limit explicitly
        if (string.Equals(disk.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase) && totalBytes >= 4_294_967_295L)
        {
            throw new IOException($"目标磁盘 {disk.DriveName} 为 FAT32 格式，单个文件不能超过 4 GB。请在 Windows 端将保存目录切换到 NTFS 或 exFAT 磁盘。");
        }

        long remainingNeeded = Math.Max(0, totalBytes - alreadySavedBytes);
        const long safetyReserveBytes = 64L * 1024L * 1024L; // Keep 64 MB headroom
        if (remainingNeeded + safetyReserveBytes > disk.AvailableFreeBytes)
        {
            throw new IOException($"Windows 目标磁盘（{disk.DriveName}）剩余空间不足：当前可用 {SharedItem.FormatBytes(disk.AvailableFreeBytes)}，本次传输还需 {SharedItem.FormatBytes(remainingNeeded)}。");
        }
    }

    public (UploadSession Session, ReceivedFileItem Record, bool Resumed) CreateOrResumeUploadSession(
        string rawFileName,
        long totalBytes,
        string source = "iPhone",
        string? fileKey = null,
        string? relativePath = null,
        int? maxChunkSize = null,
        bool allowResume = true)
    {
        string saveDir = Settings.SaveDirectory;
        Directory.CreateDirectory(saveDir);

        long normalizedTotal = Math.Max(0, totalBytes);
        string relativeSubdir = MimeTypeHelper.SanitizeRelativeDirectory(relativePath, extractDirectoryPart: true);

        // Attempt automatic resume if matching incomplete session exists (including persisted sessions across app restarts!)
        if (allowResume && !string.IsNullOrWhiteSpace(fileKey))
        {
            foreach (var existing in _uploadSessions.Values)
            {
                if (string.Equals(existing.FileKey, fileKey, StringComparison.Ordinal) &&
                    existing.TotalBytes == normalizedTotal &&
                    string.Equals(existing.TargetDirectory, saveDir, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(existing.TempFilePath))
                {
                    long confirmed = existing.GetConfirmedBytes();
                    ValidateStorageForUpload(normalizedTotal, confirmed);
                    existing.ResetSpeedWindow();
                    existing.LastActivityAt = DateTimeOffset.UtcNow;

                    ReceivedFileItem? existingRec;
                    lock (_stateLock)
                    {
                        existingRec = _receivedFiles.FirstOrDefault(r => r.Id == existing.UploadId);
                        if (existingRec == null)
                        {
                            existingRec = new ReceivedFileItem
                            {
                                Id = existing.UploadId,
                                FileName = existing.SafeFileName,
                                SavedPath = existing.TempFilePath,
                                TotalBytes = existing.TotalBytes,
                                ReceivedBytes = confirmed,
                                Status = TransferStatus.InProgress,
                                Source = source
                            };
                            _receivedFiles.Insert(0, existingRec);
                            TrimReceivedListLocked();
                        }
                        else
                        {
                            existingRec.Status = TransferStatus.InProgress;
                            existingRec.ReceivedBytes = confirmed;
                            existingRec.ErrorMessage = null;
                        }
                    }

                    ReceivedFilesChanged?.Invoke();
                    return (existing, existingRec, true);
                }
            }
        }

        ValidateStorageForUpload(normalizedTotal);

        string safeName = MimeTypeHelper.SanitizeFileName(rawFileName);
        string uploadId = Guid.NewGuid().ToString("N")[..16];
        string tempPath = Path.Combine(saveDir, $".airbridge_{uploadId}.part");
        int chunkSize = GetRecommendedChunkSize(normalizedTotal);
        if (maxChunkSize is > 0)
        {
            int clampedClientCap = Math.Clamp(maxChunkSize.Value, 1024 * 1024, 32 * 1024 * 1024);
            chunkSize = Math.Min(chunkSize, clampedClientCap);
        }
        int totalChunks = normalizedTotal == 0 ? 0 : (int)((normalizedTotal + chunkSize - 1) / chunkSize);

        var session = new UploadSession
        {
            UploadId = uploadId,
            FileKey = string.IsNullOrWhiteSpace(fileKey) ? null : fileKey,
            OriginalFileName = rawFileName,
            SafeFileName = safeName,
            RelativeSubdir = relativeSubdir,
            TempFilePath = tempPath,
            TargetDirectory = saveDir,
            TotalBytes = normalizedTotal,
            ChunkSize = chunkSize,
            TotalChunks = totalChunks,
            Source = source
        };
        session.PersistMetadata();

        string displayName = string.IsNullOrEmpty(relativeSubdir) ? safeName : $"{relativeSubdir}/{safeName}";
        var record = new ReceivedFileItem
        {
            Id = uploadId,
            FileName = displayName,
            SavedPath = tempPath,
            TotalBytes = session.TotalBytes,
            ReceivedBytes = 0,
            Status = TransferStatus.InProgress,
            Source = source
        };

        _uploadSessions[uploadId] = session;
        lock (_stateLock)
        {
            _receivedFiles.Insert(0, record);
            TrimReceivedListLocked();
        }

        ReceivedFilesChanged?.Invoke();
        BroadcastEventFireAndForget("received_updated");
        return (session, record, false);
    }

    public (UploadSession Session, ReceivedFileItem Record) CreateUploadSession(string rawFileName, long totalBytes, string source = "iPhone")
    {
        var (session, record, _) = CreateOrResumeUploadSession(rawFileName, totalBytes, source, null);
        return (session, record);
    }

    public UploadSession? GetUploadSession(string uploadId)
    {
        _uploadSessions.TryGetValue(uploadId, out var session);
        return session;
    }

    public async Task<(long ReceivedBytes, double SpeedBps)> WriteUploadChunkAsync(
        UploadSession session,
        long offset,
        Stream sourceStream,
        CancellationToken ct,
        int? chunkIndex = null)
    {
        if (offset < 0 || (session.TotalBytes > 0 && offset > session.TotalBytes))
        {
            throw new InvalidOperationException($"无效的分片偏移量 {offset}（文件总大小 {session.TotalBytes} 字节）");
        }

        if (chunkIndex.HasValue)
        {
            if (chunkIndex.Value < 0 || chunkIndex.Value >= session.TotalChunks)
            {
                throw new InvalidOperationException($"无效的分片索引 {chunkIndex.Value}");
            }
            long expectedOffset = (long)chunkIndex.Value * session.ChunkSize;
            if (offset != expectedOffset)
            {
                throw new InvalidOperationException($"分片索引 {chunkIndex.Value} 与偏移量 {offset} 不匹配");
            }
        }

        var handle = session.GetOrOpenHandle();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(UploadSession.StreamBufferSize);
        int inFlightKey = chunkIndex ?? -(int)(offset % int.MaxValue) - 1;
        long written = 0;
        long lastNotifyTick = Environment.TickCount64;

        try
        {
            int read;
            while ((read = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), offset + written, ct);
                written += read;
                RecordTransferBytes(read);
                session.UpdateInFlightProgress(inFlightKey, written, read);

                long now = Environment.TickCount64;
                if (now - lastNotifyTick >= 180)
                {
                    UpdateReceivedProgress(session.UploadId, session.GetDisplayReceivedBytes(), session.GetAverageSpeedBytesPerSecond());
                    lastNotifyTick = now;
                }
            }

            session.ClearInFlight(inFlightKey);

            if (chunkIndex.HasValue)
            {
                long expectedLen = session.GetExpectedChunkLength(chunkIndex.Value);
                if (written != expectedLen)
                {
                    throw new InvalidOperationException($"分片 {chunkIndex.Value} 大小不完整（期望 {expectedLen}，实际 {written}）");
                }
                session.MarkChunkCompleted(chunkIndex.Value);
            }
            else
            {
                session.UpdateSequentialBytes(offset + written);
            }

            long displayBytes = session.GetDisplayReceivedBytes();
            double speed = session.GetAverageSpeedBytesPerSecond();
            UpdateReceivedProgress(session.UploadId, displayBytes, speed);
            return (displayBytes, speed);
        }
        catch
        {
            session.ClearInFlight(inFlightKey);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task HandleWebSocketUploadAsync(
        UploadSession session,
        WebSocket ws,
        CancellationToken ct,
        Action<string>? trace = null)
    {
        const int headerSize = 12; // [4-byte big-endian chunkIndex][8-byte big-endian offset]
        byte[] recvBuffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        byte[] headerBuf = new byte[headerSize];
        int activeChunkIndex = -1;

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                if (!_uploadSessions.ContainsKey(session.UploadId))
                {
                    await SendWsUploadJsonAsync(ws, new { ok = false, fatal = true, error = "上传会话不存在或已取消" }, ct);
                    break;
                }

                WebSocketReceiveResult result = await ws.ReceiveAsync(recvBuffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    string text = Encoding.UTF8.GetString(recvBuffer, 0, result.Count);
                    while (!result.EndOfMessage)
                    {
                        result = await ws.ReceiveAsync(recvBuffer, ct);
                    }
                    if (text.Contains("ping", StringComparison.OrdinalIgnoreCase))
                    {
                        await SendWsUploadJsonAsync(ws, new { type = "pong" }, ct);
                    }
                    continue;
                }

                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    while (!result.EndOfMessage)
                    {
                        result = await ws.ReceiveAsync(recvBuffer, ct);
                    }
                    continue;
                }

                // Read 12-byte big-endian header (handles arbitrary WebSocket fragmentation safely)
                long chunkStartTick = Environment.TickCount64;
                int headerFilled = 0;
                int firstSliceOffset = 0;
                int firstSliceCount = 0;

                if (result.Count > 0)
                {
                    int take = Math.Min(headerSize, result.Count);
                    Buffer.BlockCopy(recvBuffer, 0, headerBuf, 0, take);
                    headerFilled = take;
                    firstSliceOffset = take;
                    firstSliceCount = result.Count - take;
                }

                while (headerFilled < headerSize && !result.EndOfMessage)
                {
                    result = await ws.ReceiveAsync(recvBuffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    int take = Math.Min(headerSize - headerFilled, result.Count);
                    if (take > 0)
                    {
                        Buffer.BlockCopy(recvBuffer, 0, headerBuf, headerFilled, take);
                        headerFilled += take;
                    }
                    firstSliceOffset = take;
                    firstSliceCount = result.Count - take;
                }

                if (headerFilled < headerSize)
                {
                    await SendWsUploadJsonAsync(ws, new { ok = false, error = "无效的二进制分片头" }, ct);
                    continue;
                }

                int chunkIndex = (int)BinaryPrimitives.ReadUInt32BigEndian(headerBuf.AsSpan(0, 4));
                long offset = (long)BinaryPrimitives.ReadUInt64BigEndian(headerBuf.AsSpan(4, 8));

                if (chunkIndex < 0 || chunkIndex >= session.TotalChunks || offset != (long)chunkIndex * session.ChunkSize)
                {
                    while (!result.EndOfMessage)
                    {
                        result = await ws.ReceiveAsync(recvBuffer, ct);
                    }
                    await SendWsUploadJsonAsync(ws, new { ok = false, chunkIndex, error = $"无效的分片索引或偏移量 ({chunkIndex}/{offset})" }, ct);
                    continue;
                }

                var handle = session.GetOrOpenHandle();
                activeChunkIndex = chunkIndex;
                long written = 0;
                long lastNotifyTick = Environment.TickCount64;

                if (firstSliceCount > 0)
                {
                    await RandomAccess.WriteAsync(handle, recvBuffer.AsMemory(firstSliceOffset, firstSliceCount), offset, ct);
                    written += firstSliceCount;
                    RecordTransferBytes(firstSliceCount);
                    session.UpdateInFlightProgress(chunkIndex, written, firstSliceCount);
                }

                while (!result.EndOfMessage)
                {
                    result = await ws.ReceiveAsync(recvBuffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (result.Count > 0)
                    {
                        await RandomAccess.WriteAsync(handle, recvBuffer.AsMemory(0, result.Count), offset + written, ct);
                        written += result.Count;
                        RecordTransferBytes(result.Count);
                        session.UpdateInFlightProgress(chunkIndex, written, result.Count);

                        long now = Environment.TickCount64;
                        if (now - lastNotifyTick >= 180)
                        {
                            UpdateReceivedProgress(session.UploadId, session.GetDisplayReceivedBytes(), session.GetAverageSpeedBytesPerSecond());
                            lastNotifyTick = now;
                        }
                    }
                }

                session.ClearInFlight(chunkIndex);
                activeChunkIndex = -1;

                long expectedLen = session.GetExpectedChunkLength(chunkIndex);
                if (written != expectedLen)
                {
                    trace?.Invoke($"WS_CHUNK_SHORT id={session.UploadId} idx={chunkIndex} got={written} exp={expectedLen}");
                    await SendWsUploadJsonAsync(ws, new { ok = false, chunkIndex, error = $"分片 {chunkIndex} 大小不完整（期望 {expectedLen}，实际 {written}）" }, ct);
                    continue;
                }

                session.MarkChunkCompleted(chunkIndex);
                long displayBytes = session.GetDisplayReceivedBytes();
                double speed = session.GetAverageSpeedBytesPerSecond();
                UpdateReceivedProgress(session.UploadId, displayBytes, speed);

                long elapsedMs = Math.Max(1, Environment.TickCount64 - chunkStartTick);
                trace?.Invoke($"WS_CHUNK_OK id={session.UploadId} idx={chunkIndex}/{session.TotalChunks} bytes={written} ms={elapsedMs}");

                await SendWsUploadJsonAsync(ws, new
                {
                    ok = true,
                    chunkIndex,
                    receivedBytes = displayBytes,
                    totalBytes = session.TotalBytes,
                    speedBps = Math.Round(speed)
                }, ct);
            }
        }
        finally
        {
            if (activeChunkIndex >= 0)
            {
                session.ClearInFlight(activeChunkIndex);
            }
            ArrayPool<byte>.Shared.Return(recvBuffer);
        }
    }

    private static async Task SendWsUploadJsonAsync(WebSocket ws, object payload, CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open) return;
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    public ReceivedFileItem CompleteUploadSession(string uploadId, bool isClipboardImage = false, string? expectedSha256 = null)
    {
        // Idempotent retry support: if client retried /complete after a dropped Wi-Fi response, return the saved record!
        if (_completedUploadsCache.TryGetValue(uploadId, out var alreadyCompleted))
        {
            return alreadyCompleted;
        }

        if (!_uploadSessions.TryGetValue(uploadId, out var session))
        {
            throw new KeyNotFoundException("找不到对应的上传会话");
        }

        if (session.HasCompletedChunks())
        {
            int[] missing = session.GetMissingChunks();
            if (missing.Length > 0)
            {
                throw new InvalidOperationException($"尚有 {missing.Length} 个分片未完成传输，无法合并保存");
            }
        }
        else if (session.TotalBytes > 0 && session.GetConfirmedBytes() < session.TotalBytes)
        {
            throw new InvalidOperationException(
                $"文件尚未传输完整（已接收 {session.GetConfirmedBytes()} / {session.TotalBytes} 字节），无法合并保存");
        }

        string? movedFinalPath = null;
        try
        {
            // Ensure empty 0-byte files are also materialized on disk
            if (!File.Exists(session.TempFilePath))
            {
                session.GetOrOpenHandle();
            }

            session.CloseHandle();

            // End-to-end SHA-256 verification before committing to final destination when client provides expected hash
            string? verifiedHash = null;
            bool? integrityVerified = null;
            string normalizedExpected = (expectedSha256 ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedExpected.Length == 64)
            {
                string actualHash = ComputeFileSha256Hex(session.TempFilePath);
                if (!string.Equals(actualHash, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IntegrityMismatchException(
                        $"SHA-256 完整性校验失败（期望 {normalizedExpected[..12]}…，实际 {actualHash[..12]}…），已自动丢弃损坏文件，请重新传输");
                }
                verifiedHash = actualHash;
                integrityVerified = true;
            }

            string targetDir;
            if (!string.IsNullOrWhiteSpace(session.RelativeSubdir))
            {
                // Preserve exact uploaded folder structure strictly inside base save directory
                targetDir = MimeTypeHelper.ResolveSafeSubdirectory(session.TargetDirectory, session.RelativeSubdir);
                Directory.CreateDirectory(targetDir);
            }
            else
            {
                targetDir = MediaOrganizerService.ResolveTargetDirectory(
                    session.TargetDirectory,
                    session.SafeFileName,
                    Settings.AutoOrganizeReceivedFiles);
            }

            string finalPath = MoveFileWithAntivirusRetry(session.TempFilePath, targetDir, session.SafeFileName);
            movedFinalPath = finalPath;
            _uploadSessions.TryRemove(uploadId, out _);
            session.DeleteMetadataFile();
            long finalSize = new FileInfo(finalPath).Length;

            if (!string.IsNullOrWhiteSpace(session.FileKey))
            {
                BackupIndex.RecordBackedUp(session.FileKey);
            }

            if (Settings.AutoConvertHeicToJpg && MediaOrganizerService.IsHeicFile(finalPath))
            {
                string capturedPath = finalPath;
                _ = Task.Run(() =>
                {
                    var (ok, jpgPath, err) = MediaOrganizerService.TryConvertHeicToJpgSidecar(capturedPath);
                    if (ok && !string.IsNullOrEmpty(jpgPath))
                    {
                        StatusNotification?.Invoke($"HEIC 已同时另存兼容 JPG：{Path.GetFileName(jpgPath)}");
                    }
                    else if (!string.IsNullOrEmpty(err))
                    {
                        StatusNotification?.Invoke(err);
                    }
                });
            }

            string finalDisplayName = string.IsNullOrWhiteSpace(session.RelativeSubdir)
                ? Path.GetFileName(finalPath)
                : $"{session.RelativeSubdir}/{Path.GetFileName(finalPath)}";

            ReceivedFileItem? completedRecord;
            lock (_stateLock)
            {
                completedRecord = _receivedFiles.FirstOrDefault(r => r.Id == uploadId);
                if (completedRecord != null)
                {
                    completedRecord.FileName = finalDisplayName;
                    completedRecord.SavedPath = finalPath;
                    completedRecord.ReceivedBytes = finalSize;
                    completedRecord.TotalBytes = Math.Max(completedRecord.TotalBytes, finalSize);
                    completedRecord.Status = TransferStatus.Completed;
                    completedRecord.CompletedAt = DateTimeOffset.Now;
                    completedRecord.Sha256Hex = verifiedHash;
                    completedRecord.IntegrityVerified = integrityVerified;
                }
            }

            completedRecord ??= new ReceivedFileItem
            {
                Id = uploadId,
                FileName = finalDisplayName,
                SavedPath = finalPath,
                ReceivedBytes = finalSize,
                TotalBytes = finalSize,
                Status = TransferStatus.Completed,
                CompletedAt = DateTimeOffset.Now,
                Source = session.Source,
                Sha256Hex = verifiedHash,
                IntegrityVerified = integrityVerified
            };

            CacheCompletedUpload(uploadId, completedRecord);
            PersistHistorySnapshot();

            // Compute server-side SHA-256 fingerprint asynchronously when client didn't supply expected hash
            if (string.IsNullOrEmpty(verifiedHash) && finalSize <= 2L * 1024L * 1024L * 1024L)
            {
                string capturedFinalPath = finalPath;
                string capturedId = uploadId;
                _ = Task.Run(() =>
                {
                    try
                    {
                        string hash = ComputeFileSha256Hex(capturedFinalPath);
                        bool updated = false;
                        lock (_stateLock)
                        {
                            var rec = _receivedFiles.FirstOrDefault(r => r.Id == capturedId);
                            if (rec != null && string.IsNullOrEmpty(rec.Sha256Hex))
                            {
                                rec.Sha256Hex = hash;
                                updated = true;
                            }
                        }
                        if (updated)
                        {
                            PersistHistorySnapshot();
                            ReceivedFilesChanged?.Invoke();
                            BroadcastEventFireAndForget("received_updated");
                        }
                    }
                    catch
                    {
                        // Non-fatal background hash error
                    }
                });
            }

            ReceivedFilesChanged?.Invoke();
            FileReceivedFromPhone?.Invoke(completedRecord);
            if (isClipboardImage)
            {
                ClipboardImageReceivedFromPhone?.Invoke(completedRecord);
            }
            BroadcastEventFireAndForget("received_updated");
            session.Dispose();
            return completedRecord;
        }
        catch (IntegrityMismatchException ex)
        {
            // Corrupted payload: remove session and clean up temporary file so next retry uploads clean data
            _uploadSessions.TryRemove(uploadId, out _);
            MarkUploadFailed(uploadId, ex.Message);
            TryDeleteFile(session.TempFilePath);
            if (!string.IsNullOrEmpty(movedFinalPath)) TryDeleteFile(movedFinalPath);
            session.DeleteMetadataFile();
            session.Dispose();
            throw;
        }
        catch
        {
            // Transient I/O error (e.g. antivirus briefly locking a multi-GB video):
            // NEVER destroy the completed .part file or remove the resumable session so client retry succeeds!
            throw;
        }
    }

    private void CacheCompletedUpload(string uploadId, ReceivedFileItem record)
    {
        _completedUploadsCache[uploadId] = record;
        _completedUploadsOrder.Enqueue(uploadId);
        while (_completedUploadsOrder.Count > 120 && _completedUploadsOrder.TryDequeue(out string? oldId))
        {
            _completedUploadsCache.TryRemove(oldId, out _);
        }
    }

    private static string MoveFileWithAntivirusRetry(string sourceTempPath, string targetDir, string safeFileName)
    {
        int[] delaysMs = { 120, 220, 350, 500, 700, 900, 1100, 1300 };
        for (int attempt = 0; ; attempt++)
        {
            string finalPath = MimeTypeHelper.GetUniqueFilePath(targetDir, safeFileName);
            try
            {
                File.Move(sourceTempPath, finalPath, overwrite: false);
                return finalPath;
            }
            catch (IOException) when (attempt < delaysMs.Length && File.Exists(sourceTempPath))
            {
                Thread.Sleep(delaysMs[attempt]);
            }
            catch (UnauthorizedAccessException) when (attempt < delaysMs.Length && File.Exists(sourceTempPath))
            {
                Thread.Sleep(delaysMs[attempt]);
            }
        }
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, UploadSession.StreamBufferSize, FileOptions.SequentialScan);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public bool CancelUploadSession(string uploadId)
    {
        if (!_uploadSessions.TryRemove(uploadId, out var session))
        {
            return false;
        }

        try
        {
            session.CloseHandle();
            TryDeleteFile(session.TempFilePath);
            session.DeleteMetadataFile();

            lock (_stateLock)
            {
                var record = _receivedFiles.FirstOrDefault(r => r.Id == uploadId);
                if (record != null)
                {
                    record.Status = TransferStatus.Cancelled;
                    record.SpeedBytesPerSecond = 0;
                }
            }
        }
        finally
        {
            session.Dispose();
        }

        ReceivedFilesChanged?.Invoke();
        BroadcastEventFireAndForget("received_updated");
        return true;
    }

    public async Task<ReceivedFileItem> SaveDirectStreamAsync(
        string rawFileName,
        Stream sourceStream,
        long contentLength,
        string source,
        CancellationToken ct,
        bool isClipboardImage = false,
        string? fileKey = null,
        string? relativePath = null,
        string? expectedSha256 = null)
    {
        (UploadSession session, _, _) = CreateOrResumeUploadSession(
            rawFileName,
            contentLength,
            source,
            fileKey: fileKey,
            relativePath: relativePath,
            allowResume: false);
        try
        {
            await WriteUploadChunkAsync(session, 0, sourceStream, ct);
            return await Task.Run(() => CompleteUploadSession(session.UploadId, isClipboardImage, expectedSha256));
        }
        catch
        {
            CancelUploadSession(session.UploadId);
            throw;
        }
    }

    public void ClearCompletedReceivedFiles()
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _receivedFiles.RemoveAll(r => r.Status != TransferStatus.InProgress) > 0;
        }
        if (changed)
        {
            PersistHistorySnapshot();
            ReceivedFilesChanged?.Invoke();
            BroadcastEventFireAndForget("received_updated");
        }
    }

    public TextMessageItem AddTextMessage(string content, string sender)
    {
        var msg = new TextMessageItem
        {
            Content = content,
            Sender = sender,
            CreatedAt = DateTimeOffset.Now
        };

        lock (_stateLock)
        {
            _textMessages.Insert(0, msg);
            if (_textMessages.Count > 150)
            {
                _textMessages.RemoveRange(150, _textMessages.Count - 150);
            }
        }

        PersistHistorySnapshot();
        TextMessagesChanged?.Invoke();
        if (!string.Equals(sender, "Windows", StringComparison.OrdinalIgnoreCase))
        {
            IncomingTextFromPhone?.Invoke(msg);
        }

        BroadcastEventFireAndForget("text_added", new
        {
            message = ToDto(msg)
        });

        return msg;
    }

    public bool RemoveTextMessage(string id)
    {
        bool removed;
        lock (_stateLock)
        {
            removed = _textMessages.RemoveAll(t => t.Id == id) > 0;
        }
        if (removed)
        {
            PersistHistorySnapshot();
            TextMessagesChanged?.Invoke();
            BroadcastEventFireAndForget("text_updated");
        }
        return removed;
    }

    private void PersistHistorySnapshot()
    {
        List<ReceivedFileItem> receivedCopy;
        List<TextMessageItem> textCopy;
        lock (_stateLock)
        {
            receivedCopy = _receivedFiles.ToList();
            textCopy = _textMessages.ToList();
        }
        _historyStore.Save(receivedCopy, textCopy);
    }

    public ConnectedClientInfo RegisterClient(WebSocket socket, string userAgent, string remoteIp)
    {
        var info = new ConnectedClientInfo
        {
            Socket = socket,
            DeviceLabel = ParseDeviceLabel(userAgent),
            RemoteIp = remoteIp
        };
        _clients[info.Id] = info;
        ClientsChanged?.Invoke();
        BroadcastEventFireAndForget("clients_updated");
        return info;
    }

    public void UnregisterClient(string clientId)
    {
        if (_clients.TryRemove(clientId, out _))
        {
            // Do not Dispose client.SendLock here: concurrent BroadcastEventAsync / pong tasks may still hold/await it.
            // SemaphoreSlim without AvailableWaitHandle accessed holds no unmanaged OS handle and is safely reclaimed by GC.
            ClientsChanged?.Invoke();
            BroadcastEventFireAndForget("clients_updated");
        }
    }

    public object BuildClientStatePayload()
    {
        List<SharedItemDto> shared;
        List<ReceivedFileDto> received;
        List<TextMessageDto> texts;

        lock (_stateLock)
        {
            shared = _sharedItems.Select(ToDto).ToList();
            received = _receivedFiles.Take(40).Select(ToDto).ToList();
            texts = _textMessages.Select(ToDto).ToList();
        }

        var disk = GetSaveDriveStatus();
        return new
        {
            deviceName = Settings.DeviceName,
            connectedClients = _clients.Count,
            freeDiskBytes = disk?.AvailableFreeBytes ?? -1,
            driveFormat = disk?.DriveFormat ?? string.Empty,
            chunkMode = Settings.ChunkMode,
            mdnsHost = $"{MdnsResponderService.SanitizeHostLabel(Settings.MdnsHostName)}.local",
            preferMdns = Settings.PreferMdnsAddress,
            requireConfirm = Settings.RequireConfirmBeforeReceive,
            enableHttps = Settings.EnableHttps,
            autoSyncClipboard = Settings.AutoSyncClipboardToPhone,
            language = LocalizationService.NormalizeLanguage(Settings.Language),
            backupIndexCount = BackupIndex.Count,
            port = Settings.Port,
            sharedItems = shared,
            receivedFiles = received,
            textMessages = texts,
            libraryRoots = GetLibraryRoots()
        };
    }

    // ---------- Authorized Shared Media / Document Library (Read-Only Sandbox) ----------

    public static string ComputeLibraryRootId(string normalizedFullPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedFullPath.ToUpperInvariant()));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public List<LibraryRootDto> GetLibraryRoots()
    {
        var result = new List<LibraryRootDto>();
        lock (_stateLock)
        {
            Settings.SharedLibraryFolders ??= new List<string>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in Settings.SharedLibraryFolders)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string full;
                try { full = NormalizeLibraryRootPath(raw); }
                catch { continue; }

                string id = ComputeLibraryRootId(full);
                if (!seenIds.Add(id)) continue;

                string name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(name)) name = full;

                result.Add(new LibraryRootDto
                {
                    Id = id,
                    Name = name,
                    FullPath = full,
                    Exists = Directory.Exists(full)
                });
            }
        }
        return result;
    }

    public LibraryRootDto? AddLibraryRoot(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return null;
        string full;
        try
        {
            full = NormalizeLibraryRootPath(folderPath);
        }
        catch
        {
            return null;
        }

        if (!Directory.Exists(full)) return null;

        string id = ComputeLibraryRootId(full);
        bool added = false;
        lock (_stateLock)
        {
            Settings.SharedLibraryFolders ??= new List<string>();
            if (!Settings.SharedLibraryFolders.Any(p =>
                string.Equals(NormalizeLibraryRootPathSafe(p), full, StringComparison.OrdinalIgnoreCase)))
            {
                Settings.SharedLibraryFolders.Add(full);
                added = true;
            }
        }

        if (added)
        {
            LibraryRootsChanged?.Invoke();
            BroadcastEventFireAndForget("library_updated");
        }

        string name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return new LibraryRootDto
        {
            Id = id,
            Name = string.IsNullOrEmpty(name) ? full : name,
            FullPath = full,
            Exists = true
        };
    }

    public bool RemoveLibraryRoot(string rootId)
    {
        bool removed;
        lock (_stateLock)
        {
            Settings.SharedLibraryFolders ??= new List<string>();
            removed = Settings.SharedLibraryFolders.RemoveAll(p =>
            {
                string norm = NormalizeLibraryRootPathSafe(p);
                return !string.IsNullOrEmpty(norm) &&
                       string.Equals(ComputeLibraryRootId(norm), rootId, StringComparison.OrdinalIgnoreCase);
            }) > 0;
        }

        if (removed)
        {
            LibraryRootsChanged?.Invoke();
            BroadcastEventFireAndForget("library_updated");
        }
        return removed;
    }

    public (string FullPath, string RootName, string NormalizedRelativePath)? ResolveSafeLibraryPath(
        string rootId,
        string? relativePath,
        bool expectDirectory)
    {
        var root = GetLibraryRoots().FirstOrDefault(r => string.Equals(r.Id, rootId, StringComparison.OrdinalIgnoreCase));
        if (root == null || !root.Exists) return null;

        string rootFull = Path.GetFullPath(root.FullPath);
        string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        string cleanRel = (relativePath ?? string.Empty).Replace('\\', '/').Trim().Trim('/');
        if (string.IsNullOrEmpty(cleanRel))
        {
            return expectDirectory && Directory.Exists(rootFull)
                ? (rootFull, root.Name, string.Empty)
                : null;
        }

        // Strict traversal & drive-letter guard
        string[] segments = cleanRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg is "." or ".." || seg.Contains(':'))
            {
                return null;
            }
        }

        string candidate;
        try
        {
            string osRel = string.Join(Path.DirectorySeparatorChar, segments);
            candidate = Path.GetFullPath(Path.Combine(rootFull, osRel));
        }
        catch
        {
            return null;
        }

        if (!candidate.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Verify existence & prevent symlinks/junctions from escaping the authorized root
        FileSystemInfo fsi = expectDirectory ? new DirectoryInfo(candidate) : new FileInfo(candidate);
        if (!fsi.Exists) return null;

        try
        {
            FileSystemInfo? resolved = fsi.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved != null)
            {
                string linkTarget = Path.GetFullPath(resolved.FullName);
                if (!linkTarget.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
                    !linkTarget.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
        }
        catch
        {
            return null;
        }

        string canonicalRel = Path.GetRelativePath(rootFull, candidate).Replace('\\', '/');
        if (canonicalRel == ".") canonicalRel = string.Empty;
        return (candidate, root.Name, canonicalRel);
    }

    public LibraryBrowseResultDto? BrowseLibraryDirectory(string rootId, string? relativePath = null, string? searchQuery = null)
    {
        var resolved = ResolveSafeLibraryPath(rootId, relativePath, expectDirectory: true);
        if (resolved == null) return null;

        var (currentDir, rootName, canonicalRel) = resolved.Value;
        var root = GetLibraryRoots().First(r => string.Equals(r.Id, rootId, StringComparison.OrdinalIgnoreCase));
        string rootFull = Path.GetFullPath(root.FullPath);

        string query = (searchQuery ?? string.Empty).Trim();
        var entries = new List<LibraryEntryDto>();
        bool truncated = false;

        if (string.IsNullOrEmpty(query))
        {
            const int maxNormalEntries = 600;
            var dirInfo = new DirectoryInfo(currentDir);
            var enumOpts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System
            };

            try
            {
                var subDirs = new List<LibraryEntryDto>();
                foreach (var d in dirInfo.EnumerateDirectories("*", enumOpts))
                {
                    if (ShouldSkipLibraryEntry(d.Name, isDir: true)) continue;
                    string rel = Path.GetRelativePath(rootFull, d.FullName).Replace('\\', '/');
                    subDirs.Add(new LibraryEntryDto
                    {
                        Name = d.Name,
                        RelativePath = rel,
                        IsDirectory = true,
                        SizeBytes = 0,
                        ModifiedUnixMs = new DateTimeOffset(d.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                        MimeType = "inode/directory",
                        CanPreview = false,
                        IsThumbImage = false
                    });
                }

                var files = new List<LibraryEntryDto>();
                foreach (var f in dirInfo.EnumerateFiles("*", enumOpts))
                {
                    if (ShouldSkipLibraryEntry(f.Name, isDir: false)) continue;
                    string rel = Path.GetRelativePath(rootFull, f.FullName).Replace('\\', '/');
                    files.Add(BuildLibraryFileDto(f, rel));
                }

                subDirs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

                foreach (var item in subDirs.Concat(files))
                {
                    if (entries.Count >= maxNormalEntries)
                    {
                        truncated = true;
                        break;
                    }
                    entries.Add(item);
                }
            }
            catch
            {
                // Return whatever readable entries were gathered
            }
        }
        else
        {
            // Bounded recursive search inside authorized current directory
            const int maxMatches = 150;
            const int maxVisitedDirs = 4000;
            const int maxDepth = 8;

            var queue = new Queue<(string DirPath, int Depth)>();
            queue.Enqueue((currentDir, 0));
            int visited = 0;

            var enumOpts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System
            };

            while (queue.Count > 0 && entries.Count < maxMatches && visited < maxVisitedDirs)
            {
                var (dir, depth) = queue.Dequeue();
                visited++;

                DirectoryInfo di;
                try { di = new DirectoryInfo(dir); }
                catch { continue; }

                try
                {
                    foreach (var f in di.EnumerateFiles("*", enumOpts))
                    {
                        if (ShouldSkipLibraryEntry(f.Name, isDir: false)) continue;
                        if (f.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            string rel = Path.GetRelativePath(rootFull, f.FullName).Replace('\\', '/');
                            entries.Add(BuildLibraryFileDto(f, rel));
                            if (entries.Count >= maxMatches)
                            {
                                truncated = true;
                                break;
                            }
                        }
                    }

                    if (depth < maxDepth && entries.Count < maxMatches)
                    {
                        foreach (var sub in di.EnumerateDirectories("*", enumOpts))
                        {
                            if (ShouldSkipLibraryEntry(sub.Name, isDir: true)) continue;
                            if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                            if (sub.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && entries.Count < maxMatches)
                            {
                                string rel = Path.GetRelativePath(rootFull, sub.FullName).Replace('\\', '/');
                                entries.Add(new LibraryEntryDto
                                {
                                    Name = sub.Name,
                                    RelativePath = rel,
                                    IsDirectory = true,
                                    SizeBytes = 0,
                                    ModifiedUnixMs = new DateTimeOffset(sub.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                                    MimeType = "inode/directory",
                                    CanPreview = false,
                                    IsThumbImage = false
                                });
                            }

                            queue.Enqueue((sub.FullName, depth + 1));
                        }
                    }
                }
                catch
                {
                    // Skip unreadable branch
                }
            }

            if (visited >= maxVisitedDirs) truncated = true;
        }

        return new LibraryBrowseResultDto
        {
            RootId = rootId,
            RootName = rootName,
            CurrentPath = canonicalRel,
            SearchQuery = query,
            Truncated = truncated,
            Entries = entries
        };
    }

    private static LibraryEntryDto BuildLibraryFileDto(FileInfo f, string rel) => new()
    {
        Name = f.Name,
        RelativePath = rel,
        IsDirectory = false,
        SizeBytes = f.Length,
        ModifiedUnixMs = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
        MimeType = MimeTypeHelper.GetMimeType(f.Name),
        CanPreview = MimeTypeHelper.CanPreviewInIosSafari(f.Name),
        IsThumbImage = MimeTypeHelper.IsBrowserThumbImage(f.Name)
    };

    private static bool ShouldSkipLibraryEntry(string name, bool isDir)
    {
        if (string.IsNullOrEmpty(name)) return true;
        if (SkippedLibraryNames.Contains(name)) return true;
        if (!isDir && name.StartsWith(".airbridge_", StringComparison.OrdinalIgnoreCase) && name.Contains(".part", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private static string NormalizeLibraryRootPath(string path)
    {
        string full = Path.GetFullPath(path.Trim());
        string? root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        return full;
    }

    private static string NormalizeLibraryRootPathSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return NormalizeLibraryRootPath(path); }
        catch { return string.Empty; }
    }

    public void BroadcastEventFireAndForget(string eventType, object? payload = null)
    {
        _ = Task.Run(() => BroadcastEventAsync(eventType, payload));
    }

    public async Task BroadcastEventAsync(string eventType, object? payload = null)
    {
        if (_clients.IsEmpty) return;

        string json = JsonSerializer.Serialize(new
        {
            type = eventType,
            data = payload,
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, JsonOptions);

        byte[] bytes = Encoding.UTF8.GetBytes(json);
        var segment = new ArraySegment<byte>(bytes);

        foreach (var kv in _clients)
        {
            var client = kv.Value;
            if (client.Socket.State != WebSocketState.Open) continue;

            try
            {
                await client.SendLock.WaitAsync();
                try
                {
                    if (client.Socket.State == WebSocketState.Open)
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await client.Socket.SendAsync(segment, WebSocketMessageType.Text, true, cts.Token);
                    }
                }
                finally
                {
                    client.SendLock.Release();
                }
            }
            catch
            {
                // Closed socket will be cleaned up by its receive loop
            }
        }
    }

    private void UpdateReceivedProgress(string uploadId, long receivedBytes, double speedBps)
    {
        bool changed = false;
        lock (_stateLock)
        {
            var record = _receivedFiles.FirstOrDefault(r => r.Id == uploadId);
            if (record != null)
            {
                record.ReceivedBytes = receivedBytes;
                record.SpeedBytesPerSecond = speedBps;
                changed = true;
            }
        }
        if (changed)
        {
            ReceivedFilesChanged?.Invoke();
        }
    }

    private void MarkUploadFailed(string uploadId, string error)
    {
        lock (_stateLock)
        {
            var record = _receivedFiles.FirstOrDefault(r => r.Id == uploadId);
            if (record != null)
            {
                record.Status = TransferStatus.Failed;
                record.ErrorMessage = error;
                record.SpeedBytesPerSecond = 0;
            }
        }
        ReceivedFilesChanged?.Invoke();
        BroadcastEventFireAndForget("received_updated");
    }

    private void TrimReceivedListLocked()
    {
        if (_receivedFiles.Count <= 100) return;
        for (int i = _receivedFiles.Count - 1; i >= 0 && _receivedFiles.Count > 100; i--)
        {
            if (_receivedFiles[i].Status != TransferStatus.InProgress)
            {
                _receivedFiles.RemoveAt(i);
            }
        }
    }

    private static (long TotalSize, int Count) ComputeDirectoryStats(DirectoryInfo dir)
    {
        long size = 0;
        int count = 0;
        try
        {
            foreach (var fi in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    size += fi.Length;
                    count++;
                }
                catch
                {
                    // Skip inaccessible files
                }
            }
        }
        catch
        {
            // Skip inaccessible subdirectories
        }
        return (size, count);
    }

    private static string ParseDeviceLabel(string userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return "移动设备";
        string ua = userAgent;
        string device = ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
            : ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad"
            : ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "Mac / iPad"
            : ua.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
            : ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : "设备";

        string browser = ua.Contains("CriOS", StringComparison.OrdinalIgnoreCase) ? "Chrome"
            : ua.Contains("EdgiOS", StringComparison.OrdinalIgnoreCase) ? "Edge"
            : ua.Contains("Safari", StringComparison.OrdinalIgnoreCase) ? "Safari"
            : "浏览器";

        return $"{device} · {browser}";
    }

    private static SharedItemDto ToDto(SharedItem item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        IsDirectory = item.IsDirectory,
        SizeBytes = item.SizeBytes,
        FileCount = item.FileCount,
        MimeType = item.MimeType,
        CanPreview = !item.IsDirectory && MimeTypeHelper.CanPreviewInIosSafari(item.Name),
        AddedAtUnixMs = item.AddedAt.ToUnixTimeMilliseconds(),
        DownloadCount = item.DownloadCount
    };

    private static ReceivedFileDto ToDto(ReceivedFileItem item) => new()
    {
        Id = item.Id,
        FileName = item.FileName,
        TotalBytes = item.TotalBytes,
        ReceivedBytes = item.ReceivedBytes,
        ProgressPercent = Math.Round(item.ProgressPercent, 1),
        SpeedBytesPerSecond = Math.Round(item.SpeedBytesPerSecond),
        Status = item.Status.ToString().ToLowerInvariant(),
        Source = item.Source,
        TimestampUnixMs = (item.CompletedAt ?? item.StartedAt).ToUnixTimeMilliseconds(),
        Sha256Hex = item.Sha256Hex,
        IntegrityVerified = item.IntegrityVerified
    };

    private static TextMessageDto ToDto(TextMessageItem item) => new()
    {
        Id = item.Id,
        Content = item.Content,
        Sender = item.Sender,
        CreatedAtUnixMs = item.CreatedAt.ToUnixTimeMilliseconds()
    };

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }

    public void Dispose()
    {
        // Flush and close open upload handles cleanly WITHOUT deleting .part / .meta.json so uploads resume across restarts!
        foreach (var kv in _uploadSessions)
        {
            try
            {
                kv.Value.PersistMetadata();
                kv.Value.CloseHandle();
                kv.Value.Dispose();
            }
            catch
            {
                // Ignore
            }
        }
        _uploadSessions.Clear();

        _clients.Clear();
    }
}
