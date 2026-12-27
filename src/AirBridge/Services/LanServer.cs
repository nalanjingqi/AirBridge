using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AirBridge.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace AirBridge.Services;

public sealed class LanServer : IAsyncDisposable
{
    public const int ChunkSizeBytes = 8 * 1024 * 1024; // 8 MB per chunk
    private const string AuthCookieName = "ab_token";
    private static readonly string WebAssetVersion = Guid.NewGuid().ToString("N")[..8];
    private static readonly object TraceLogLock = new();
    private static readonly string TraceLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AirBridge",
        "upload-trace.log");

    private static void LogUploadTrace(string line)
    {
        try
        {
            lock (TraceLogLock)
            {
                string? dir = Path.GetDirectoryName(TraceLogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(TraceLogPath) && new FileInfo(TraceLogPath).Length > 200 * 1024)
                {
                    File.WriteAllText(TraceLogPath, string.Empty, Encoding.UTF8);
                }
                File.AppendAllText(TraceLogPath, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // Non-fatal diagnostic trace
        }
    }

    private static void ApplyUploadResponseHeaders(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (string.Equals(ctx.Request.Query["close"].FirstOrDefault(), "1", StringComparison.Ordinal))
        {
            ctx.Response.Headers.Connection = "close";
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly TransferHub _hub;
    private readonly CertificateService _certService;
    private WebApplication? _app;
    private X509Certificate2? _activeServerCert;

    public int BoundPort { get; private set; }
    public int CertHelperHttpPort { get; private set; }
    public bool IsHttpsActive { get; private set; }
    public bool IsRunning => _app != null;
    public CertificateService Certificates => _certService;

    public LanServer(TransferHub hub, CertificateService? certService = null)
    {
        _hub = hub;
        _certService = certService ?? new CertificateService();
    }

    public async Task<int> StartAsync(int preferredPort, CancellationToken ct = default)
    {
        if (_app != null)
        {
            return BoundPort;
        }

        bool useHttps = _hub.Settings.EnableHttps;
        X509Certificate2? serverCert = null;
        if (useHttps)
        {
            var ips = NetworkService.GetCandidateAdapters().Select(a => a.IpAddress).ToList();
            (serverCert, _) = _certService.EnsureServerCertificate(_hub.Settings.MdnsHostName, ips);
        }

        // Try preferred port first; if busy, try next ports or ephemeral
        Exception? lastError = null;
        int[] candidatePorts = preferredPort == 0
            ? new[] { 0 }
            : Enumerable.Range(preferredPort, 15).Concat(new[] { 0 }).ToArray();

        foreach (int candidate in candidatePorts)
        {
            int certHttpPort = (useHttps && candidate > 0 && candidate < 65534) ? candidate + 1 : 0;
            var app = BuildWebApplication(candidate, serverCert, certHttpPort);
            try
            {
                await app.StartAsync(ct);
                _app = app;
                _activeServerCert = serverCert;
                IsHttpsActive = useHttps;
                (BoundPort, CertHelperHttpPort) = ExtractBoundPorts(app, candidate, useHttps);
                return BoundPort;
            }
            catch (Exception ex)
            {
                lastError = ex;
                await app.DisposeAsync();
            }
        }

        serverCert?.Dispose();
        throw new InvalidOperationException($"无法启动局域网传输服务: {lastError?.Message}", lastError);
    }

    public async Task StopAsync()
    {
        if (_app != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _app.StopAsync(cts.Token);
            }
            catch
            {
                // Ignore shutdown exceptions
            }
            await _app.DisposeAsync();
            _app = null;
            BoundPort = 0;
            CertHelperHttpPort = 0;
            IsHttpsActive = false;
        }
        _activeServerCert?.Dispose();
        _activeServerCert = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private WebApplication BuildWebApplication(int port, X509Certificate2? httpsCert, int certHelperHttpPort)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = null;      // Unlimited upload size (10 GB / 50 GB+ supported)
            kestrel.Limits.MinRequestBodyDataRate = null;  // Never abort slow mobile Wi-Fi uploads
            kestrel.Limits.MinResponseDataRate = null;     // Never abort paused/slow multi-GB downloads to iPhone
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(30);
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(3);

            if (httpsCert != null)
            {
                kestrel.Listen(IPAddress.Any, port, listen => listen.UseHttps(httpsCert));
                if (certHelperHttpPort > 0)
                {
                    // Companion HTTP port solely for easy iPhone Root CA profile download (/ca.cer)
                    kestrel.Listen(IPAddress.Any, certHelperHttpPort);
                }
            }
            else
            {
                kestrel.Listen(IPAddress.Any, port);
            }
        });

        var app = builder.Build();

        // When HTTPS is enabled, restrict the companion HTTP port strictly to /ca.cer & /cert-guide
        // so APIs and file transfers cannot be accessed unencrypted over HTTP.
        if (httpsCert != null && certHelperHttpPort > 0)
        {
            app.Use(async (ctx, next) =>
            {
                if (!ctx.Request.IsHttps)
                {
                    bool isCertHelperPath =
                        ctx.Request.Path.Equals("/ca.cer", StringComparison.OrdinalIgnoreCase) ||
                        ctx.Request.Path.Equals("/cert-guide", StringComparison.OrdinalIgnoreCase);

                    if (isCertHelperPath &&
                        (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
                    {
                        await next();
                        return;
                    }

                    int targetHttpsPort = BoundPort > 0 ? BoundPort : port;
                    if (HttpMethods.IsGet(ctx.Request.Method) &&
                        (ctx.Request.Path == "/" || ctx.Request.Path == "/index.html"))
                    {
                        string host = ctx.Request.Host.Host;
                        string redirectUrl = $"https://{host}:{targetHttpsPort}{ctx.Request.Path}{ctx.Request.QueryString}";
                        ctx.Response.Redirect(redirectUrl, permanent: false);
                        return;
                    }

                    ctx.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    await ctx.Response.WriteAsync(
                        $"{{\"error\":\"已启用 HTTPS 加密模式，请通过 https:// 端口 {targetHttpsPort} 访问，本 HTTP 端口仅提供 /cert-guide 与 /ca.cer 证书安装引导\"}}");
                    return;
                }

                await next();
            });
        }

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(25)
        });

        // Illustrated iOS HTTPS Root CA installation guide (accessible over HTTP companion port without TLS warnings)
        app.MapGet("/cert-guide", (HttpContext ctx) =>
        {
            int targetHttpsPort = BoundPort > 0 ? BoundPort : _hub.Settings.Port;
            string host = ctx.Request.Host.Host;
            string httpsUrl = $"https://{host}:{targetHttpsPort}/";
            string lang = LocalizationService.NormalizeLanguage(ctx.Request.Query["lang"].FirstOrDefault() ?? _hub.Settings.Language);
            string html = BuildCertGuideHtml(httpsUrl, _hub.Settings.DeviceName, lang);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(html, "text/html; charset=utf-8");
        });

        // Root CA profile download endpoint (iOS Safari automatically prompts to install profile!)
        app.MapGet("/ca.cer", (HttpContext ctx) =>
        {
            byte[]? der = _certService.GetRootCaDerBytes();
            if (der == null)
            {
                var ips = NetworkService.GetCandidateAdapters().Select(a => a.IpAddress).ToList();
                var (tempCert, generatedDer) = _certService.EnsureServerCertificate(_hub.Settings.MdnsHostName, ips);
                tempCert.Dispose();
                der = generatedDer;
            }
            ctx.Response.Headers.ContentDisposition = "attachment; filename=\"AirBridge_Root_CA.cer\"";
            return Results.Bytes(der, "application/x-x509-ca-cert");
        });

        // Static / PWA shell endpoints (always accessible so login screen renders)
        app.MapGet("/", (HttpContext ctx) =>
        {
            // Auto-authenticate when scanning QR code with ?t=<pin>
            string? queryToken = ctx.Request.Query["t"].FirstOrDefault() ?? ctx.Request.Query["token"].FirstOrDefault();
            if (!string.IsNullOrEmpty(queryToken) && IsValidToken(queryToken))
            {
                SetAuthCookie(ctx, queryToken);
            }

            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";
            string html = ReadEmbeddedResource("AirBridge.WebUI.index.html")
                .Replace("href=\"/app.css\"", $"href=\"/app.css?v={WebAssetVersion}\"", StringComparison.Ordinal)
                .Replace("src=\"/app.js\"", $"src=\"/app.js?v={WebAssetVersion}\"", StringComparison.Ordinal);
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/app.css", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";
            return Results.Content(ReadEmbeddedResource("AirBridge.WebUI.app.css"), "text/css; charset=utf-8");
        });

        app.MapGet("/app.js", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";
            return Results.Content(ReadEmbeddedResource("AirBridge.WebUI.app.js"), "application/javascript; charset=utf-8");
        });

        app.MapGet("/manifest.json", () =>
            Results.Content(ReadEmbeddedResource("AirBridge.WebUI.manifest.json"), "application/manifest+json; charset=utf-8"));

        app.MapGet("/apple-touch-icon.png", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(IconGenerator.GetAppleTouchIconPng(), "image/png");
        });

        app.MapGet("/icon-192.png", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(IconGenerator.GetPwaIcon192Png(), "image/png");
        });

        app.MapGet("/icon.png", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(IconGenerator.GetSquircleLogoPng(), "image/png");
        });

        app.MapGet("/favicon.ico", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "public, max-age=86400";
            byte[] ico = IconGenerator.GetFaviconIco();
            return ico.Length > 0
                ? Results.Bytes(ico, "image/x-icon")
                : Results.Bytes(IconGenerator.GetSquircleLogoPng(), "image/png");
        });

        app.MapGet("/icon.svg", () =>
        {
            const string svg = """
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 180 180">
                  <defs>
                    <linearGradient id="g" x1="0" y1="0" x2="1" y2="1">
                      <stop offset="0%" stop-color="#12B8FF"/>
                      <stop offset="52%" stop-color="#0A84FF"/>
                      <stop offset="100%" stop-color="#6E48FF"/>
                    </linearGradient>
                    <radialGradient id="shine" cx="25%" cy="18%" r="60%">
                      <stop offset="0%" stop-color="#ffffff" stop-opacity="0.38"/>
                      <stop offset="100%" stop-color="#ffffff" stop-opacity="0"/>
                    </radialGradient>
                  </defs>
                  <rect width="180" height="180" rx="44" fill="url(#g)"/>
                  <rect width="180" height="180" rx="44" fill="url(#shine)"/>
                  <rect x="2" y="2" width="176" height="176" rx="42" fill="none" stroke="#ffffff" stroke-opacity="0.32" stroke-width="3"/>
                  <path d="M44 68h92m-22-22 22 22-22 22M136 118H44m22-22-22 22 22 22"
                        stroke="#0a1638" stroke-opacity="0.22" stroke-width="16" stroke-linecap="round" stroke-linejoin="round" fill="none"/>
                  <path d="M44 64h92m-22-22 22 22-22 22M136 114H44m22-22-22 22 22 22"
                        stroke="#fff" stroke-width="15.5" stroke-linecap="round" stroke-linejoin="round" fill="none"/>
                </svg>
                """;
            return Results.Content(svg, "image/svg+xml; charset=utf-8");
        });

        // Auth endpoints
        app.MapGet("/api/auth/status", (HttpContext ctx) =>
        {
            bool authenticated = IsAuthorized(ctx);
            var disk = _hub.GetSaveDriveStatus();
            return Results.Json(new
            {
                requirePin = _hub.Settings.RequirePin,
                authenticated,
                deviceName = _hub.Settings.DeviceName,
                chunkSize = _hub.GetRecommendedChunkSize(0),
                chunkMode = _hub.Settings.ChunkMode,
                mdnsHost = $"{MdnsResponderService.SanitizeHostLabel(_hub.Settings.MdnsHostName)}.local",
                preferMdns = _hub.Settings.PreferMdnsAddress,
                requireConfirm = _hub.Settings.RequireConfirmBeforeReceive,
                enableHttps = IsHttpsActive,
                language = LocalizationService.NormalizeLanguage(_hub.Settings.Language),
                freeDiskBytes = disk?.AvailableFreeBytes ?? -1,
                driveFormat = disk?.DriveFormat ?? string.Empty,
                port = BoundPort
            }, JsonOptions);
        });

        app.MapPost("/api/auth/verify", async (HttpContext ctx) =>
        {
            VerifyPinRequest? body;
            try
            {
                body = await JsonSerializer.DeserializeAsync<VerifyPinRequest>(ctx.Request.Body, JsonOptions);
            }
            catch
            {
                return Results.BadRequest(new { ok = false, error = "请求格式无效" });
            }

            string pin = body?.Pin?.Trim() ?? string.Empty;
            if (!_hub.Settings.RequirePin || IsValidToken(pin))
            {
                string tokenToSet = _hub.Settings.RequirePin ? _hub.Settings.Pin : "open";
                SetAuthCookie(ctx, tokenToSet);
                return Results.Json(new { ok = true, token = tokenToSet }, JsonOptions);
            }

            return Results.Json(new { ok = false, error = "连接码不正确，请查看 Windows 窗口显示的数字" }, JsonOptions, statusCode: 401);
        });

        // Authenticated state snapshot
        app.MapGet("/api/state", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            return Results.Json(_hub.BuildClientStatePayload(), JsonOptions);
        });

        // Chunked resumable upload endpoints (iPhone -> Windows)
        app.MapPost("/api/upload/init", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            ApplyUploadResponseHeaders(ctx);

            InitUploadRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<InitUploadRequest>(ctx.Request.Body, JsonOptions);
            }
            catch
            {
                return Results.BadRequest(new { error = "无效的上传参数" });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.FileName))
            {
                return Results.BadRequest(new { error = "缺少文件名" });
            }

            string source = string.IsNullOrWhiteSpace(req.Source) ? "iPhone" : req.Source;
            string remoteIp = NormalizeRemoteIp(ctx);

            // Check if this is a brand-new upload (not resuming an already-approved exact fileKey)
            bool isAlreadyActiveResume = _hub.HasResumableSessionFor(req.FileKey, req.TotalBytes);
            if (!isAlreadyActiveResume && _hub.Settings.RequireConfirmBeforeReceive)
            {
                bool allowed = await _hub.RequestReceiveApprovalAsync(req.FileName, req.TotalBytes, source, remoteIp, ctx.RequestAborted);
                if (!allowed)
                {
                    return Results.Json(new { error = "电脑端已拒绝接收该文件（或确认超时）" }, JsonOptions, statusCode: 403);
                }
            }

            try
            {
                var (session, _, resumed) = _hub.CreateOrResumeUploadSession(
                    req.FileName,
                    req.TotalBytes,
                    source,
                    req.FileKey,
                    req.RelativePath,
                    req.MaxChunkSize);

                LogUploadTrace($"INIT conn={ctx.Connection.Id} id={session.UploadId} file={session.SafeFileName} bytes={session.TotalBytes} chunk={session.ChunkSize}x{session.TotalChunks} resumed={resumed} done={session.GetCompletedChunksSnapshot().Length}");
                return Results.Json(new
                {
                    uploadId = session.UploadId,
                    safeFileName = session.SafeFileName,
                    relativeSubdir = session.RelativeSubdir,
                    chunkSize = session.ChunkSize,
                    totalChunks = session.TotalChunks,
                    completedChunks = session.GetCompletedChunksSnapshot(),
                    receivedBytes = session.GetConfirmedBytes(),
                    resumed
                }, JsonOptions);
            }
            catch (IOException ioEx)
            {
                return Results.Json(new { error = ioEx.Message }, JsonOptions, statusCode: 507);
            }
        });

        app.MapGet("/api/upload/{uploadId}/status", (HttpContext ctx, string uploadId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            ApplyUploadResponseHeaders(ctx);
            var session = _hub.GetUploadSession(uploadId);
            if (session == null) return Results.NotFound(new { error = "上传会话不存在" });

            return Results.Json(new
            {
                uploadId = session.UploadId,
                receivedBytes = session.GetConfirmedBytes(),
                totalBytes = session.TotalBytes,
                chunkSize = session.ChunkSize,
                totalChunks = session.TotalChunks,
                completedChunks = session.GetCompletedChunksSnapshot()
            }, JsonOptions);
        });

        // Support BOTH PUT (legacy/tests) and POST (more reliable across iOS Safari CFNetwork HTTP/1.1 Keep-Alive)
        Func<HttpContext, string, Task<IResult>> handleChunkUpload = async (HttpContext ctx, string uploadId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            ApplyUploadResponseHeaders(ctx);

            var session = _hub.GetUploadSession(uploadId);
            if (session == null) return Results.NotFound(new { error = "上传会话不存在或已取消" });

            long offset = 0;
            string? offsetRaw = ctx.Request.Query["offset"].FirstOrDefault() ?? ctx.Request.Headers["X-Chunk-Offset"].FirstOrDefault();
            if (!string.IsNullOrEmpty(offsetRaw) && !long.TryParse(offsetRaw, out offset))
            {
                return Results.BadRequest(new { error = "无效的分片偏移量" });
            }

            int? chunkIndex = null;
            string? idxRaw = ctx.Request.Query["chunkIndex"].FirstOrDefault() ?? ctx.Request.Headers["X-Chunk-Index"].FirstOrDefault();
            if (!string.IsNullOrEmpty(idxRaw))
            {
                if (!int.TryParse(idxRaw, out int parsedIdx))
                {
                    return Results.BadRequest(new { error = "无效的分片序号" });
                }
                chunkIndex = parsedIdx;
            }

            long startTick = Environment.TickCount64;
            try
            {
                (long receivedBytes, double speedBps) = await _hub.WriteUploadChunkAsync(
                    session, offset, ctx.Request.Body, ctx.RequestAborted, chunkIndex);

                LogUploadTrace($"HTTP_CHUNK_OK method={ctx.Request.Method} conn={ctx.Connection.Id} id={uploadId} idx={chunkIndex} close={ctx.Request.Query["close"].FirstOrDefault() ?? "0"} a={ctx.Request.Query["a"].FirstOrDefault() ?? "1"} ms={Environment.TickCount64 - startTick}");
                return Results.Json(new
                {
                    ok = true,
                    uploadId = session.UploadId,
                    chunkIndex,
                    receivedBytes,
                    totalBytes = session.TotalBytes,
                    speedBps = Math.Round(speedBps)
                }, JsonOptions);
            }
            catch (OperationCanceledException)
            {
                LogUploadTrace($"HTTP_CHUNK_CANCEL conn={ctx.Connection.Id} id={uploadId} idx={chunkIndex} ms={Environment.TickCount64 - startTick}");
                return Results.StatusCode(499);
            }
            catch (InvalidOperationException ex)
            {
                LogUploadTrace($"HTTP_CHUNK_ERR conn={ctx.Connection.Id} id={uploadId} idx={chunkIndex} err={ex.Message}");
                return Results.BadRequest(new { error = ex.Message });
            }
        };

        app.MapPut("/api/upload/{uploadId}/chunk", handleChunkUpload);
        app.MapPost("/api/upload/{uploadId}/chunk", handleChunkUpload);

        // Single-stream direct upload fallback (bypasses iOS Photos File.slice non-zero offset bugs cleanly)
        app.MapPost("/api/upload/direct", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            ApplyUploadResponseHeaders(ctx);

            string? rawName = ctx.Request.Query["filename"].FirstOrDefault()
                              ?? ctx.Request.Headers["X-Filename"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(rawName))
            {
                try { rawName = Uri.UnescapeDataString(rawName); } catch { }
            }
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return Results.BadRequest(new { ok = false, error = "缺少文件名" });
            }

            string? fileKey = ctx.Request.Query["fileKey"].FirstOrDefault()
                              ?? ctx.Request.Headers["X-File-Key"].FirstOrDefault();
            string? relativePath = ctx.Request.Query["relativePath"].FirstOrDefault()
                                   ?? ctx.Request.Headers["X-Relative-Path"].FirstOrDefault();
            string? expectedSha256 = ctx.Request.Query["sha256"].FirstOrDefault()
                                     ?? ctx.Request.Headers["X-Expected-Sha256"].FirstOrDefault();
            string source = ctx.Request.Query["source"].FirstOrDefault() ?? "iPhone";
            string? replaceUploadId = ctx.Request.Query["replaceUploadId"].FirstOrDefault();

            long totalBytes = ctx.Request.ContentLength ?? 0;
            if (totalBytes <= 0 && long.TryParse(ctx.Request.Query["totalBytes"].FirstOrDefault(), out long qLen) && qLen > 0)
            {
                totalBytes = qLen;
            }

            bool alreadyApproved = false;
            if (!string.IsNullOrWhiteSpace(replaceUploadId) && _hub.GetUploadSession(replaceUploadId) != null)
            {
                alreadyApproved = true;
                _hub.CancelUploadSession(replaceUploadId);
            }
            else if (_hub.HasResumableSessionFor(fileKey, totalBytes))
            {
                alreadyApproved = true;
            }

            if (!alreadyApproved && _hub.Settings.RequireConfirmBeforeReceive)
            {
                bool allowed = await _hub.RequestReceiveApprovalAsync(rawName, totalBytes, source, NormalizeRemoteIp(ctx), ctx.RequestAborted);
                if (!allowed)
                {
                    return Results.Json(new { ok = false, error = "电脑端已拒绝接收该文件（或确认超时）" }, JsonOptions, statusCode: 403);
                }
            }

            try
            {
                var record = await _hub.SaveDirectStreamAsync(
                    rawName,
                    ctx.Request.Body,
                    totalBytes,
                    source,
                    ctx.RequestAborted,
                    isClipboardImage: false,
                    fileKey: fileKey,
                    relativePath: relativePath,
                    expectedSha256: expectedSha256);

                return Results.Json(new
                {
                    ok = true,
                    id = record.Id,
                    fileName = record.FileName,
                    savedBytes = record.ReceivedBytes,
                    sha256Hex = record.Sha256Hex,
                    integrityVerified = record.IntegrityVerified
                }, JsonOptions);
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(499);
            }
            catch (IntegrityMismatchException ex)
            {
                return Results.Json(new { ok = false, error = ex.Message }, JsonOptions, statusCode: 422);
            }
            catch (IOException ioEx)
            {
                return Results.Json(new { ok = false, error = ioEx.Message }, JsonOptions, statusCode: 507);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(detail: ex.Message, statusCode: 500);
            }
        });

        app.MapPost("/api/upload/{uploadId}/complete", async (HttpContext ctx, string uploadId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            ApplyUploadResponseHeaders(ctx);

            string? expectedSha256 = null;
            if (ctx.Request.ContentLength is > 0 || (ctx.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true))
            {
                try
                {
                    var body = await JsonSerializer.DeserializeAsync<CompleteUploadRequest>(ctx.Request.Body, JsonOptions);
                    expectedSha256 = body?.ExpectedSha256;
                }
                catch
                {
                    // Allow empty / non-JSON body for backwards compatibility
                }
            }

            try
            {
                // Run disk flush / SHA-256 / antivirus-retry File.Move on background pool so Kestrel I/O threads stay responsive
                var record = await Task.Run(() => _hub.CompleteUploadSession(uploadId, isClipboardImage: false, expectedSha256: expectedSha256));
                LogUploadTrace($"COMPLETE_OK conn={ctx.Connection.Id} id={uploadId} file={record.FileName} bytes={record.ReceivedBytes}");
                return Results.Json(new
                {
                    ok = true,
                    id = record.Id,
                    fileName = record.FileName,
                    savedBytes = record.ReceivedBytes,
                    sha256Hex = record.Sha256Hex,
                    integrityVerified = record.IntegrityVerified
                }, JsonOptions);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new { error = "上传会话不存在" });
            }
            catch (IntegrityMismatchException ex)
            {
                return Results.Json(new { ok = false, error = ex.Message }, JsonOptions, statusCode: 422);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(detail: ex.Message, statusCode: 500);
            }
        });

        app.MapDelete("/api/upload/{uploadId}", (HttpContext ctx, string uploadId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            bool cancelled = _hub.CancelUploadSession(uploadId);
            return Results.Json(new { ok = cancelled }, JsonOptions);
        });

        // iOS Shortcuts direct upload endpoint (zero-buffer streaming multipart + raw binary — no C:\ temp copy!)
        app.MapPost("/api/shortcut/upload", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();

            var savedNames = new List<string>();
            long totalSavedBytes = 0;

            if (_hub.Settings.RequireConfirmBeforeReceive)
            {
                string hintName = ctx.Request.Query["filename"].FirstOrDefault() ?? "快捷指令文件";
                bool allowed = await _hub.RequestReceiveApprovalAsync(hintName, ctx.Request.ContentLength ?? 0, "iOS 快捷指令", NormalizeRemoteIp(ctx), ctx.RequestAborted);
                if (!allowed)
                {
                    return Results.Json(new { ok = false, error = "电脑端已拒绝接收该文件" }, JsonOptions, statusCode: 403);
                }
            }

            try
            {
                if (ctx.Request.ContentLength is > 0)
                {
                    _hub.ValidateStorageForUpload(ctx.Request.ContentLength.Value);
                }

                if (ctx.Request.HasFormContentType &&
                    MediaTypeHeaderValue.TryParse(ctx.Request.ContentType, out var mediaType) &&
                    !string.IsNullOrEmpty(HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value))
                {
                    string boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value!;
                    var reader = new MultipartReader(boundary, ctx.Request.Body);
                    string? textFallback = null;

                    MultipartSection? section;
                    while ((section = await reader.ReadNextSectionAsync(ctx.RequestAborted)) != null)
                    {
                        if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var cd))
                        {
                            continue;
                        }

                        bool isFileSection = cd.IsFileDisposition() ||
                                             !string.IsNullOrWhiteSpace(cd.FileNameStar.Value) ||
                                             !string.IsNullOrWhiteSpace(cd.FileName.Value);

                        if (isFileSection)
                        {
                            string? rawName = cd.FileNameStar.Value ?? HeaderUtilities.RemoveQuotes(cd.FileName).Value;
                            string fileName = string.IsNullOrWhiteSpace(rawName)
                                ? $"shortcut_{DateTime.Now:yyyyMMdd_HHmmss}{GuessExtensionFromContentType(section.ContentType)}"
                                : rawName;

                            var saved = await _hub.SaveDirectStreamAsync(fileName, section.Body, 0, "iOS 快捷指令", ctx.RequestAborted);
                            savedNames.Add(saved.FileName);
                            totalSavedBytes += saved.ReceivedBytes;
                        }
                        else if (string.Equals(HeaderUtilities.RemoveQuotes(cd.Name).Value, "text", StringComparison.OrdinalIgnoreCase))
                        {
                            using var sr = new StreamReader(section.Body, Encoding.UTF8);
                            string val = await sr.ReadToEndAsync(ctx.RequestAborted);
                            if (!string.IsNullOrWhiteSpace(val)) textFallback = val.Trim();
                        }
                    }

                    if (savedNames.Count == 0 && !string.IsNullOrWhiteSpace(textFallback))
                    {
                        _hub.AddTextMessage(textFallback, "iOS 快捷指令");
                        return Results.Json(new { ok = true, message = "文字已发送到 Windows" }, JsonOptions);
                    }

                    if (savedNames.Count == 0)
                    {
                        return Results.BadRequest(new { ok = false, error = "未收到文件数据" });
                    }
                }
                else
                {
                    string? rawName = ctx.Request.Query["filename"].FirstOrDefault()
                                      ?? ctx.Request.Headers["X-Filename"].FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(rawName))
                    {
                        try { rawName = Uri.UnescapeDataString(rawName); } catch { }
                    }
                    else
                    {
                        rawName = $"shortcut_{DateTime.Now:yyyyMMdd_HHmmss}{GuessExtensionFromContentType(ctx.Request.ContentType)}";
                    }

                    long len = ctx.Request.ContentLength ?? 0;
                    var saved = await _hub.SaveDirectStreamAsync(rawName, ctx.Request.Body, len, "iOS 快捷指令", ctx.RequestAborted);
                    savedNames.Add(saved.FileName);
                    totalSavedBytes += saved.ReceivedBytes;
                }
            }
            catch (IOException ioEx)
            {
                return Results.Json(new { ok = false, error = ioEx.Message }, JsonOptions, statusCode: 507);
            }

            string summary = savedNames.Count == 1
                ? $"已保存到 Windows：{savedNames[0]} ({SharedItem.FormatBytes(totalSavedBytes)})"
                : $"已保存 {savedNames.Count} 个文件到 Windows ({SharedItem.FormatBytes(totalSavedBytes)})";

            return Results.Json(new
            {
                ok = true,
                count = savedNames.Count,
                files = savedNames,
                totalBytes = totalSavedBytes,
                message = summary
            }, JsonOptions);
        });

        app.MapPost("/api/shortcut/text", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();

            string content = string.Empty;
            if (ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                content = form["text"].FirstOrDefault() ?? form["content"].FirstOrDefault() ?? string.Empty;
            }
            else if (ctx.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
            {
                var dto = await JsonSerializer.DeserializeAsync<SendTextRequest>(ctx.Request.Body, JsonOptions);
                content = dto?.Content ?? string.Empty;
            }
            else
            {
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                content = await reader.ReadToEndAsync(ctx.RequestAborted);
            }

            if (string.IsNullOrWhiteSpace(content))
            {
                return Results.BadRequest(new { ok = false, error = "文字内容为空" });
            }

            var msg = _hub.AddTextMessage(content.Trim(), "iOS 快捷指令");
            return Results.Json(new { ok = true, id = msg.Id, message = "已发送文字到 Windows" }, JsonOptions);
        });

        // Windows -> iPhone download & preview endpoints
        app.MapGet("/api/files/{id}/download", async (HttpContext ctx, string id) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();

            var item = _hub.FindSharedItem(id);
            if (item == null) return Results.NotFound(new { error = "文件不存在或已移除" });

            if (!item.IsDirectory)
            {
                if (!File.Exists(item.FullPath))
                {
                    return Results.NotFound(new { error = "磁盘上的原文件已移动或删除" });
                }

                bool inline = ctx.Request.Query["inline"].FirstOrDefault() == "1";
                // Only increment download count on real downloads (never on inline thumbnails/previews or Range seek subrequests)
                if (!inline && string.IsNullOrEmpty(ctx.Request.Headers.Range.FirstOrDefault()))
                {
                    _hub.IncrementDownloadCount(id);
                }

                if (inline)
                {
                    ctx.Response.Headers.CacheControl = "private, max-age=3600";
                }

                ctx.Response.Headers.ContentDisposition = MimeTypeHelper.BuildContentDisposition(
                    inline ? "inline" : "attachment", item.Name);

                var stream = new CountingReadFileStream(item.FullPath, _hub.RecordTransferBytes);
                return Results.Stream(stream, item.MimeType, enableRangeProcessing: true);
            }

            // Directory: stream ZIP on the fly without temp files!
            if (!Directory.Exists(item.FullPath))
            {
                return Results.NotFound(new { error = "磁盘上的文件夹已移动或删除" });
            }

            _hub.IncrementDownloadCount(id);
            await StreamItemsAsZipAsync(ctx, new[] { item }, $"{item.Name}.zip", _hub.RecordTransferBytes);
            return Results.Empty;
        });

        app.MapGet("/api/files/{id}/entries", (HttpContext ctx, string id) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            var listing = _hub.GetFolderListing(id);
            return listing == null
                ? Results.NotFound(new { error = "文件夹不存在" })
                : Results.Json(listing, JsonOptions);
        });

        app.MapGet("/api/files/{id}/entry", (HttpContext ctx, string id) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            string? relPath = ctx.Request.Query["path"].FirstOrDefault();
            string? safeFullPath = _hub.ResolveSafeFolderEntryPath(id, relPath ?? string.Empty);
            if (safeFullPath == null)
            {
                return Results.NotFound(new { error = "文件不存在" });
            }

            string fileName = Path.GetFileName(safeFullPath);
            string mime = MimeTypeHelper.GetMimeType(fileName);
            bool inline = ctx.Request.Query["inline"].FirstOrDefault() == "1";

            if (inline)
            {
                ctx.Response.Headers.CacheControl = "private, max-age=3600";
            }

            ctx.Response.Headers.ContentDisposition = MimeTypeHelper.BuildContentDisposition(
                inline ? "inline" : "attachment", fileName);

            var stream = new CountingReadFileStream(safeFullPath, _hub.RecordTransferBytes);
            return Results.Stream(stream, mime, enableRangeProcessing: true);
        });

        app.MapGet("/api/files/download-all.zip", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            var items = _hub.GetSharedItems();
            if (items.Count == 0)
            {
                return Results.NotFound(new { error = "当前没有分享的文件" });
            }

            _hub.IncrementDownloadCounts(items.Select(i => i.Id));
            await StreamItemsAsZipAsync(ctx, items, $"AirBridge_{DateTime.Now:yyyyMMdd_HHmmss}.zip", _hub.RecordTransferBytes);
            return Results.Empty;
        });

        app.MapGet("/api/files/download-selected.zip", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            string? rawIds = ctx.Request.Query["ids"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(rawIds))
            {
                return Results.BadRequest(new { error = "未指定要下载的文件" });
            }

            var idSet = new HashSet<string>(
                rawIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.Ordinal);

            var selected = _hub.GetSharedItems().Where(i => idSet.Contains(i.Id)).ToList();
            if (selected.Count == 0)
            {
                return Results.NotFound(new { error = "所选文件已移除或不存在" });
            }

            _hub.IncrementDownloadCounts(selected.Select(i => i.Id));
            await StreamItemsAsZipAsync(ctx, selected, $"AirBridge_Selected_{DateTime.Now:yyyyMMdd_HHmmss}.zip", _hub.RecordTransferBytes);
            return Results.Empty;
        });

        // Direct clipboard screenshot upload from iPhone -> saves to disk + copies into Windows clipboard if auto-copy is enabled
        app.MapPost("/api/clipboard/image", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            try
            {
                string? rawName = ctx.Request.Query["filename"].FirstOrDefault()
                                  ?? ctx.Request.Headers["X-Filename"].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    try { rawName = Uri.UnescapeDataString(rawName); } catch { }
                }
                else
                {
                    rawName = $"iPhone截图_{DateTime.Now:yyyyMMdd_HHmmss}{GuessExtensionFromContentType(ctx.Request.ContentType)}";
                }

                long len = ctx.Request.ContentLength ?? 0;
                if (_hub.Settings.RequireConfirmBeforeReceive)
                {
                    bool allowed = await _hub.RequestReceiveApprovalAsync(rawName, len, "iPhone 剪贴板图片", NormalizeRemoteIp(ctx), ctx.RequestAborted);
                    if (!allowed)
                    {
                        return Results.Json(new { ok = false, error = "电脑端已拒绝接收该截图" }, JsonOptions, statusCode: 403);
                    }
                }
                var saved = await _hub.SaveDirectStreamAsync(rawName, ctx.Request.Body, len, "iPhone 剪贴板图片", ctx.RequestAborted, isClipboardImage: true);
                return Results.Json(new
                {
                    ok = true,
                    id = saved.Id,
                    fileName = saved.FileName,
                    savedBytes = saved.ReceivedBytes
                }, JsonOptions);
            }
            catch (IOException ioEx)
            {
                return Results.Json(new { ok = false, error = ioEx.Message }, JsonOptions, statusCode: 507);
            }
        });

        // Bidirectional text / clipboard endpoints
        app.MapPost("/api/text", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            SendTextRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<SendTextRequest>(ctx.Request.Body, JsonOptions);
            }
            catch
            {
                return Results.BadRequest(new { error = "请求格式无效" });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.Content))
            {
                return Results.BadRequest(new { error = "内容不能为空" });
            }

            var msg = _hub.AddTextMessage(req.Content.Trim(), "iPhone");
            return Results.Json(new
            {
                ok = true,
                id = msg.Id,
                content = msg.Content,
                sender = msg.Sender,
                createdAtUnixMs = msg.CreatedAt.ToUnixTimeMilliseconds()
            }, JsonOptions);
        });

        app.MapDelete("/api/text/{id}", (HttpContext ctx, string id) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            bool ok = _hub.RemoveTextMessage(id);
            return Results.Json(new { ok }, JsonOptions);
        });

        // Incremental Photo Backup duplicate-check & ledger reset endpoints
        app.MapPost("/api/backup/check", async (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            BackupCheckRequest? body;
            try
            {
                body = await JsonSerializer.DeserializeAsync<BackupCheckRequest>(ctx.Request.Body, JsonOptions);
            }
            catch
            {
                return Results.BadRequest(new { error = "无效的备份校验请求" });
            }

            var existing = body?.Keys != null
                ? _hub.BackupIndex.FilterExistingKeys(body.Keys)
                : new List<string>();

            return Results.Json(new
            {
                existingKeys = existing,
                totalBackedUp = _hub.BackupIndex.Count
            }, JsonOptions);
        });

        app.MapDelete("/api/backup/index", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            int cleared = _hub.BackupIndex.Clear();
            return Results.Json(new { ok = true, cleared, totalBackedUp = 0 }, JsonOptions);
        });

        // Authorized Read-Only Shared Library endpoints (iPhone remote browse, search, Range stream & ZIP)
        app.MapGet("/api/library/roots", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            return Results.Json(new { roots = _hub.GetLibraryRoots() }, JsonOptions);
        });

        app.MapGet("/api/library/{rootId}/browse", (HttpContext ctx, string rootId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            string? relPath = ctx.Request.Query["path"].FirstOrDefault();
            string? search = ctx.Request.Query["q"].FirstOrDefault();
            var result = _hub.BrowseLibraryDirectory(rootId, relPath, search);
            return result == null
                ? Results.NotFound(new { error = "未找到该共享目录或无访问权限" })
                : Results.Json(result, JsonOptions);
        });

        app.MapGet("/api/library/{rootId}/file", (HttpContext ctx, string rootId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            string? relPath = ctx.Request.Query["path"].FirstOrDefault();
            var resolved = _hub.ResolveSafeLibraryPath(rootId, relPath, expectDirectory: false);
            if (resolved == null)
            {
                return Results.NotFound(new { error = "文件不存在或无访问权限" });
            }

            string fullPath = resolved.Value.FullPath;
            string fileName = Path.GetFileName(fullPath);
            string mime = MimeTypeHelper.GetMimeType(fileName);
            bool inline = ctx.Request.Query["inline"].FirstOrDefault() == "1";

            if (inline)
            {
                ctx.Response.Headers.CacheControl = "private, max-age=3600";
            }

            ctx.Response.Headers.ContentDisposition = MimeTypeHelper.BuildContentDisposition(
                inline ? "inline" : "attachment", fileName);

            var stream = new CountingReadFileStream(fullPath, _hub.RecordTransferBytes);
            return Results.Stream(stream, mime, enableRangeProcessing: true);
        });

        app.MapGet("/api/library/{rootId}/zip", async (HttpContext ctx, string rootId) =>
        {
            if (!IsAuthorized(ctx)) return UnauthorizedResult();
            string? relPath = ctx.Request.Query["path"].FirstOrDefault();
            var resolved = _hub.ResolveSafeLibraryPath(rootId, relPath, expectDirectory: true);
            if (resolved == null)
            {
                return Results.NotFound(new { error = "文件夹不存在或无访问权限" });
            }

            string fullDir = resolved.Value.FullPath;
            string folderName = Path.GetFileName(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(folderName)) folderName = resolved.Value.RootName;

            var descriptor = new SharedItem
            {
                Name = folderName,
                FullPath = fullDir,
                IsDirectory = true
            };
            await StreamItemsAsZipAsync(ctx, new[] { descriptor }, $"{folderName}.zip", _hub.RecordTransferBytes);
            return Results.Empty;
        });

        // WebSocket real-time sync channel
        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            if (!IsAuthorized(ctx))
            {
                ctx.Response.StatusCode = 401;
                return;
            }

            using WebSocket ws = await ctx.WebSockets.AcceptWebSocketAsync();
            string ua = ctx.Request.Headers.UserAgent.ToString();
            string ip = NormalizeRemoteIp(ctx);
            var client = _hub.RegisterClient(ws, ua, ip);

            try
            {
                byte[] buffer = new byte[4096];
                while (ws.State == WebSocketState.Open && !ctx.RequestAborted.IsCancellationRequested)
                {
                    WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, ctx.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                    // Respond to client text ping with lightweight pong
                    if (result.MessageType == WebSocketMessageType.Text && result.Count > 0)
                    {
                        string text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        if (text.Contains("ping", StringComparison.OrdinalIgnoreCase))
                        {
                            byte[] pong = Encoding.UTF8.GetBytes("{\"type\":\"pong\"}");
                            await client.SendLock.WaitAsync(ctx.RequestAborted);
                            try
                            {
                                if (ws.State == WebSocketState.Open)
                                {
                                    await ws.SendAsync(pong, WebSocketMessageType.Text, true, ctx.RequestAborted);
                                }
                            }
                            finally
                            {
                                client.SendLock.Release();
                            }
                        }
                    }
                }
            }
            catch
            {
                // Client disconnected
            }
            finally
            {
                _hub.UnregisterClient(client.Id);
                if (ws.State == WebSocketState.CloseReceived)
                {
                    try
                    {
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    }
                    catch
                    {
                        // Ignore
                    }
                }
                else if (ws.State == WebSocketState.Open)
                {
                    try
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    }
                    catch
                    {
                        // Ignore
                    }
                }
            }
        });

        // Dedicated binary WebSocket chunk upload tunnel (single persistent TCP stream, zero HTTP/1.1 Keep-Alive stalls on iOS Safari!)
        app.Map("/ws/upload/{uploadId}", async (HttpContext ctx, string uploadId) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            if (!IsAuthorized(ctx))
            {
                ctx.Response.StatusCode = 401;
                return;
            }

            var session = _hub.GetUploadSession(uploadId);
            if (session == null)
            {
                ctx.Response.StatusCode = 404;
                return;
            }

            using WebSocket ws = await ctx.WebSockets.AcceptWebSocketAsync();
            LogUploadTrace($"WS_OPEN conn={ctx.Connection.Id} id={uploadId} file={session.SafeFileName} chunks={session.TotalChunks}");
            try
            {
                await _hub.HandleWebSocketUploadAsync(session, ws, ctx.RequestAborted, LogUploadTrace);
            }
            catch (OperationCanceledException)
            {
                LogUploadTrace($"WS_CANCEL conn={ctx.Connection.Id} id={uploadId}");
            }
            catch (Exception ex)
            {
                LogUploadTrace($"WS_ERR conn={ctx.Connection.Id} id={uploadId} err={ex.GetType().Name}:{ex.Message}");
            }
            finally
            {
                LogUploadTrace($"WS_CLOSE conn={ctx.Connection.Id} id={uploadId} state={ws.State}");
                if (ws.State == WebSocketState.CloseReceived)
                {
                    try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
                }
                else if (ws.State == WebSocketState.Open)
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
                }
            }
        });

        return app;
    }

    private static async Task StreamItemsAsZipAsync(
        HttpContext ctx,
        IReadOnlyList<SharedItem> items,
        string zipFileName,
        Action<long>? onBytesRead = null)
    {
        // ZipArchive writes headers synchronously on the response stream; allow sync IO for this endpoint only
        var syncIo = ctx.Features.Get<IHttpBodyControlFeature>();
        if (syncIo != null)
        {
            syncIo.AllowSynchronousIO = true;
        }

        ctx.Response.ContentType = "application/zip";
        ctx.Response.Headers.ContentDisposition = MimeTypeHelper.BuildContentDisposition("attachment", zipFileName);

        var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var archive = new ZipArchive(ctx.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var item in items)
        {
            if (ctx.RequestAborted.IsCancellationRequested) break;

            if (!item.IsDirectory)
            {
                if (!File.Exists(item.FullPath)) continue;
                string entryName = MakeUniqueZipEntryName(usedEntryNames, item.Name);
                await AddFileToZipAsync(archive, item.FullPath, entryName, onBytesRead, ctx.RequestAborted);
            }
            else if (Directory.Exists(item.FullPath))
            {
                string prefix = items.Count > 1 ? item.Name + "/" : string.Empty;
                var enumOpts = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System
                };
                foreach (string file in Directory.EnumerateFiles(item.FullPath, "*", enumOpts))
                {
                    if (ctx.RequestAborted.IsCancellationRequested) break;
                    string rel = Path.GetRelativePath(item.FullPath, file).Replace('\\', '/');
                    string entryName = MakeUniqueZipEntryName(usedEntryNames, prefix + rel);
                    await AddFileToZipAsync(archive, file, entryName, onBytesRead, ctx.RequestAborted);
                }
            }
        }
    }

    private static async Task AddFileToZipAsync(
        ZipArchive archive,
        string filePath,
        string entryName,
        Action<long>? onBytesRead,
        CancellationToken ct)
    {
        try
        {
            // NoCompression (Store) avoids CPU bottleneck so Gigabit LAN saturates cleanly (supports ZIP64 > 4 GB)
            var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
            await using var entryStream = entry.Open();
            await using var fs = new CountingReadFileStream(filePath, onBytesRead);
            await fs.CopyToAsync(entryStream, UploadSession.StreamBufferSize, ct);
        }
        catch
        {
            // Skip unreadable file without crashing whole archive
        }
    }

    private static string MakeUniqueZipEntryName(HashSet<string> used, string rawName)
    {
        if (used.Add(rawName)) return rawName;
        string dir = Path.GetDirectoryName(rawName)?.Replace('\\', '/') ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(rawName);
        string ext = Path.GetExtension(rawName);

        for (int i = 1; i < 10000; i++)
        {
            string candidate = string.IsNullOrEmpty(dir) ? $"{stem} ({i}){ext}" : $"{dir}/{stem} ({i}){ext}";
            if (used.Add(candidate)) return candidate;
        }
        return $"{rawName}_{Guid.NewGuid():N}";
    }

    private bool IsAuthorized(HttpContext ctx)
    {
        if (!_hub.Settings.RequirePin) return true;

        string? token = ctx.Request.Headers["X-AirBridge-Token"].FirstOrDefault()
                        ?? ctx.Request.Query["token"].FirstOrDefault()
                        ?? ctx.Request.Query["t"].FirstOrDefault()
                        ?? ctx.Request.Cookies[AuthCookieName];

        return !string.IsNullOrEmpty(token) && IsValidToken(token);
    }

    private bool IsValidToken(string provided)
    {
        string expected = _hub.Settings.Pin;
        if (string.IsNullOrEmpty(expected)) return false;

        byte[] a = Encoding.UTF8.GetBytes(provided);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static void SetAuthCookie(HttpContext ctx, string token)
    {
        ctx.Response.Cookies.Append(AuthCookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromDays(30)
        });
    }

    private static IResult UnauthorizedResult() =>
        Results.Json(new { error = "未授权，请重新扫码或输入 6 位连接码" }, JsonOptions, statusCode: 401);

    private static string ReadEmbeddedResource(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            throw new FileNotFoundException($"Missing embedded resource: {resourceName}");
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static (int MainPort, int CertHttpPort) ExtractBoundPorts(WebApplication app, int fallback, bool useHttps)
    {
        int mainPort = fallback;
        int certPort = 0;

        foreach (string url in app.Urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Port <= 0) continue;
            if (useHttps)
            {
                if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) mainPort = uri.Port;
                else if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) certPort = uri.Port;
            }
            else
            {
                mainPort = uri.Port;
            }
        }
        return (mainPort, certPort);
    }

    private static string NormalizeRemoteIp(HttpContext ctx)
    {
        IPAddress? ip = ctx.Connection.RemoteIpAddress;
        if (ip == null) return "unknown";
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();
    }

    /// <summary>
    /// Seekable FileStream wrapper that reports bytes read into live throughput telemetry without breaking HTTP Range processing.
    /// </summary>
    private sealed class CountingReadFileStream : FileStream
    {
        private readonly Action<long>? _onBytesRead;

        public CountingReadFileStream(string path, Action<long>? onBytesRead)
            : base(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, UploadSession.StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan)
        {
            _onBytesRead = onBytesRead;
        }

        public override int Read(byte[] array, int offset, int count)
        {
            int n = base.Read(array, offset, count);
            if (n > 0) _onBytesRead?.Invoke(n);
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = base.Read(buffer);
            if (n > 0) _onBytesRead?.Invoke(n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await base.ReadAsync(buffer, cancellationToken);
            if (n > 0) _onBytesRead?.Invoke(n);
            return n;
        }
    }

    private static string GuessExtensionFromContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return ".bin";
        string ct = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return ct switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/heic" => ".heic",
            "image/heif" => ".heif",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "video/mp4" => ".mp4",
            "video/quicktime" => ".mov",
            "audio/mp4" or "audio/m4a" => ".m4a",
            "audio/mpeg" => ".mp3",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "text/plain" => ".txt",
            _ => ".bin"
        };
    }

    private sealed class VerifyPinRequest
    {
        public string? Pin { get; set; }
    }

    private sealed class InitUploadRequest
    {
        public string? FileName { get; set; }
        public long TotalBytes { get; set; }
        public string? Source { get; set; }
        public string? FileKey { get; set; }
        public string? RelativePath { get; set; }
        public int? MaxChunkSize { get; set; }
    }

    private sealed class BackupCheckRequest
    {
        public List<string>? Keys { get; set; }
    }

    private sealed class CompleteUploadRequest
    {
        public string? ExpectedSha256 { get; set; }
    }

    private static string BuildCertGuideHtml(string httpsUrl, string deviceName, string lang = "zh")
    {
        string safeDevice = System.Net.WebUtility.HtmlEncode(deviceName);
        string safeHttpsUrl = System.Net.WebUtility.HtmlEncode(httpsUrl);
        bool isEn = lang == LocalizationService.LangEn;
        bool isJa = lang == LocalizationService.LangJa;

        string htmlLang = isEn ? "en" : (isJa ? "ja" : "zh-CN");
        string pageTitle = isEn ? "AirBridge · iPhone HTTPS Root CA Setup"
            : (isJa ? "AirBridge · iPhone HTTPS 証明書インストールガイド" : "AirBridge · iPhone HTTPS 根证书安装引导");
        string badgeTxt = isEn ? $"🔒 LAN TLS Encryption · {safeDevice}"
            : (isJa ? $"🔒 LAN TLS 暗号化 · {safeDevice}" : $"🔒 局域网 TLS 加密 · {safeDevice}");
        string h1Txt = isEn ? "Install AirBridge Local Root CA"
            : (isJa ? "AirBridge ローカルルート証明書をインストール" : "安装 AirBridge 本地根证书");
        string leadTxt = isEn ? "One-time setup on iPhone (~20s) to remove TLS warnings and enable encrypted transfer & full Clipboard API."
            : (isJa ? "iPhone で初回のみ約 20 秒設定すると、警告なしで HTTPS 暗号化転送とクリップボード API が利用できます。"
            : "仅需在 iPhone 上操作一次（约 20 秒），即可永久消除安全警告、启用端到端 TLS 加密与完整剪贴板 API。");
        string dlBtnTxt = isEn ? "1. Download Local Root CA (.cer)"
            : (isJa ? "1. ローカルルート証明書 (.cer) をダウンロード" : "1. 点此下载本地根证书 (.cer)");
        string s1Title = isEn ? "Tap \"Allow\" in Safari to download profile"
            : (isJa ? "Safari で「許可」をタップしてプロファイルを保存" : "在 Safari 点击「允许」下载描述文件");
        string s1Desc = isEn ? "After tapping the button above, Safari asks to download a configuration profile. Tap <strong>Allow</strong>."
            : (isJa ? "上の青いボタンをタップすると構成プロファイルのダウンロード確認が出ます。<strong>許可</strong>を選択してください。"
            : "点击上方蓝色按钮后，Safari 会提示网站正尝试下载配置描述文件，请轻点 <strong>允许</strong>。");
        string s2Title = isEn ? "Install the profile in iPhone Settings"
            : (isJa ? "iPhone の「設定」からプロファイルをインストール" : "在 iPhone 设置中安装描述文件");
        string s2Desc = isEn ? "Open Settings and install <strong>AirBridge Local Root CA</strong>:"
            : (isJa ? "設定アプリを開き、<strong>AirBridge Local Root CA</strong> をインストールしてください："
            : "打开系统设置顶部提示或进入以下路径，选择 <strong>AirBridge Local Root CA</strong> 点右上角安装：");
        string s2Path = isEn ? "Settings → General → VPN & Device Management → Downloaded Profile"
            : (isJa ? "設定 → 一般 → VPNとデバイス管理 → ダウンロード済みプロファイル"
            : "设置 → 通用 → VPN 与设备管理 → 已下载描述文件");
        string s3Title = isEn ? "Enable Full Trust for Root Certificate (Important)"
            : (isJa ? "ルート証明書の全面信頼をオンにする（重要）" : "开启根证书完全信任（关键一步）");
        string s3Desc = isEn ? "Finally, toggle <strong>AirBridge Local Root CA</strong> ON under Certificate Trust Settings:"
            : (isJa ? "最後に以下の画面で <strong>AirBridge Local Root CA</strong> のスイッチをオンにします："
            : "安装完成后，进入以下路径将 <strong>AirBridge Local Root CA</strong> 的开关拨至绿色：");
        string s3Path = isEn ? "Settings → General → About → Certificate Trust Settings"
            : (isJa ? "設定 → 一般 → 情報 → 証明書信頼設定"
            : "设置 → 通用 → 关于本机 → 证书信任设置");
        string doneBtnTxt = isEn ? "All Trusted? Open Encrypted AirBridge (HTTPS) →"
            : (isJa ? "信頼設定が完了しました → 暗号化 AirBridge (HTTPS) を開く"
            : "已完成信任 → 进入加密版 AirBridge (HTTPS)");

        return $$"""
            <!DOCTYPE html>
            <html lang="{{htmlLang}}">
            <head>
              <meta charset="UTF-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover" />
              <title>{{pageTitle}}</title>
              <style>
                :root { color-scheme: dark; }
                * { box-sizing: border-box; }
                body {
                  margin: 0; font-family: -apple-system, BlinkMacSystemFont, "SF Pro Text", "PingFang SC", "Hiragino Sans", sans-serif;
                  background: radial-gradient(circle at 15% 10%, rgba(22,168,255,0.22), transparent 45%),
                              radial-gradient(circle at 85% 90%, rgba(110,86,255,0.24), transparent 50%), #070b14;
                  color: #f3f7ff; min-height: 100vh; padding: 20px 16px 40px;
                }
                .wrap { max-width: 500px; margin: 0 auto; }
                .lang-row { display: flex; justify-content: flex-end; gap: 6px; margin-bottom: 10px; }
                .lang-link { color: #9db0ce; text-decoration: none; font-size: 12px; font-weight: 600; padding: 4px 10px; border-radius: 999px; background: rgba(255,255,255,0.08); }
                .hero {
                  background: rgba(18, 25, 42, 0.86); border: 1px solid rgba(160, 200, 255, 0.2);
                  border-radius: 24px; padding: 22px; text-align: center;
                  box-shadow: 0 18px 40px rgba(0, 0, 0, 0.45);
                }
                .badge {
                  display: inline-flex; align-items: center; gap: 6px; padding: 5px 12px;
                  border-radius: 999px; background: rgba(16, 168, 255, 0.16); color: #38b6ff;
                  font-size: 12px; font-weight: 700; margin-bottom: 10px;
                }
                h1 { margin: 4px 0 8px; font-size: 20px; }
                p { margin: 0; font-size: 13.5px; color: #9db0ce; line-height: 1.55; }
                .btn {
                  display: flex; align-items: center; justify-content: center; gap: 8px;
                  width: 100%; padding: 14px 18px; border-radius: 15px; text-decoration: none;
                  font-size: 15px; font-weight: 700; color: #fff; margin-top: 16px;
                  background: linear-gradient(135deg, #12b8ff, #0a84ff, #6e56ff);
                  box-shadow: 0 10px 24px rgba(10, 132, 255, 0.36);
                }
                .btn-green {
                  background: linear-gradient(135deg, #22c55e, #10b981);
                  box-shadow: 0 10px 24px rgba(16, 185, 129, 0.3);
                }
                .step {
                  margin-top: 14px; background: rgba(18, 25, 42, 0.78);
                  border: 1px solid rgba(255, 255, 255, 0.1); border-radius: 18px; padding: 15px 16px;
                  display: flex; gap: 13px; align-items: flex-start;
                }
                .num {
                  width: 28px; height: 28px; border-radius: 999px; flex-shrink: 0;
                  background: linear-gradient(135deg, #16a8ff, #6e56ff); color: #fff;
                  font-size: 14px; font-weight: 800; display: flex; align-items: center; justify-content: center;
                }
                .step h3 { margin: 0 0 4px; font-size: 14.5px; }
                .path {
                  display: inline-block; margin-top: 6px; padding: 4px 9px; border-radius: 8px;
                  background: rgba(255, 255, 255, 0.08); color: #dce8ff; font-size: 12px; font-weight: 600;
                }
              </style>
            </head>
            <body>
              <div class="wrap">
                <div class="lang-row">
                  <a class="lang-link" href="/cert-guide?lang=zh">中文</a>
                  <a class="lang-link" href="/cert-guide?lang=en">EN</a>
                  <a class="lang-link" href="/cert-guide?lang=ja">日本語</a>
                </div>
                <div class="hero">
                  <div class="badge">{{badgeTxt}}</div>
                  <h1>{{h1Txt}}</h1>
                  <p>{{leadTxt}}</p>
                  <a class="btn" href="/ca.cer">{{dlBtnTxt}}</a>
                </div>

                <div class="step">
                  <div class="num">1</div>
                  <div>
                    <h3>{{s1Title}}</h3>
                    <p>{{s1Desc}}</p>
                  </div>
                </div>

                <div class="step">
                  <div class="num">2</div>
                  <div>
                    <h3>{{s2Title}}</h3>
                    <p>{{s2Desc}}</p>
                    <div class="path">{{s2Path}}</div>
                  </div>
                </div>

                <div class="step">
                  <div class="num">3</div>
                  <div>
                    <h3>{{s3Title}}</h3>
                    <p>{{s3Desc}}</p>
                    <div class="path">{{s3Path}}</div>
                  </div>
                </div>

                <a class="btn btn-green" href="{{safeHttpsUrl}}">{{doneBtnTxt}}</a>
              </div>
            </body>
            </html>
            """;
    }

    private sealed class SendTextRequest
    {
        public string? Content { get; set; }
    }
}
