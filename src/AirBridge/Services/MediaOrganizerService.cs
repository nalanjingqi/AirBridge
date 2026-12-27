using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace AirBridge.Services;

/// <summary>
/// Handles optional date/category auto-organization and lossless-preserving HEIC -> JPG sidecar conversion via Windows WIC.
/// </summary>
public static class MediaOrganizerService
{
    public static string ResolveTargetDirectory(string baseSaveDirectory, string fileName, bool autoOrganize, DateTimeOffset? timestamp = null)
    {
        if (!autoOrganize)
        {
            return baseSaveDirectory;
        }

        DateTimeOffset now = timestamp ?? DateTimeOffset.Now;
        string monthFolder = now.ToString("yyyy-MM");
        string category = ClassifyFileCategory(fileName);
        string targetDir = Path.Combine(baseSaveDirectory, monthFolder, category);
        Directory.CreateDirectory(targetDir);
        return targetDir;
    }

    public static string ClassifyFileCategory(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".heic" or ".heif" or ".dng" or ".raw" or ".tiff" or ".tif" or ".svg"
                => "照片",
            ".mp4" or ".mov" or ".m4v" or ".mkv" or ".avi" or ".webm" or ".wmv" or ".flv" or ".ts"
                => "视频",
            ".mp3" or ".m4a" or ".wav" or ".flac" or ".aac" or ".ogg" or ".wma" or ".opus"
                => "音频",
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".md" or ".csv" or ".rtf" or ".epub" or ".pages" or ".numbers" or ".key"
                => "文档",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" or ".iso" or ".dmg"
                => "压缩包",
            _ => "其他"
        };
    }

    public static bool IsHeicFile(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".heic" or ".heif";
    }

    /// <summary>
    /// Converts an incoming HEIC/HEIF file to a high-quality JPEG copy right next to it using Windows WIC.
    /// Original HEIC file is always preserved untouched. Fails gracefully if Windows HEIF Image Extensions are not installed.
    /// </summary>
    public static (bool Success, string? JpgPath, string? Error) TryConvertHeicToJpgSidecar(string heicFilePath, int quality = 92)
    {
        if (!IsHeicFile(heicFilePath) || !File.Exists(heicFilePath))
        {
            return (false, null, null);
        }

        try
        {
            string dir = Path.GetDirectoryName(heicFilePath)!;
            string stem = Path.GetFileNameWithoutExtension(heicFilePath);
            string targetJpg = MimeTypeHelper.GetUniqueFilePath(dir, stem + ".jpg");

            using var sourceStream = new FileStream(heicFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(sourceStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return (false, null, "HEIC 图像帧为空");
            }

            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 60, 100) };
            encoder.Frames.Add(BitmapFrame.Create(decoder.Frames[0]));

            using var outStream = new FileStream(targetJpg, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            encoder.Save(outStream);

            return (true, targetJpg, null);
        }
        catch (Exception ex)
        {
            return (false, null, $"未安装系统 HEIF 扩展或解码失败（原 HEIC 已完整保存）：{ex.Message}");
        }
    }
}
