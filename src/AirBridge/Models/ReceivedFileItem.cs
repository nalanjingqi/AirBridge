using System;

namespace AirBridge.Models;

public enum TransferStatus
{
    InProgress,
    Completed,
    Cancelled,
    Failed
}

public sealed class ReceivedFileItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string FileName { get; set; } = string.Empty;
    public string SavedPath { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public double SpeedBytesPerSecond { get; set; }
    public TransferStatus Status { get; set; } = TransferStatus.InProgress;
    public string Source { get; set; } = "iPhone";
    public string? ErrorMessage { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Sha256Hex { get; set; }
    public bool? IntegrityVerified { get; set; }

    public double ProgressPercent => TotalBytes <= 0
        ? (Status == TransferStatus.Completed ? 100.0 : 0.0)
        : Math.Clamp((double)ReceivedBytes / TotalBytes * 100.0, 0.0, 100.0);
}

public sealed class ReceivedFileDto
{
    public string Id { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public long ReceivedBytes { get; init; }
    public double ProgressPercent { get; init; }
    public double SpeedBytesPerSecond { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public long TimestampUnixMs { get; init; }
    public string? Sha256Hex { get; init; }
    public bool? IntegrityVerified { get; init; }
}
