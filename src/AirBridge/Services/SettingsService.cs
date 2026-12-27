using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AirBridge.Models;

namespace AirBridge.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;

    public SettingsService(string? customSettingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsPath))
        {
            _settingsPath = customSettingsPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _settingsPath = Path.Combine(appData, "AirBridge", "settings.json");
        }
    }

    public AppSettings Load()
    {
        AppSettings settings = new();
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    settings = loaded;
                }
            }
        }
        catch
        {
            settings = new AppSettings();
        }

        if (settings.Port < 1024 || settings.Port > 65535)
        {
            settings.Port = 9527;
        }

        if (string.IsNullOrWhiteSpace(settings.SaveDirectory))
        {
            settings.SaveDirectory = AppSettings.GetDefaultSaveDirectory();
        }

        if (string.IsNullOrWhiteSpace(settings.DeviceName))
        {
            settings.DeviceName = Environment.MachineName;
        }

        if (!settings.KeepFixedPin || string.IsNullOrWhiteSpace(settings.Pin) || settings.Pin.Length != 6)
        {
            settings.Pin = GeneratePin();
        }

        EnsureDirectoryExists(settings.SaveDirectory);
        Save(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore write errors in restricted environments
        }
    }

    public static string GeneratePin()
    {
        return RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
    }

    public static void EnsureDirectoryExists(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch
        {
            // Will surface cleanly if save path is unwritable
        }
    }
}
