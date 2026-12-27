using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AirBridge.Models;

namespace AirBridge.Services;

public sealed class PeerStatusInfo
{
    public string DeviceName { get; init; } = "AirBridge PC";
    public bool RequirePin { get; init; }
    public bool Authenticated { get; init; }
    public bool EnableHttps { get; init; }
    public int Port { get; init; }
}

/// <summary>
/// Pure-C# PC-to-PC LAN AirDrop client that sends files (chunked + SHA-256 verified)
/// and clipboard text directly to another discovered AirBridge instance.
/// </summary>
public static class PeerTransferClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static HttpClient CreateLanHttpClient(string baseUrl, string? pinToken, TimeSpan? timeout = null)
    {
        var handler = new HttpClientHandler
        {
            // LAN peer HTTPS uses AirBridge's local self-signed Root CA
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/')),
            Timeout = timeout ?? Timeout.InfiniteTimeSpan
        };
        if (!string.IsNullOrWhiteSpace(pinToken))
        {
            client.DefaultRequestHeaders.Add("X-AirBridge-Token", pinToken.Trim());
        }
        return client;
    }

    public static async Task<PeerStatusInfo?> ProbePeerAsync(string baseUrl, string? pinToken = null, CancellationToken ct = default)
    {
        try
        {
            using var client = CreateLanHttpClient(baseUrl, pinToken, TimeSpan.FromSeconds(4));
            var res = await client.GetAsync("/api/auth/status", ct);
            if (!res.IsSuccessStatusCode) return null;
            string json = await res.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<PeerStatusInfo>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<(bool Ok, string Message)> SendTextToPeerAsync(
        string baseUrl,
        string? pinToken,
        string content,
        string senderName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content)) return (false, "文字内容为空");

        try
        {
            using var client = CreateLanHttpClient(baseUrl, pinToken, TimeSpan.FromSeconds(10));
            string payload = JsonSerializer.Serialize(new { content }, JsonOptions);
            var res = await client.PostAsync("/api/text", new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return (false, "对方需要 6 位连接安全码（PIN 不正确）");
            }
            if (!res.IsSuccessStatusCode)
            {
                return (false, $"发送失败（HTTP {(int)res.StatusCode}）");
            }
            return (true, "已发送文字到目标电脑");
        }
        catch (Exception ex)
        {
            return (false, $"连接目标电脑失败：{ex.Message}");
        }
    }

    public static async Task<(bool Ok, string Message, string? Sha256)> SendFileToPeerAsync(
        string baseUrl,
        string? pinToken,
        string localFilePath,
        string senderDeviceName,
        Action<double, double>? onProgress = null, // (percent 0..100, speedBps)
        CancellationToken ct = default)
    {
        if (!File.Exists(localFilePath))
        {
            return (false, "本地文件不存在", null);
        }

        var fi = new FileInfo(localFilePath);
        long totalBytes = fi.Length;
        string fileName = fi.Name;
        string fileKey = $"{fileName}|{totalBytes}|{fi.LastWriteTimeUtc.Ticks}";

        try
        {
            using var client = CreateLanHttpClient(baseUrl, pinToken);

            // 1. Initialize chunked upload session on peer
            string initBody = JsonSerializer.Serialize(new
            {
                fileName,
                totalBytes,
                fileKey,
                source = $"{senderDeviceName} (Windows)"
            }, JsonOptions);

            using var initRes = await client.PostAsync(
                "/api/upload/init",
                new StringContent(initBody, Encoding.UTF8, "application/json"),
                ct);

            string initText = await initRes.Content.ReadAsStringAsync(ct);
            if (initRes.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return (false, "目标电脑需要正确的 6 位连接安全码", null);
            }
            if (initRes.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return (false, "目标电脑拒绝接收该文件或确认超时", null);
            }
            if (!initRes.IsSuccessStatusCode)
            {
                return (false, $"初始化传输失败（HTTP {(int)initRes.StatusCode}）", null);
            }

            using var initDoc = JsonDocument.Parse(initText);
            string uploadId = initDoc.RootElement.GetProperty("uploadId").GetString()!;
            int chunkSize = initDoc.RootElement.TryGetProperty("chunkSize", out var csProp) && csProp.GetInt32() > 0
                ? csProp.GetInt32()
                : 8 * 1024 * 1024;
            int totalChunks = initDoc.RootElement.TryGetProperty("totalChunks", out var tcProp)
                ? tcProp.GetInt32()
                : (totalBytes == 0 ? 0 : (int)((totalBytes + chunkSize - 1) / chunkSize));

            // 2. Stream file chunks while computing incremental SHA-256 on the fly (single pass!)
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, UploadSession.StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

            long sentBytes = 0;
            long startTick = Environment.TickCount64;
            byte[] chunkBuffer = new byte[Math.Min(chunkSize, (int)Math.Max(1, Math.Min(totalBytes, chunkSize)))];

            for (int idx = 0; idx < totalChunks; idx++)
            {
                ct.ThrowIfCancellationRequested();
                long offset = (long)idx * chunkSize;
                int expected = (int)Math.Min(chunkSize, totalBytes - offset);
                if (chunkBuffer.Length < expected) chunkBuffer = new byte[expected];

                int filled = 0;
                while (filled < expected)
                {
                    int n = await fs.ReadAsync(chunkBuffer.AsMemory(filled, expected - filled), ct);
                    if (n == 0) break;
                    filled += n;
                }

                sha.AppendData(chunkBuffer, 0, filled);

                using var content = new ByteArrayContent(chunkBuffer, 0, filled);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var putRes = await client.PutAsync($"/api/upload/{uploadId}/chunk?offset={offset}&chunkIndex={idx}", content, ct);
                if (!putRes.IsSuccessStatusCode)
                {
                    return (false, $"分片 {idx + 1}/{totalChunks} 传输失败（HTTP {(int)putRes.StatusCode}）", null);
                }

                sentBytes += filled;
                double elapsedSec = Math.Max(0.05, (Environment.TickCount64 - startTick) / 1000.0);
                double pct = totalBytes > 0 ? (double)sentBytes / totalBytes * 100.0 : 100.0;
                onProgress?.Invoke(Math.Min(100.0, pct), sentBytes / elapsedSec);
            }

            string sha256Hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();

            // 3. Finalize & verify end-to-end SHA-256 on target peer!
            string completeBody = JsonSerializer.Serialize(new { expectedSha256 = sha256Hex }, JsonOptions);
            using var completeRes = await client.PostAsync(
                $"/api/upload/{uploadId}/complete",
                new StringContent(completeBody, Encoding.UTF8, "application/json"),
                ct);

            if (!completeRes.IsSuccessStatusCode)
            {
                string errText = await completeRes.Content.ReadAsStringAsync(ct);
                return (false, $"目标端校验或保存失败（HTTP {(int)completeRes.StatusCode}）：{errText}", null);
            }

            onProgress?.Invoke(100.0, sentBytes / Math.Max(0.05, (Environment.TickCount64 - startTick) / 1000.0));
            return (true, $"已发送 {fileName}（SHA-256 校验通过）", sha256Hex);
        }
        catch (OperationCanceledException)
        {
            return (false, "传输已取消", null);
        }
        catch (Exception ex)
        {
            return (false, $"发送失败：{ex.Message}", null);
        }
    }
}
