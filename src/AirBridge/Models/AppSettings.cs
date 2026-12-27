using System;
using System.Collections.Generic;
using System.IO;

namespace AirBridge.Models;

public sealed class AppSettings
{
    public int Port { get; set; } = 9527;
    public string SaveDirectory { get; set; } = GetDefaultSaveDirectory();
    public string Pin { get; set; } = string.Empty;
    public bool KeepFixedPin { get; set; } = true;
    public bool RequirePin { get; set; } = true;
    public bool AutoCopyIncomingText { get; set; } = false;
    public bool AutoSyncClipboardToPhone { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public string Theme { get; set; } = "dark"; // "dark" or "light"
    public string Language { get; set; } = "zh"; // "zh" | "en" | "ja"
    public string ChunkMode { get; set; } = "auto"; // "auto" (4-32MB), "turbo" (32MB), "stable" (8MB)
    public string MdnsHostName { get; set; } = "airbridge"; // Resolves as airbridge.local on iPhone Bonjour
    public bool PreferMdnsAddress { get; set; } = true;
    public bool AutoConvertHeicToJpg { get; set; } = false;
    public bool AutoOrganizeReceivedFiles { get; set; } = false;
    public bool AutoOpenReceivedFile { get; set; } = false;
    public bool RequireConfirmBeforeReceive { get; set; } = false;
    public bool EnableHttps { get; set; } = false;
    public string DeviceName { get; set; } = Environment.MachineName;
    public List<string> SharedLibraryFolders { get; set; } = new();

    public static string GetDefaultSaveDirectory()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(userProfile, "Downloads", "AirBridge");
        return downloads;
    }
}
