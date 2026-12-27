using System;
using System.Collections.Generic;

namespace AirBridge.Models;

public sealed class SharedItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; set; }
    public int FileCount { get; set; } = 1;
    public string MimeType { get; init; } = "application/octet-stream";
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.Now;
    public int DownloadCount { get; set; }

    public string FormattedSize => FormatBytes(SizeBytes);
    public string KindBadge => IsDirectory ? $"文件夹 · {FileCount} 个文件" : GetExtensionLabel(Name);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes;
        int idx = 0;
        while (val >= 1024 && idx < units.Length - 1)
        {
            val /= 1024;
            idx++;
        }
        return idx == 0 ? $"{val:0} {units[idx]}" : $"{val:0.##} {units[idx]}";
    }

    private static string GetExtensionLabel(string name)
    {
        string ext = System.IO.Path.GetExtension(name);
        return string.IsNullOrWhiteSpace(ext) ? "文件" : ext.TrimStart('.').ToUpperInvariant();
    }
}

public sealed class SharedItemDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; init; }
    public int FileCount { get; init; }
    public string MimeType { get; init; } = string.Empty;
    public bool CanPreview { get; init; }
    public long AddedAtUnixMs { get; init; }
    public int DownloadCount { get; init; }
}

public sealed class FolderEntryDto
{
    public string RelativePath { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string MimeType { get; init; } = string.Empty;
}

public sealed class FolderListingDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<FolderEntryDto> Files { get; init; } = new();
}
