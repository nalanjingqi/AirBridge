using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AirBridge.Models;

namespace AirBridge.Services;

/// <summary>
/// Lightweight atomic JSON persistence for completed received files and clipboard text messages,
/// so transfer history survives AirBridge restarts cleanly.
/// </summary>
public sealed class HistoryStoreService
{
    private const int MaxReceivedRecords = 300;
    private const int MaxTextRecords = 150;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly object _ioLock = new();
    private readonly string _historyPath;

    public HistoryStoreService(string? customHistoryPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customHistoryPath))
        {
            _historyPath = customHistoryPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _historyPath = Path.Combine(appData, "AirBridge", "history.json");
        }
    }

    public (List<ReceivedFileItem> Received, List<TextMessageItem> Texts) Load()
    {
        try
        {
            if (!File.Exists(_historyPath))
            {
                return (new List<ReceivedFileItem>(), new List<TextMessageItem>());
            }

            string json = File.ReadAllText(_historyPath);
            var snapshot = JsonSerializer.Deserialize<HistorySnapshot>(json, JsonOptions);
            if (snapshot == null)
            {
                return (new List<ReceivedFileItem>(), new List<TextMessageItem>());
            }

            var received = (snapshot.ReceivedFiles ?? new List<ReceivedFileItem>())
                .Where(r => r != null && r.Status == TransferStatus.Completed && !string.IsNullOrWhiteSpace(r.FileName))
                .Take(MaxReceivedRecords)
                .ToList();

            var texts = (snapshot.TextMessages ?? new List<TextMessageItem>())
                .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Content))
                .Take(MaxTextRecords)
                .ToList();

            return (received, texts);
        }
        catch
        {
            return (new List<ReceivedFileItem>(), new List<TextMessageItem>());
        }
    }

    public void Save(IEnumerable<ReceivedFileItem> receivedFiles, IEnumerable<TextMessageItem> textMessages)
    {
        lock (_ioLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_historyPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var snapshot = new HistorySnapshot
                {
                    ReceivedFiles = receivedFiles
                        .Where(r => r.Status == TransferStatus.Completed)
                        .Take(MaxReceivedRecords)
                        .ToList(),
                    TextMessages = textMessages
                        .Take(MaxTextRecords)
                        .ToList()
                };

                string tempPath = _historyPath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot, JsonOptions));
                File.Move(tempPath, _historyPath, overwrite: true);
            }
            catch
            {
                // Ignore non-fatal persistence failure
            }
        }
    }

    private sealed class HistorySnapshot
    {
        public List<ReceivedFileItem>? ReceivedFiles { get; set; }
        public List<TextMessageItem>? TextMessages { get; set; }
    }
}
