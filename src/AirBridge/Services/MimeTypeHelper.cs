using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AirBridge.Services;

public static class MimeTypeHelper
{
    private static readonly Dictionary<string, string> MimeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".bmp"] = "image/bmp",
        [".heic"] = "image/heic",
        [".heif"] = "image/heif",
        [".ico"] = "image/x-icon",

        [".mp4"] = "video/mp4",
        [".m4v"] = "video/mp4",
        [".mov"] = "video/quicktime",
        [".webm"] = "video/webm",
        [".mkv"] = "video/x-matroska",
        [".avi"] = "video/x-msvideo",

        [".mp3"] = "audio/mpeg",
        [".m4a"] = "audio/mp4",
        [".aac"] = "audio/aac",
        [".wav"] = "audio/wav",
        [".flac"] = "audio/flac",
        [".ogg"] = "audio/ogg",

        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain; charset=utf-8",
        [".md"] = "text/markdown; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".csv"] = "text/csv; charset=utf-8",
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".xml"] = "application/xml; charset=utf-8",

        [".zip"] = "application/zip",
        [".rar"] = "application/vnd.rar",
        [".7z"] = "application/x-7z-compressed",
        [".tar"] = "application/x-tar",
        [".gz"] = "application/gzip",

        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".epub"] = "application/epub+zip",
        [".ipa"] = "application/octet-stream",
        [".apk"] = "application/vnd.android.package-archive"
    };

    private static readonly HashSet<string> PreviewableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".mp4", ".mov", ".m4v", ".mp3", ".m4a", ".wav", ".pdf", ".txt"
    };

    public static string GetMimeType(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && MimeMap.TryGetValue(ext, out string? mime))
        {
            return mime;
        }
        return "application/octet-stream";
    }

    public static bool CanPreviewInIosSafari(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && PreviewableExtensions.Contains(ext);
    }

    public static bool IsBrowserThumbImage(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp";
    }

    /// <summary>
    /// Sanitizes an incoming client-supplied relative path (e.g. "Trip2026/Day1/IMG_01.jpg")
    /// into a safe forward-slash relative directory (e.g. "Trip2026/Day1"), rejecting traversal and reserved names.
    /// </summary>
    public static string SanitizeRelativeDirectory(string? rawRelativePath, bool extractDirectoryPart = true)
    {
        if (string.IsNullOrWhiteSpace(rawRelativePath)) return string.Empty;

        string normalized = rawRelativePath.Replace('\\', '/').Trim().Trim('/');
        if (string.IsNullOrEmpty(normalized)) return string.Empty;

        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int limit = extractDirectoryPart ? parts.Length - 1 : parts.Length;
        if (limit <= 0) return string.Empty;

        char[] invalid = Path.GetInvalidFileNameChars();
        var cleanSegments = new List<string>();
        int totalLen = 0;

        for (int i = 0; i < limit && cleanSegments.Count < 12; i++)
        {
            string rawSeg = parts[i].Trim();
            if (string.IsNullOrEmpty(rawSeg) || rawSeg is "." or ".." || rawSeg.Contains(':'))
            {
                continue;
            }

            var sb = new StringBuilder(rawSeg.Length);
            foreach (char c in rawSeg)
            {
                sb.Append(Array.IndexOf(invalid, c) >= 0 || c < 32 ? '_' : c);
            }

            string seg = sb.ToString().Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(seg) || seg is "." or "..") continue;

            string upperStem = Path.GetFileNameWithoutExtension(seg).ToUpperInvariant();
            if (upperStem is "CON" or "PRN" or "AUX" or "NUL" or
                "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9" or
                "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9")
            {
                seg = "_" + seg;
            }

            if (seg.Length > 60) seg = seg[..60];
            if (totalLen + seg.Length + 1 > 150) break;

            cleanSegments.Add(seg);
            totalLen += seg.Length + 1;
        }

        return string.Join('/', cleanSegments);
    }

    public static string ResolveSafeSubdirectory(string baseDirectory, string? sanitizedRelativeSubdir)
    {
        string baseFull = Path.GetFullPath(baseDirectory);
        if (string.IsNullOrWhiteSpace(sanitizedRelativeSubdir))
        {
            return baseFull;
        }

        string rootWithSep = baseFull.EndsWith(Path.DirectorySeparatorChar)
            ? baseFull
            : baseFull + Path.DirectorySeparatorChar;

        try
        {
            string rel = sanitizedRelativeSubdir.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(baseFull, rel));
            if (candidate.Equals(baseFull, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }
        catch
        {
            // Fallback to base directory
        }

        return baseFull;
    }

    public static string SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return $"file_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        }

        // Strip directory separators from both Windows and Unix paths
        string name = rawName.Trim();
        int lastSlash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (lastSlash >= 0)
        {
            name = name[(lastSlash + 1)..];
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (Array.IndexOf(invalid, c) >= 0 || c < 32)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return $"file_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        }

        // Guard against Windows reserved device names
        string stem = Path.GetFileNameWithoutExtension(cleaned).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or
            "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9" or
            "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9")
        {
            cleaned = "_" + cleaned;
        }

        if (cleaned.Length > 180)
        {
            string ext = Path.GetExtension(cleaned);
            string baseName = Path.GetFileNameWithoutExtension(cleaned);
            int maxBase = Math.Max(1, 180 - ext.Length);
            cleaned = baseName[..Math.Min(baseName.Length, maxBase)] + ext;
        }

        return cleaned;
    }

    public static string GetUniqueFilePath(string directory, string safeFileName)
    {
        Directory.CreateDirectory(directory);
        string candidate = Path.Combine(directory, safeFileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        string stem = Path.GetFileNameWithoutExtension(safeFileName);
        string ext = Path.GetExtension(safeFileName);
        for (int i = 1; i < 10000; i++)
        {
            candidate = Path.Combine(directory, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    public static string BuildContentDisposition(string dispositionType, string fileName)
    {
        // RFC 5987 UTF-8 filename* ensures Chinese and emoji filenames download cleanly in iOS Safari
        string asciiFallback = BuildAsciiFallback(fileName);
        string utf8Encoded = Uri.EscapeDataString(fileName);
        return $"{dispositionType}; filename=\"{asciiFallback}\"; filename*=UTF-8''{utf8Encoded}";
    }

    private static string BuildAsciiFallback(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);
        foreach (char c in fileName)
        {
            if (c >= 32 && c <= 126 && c != '"' && c != '\\' && c != ';')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('_');
            }
        }
        string result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "download.bin" : result;
    }
}
