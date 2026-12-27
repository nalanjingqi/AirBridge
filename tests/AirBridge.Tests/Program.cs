using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AirBridge.Models;
using AirBridge.Services;

namespace AirBridge.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("=== AirBridge Automated Verification Suite ===");

        RunTest("QR Code Round-Trip & Reed-Solomon Verification (Versions 1..10)", TestQrCodeRoundTripAllVersions);
        RunTest("Filename Sanitization & Path Traversal Guard", TestFilenameSanitization);
        RunTest("Media Auto-Organizer (Date + Category Classification)", TestMediaOrganizerClassification);
        RunTest("mDNS Wire Protocol (RFC 6762/6763 airbridge.local A & _http._tcp.local PTR/SRV/TXT)", TestMdnsWireProtocol);
        await RunAsyncTest("Single-Instance Named Pipe IPC (Concurrent Multi-File Explorer Right-Click)", TestSingleInstanceNamedPipeIpcAsync);
        await RunAsyncTest("Parallel Out-of-Order Chunks + Cross-Restart Persisted Resume + SHA-256 Verify", TestParallelChunksAndCrossRestartResumeAsync);
        await RunAsyncTest("Receive Confirmation Workflow (Deny / Trust Device) + Device Disconnect Kick", TestReceiveConfirmationAndKickAsync);
        await RunAsyncTest("Pure C# Local Root CA + SAN Cert + Live Kestrel HTTPS TLS Handshake & Companion HTTP Guard", TestLiveHttpsTlsServerAsync);
        await RunAsyncTest("Embedded Kestrel Server: Auth, Chunked Upload/Resume, Cancel, Range Download, Folder & Multi-Select ZIP, Telemetry, Shortcuts, Clipboard Image, WebSocket", TestEndToEndLanServerAsync);
        await RunAsyncTest("Bug-Fix Regressions: Inline Thumb No-Count, Zero-Chunk Complete Guard, Concurrent Approval Auto-Trust & Cancel, WS Unregister Race", TestBugFixRegressionsAsync);
        await RunAsyncTest("Feature 1: Incremental Backup Index (Cross-Restart Dedup) & Folder-Structure Upload Traversal Guard", TestIncrementalBackupAndFolderUploadAsync);
        await RunAsyncTest("Feature 3: Authorized Shared Read-Only Library (Browse, Recursive Search, Range Stream, ZIP, Sandbox Guard)", TestSharedReadOnlyLibraryAsync);
        await RunAsyncTest("Feature 4: History Persistence Across Restart + End-to-End SHA-256 Match & Corruption Reject (422)", TestHistoryPersistenceAndSha256IntegrityAsync);
        await RunAsyncTest("Feature 5: Connection Diagnostics Engine + HTTPS Companion /cert-guide Illustrated Page", TestDiagnosticsAndHttpsCertGuideAsync);
        await RunAsyncTest("Feature 6: mDNS _airbridge._tcp.local Peer Radar Protocol + Live PC-to-PC SHA-256 File & Text Transfer", TestMdnsPeerRadarAndPcToPcTransferAsync);
        await RunAsyncTest("Multi-Language (zh/en/ja): Dictionary Completeness, Format Placeholders, Host Sync & Localized /cert-guide", TestMultiLanguageLocalizationAsync);
        await RunAsyncTest("Video Transfer Resilience: Client maxChunkSize Cap, Idempotent /complete Retry & Antivirus Lock Recovery", TestVideoTransferResilienceAsync);

        Console.WriteLine();
        Console.WriteLine($"Summary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}\n       {ex}");
        }
    }

    private static async Task RunAsyncTest(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}\n       {ex}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
    }

    // =========================================================================
    // Test 1: Independent ISO/IEC 18004 QR Code Decoder + RS Syndrome Validator
    // =========================================================================
    private static void TestQrCodeRoundTripAllVersions()
    {
        string[] testPayloads =
        {
            "HI",                                                       // V1
            "http://192.168.1.8:9527/?t=482910",                        // V2-3 realistic LAN URL
            "http://172.20.10.2:9527/?t=903412",                        // iPhone hotspot URL
            new string('A', 40),                                        // V3
            new string('B', 60),                                        // V4
            new string('C', 80),                                        // V5
            new string('D', 100),                                       // V6
            new string('E', 120),                                       // V7 (has version info!)
            new string('F', 148),                                       // V8 (2 groups!)
            new string('G', 175),                                       // V9 (2 groups!)
            "http://192.168.31.188:9527/?t=123456&note=" + new string('X', 165), // V10 (16-bit char count!)
            "中文UTF8测试: http://10.0.0.5:9527/?t=654321"               // Multi-byte UTF-8
        };

        foreach (string expected in testPayloads)
        {
            bool[,] matrix = QrCodeGenerator.Encode(expected);
            string decoded = DecodeAndValidateQrMatrix(matrix);
            Assert(decoded == expected, $"QR round-trip mismatch! Expected length {expected.Length}, got '{decoded}'");

            string svg = QrCodeGenerator.CreateSvg(expected);
            Assert(svg.StartsWith("<svg") && svg.EndsWith("</svg>"), "SVG generation invalid");
        }
    }

    private static string DecodeAndValidateQrMatrix(bool[,] m)
    {
        int size = m.GetLength(0);
        Assert(size == m.GetLength(1) && (size - 21) % 4 == 0, $"Invalid QR dimension {size}");
        int version = (size - 21) / 4 + 1;
        var spec = QrCodeGenerator.VersionSpecs.Single(v => v.Version == version);

        // 1. Verify fixed dark module
        Assert(m[size - 8, 8], $"Fixed dark module missing for V{version}");

        // 2. Verify timing patterns
        for (int i = 8; i < size - 8; i++)
        {
            bool expectedTiming = (i % 2) == 0;
            Assert(m[6, i] == expectedTiming && m[i, 6] == expectedTiming, $"Timing pattern mismatch at {i}");
        }

        // 3. Extract and compare BOTH format info copies
        int fmt1 = 0;
        int[] r1 = { 0, 1, 2, 3, 4, 5, 7, 8, 8, 8, 8, 8, 8, 8, 8 };
        int[] c1 = { 8, 8, 8, 8, 8, 8, 8, 8, 7, 5, 4, 3, 2, 1, 0 };
        for (int k = 0; k < 15; k++)
        {
            if (m[r1[k], c1[k]]) fmt1 |= (1 << k);
        }

        int fmt2 = 0;
        int[] r2 = { 8, 8, 8, 8, 8, 8, 8, 8, size - 7, size - 6, size - 5, size - 4, size - 3, size - 2, size - 1 };
        int[] c2 = { size - 1, size - 2, size - 3, size - 4, size - 5, size - 6, size - 7, size - 8, 8, 8, 8, 8, 8, 8, 8 };
        for (int k = 0; k < 15; k++)
        {
            if (m[r2[k], c2[k]]) fmt2 |= (1 << k);
        }

        Assert(fmt1 == fmt2, $"Format info copy mismatch on V{version}: {fmt1:X} vs {fmt2:X}");
        int unmaskedFmt = fmt1 ^ 0x5412;
        // Verify BCH(15,5) remainder == 0
        int rem = unmaskedFmt;
        for (int i = 4; i >= 0; i--)
        {
            if ((rem & (1 << (i + 10))) != 0) rem ^= 0x537 << i;
        }
        Assert(rem == 0, $"Format info BCH check failed on V{version}");

        int ecBits = (unmaskedFmt >> 13) & 0b11;
        int mask = (unmaskedFmt >> 10) & 0b111;
        Assert(ecBits == 0b00, $"Expected EC level M (00), got {ecBits}");

        // 4. Verify BOTH version info copies for V7+
        if (version >= 7)
        {
            int v1 = 0, v2 = 0;
            for (int i = 0; i < 18; i++)
            {
                int r = size - 11 + (i % 3);
                int c = i / 3;
                if (m[r, c]) v1 |= (1 << i);
                if (m[c, r]) v2 |= (1 << i);
            }
            Assert(v1 == v2, $"Version info copies mismatch on V{version}");
            Assert((v1 >> 12) == version, $"Version info value mismatch: {v1 >> 12} vs {version}");
            int vrem = v1;
            for (int i = 5; i >= 0; i--)
            {
                if ((vrem & (1 << (i + 12))) != 0) vrem ^= 0x1F25 << i;
            }
            Assert(vrem == 0, $"Version info BCH check failed on V{version}");
        }

        // 5. Recompute function mask independently and read unmasked codewords
        var isFunc = BuildFunctionMask(size, spec);
        int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        int totalCodewords = spec.TotalDataCodewords + totalBlocks * spec.EcCodewordsPerBlock;
        var rawCodewords = new byte[totalCodewords];

        int bitIdx = 0;
        bool up = true;
        for (int rightCol = size - 1; rightCol >= 1; rightCol -= 2)
        {
            if (rightCol == 6) rightCol = 5;
            for (int step = 0; step < size; step++)
            {
                int r = up ? (size - 1 - step) : step;
                for (int dx = 0; dx < 2; dx++)
                {
                    int c = rightCol - dx;
                    if (isFunc[r, c]) continue;
                    if (bitIdx >= totalCodewords * 8) continue;

                    bool bit = m[r, c] ^ QrCodeGenerator.ShouldInvert(mask, r, c);
                    if (bit)
                    {
                        rawCodewords[bitIdx >> 3] |= (byte)(1 << (7 - (bitIdx & 7)));
                    }
                    bitIdx++;
                }
            }
            up = !up;
        }
        Assert(bitIdx == totalCodewords * 8, $"Expected {totalCodewords * 8} bits, read {bitIdx}");

        // 6. De-interleave blocks & verify Reed-Solomon syndromes == 0 on every block!
        var dataBlocks = new List<byte[]>();
        for (int i = 0; i < spec.Group1Blocks; i++) dataBlocks.Add(new byte[spec.Group1DataCodewords]);
        for (int i = 0; i < spec.Group2Blocks; i++) dataBlocks.Add(new byte[spec.Group2DataCodewords]);
        var ecBlocks = Enumerable.Range(0, totalBlocks).Select(_ => new byte[spec.EcCodewordsPerBlock]).ToList();

        int pos = 0;
        int maxData = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        for (int col = 0; col < maxData; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (col < dataBlocks[b].Length) dataBlocks[b][col] = rawCodewords[pos++];
            }
        }
        for (int col = 0; col < spec.EcCodewordsPerBlock; col++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                ecBlocks[b][col] = rawCodewords[pos++];
            }
        }

        // Verify GF(256) RS syndrome S_j = P(alpha^j) == 0 for j = 0 .. ecLen-1
        byte[] gfExp = BuildGfExp();
        for (int b = 0; b < totalBlocks; b++)
        {
            byte[] fullPoly = dataBlocks[b].Concat(ecBlocks[b]).ToArray();
            for (int j = 0; j < spec.EcCodewordsPerBlock; j++)
            {
                byte alpha = gfExp[j];
                byte eval = 0;
                foreach (byte coeff in fullPoly)
                {
                    eval = (byte)(QrCodeGenerator.GfMul(eval, alpha) ^ coeff);
                }
                Assert(eval == 0, $"Reed-Solomon syndrome non-zero on V{version} block {b} root {j}");
            }
        }

        // 7. Decode byte-mode payload
        byte[] allData = dataBlocks.SelectMany(x => x).ToArray();
        int bitPos = 0;
        int ReadBits(int count)
        {
            int val = 0;
            for (int i = 0; i < count; i++)
            {
                int b = (allData[bitPos >> 3] >> (7 - (bitPos & 7))) & 1;
                val = (val << 1) | b;
                bitPos++;
            }
            return val;
        }

        int mode = ReadBits(4);
        Assert(mode == 0b0100, $"Expected byte mode 0100, got {mode}");
        int charCount = ReadBits(version <= 9 ? 8 : 16);
        byte[] decodedBytes = new byte[charCount];
        for (int i = 0; i < charCount; i++)
        {
            decodedBytes[i] = (byte)ReadBits(8);
        }
        return Encoding.UTF8.GetString(decodedBytes);
    }

    private static bool[,] BuildFunctionMask(int size, QrCodeGenerator.VersionSpec spec)
    {
        var f = new bool[size, size];
        void MarkFinder(int tr, int lc)
        {
            for (int dr = -1; dr <= 7; dr++)
                for (int dc = -1; dc <= 7; dc++)
                {
                    int r = tr + dr, c = lc + dc;
                    if (r >= 0 && r < size && c >= 0 && c < size) f[r, c] = true;
                }
        }
        MarkFinder(0, 0);
        MarkFinder(0, size - 7);
        MarkFinder(size - 7, 0);

        for (int i = 0; i < size; i++) { f[6, i] = true; f[i, 6] = true; }
        for (int i = 0; i < 9; i++) { f[8, i] = true; f[i, 8] = true; }
        for (int i = size - 8; i < size; i++) { f[8, i] = true; f[i, 8] = true; }

        foreach (int r in spec.AlignmentCenters)
        {
            foreach (int c in spec.AlignmentCenters)
            {
                if ((r <= 8 && c <= 8) || (r <= 8 && c >= size - 9) || (r >= size - 9 && c <= 8)) continue;
                for (int dr = -2; dr <= 2; dr++)
                    for (int dc = -2; dc <= 2; dc++)
                        f[r + dr, c + dc] = true;
            }
        }

        if (spec.Version >= 7)
        {
            for (int i = 0; i < 6; i++)
                for (int j = 0; j < 3; j++)
                {
                    f[size - 11 + j, i] = true;
                    f[i, size - 11 + j] = true;
                }
        }
        return f;
    }

    private static byte[] BuildGfExp()
    {
        var exp = new byte[255];
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            exp[i] = (byte)x;
            x <<= 1;
            if ((x & 0x100) != 0) x ^= 0x11D;
        }
        return exp;
    }

    // =========================================================================
    // Test 2: Filename Sanitization & Uniqueness
    // =========================================================================
    private static void TestFilenameSanitization()
    {
        Assert(MimeTypeHelper.SanitizeFileName("../../Windows/System32/evil.exe") == "evil.exe", "Unix traversal strip failed");
        Assert(MimeTypeHelper.SanitizeFileName("C:\\temp\\..\\bad:name?.jpg") == "bad_name_.jpg", "Invalid char replacement failed");
        Assert(MimeTypeHelper.SanitizeFileName("CON.txt") == "_CON.txt", "Reserved device name guard failed");
        Assert(MimeTypeHelper.SanitizeFileName("旅行照片 2026.HEIC") == "旅行照片 2026.HEIC", "Unicode filename altered unexpectedly");

        string tmp = Path.Combine(Path.GetTempPath(), "AirBridge_SanitizeTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string p1 = MimeTypeHelper.GetUniqueFilePath(tmp, "photo.jpg");
            File.WriteAllText(p1, "1");
            string p2 = MimeTypeHelper.GetUniqueFilePath(tmp, "photo.jpg");
            Assert(Path.GetFileName(p2) == "photo (1).jpg", $"Expected 'photo (1).jpg', got '{Path.GetFileName(p2)}'");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    // =========================================================================
    // Test 3: Live Kestrel Server End-to-End Integration Suite
    // =========================================================================
    private static async Task TestEndToEndLanServerAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_E2E_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        string shareDir = Path.Combine(tempRoot, "ShareSource");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(shareDir);

        var settings = new AppSettings
        {
            Port = 0, // Ephemeral port for deterministic test isolation
            SaveDirectory = saveDir,
            Pin = "482910",
            RequirePin = true,
            KeepFixedPin = true,
            DeviceName = "Test-Windows-PC"
        };

        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub);
        int port = await server.StartAsync(0);
        Assert(port > 0, "Server failed to bind ephemeral port");

        string baseUrl = $"http://127.0.0.1:{port}";

        try
        {
            using var anonClient = new HttpClient { BaseAddress = new Uri(baseUrl) };

            // 1. Auth guard check
            var unauthRes = await anonClient.GetAsync("/api/state");
            Assert(unauthRes.StatusCode == HttpStatusCode.Unauthorized, "Unauthenticated /api/state should be 401");

            var wrongPinRes = await anonClient.PostAsync("/api/auth/verify",
                new StringContent("{\"pin\":\"000000\"}", Encoding.UTF8, "application/json"));
            Assert(wrongPinRes.StatusCode == HttpStatusCode.Unauthorized, "Wrong PIN should be 401");

            // Authenticated HttpClient with cookie container (simulates scanning QR code /?t=482910)
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer() };
            using var client = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
            var qrLanding = await client.GetAsync("/?t=482910");
            Assert(qrLanding.IsSuccessStatusCode, "QR landing page failed");
            string html = await qrLanding.Content.ReadAsStringAsync();
            Assert(html.Contains("AirBridge"), "Embedded index.html missing brand title");

            var stateRes = await client.GetAsync("/api/state");
            Assert(stateRes.IsSuccessStatusCode, "Cookie-authenticated /api/state should succeed");

            // 2. Multi-chunk resumable upload (2.5 MB across 3 chunks + fileKey cross-init resume + SHA256 verify)
            byte[] payload = new byte[2_500_000];
            RandomNumberGenerator.Fill(payload);
            byte[] expectedHash = SHA256.HashData(payload);
            string fileKey = $"4K_视频_测试.MOV|{payload.Length}|1760000000000";

            var initRes = await client.PostAsync("/api/upload/init",
                new StringContent(JsonSerializer.Serialize(new { fileName = "4K_视频_测试.MOV", totalBytes = payload.Length, fileKey }),
                    Encoding.UTF8, "application/json"));
            Assert(initRes.IsSuccessStatusCode, "Upload init failed");
            using var initDoc = JsonDocument.Parse(await initRes.Content.ReadAsStringAsync());
            string uploadId = initDoc.RootElement.GetProperty("uploadId").GetString()!;
            Assert(!initDoc.RootElement.GetProperty("resumed").GetBoolean(), "Fresh upload should not be marked resumed");

            // Send chunk 0 (0..900_000)
            using (var c0 = new ByteArrayContent(payload, 0, 900_000))
            {
                c0.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                var put0 = await client.PutAsync($"/api/upload/{uploadId}/chunk?offset=0", c0);
                Assert(put0.IsSuccessStatusCode, $"Chunk 0 PUT failed: {put0.StatusCode}");
            }

            // Simulate page reload / reconnect: call /api/upload/init again with SAME fileKey -> must resume at 900_000!
            var resumeInitRes = await client.PostAsync("/api/upload/init",
                new StringContent(JsonSerializer.Serialize(new { fileName = "4K_视频_测试.MOV", totalBytes = payload.Length, fileKey }),
                    Encoding.UTF8, "application/json"));
            Assert(resumeInitRes.IsSuccessStatusCode, "Resume init failed");
            using var resumeDoc = JsonDocument.Parse(await resumeInitRes.Content.ReadAsStringAsync());
            Assert(resumeDoc.RootElement.GetProperty("resumed").GetBoolean(), "Expected resumed=true for matching fileKey");
            Assert(resumeDoc.RootElement.GetProperty("uploadId").GetString() == uploadId, "Expected same uploadId on resume");
            Assert(resumeDoc.RootElement.GetProperty("receivedBytes").GetInt64() == 900_000, "Expected resume offset 900_000");

            // Send remaining chunks from resumed offset (including testing adaptive chunk size recommendation)
            Assert(hub.GetRecommendedChunkSize(2L * 1024 * 1024 * 1024) == 16 * 1024 * 1024, "Expected 16 MB chunk for >=1GB files in auto 3-way parallel mode");
            Assert(hub.GetRecommendedChunkSize(200L * 1024 * 1024) == 8 * 1024 * 1024, "Expected 8 MB chunk for 64MB..1GB files in auto 3-way parallel mode");
            Assert(hub.GetRecommendedChunkSize(10L * 1024 * 1024) == 4 * 1024 * 1024, "Expected 4 MB chunk for <64MB files");

            // Verify impossibly huge file (> free disk space) is rejected immediately with HTTP 507
            var hugeRes = await client.PostAsync("/api/upload/init",
                new StringContent(JsonSerializer.Serialize(new { fileName = "too_big.iso", totalBytes = 900_000_000_000_000L }),
                    Encoding.UTF8, "application/json"));
            Assert(hugeRes.StatusCode == HttpStatusCode.InsufficientStorage, $"Expected 507 InsufficientStorage, got {hugeRes.StatusCode}");

            int[] remainingBounds = { 900_000, 1_800_000, payload.Length };
            for (int i = 0; i < remainingBounds.Length - 1; i++)
            {
                int start = remainingBounds[i];
                int len = remainingBounds[i + 1] - start;
                using var chunkContent = new ByteArrayContent(payload, start, len);
                chunkContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                var putRes = await client.PutAsync($"/api/upload/{uploadId}/chunk?offset={start}", chunkContent);
                Assert(putRes.IsSuccessStatusCode, $"Resumed chunk {i} PUT failed: {putRes.StatusCode}");
            }

            var completeRes = await client.PostAsync($"/api/upload/{uploadId}/complete", null);
            Assert(completeRes.IsSuccessStatusCode, "Upload complete failed");
            string savedVideoPath = Path.Combine(saveDir, "4K_视频_测试.MOV");
            Assert(File.Exists(savedVideoPath), "Completed upload not found on disk");
            byte[] actualHash = SHA256.HashData(await File.ReadAllBytesAsync(savedVideoPath));
            Assert(actualHash.SequenceEqual(expectedHash), "Uploaded file SHA256 mismatch after resume!");
            Assert(Directory.GetFiles(saveDir, "*.part").Length == 0, "Stale .part temp file left behind");

            // 3. Upload cancel cleans up .part file
            var cancelInit = await client.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"cancel_me.bin\",\"totalBytes\":1024}", Encoding.UTF8, "application/json"));
            using var cancelDoc = JsonDocument.Parse(await cancelInit.Content.ReadAsStringAsync());
            string cancelId = cancelDoc.RootElement.GetProperty("uploadId").GetString()!;
            await client.PutAsync($"/api/upload/{cancelId}/chunk?offset=0", new ByteArrayContent(new byte[512]));
            var delRes = await client.DeleteAsync($"/api/upload/{cancelId}");
            Assert(delRes.IsSuccessStatusCode, "Cancel upload failed");
            Assert(Directory.GetFiles(saveDir, "*.part").Length == 0, "Cancelled upload did not clean .part file");

            // 4. Windows -> iPhone single file download + HTTP Range seeking + RFC 5987 UTF-8 filename
            string sharedFile = Path.Combine(shareDir, "演示文件_中文.mp4");
            byte[] sharedBytes = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
            await File.WriteAllBytesAsync(sharedFile, sharedBytes);
            var addedFiles = hub.AddSharedPaths(new[] { sharedFile });
            Assert(addedFiles.Count == 1, "Failed to add shared file");
            string fileId = addedFiles[0].Id;

            var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/files/{fileId}/download");
            rangeReq.Headers.Range = new RangeHeaderValue(100, 199);
            var rangeRes = await client.SendAsync(rangeReq);
            Assert(rangeRes.StatusCode == HttpStatusCode.PartialContent, $"Expected 206 PartialContent, got {rangeRes.StatusCode}");
            byte[] slice = await rangeRes.Content.ReadAsByteArrayAsync();
            Assert(slice.Length == 100 && slice.SequenceEqual(sharedBytes[100..200]), "Range bytes mismatch");
            string cd = rangeRes.Content.Headers.ContentDisposition?.ToString() ?? string.Empty;
            Assert(cd.Contains("UTF-8''", StringComparison.OrdinalIgnoreCase), $"Missing RFC 5987 filename*: {cd}");

            // 5. Folder sharing: listing, path-traversal defense, individual entry download, & streaming ZIP
            string nestedFolder = Path.Combine(shareDir, "旅行相册");
            Directory.CreateDirectory(Path.Combine(nestedFolder, "Day1"));
            await File.WriteAllTextAsync(Path.Combine(nestedFolder, "readme.txt"), "Hello AirBridge");
            await File.WriteAllTextAsync(Path.Combine(nestedFolder, "Day1", "note.txt"), "Nested File Content");
            var addedFolder = hub.AddSharedPaths(new[] { nestedFolder });
            string folderId = addedFolder[0].Id;

            var entriesRes = await client.GetAsync($"/api/files/{folderId}/entries");
            Assert(entriesRes.IsSuccessStatusCode, "Folder listing failed");
            string entriesJson = await entriesRes.Content.ReadAsStringAsync();
            Assert(entriesJson.Contains("Day1/note.txt"), "Nested entry missing from listing");

            var traversalRes = await client.GetAsync($"/api/files/{folderId}/entry?path=../演示文件_中文.mp4");
            Assert(traversalRes.StatusCode == HttpStatusCode.NotFound, "Path traversal was not blocked!");

            var singleEntryRes = await client.GetAsync($"/api/files/{folderId}/entry?path=Day1/note.txt");
            Assert(await singleEntryRes.Content.ReadAsStringAsync() == "Nested File Content", "Folder single entry download mismatch");

            var zipRes = await client.GetAsync($"/api/files/{folderId}/download");
            Assert(zipRes.IsSuccessStatusCode, "Folder streaming ZIP failed");
            using (var zipStream = await zipRes.Content.ReadAsStreamAsync())
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                Assert(zip.Entries.Count == 2, $"Expected 2 ZIP entries, got {zip.Entries.Count}");
                var noteEntry = zip.GetEntry("Day1/note.txt");
                Assert(noteEntry != null, "Missing Day1/note.txt inside streamed ZIP");
                using var sr = new StreamReader(noteEntry!.Open());
                Assert(await sr.ReadToEndAsync() == "Nested File Content", "ZIP entry content mismatch");
            }

            // 5b. Multi-select streaming ZIP download (/api/files/download-selected.zip?ids=...)
            string extraFile = Path.Combine(shareDir, "extra_pic.jpg");
            await File.WriteAllBytesAsync(extraFile, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 });
            var addedExtra = hub.AddSharedPaths(new[] { extraFile });
            string extraId = addedExtra[0].Id;

            var selZipRes = await client.GetAsync($"/api/files/download-selected.zip?ids={fileId},{extraId}");
            Assert(selZipRes.IsSuccessStatusCode, "Selected items ZIP download failed");
            using (var selStream = await selZipRes.Content.ReadAsStreamAsync())
            using (var selZip = new ZipArchive(selStream, ZipArchiveMode.Read))
            {
                Assert(selZip.Entries.Count == 2, $"Expected 2 selected ZIP entries, got {selZip.Entries.Count}");
                Assert(selZip.GetEntry("演示文件_中文.mp4") != null && selZip.GetEntry("extra_pic.jpg") != null, "Selected ZIP entries mismatch");
            }

            // Verify throughput telemetry accounted for uploads + downloads
            var (_, peakBps, totalTransferred) = hub.SampleThroughput(1.0);
            Assert(totalTransferred > payload.Length && peakBps > 0, $"Throughput telemetry missing bytes: total={totalTransferred}, peak={peakBps}");

            // 6. iOS Shortcuts API (both multipart/form-data and raw binary + text)
            using (var mp = new MultipartFormDataContent())
            {
                mp.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("shortcut-multipart-body")), "file", "shortcut_pic.jpg");
                var scRes = await anonClient.PostAsync("/api/shortcut/upload?token=482910", mp);
                Assert(scRes.IsSuccessStatusCode, "Shortcuts multipart upload failed");
                Assert(File.ReadAllText(Path.Combine(saveDir, "shortcut_pic.jpg")) == "shortcut-multipart-body", "Shortcuts multipart content mismatch");
            }

            using (var rawContent = new ByteArrayContent(Encoding.UTF8.GetBytes("shortcut-raw-body")))
            {
                rawContent.Headers.ContentType = new MediaTypeHeaderValue("image/heic");
                var scRawRes = await anonClient.PostAsync("/api/shortcut/upload?token=482910&filename=IMG_9999.HEIC", rawContent);
                Assert(scRawRes.IsSuccessStatusCode, "Shortcuts raw upload failed");
                Assert(File.ReadAllText(Path.Combine(saveDir, "IMG_9999.HEIC")) == "shortcut-raw-body", "Shortcuts raw content mismatch");
            }

            var scTextRes = await anonClient.PostAsync("/api/shortcut/text?token=482910",
                new StringContent("验证码 884210", Encoding.UTF8, "text/plain"));
            Assert(scTextRes.IsSuccessStatusCode, "Shortcuts text upload failed");
            Assert(hub.GetTextMessages().Any(m => m.Content == "验证码 884210"), "Shortcut text missing in hub");

            // 6b. Clipboard image direct upload endpoint
            ReceivedFileItem? clipEventItem = null;
            hub.ClipboardImageReceivedFromPhone += rec => clipEventItem = rec;
            byte[] fakePng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
            using (var pngContent = new ByteArrayContent(fakePng))
            {
                pngContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                var clipImgRes = await client.PostAsync("/api/clipboard/image?filename=iphone_snap.png", pngContent);
                Assert(clipImgRes.IsSuccessStatusCode, "Clipboard image upload failed");
            }
            Assert(clipEventItem != null && File.ReadAllBytes(clipEventItem!.SavedPath).SequenceEqual(fakePng),
                "Clipboard image event or saved bytes mismatch");

            // 7. WebSocket real-time push test
            using var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Safari/604.1");
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token=482910"), CancellationToken.None);

            // Allow server accept loop to register client
            await Task.Delay(100);
            Assert(hub.GetConnectedClients().Count == 1, "WebSocket client not registered");
            Assert(hub.GetConnectedClients()[0].DeviceLabel.Contains("iPhone"), "Device label parsing failed");

            hub.AddTextMessage("Hello from Windows!", "Windows");

            var wsBuf = new byte[4096];
            using var wsCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            string receivedEvent = string.Empty;
            while (!receivedEvent.Contains("text_added"))
            {
                var res = await ws.ReceiveAsync(wsBuf, wsCts.Token);
                receivedEvent = Encoding.UTF8.GetString(wsBuf, 0, res.Count);
            }
            Assert(receivedEvent.Contains("Hello from Windows!"), "WebSocket broadcast payload mismatch");
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }

    // =========================================================================
    // Test 4: mDNS RFC 6762 / 6763 Packet Parsing & Response Verification
    // =========================================================================
    private static void TestMdnsWireProtocol()
    {
        var ip = IPAddress.Parse("192.168.1.88");

        // 1. Standard A query for airbridge.local
        byte[] queryA = MdnsResponderService.BuildQueryPacket("airbridge.local", qtype: 1, unicastResponse: false, txId: 0x1234);
        bool matched = MdnsResponderService.TryBuildResponseForQuery(
            queryA, queryA.Length, "airbridge.local", "AirBridge-airbridge._http._tcp.local", ip, 9527,
            out byte[]? respA, out bool unicast);
        Assert(matched && respA != null && !unicast, "mDNS A query should match multicast");
        Assert(respA![0] == 0 && respA[1] == 0, "Multicast mDNS response txId must be 0");
        Assert(respA[2] == 0x84 && respA[3] == 0x00, "mDNS response flags must be 0x8400 (QR+AA)");
        Assert(respA[7] == 1, "Expected ANCOUNT=1 for A response");
        // Verify trailing 4 bytes equal 192.168.1.88
        Assert(respA[^4] == 192 && respA[^3] == 168 && respA[^2] == 1 && respA[^1] == 88, "mDNS A record IPv4 RDATA mismatch");

        // 2. QU unicast bit query echoes txId
        byte[] queryQu = MdnsResponderService.BuildQueryPacket("AIRBRIDGE.LOCAL", qtype: 1, unicastResponse: true, txId: 0xABCD);
        bool matchedQu = MdnsResponderService.TryBuildResponseForQuery(
            queryQu, queryQu.Length, "airbridge.local", "AirBridge-airbridge._http._tcp.local", ip, 9527,
            out byte[]? respQu, out bool unicastQu);
        Assert(matchedQu && unicastQu && respQu != null, "Case-insensitive QU query failed");
        Assert(respQu![0] == 0xAB && respQu[1] == 0xCD, "Unicast reply must echo query txId");

        // 3. _http._tcp.local PTR service discovery query returns 4 records (PTR+SRV+TXT+A)
        byte[] queryPtr = MdnsResponderService.BuildQueryPacket("_http._tcp.local", qtype: 12);
        bool matchedPtr = MdnsResponderService.TryBuildResponseForQuery(
            queryPtr, queryPtr.Length, "airbridge.local", "AirBridge-airbridge._http._tcp.local", ip, 9527,
            out byte[]? respPtr, out _);
        Assert(matchedPtr && respPtr != null && respPtr[7] == 4, "Expected ANCOUNT=4 for _http._tcp.local PTR response");

        // 4. Unrelated domain must be ignored
        byte[] queryOther = MdnsResponderService.BuildQueryPacket("printer.local", qtype: 1);
        bool matchedOther = MdnsResponderService.TryBuildResponseForQuery(
            queryOther, queryOther.Length, "airbridge.local", "AirBridge-airbridge._http._tcp.local", ip, 9527,
            out _, out _);
        Assert(!matchedOther, "Unrelated domain should not trigger response");
    }

    // =========================================================================
    // Test 5: Single-Instance Named Pipe IPC (Concurrent Explorer Multi-Select)
    // =========================================================================
    private static async Task TestSingleInstanceNamedPipeIpcAsync()
    {
        string testPipe = "AirBridge_TestPipe_" + Guid.NewGuid().ToString("N");
        var received = new List<string>();
        var gate = new object();

        using var ipc = new SingleInstanceIpcService(testPipe);
        ipc.MessageReceived += msg =>
        {
            lock (gate)
            {
                received.AddRange(msg.Paths);
            }
        };
        ipc.StartListening();
        await Task.Delay(80);

        // Simulate 3 Explorer instances sending paths simultaneously
        var tasks = Enumerable.Range(1, 3).Select(i => Task.Run(() =>
        {
            bool sent = SingleInstanceIpcService.TrySendToRunningInstance(
                new IpcMessage { Action = "send", Paths = new List<string> { $@"C:\fake\file_{i}.jpg" } },
                testPipe);
            Assert(sent, $"IPC send {i} failed");
        })).ToArray();
        await Task.WhenAll(tasks);

        for (int wait = 0; wait < 20; wait++)
        {
            lock (gate) { if (received.Count == 3) break; }
            await Task.Delay(50);
        }

        lock (gate)
        {
            Assert(received.Count == 3, $"Expected 3 IPC paths, got {received.Count}");
        }

        var parsed = SingleInstanceIpcService.ExtractSendPathsFromArgs(new[] { "--send", @"C:\a\b.txt" });
        Assert(parsed.Count == 1 && parsed[0] == @"C:\a\b.txt", "Arg extraction failed");
    }

    // =========================================================================
    // Test 6: Concurrent Out-of-Order Chunks + Cross-Restart Persisted Resume
    // =========================================================================
    private static async Task TestParallelChunksAndCrossRestartResumeAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_ParallelResume_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        Directory.CreateDirectory(saveDir);

        // 10 MB file -> with 4 MB auto chunks => 3 chunks (4 MB, 4 MB, 2 MB)
        byte[] payload = new byte[10 * 1024 * 1024];
        RandomNumberGenerator.Fill(payload);
        byte[] expectedHash = SHA256.HashData(payload);
        string fileKey = $"ProRes_Huge.mov|{payload.Length}|1765432100000";

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = saveDir,
            Pin = "778899",
            RequirePin = true,
            ChunkMode = "auto"
        };

        string savedUploadId;
        int chunkSize;

        try
        {
            // --- INSTANCE 1: Upload chunks 2 and 0 CONCURRENTLY out-of-order, leave chunk 1 missing, then shut down! ---
            using (var hub1 = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json")))
            await using (var server1 = new LanServer(hub1))
            {
                int port1 = await server1.StartAsync(0);
                using var http1 = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port1}") };
                http1.DefaultRequestHeaders.Add("X-AirBridge-Token", "778899");

                var init1 = await http1.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new { fileName = "ProRes_Huge.mov", totalBytes = payload.Length, fileKey }),
                        Encoding.UTF8, "application/json"));
                Assert(init1.IsSuccessStatusCode, "Instance 1 init failed");
                using var doc1 = JsonDocument.Parse(await init1.Content.ReadAsStringAsync());
                savedUploadId = doc1.RootElement.GetProperty("uploadId").GetString()!;
                chunkSize = doc1.RootElement.GetProperty("chunkSize").GetInt32();
                int totalChunks = doc1.RootElement.GetProperty("totalChunks").GetInt32();
                Assert(totalChunks == 3 && chunkSize == 4 * 1024 * 1024, $"Unexpected chunk layout: {totalChunks} x {chunkSize}");

                // Upload chunk 2 (8MB..10MB) and chunk 0 (0..4MB) in parallel!
                var t2 = Task.Run(async () =>
                {
                    using var c2 = new ByteArrayContent(payload, 2 * chunkSize, payload.Length - 2 * chunkSize);
                    var r = await http1.PutAsync($"/api/upload/{savedUploadId}/chunk?offset={2 * chunkSize}&chunkIndex=2", c2);
                    Assert(r.IsSuccessStatusCode, "Parallel chunk 2 failed");
                });
                var t0 = Task.Run(async () =>
                {
                    using var c0 = new ByteArrayContent(payload, 0, chunkSize);
                    var r = await http1.PutAsync($"/api/upload/{savedUploadId}/chunk?offset=0&chunkIndex=0", c0);
                    Assert(r.IsSuccessStatusCode, "Parallel chunk 0 failed");
                });
                await Task.WhenAll(t2, t0);

                // Completing while chunk 1 is still missing must be rejected with 400!
                var badComplete = await http1.PostAsync($"/api/upload/{savedUploadId}/complete", null);
                Assert(badComplete.StatusCode == HttpStatusCode.BadRequest, "Completing with missing chunk should return 400");

                await server1.StopAsync();
            }

            // Confirm .part and .part.meta.json survived app shutdown!
            Assert(Directory.GetFiles(saveDir, "*.part").Length == 1, ".part file should survive restart");
            Assert(Directory.GetFiles(saveDir, "*.part.meta.json").Length == 1, ".part.meta.json should survive restart");

            // --- INSTANCE 2 (Simulating AirBridge.exe restart): Re-init with same fileKey -> resumes [0, 2]! ---
            using (var hub2 = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json")))
            await using (var server2 = new LanServer(hub2))
            {
                Assert(hub2.GetPendingResumeCount() == 1, "Hub 2 failed to load persisted incomplete session on startup");
                int port2 = await server2.StartAsync(0);
                using var http2 = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port2}") };
                http2.DefaultRequestHeaders.Add("X-AirBridge-Token", "778899");

                var init2 = await http2.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new { fileName = "ProRes_Huge.mov", totalBytes = payload.Length, fileKey }),
                        Encoding.UTF8, "application/json"));
                Assert(init2.IsSuccessStatusCode, "Instance 2 resume init failed");
                using var doc2 = JsonDocument.Parse(await init2.Content.ReadAsStringAsync());
                Assert(doc2.RootElement.GetProperty("resumed").GetBoolean(), "Expected cross-restart resumed=true");
                Assert(doc2.RootElement.GetProperty("uploadId").GetString() == savedUploadId, "Expected same uploadId after restart");
                int[] completed = doc2.RootElement.GetProperty("completedChunks").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                Assert(completed.SequenceEqual(new[] { 0, 2 }), $"Expected completedChunks [0, 2], got [{string.Join(',', completed)}]");

                // Upload ONLY missing chunk 1 (4MB..8MB)
                using var c1 = new ByteArrayContent(payload, chunkSize, chunkSize);
                var r1 = await http2.PutAsync($"/api/upload/{savedUploadId}/chunk?offset={chunkSize}&chunkIndex=1", c1);
                Assert(r1.IsSuccessStatusCode, "Missing chunk 1 upload failed");

                var complete2 = await http2.PostAsync($"/api/upload/{savedUploadId}/complete", null);
                Assert(complete2.IsSuccessStatusCode, "Final complete after restart failed");

                string finalPath = Path.Combine(saveDir, "ProRes_Huge.mov");
                Assert(File.Exists(finalPath), "Final resumed file missing");
                byte[] actualHash = SHA256.HashData(await File.ReadAllBytesAsync(finalPath));
                Assert(actualHash.SequenceEqual(expectedHash), "SHA-256 mismatch after parallel out-of-order cross-restart resume!");
                Assert(Directory.GetFiles(saveDir, "*.part*").Length == 0, "Temp .part/.meta files not cleaned after completion");

                await server2.StopAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }

    // =========================================================================
    // Test 7: Media Auto-Organizer (Date + Category Classification)
    // =========================================================================
    private static void TestMediaOrganizerClassification()
    {
        Assert(MediaOrganizerService.ClassifyFileCategory("IMG_001.HEIC") == "照片", "HEIC should classify as 照片");
        Assert(MediaOrganizerService.ClassifyFileCategory("clip.MOV") == "视频", "MOV should classify as 视频");
        Assert(MediaOrganizerService.ClassifyFileCategory("voice.m4a") == "音频", "m4a should classify as 音频");
        Assert(MediaOrganizerService.ClassifyFileCategory("report.pdf") == "文档", "pdf should classify as 文档");
        Assert(MediaOrganizerService.ClassifyFileCategory("archive.zip") == "压缩包", "zip should classify as 压缩包");
        Assert(MediaOrganizerService.ClassifyFileCategory("unknown.xyz") == "其他", "unknown should classify as 其他");

        string tmp = Path.Combine(Path.GetTempPath(), "AirBridge_Org_" + Guid.NewGuid().ToString("N"));
        try
        {
            var dt = new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.FromHours(8));
            string resolved = MediaOrganizerService.ResolveTargetDirectory(tmp, "IMG_8888.HEIC", autoOrganize: true, timestamp: dt);
            Assert(resolved.EndsWith(Path.Combine("2026-12", "照片"), StringComparison.Ordinal), $"Unexpected organized path: {resolved}");
            Assert(Directory.Exists(resolved), "Organized target directory was not created");
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    // =========================================================================
    // Test 8: Receive Confirmation Workflow (Deny / Trust) + Device Kick
    // =========================================================================
    private static async Task TestReceiveConfirmationAndKickAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_Confirm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = tempRoot,
            Pin = "556677",
            RequirePin = true,
            RequireConfirmBeforeReceive = true
        };

        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub);

        int approvalPromptCount = 0;
        ApprovalDecision nextDecision = ApprovalDecision.Deny;
        hub.TransferApprovalRequested += pending =>
        {
            Interlocked.Increment(ref approvalPromptCount);
            _ = Task.Run(async () =>
            {
                await Task.Delay(30);
                hub.ResolveApproval(pending.Id, nextDecision);
            });
        };

        try
        {
            int port = await server.StartAsync(0);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            http.DefaultRequestHeaders.Add("X-AirBridge-Token", "556677");

            // 1. Deny first request -> HTTP 403
            nextDecision = ApprovalDecision.Deny;
            var denyRes = await http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"blocked.jpg\",\"totalBytes\":100}", Encoding.UTF8, "application/json"));
            Assert(denyRes.StatusCode == HttpStatusCode.Forbidden, $"Expected 403 on Deny, got {denyRes.StatusCode}");
            Assert(approvalPromptCount == 1, "Expected 1 approval prompt");

            // 2. TrustDevice on second request -> HTTP 200
            nextDecision = ApprovalDecision.TrustDevice;
            var trustRes = await http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"allowed1.jpg\",\"totalBytes\":100}", Encoding.UTF8, "application/json"));
            Assert(trustRes.IsSuccessStatusCode, $"Expected 200 on TrustDevice, got {trustRes.StatusCode}");
            Assert(approvalPromptCount == 2, "Expected 2 approval prompts");

            // 3. Third request from same trusted IP -> auto-approved with NO new prompt!
            var autoRes = await http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"allowed2.jpg\",\"totalBytes\":100}", Encoding.UTF8, "application/json"));
            Assert(autoRes.IsSuccessStatusCode, "Trusted device should auto-approve");
            Assert(approvalPromptCount == 2, $"Trusted IP should NOT prompt again, count={approvalPromptCount}");

            // 4. Connect WebSocket, then kick + revoke trust
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token=556677"), CancellationToken.None);
            await Task.Delay(80);
            var clients = hub.GetConnectedClients();
            Assert(clients.Count == 1, "Expected 1 connected client before kick");

            bool kicked = await hub.DisconnectClientAsync(clients[0].Id, revokeTrust: true);
            Assert(kicked, "DisconnectClientAsync returned false");

            var buf = new byte[512];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            string msg = string.Empty;
            while (!msg.Contains("kicked"))
            {
                var recv = await ws.ReceiveAsync(buf, cts.Token);
                if (recv.MessageType == WebSocketMessageType.Close) break;
                msg = Encoding.UTF8.GetString(buf, 0, recv.Count);
            }
            Assert(msg.Contains("kicked"), $"Expected kicked notice, got '{msg}'");
            Assert(hub.GetConnectedClients().Count == 0, "Expected 0 clients after kick");
            Assert(!hub.IsDeviceTrusted("127.0.0.1"), "Expected trust revoked after kick");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 9: Pure C# Root CA + SAN Cert + Live Kestrel HTTPS TLS Handshake
    // =========================================================================
    private static async Task TestLiveHttpsTlsServerAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_HTTPS_" + Guid.NewGuid().ToString("N"));
        string certDir = Path.Combine(tempRoot, "certs");
        Directory.CreateDirectory(tempRoot);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = tempRoot,
            Pin = "112233",
            RequirePin = true,
            EnableHttps = true,
            MdnsHostName = "airbridge"
        };

        var certService = new CertificateService(certDir);
        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub, certService);

        try
        {
            // Use a specific high port so the companion HTTP port (port + 1) is also activated and verified
            int httpsPort = await server.StartAsync(19527);
            Assert(server.IsHttpsActive && httpsPort > 0, "HTTPS server did not start");
            Assert(server.CertHelperHttpPort == httpsPort + 1, $"Expected companion HTTP port {httpsPort + 1}, got {server.CertHelperHttpPort}");

            byte[]? caDer = certService.GetRootCaDerBytes();
            Assert(caDer != null && caDer.Length > 200, "Root CA DER file missing");
            using var caCert = X509CertificateLoader.LoadCertificate(caDer!);

            // Verify companion HTTP port ONLY serves /ca.cer, redirects / to HTTPS, and blocks /api/* with 426
            using var noRedirectHandler = new HttpClientHandler { AllowAutoRedirect = false };
            using var httpCompanion = new HttpClient(noRedirectHandler) { BaseAddress = new Uri($"http://127.0.0.1:{server.CertHelperHttpPort}") };

            var httpCaRes = await httpCompanion.GetAsync("/ca.cer");
            Assert(httpCaRes.IsSuccessStatusCode, $"Companion HTTP /ca.cer should succeed, got {httpCaRes.StatusCode}");
            byte[] httpCaBytes = await httpCaRes.Content.ReadAsByteArrayAsync();
            Assert(httpCaBytes.SequenceEqual(caDer!), "Companion HTTP /ca.cer bytes mismatch");

            var httpRootRes = await httpCompanion.GetAsync("/");
            Assert(httpRootRes.StatusCode == HttpStatusCode.Redirect, $"Companion HTTP / should redirect (302), got {httpRootRes.StatusCode}");
            Assert(httpRootRes.Headers.Location?.ToString().StartsWith($"https://127.0.0.1:{httpsPort}/", StringComparison.OrdinalIgnoreCase) == true,
                $"Unexpected redirect location: {httpRootRes.Headers.Location}");

            var httpApiRes = await httpCompanion.GetAsync("/api/auth/status");
            Assert(httpApiRes.StatusCode == HttpStatusCode.UpgradeRequired, $"Companion HTTP /api/* must be blocked (426), got {httpApiRes.StatusCode}");

            bool verifiedIssuerAndSan = false;
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                {
                    if (cert == null) return false;
                    using var x509 = new X509Certificate2(cert);
                    bool issuerOk = x509.Issuer.Contains("AirBridge Local Root CA", StringComparison.Ordinal);
                    string san = x509.Extensions["2.5.29.17"]?.Format(false) ?? string.Empty;
                    verifiedIssuerAndSan = issuerOk && san.Contains("airbridge.local", StringComparison.OrdinalIgnoreCase);
                    return verifiedIssuerAndSan;
                }
            };

            using var httpsClient = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{httpsPort}") };
            var statusRes = await httpsClient.GetAsync("/api/auth/status");
            Assert(statusRes.IsSuccessStatusCode, $"HTTPS /api/auth/status failed: {statusRes.StatusCode}");
            string statusJson = await statusRes.Content.ReadAsStringAsync();
            Assert(statusJson.Contains("\"enableHttps\":true"), $"Expected enableHttps:true, got {statusJson}");
            Assert(verifiedIssuerAndSan, "Server TLS cert issuer or airbridge.local SAN check failed");

            var caRes = await httpsClient.GetAsync("/ca.cer");
            Assert(caRes.IsSuccessStatusCode, "HTTPS /ca.cer download failed");
            byte[] downloadedCa = await caRes.Content.ReadAsByteArrayAsync();
            Assert(downloadedCa.SequenceEqual(caDer!), "/ca.cer bytes mismatch");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 10: Regression Suite for Audit Bug Fixes
    // =========================================================================
    private static async Task TestBugFixRegressionsAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_Reg_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        string shareDir = Path.Combine(tempRoot, "Share");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(shareDir);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = saveDir,
            Pin = "246810",
            RequirePin = true,
            RequireConfirmBeforeReceive = false
        };

        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub);

        try
        {
            int port = await server.StartAsync(0);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            http.DefaultRequestHeaders.Add("X-AirBridge-Token", "246810");

            // 1. Inline thumbnail preview (?inline=1) must NOT increment DownloadCount, while real download & download-all.zip DO
            string imgPath = Path.Combine(shareDir, "preview_test.jpg");
            await File.WriteAllBytesAsync(imgPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 });
            var added = hub.AddSharedPaths(new[] { imgPath });
            string id = added[0].Id;

            var inlineRes = await http.GetAsync($"/api/files/{id}/download?inline=1");
            Assert(inlineRes.IsSuccessStatusCode, "Inline preview failed");
            Assert(inlineRes.Headers.CacheControl?.MaxAge == TimeSpan.FromSeconds(3600), "Inline preview missing Cache-Control max-age=3600");
            Assert(hub.FindSharedItem(id)!.DownloadCount == 0, $"Inline thumbnail must NOT increment DownloadCount (got {hub.FindSharedItem(id)!.DownloadCount})");

            var realDl = await http.GetAsync($"/api/files/{id}/download");
            Assert(realDl.IsSuccessStatusCode, "Real file download failed");
            Assert(hub.FindSharedItem(id)!.DownloadCount == 1, $"Real download should set DownloadCount=1 (got {hub.FindSharedItem(id)!.DownloadCount})");

            var zipAll = await http.GetAsync("/api/files/download-all.zip");
            Assert(zipAll.IsSuccessStatusCode, "download-all.zip failed");
            Assert(hub.FindSharedItem(id)!.DownloadCount == 2, $"download-all.zip should increment DownloadCount to 2 (got {hub.FindSharedItem(id)!.DownloadCount})");

            // 2. Completing a non-empty upload with 0 chunks uploaded must fail with 400 (no silent empty file saved)
            var zeroInit = await http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"empty_attack.bin\",\"totalBytes\":4096}", Encoding.UTF8, "application/json"));
            Assert(zeroInit.IsSuccessStatusCode, "Zero-chunk init failed");
            using var zeroDoc = JsonDocument.Parse(await zeroInit.Content.ReadAsStringAsync());
            string zeroId = zeroDoc.RootElement.GetProperty("uploadId").GetString()!;

            var zeroComplete = await http.PostAsync($"/api/upload/{zeroId}/complete", null);
            Assert(zeroComplete.StatusCode == HttpStatusCode.BadRequest, $"0-chunk complete should return 400, got {zeroComplete.StatusCode}");
            Assert(!File.Exists(Path.Combine(saveDir, "empty_attack.bin")), "Incomplete upload should not be saved as final file");
            await http.DeleteAsync($"/api/upload/{zeroId}");

            // 3. Concurrent receive approvals: TrustDevice auto-approves peer queued requests from same IP, AND aborting HTTP request immediately completes pending approval
            settings.RequireConfirmBeforeReceive = true;
            var captured = new System.Collections.Concurrent.ConcurrentBag<PendingTransferApproval>();
            hub.TransferApprovalRequested += p => captured.Add(p);

            // Launch 2 concurrent upload/init calls from same IP
            var req1Task = http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"batch1.jpg\",\"totalBytes\":50}", Encoding.UTF8, "application/json"));
            var req2Task = http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"batch2.jpg\",\"totalBytes\":50}", Encoding.UTF8, "application/json"));

            for (int i = 0; i < 40 && captured.Count < 2; i++) await Task.Delay(25);
            Assert(captured.Count == 2, $"Expected 2 concurrent pending approvals, got {captured.Count}");

            // Approve ONLY the first one with TrustDevice -> second one must be auto-approved immediately!
            var firstPending = captured.First();
            hub.ResolveApproval(firstPending.Id, ApprovalDecision.TrustDevice);

            var r1 = await req1Task;
            var r2 = await req2Task;
            Assert(r1.IsSuccessStatusCode && r2.IsSuccessStatusCode, "Both concurrently queued requests should succeed after TrustDevice");
            Assert(captured.All(p => p.IsCompleted), "All peer pending approvals should be completed");

            // Revoke trust, send a request, then cancel HTTP client -> pending approval must complete immediately
            hub.RevokeDeviceTrust("127.0.0.1");
            PendingTransferApproval? cancelTarget = null;
            hub.TransferApprovalRequested += p => { if (p.FileName == "cancel_wait.jpg") cancelTarget = p; };

            using var cancelCts = new CancellationTokenSource();
            var cancelReqTask = http.PostAsync("/api/upload/init",
                new StringContent("{\"fileName\":\"cancel_wait.jpg\",\"totalBytes\":50}", Encoding.UTF8, "application/json"),
                cancelCts.Token);

            for (int i = 0; i < 40 && cancelTarget == null; i++) await Task.Delay(25);
            Assert(cancelTarget != null && !cancelTarget!.IsCompleted, "Pending approval should be active before cancel");
            cancelCts.Cancel();
            try { await cancelReqTask; } catch (OperationCanceledException) { }
            for (int i = 0; i < 40 && !cancelTarget!.IsCompleted; i++) await Task.Delay(25);
            Assert(cancelTarget!.IsCompleted, "Aborted HTTP /api/upload/init must immediately complete pending approval");

            // 4. Stress test concurrent WebSocket BroadcastEventAsync + UnregisterClient (no ObjectDisposedException)
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token=246810"), CancellationToken.None);
            await Task.Delay(60);
            var cid = hub.GetConnectedClients().First().Id;

            var bcastTask = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await hub.BroadcastEventAsync("shared_updated");
                }
            });
            var unregTask = Task.Run(async () =>
            {
                await Task.Delay(5);
                hub.UnregisterClient(cid);
            });
            await Task.WhenAll(bcastTask, unregTask);
            try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 11: Feature 1 — Incremental Backup Dedup + Folder-Structure Upload
    // =========================================================================
    private static async Task TestIncrementalBackupAndFolderUploadAsync()
    {
        // Unit checks for relative directory sanitizer
        Assert(MimeTypeHelper.SanitizeRelativeDirectory("2026旅行/Day1/IMG_001.jpg") == "2026旅行/Day1", "Valid Chinese relative dir failed");
        Assert(MimeTypeHelper.SanitizeRelativeDirectory("../../Windows/CON/evil.exe") == "Windows/_CON", "Traversal & reserved segment sanitization failed");
        Assert(MimeTypeHelper.SanitizeRelativeDirectory("C:\\secret\\file.txt") == "secret", "Drive letter segment should be stripped");
        Assert(MimeTypeHelper.SanitizeRelativeDirectory("flat.jpg") == string.Empty, "Flat file should yield empty relative subdir");

        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_F1_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        string backupIndexPath = Path.Combine(tempRoot, "backup_index.json");
        Directory.CreateDirectory(saveDir);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = saveDir,
            Pin = "314159",
            RequirePin = true
        };

        byte[] content = Encoding.UTF8.GetBytes("Folder-structure-preserved-photo-bytes-2026!");
        string key1 = $"2026旅行/Day1/IMG_01.jpg|{content.Length}|1766000000000";

        try
        {
            // Instance 1: Upload a file with nested folder structure + verify persisted backup ledger
            using (var hub1 = new TransferHub(settings, backupIndexPath, Path.Combine(tempRoot, "history.json")))
            await using (var server1 = new LanServer(hub1))
            {
                int port = await server1.StartAsync(0);
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
                http.DefaultRequestHeaders.Add("X-AirBridge-Token", "314159");

                var initRes = await http.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new
                    {
                        fileName = "IMG_01.jpg",
                        totalBytes = content.Length,
                        fileKey = key1,
                        relativePath = "2026旅行/Day1/IMG_01.jpg"
                    }), Encoding.UTF8, "application/json"));
                Assert(initRes.IsSuccessStatusCode, "Folder upload init failed");
                using var doc = JsonDocument.Parse(await initRes.Content.ReadAsStringAsync());
                string uploadId = doc.RootElement.GetProperty("uploadId").GetString()!;
                Assert(doc.RootElement.GetProperty("relativeSubdir").GetString() == "2026旅行/Day1", "Expected relativeSubdir echo");

                var putRes = await http.PutAsync($"/api/upload/{uploadId}/chunk?offset=0&chunkIndex=0", new ByteArrayContent(content));
                Assert(putRes.IsSuccessStatusCode, "Folder upload chunk failed");

                var compRes = await http.PostAsync($"/api/upload/{uploadId}/complete", null);
                Assert(compRes.IsSuccessStatusCode, "Folder upload complete failed");

                string expectedDiskPath = Path.Combine(saveDir, "2026旅行", "Day1", "IMG_01.jpg");
                Assert(File.Exists(expectedDiskPath), $"Expected nested file at {expectedDiskPath}");
                Assert(File.ReadAllBytes(expectedDiskPath).SequenceEqual(content), "Nested file content mismatch");

                // Attempt malicious traversal upload -> must stay strictly inside saveDir!
                var evilInit = await http.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new
                    {
                        fileName = "escape.txt",
                        totalBytes = 4,
                        relativePath = "../../../escape.txt"
                    }), Encoding.UTF8, "application/json"));
                using var evilDoc = JsonDocument.Parse(await evilInit.Content.ReadAsStringAsync());
                string evilId = evilDoc.RootElement.GetProperty("uploadId").GetString()!;
                await http.PutAsync($"/api/upload/{evilId}/chunk?offset=0&chunkIndex=0", new ByteArrayContent(Encoding.UTF8.GetBytes("safe")));
                await http.PostAsync($"/api/upload/{evilId}/complete", null);
                Assert(File.Exists(Path.Combine(saveDir, "escape.txt")), "Traversal upload should be neutralized into saveDir root");
                Assert(!File.Exists(Path.Combine(tempRoot, "escape.txt")), "Traversal escaped saveDir!");

                await server1.StopAsync();
            }

            // Instance 2 (after restart): POST /api/backup/check must recognize key1 as already backed up!
            using (var hub2 = new TransferHub(settings, backupIndexPath, Path.Combine(tempRoot, "history.json")))
            await using (var server2 = new LanServer(hub2))
            {
                int port2 = await server2.StartAsync(0);
                using var http2 = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port2}") };
                http2.DefaultRequestHeaders.Add("X-AirBridge-Token", "314159");

                var checkRes = await http2.PostAsync("/api/backup/check",
                    new StringContent(JsonSerializer.Serialize(new { keys = new[] { key1, "new_photo.jpg|999|1" } }),
                        Encoding.UTF8, "application/json"));
                Assert(checkRes.IsSuccessStatusCode, "/api/backup/check failed");
                using var checkDoc = JsonDocument.Parse(await checkRes.Content.ReadAsStringAsync());
                var existing = checkDoc.RootElement.GetProperty("existingKeys").EnumerateArray().Select(e => e.GetString()).ToList();
                Assert(existing.Count == 1 && existing[0] == key1, "Backup index failed to report existing key across restart");

                // Reset backup index -> existingKeys must become empty
                var delRes = await http2.DeleteAsync("/api/backup/index");
                Assert(delRes.IsSuccessStatusCode, "DELETE /api/backup/index failed");
                var check2 = await http2.PostAsync("/api/backup/check",
                    new StringContent(JsonSerializer.Serialize(new { keys = new[] { key1 } }), Encoding.UTF8, "application/json"));
                using var check2Doc = JsonDocument.Parse(await check2.Content.ReadAsStringAsync());
                Assert(check2Doc.RootElement.GetProperty("existingKeys").GetArrayLength() == 0, "Backup index was not cleared");

                await server2.StopAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 12: Feature 3 — Authorized Shared Read-Only Media/Document Library
    // =========================================================================
    private static async Task TestSharedReadOnlyLibraryAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_F3_" + Guid.NewGuid().ToString("N"));
        string libRoot = Path.Combine(tempRoot, "MediaVault");
        string sciFiDir = Path.Combine(libRoot, "SciFi");
        string docsDir = Path.Combine(libRoot, "Docs");
        Directory.CreateDirectory(sciFiDir);
        Directory.CreateDirectory(docsDir);

        string outsideSecret = Path.Combine(tempRoot, "secret.txt");
        await File.WriteAllTextAsync(outsideSecret, "TOP-SECRET-OUTSIDE-SANDBOX");

        byte[] videoBytes = Enumerable.Range(0, 2048).Select(i => (byte)(i % 239)).ToArray();
        await File.WriteAllBytesAsync(Path.Combine(sciFiDir, "trailer_4k.mp4"), videoBytes);
        await File.WriteAllTextAsync(Path.Combine(docsDir, "manual_guide.pdf"), "%PDF-1.7 test");

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = tempRoot,
            Pin = "987654",
            RequirePin = true
        };

        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub);

        try
        {
            var addedRoot = hub.AddLibraryRoot(libRoot);
            Assert(addedRoot != null && addedRoot!.Name == "MediaVault", "AddLibraryRoot failed");
            string rootId = addedRoot!.Id;

            int port = await server.StartAsync(0);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            http.DefaultRequestHeaders.Add("X-AirBridge-Token", "987654");

            // 1. Roots listing
            var rootsRes = await http.GetAsync("/api/library/roots");
            Assert(rootsRes.IsSuccessStatusCode, "/api/library/roots failed");
            string rootsJson = await rootsRes.Content.ReadAsStringAsync();
            Assert(rootsJson.Contains("MediaVault") && rootsJson.Contains(rootId), "Library root missing from API");

            // 2. Browse root & subdirectory
            var browseRoot = await http.GetAsync($"/api/library/{rootId}/browse");
            Assert(browseRoot.IsSuccessStatusCode, "Browse library root failed");
            string rootBody = await browseRoot.Content.ReadAsStringAsync();
            Assert(rootBody.Contains("SciFi") && rootBody.Contains("Docs"), "Expected SciFi and Docs subfolders");

            // 3. Recursive search
            var searchRes = await http.GetAsync($"/api/library/{rootId}/browse?q=manual_guide");
            Assert(searchRes.IsSuccessStatusCode, "Recursive search failed");
            string searchBody = await searchRes.Content.ReadAsStringAsync();
            Assert(searchBody.Contains("Docs/manual_guide.pdf"), $"Search result missing nested PDF: {searchBody}");

            // 4. Sandbox traversal defense
            var evilFile = await http.GetAsync($"/api/library/{rootId}/file?path=../secret.txt");
            Assert(evilFile.StatusCode == HttpStatusCode.NotFound, $"Library file traversal must be 404, got {evilFile.StatusCode}");
            var evilDir = await http.GetAsync($"/api/library/{rootId}/browse?path=..");
            Assert(evilDir.StatusCode == HttpStatusCode.NotFound, $"Library browse traversal must be 404, got {evilDir.StatusCode}");

            // 5. HTTP Range video streaming + Cache-Control on inline
            var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/library/{rootId}/file?path=SciFi/trailer_4k.mp4&inline=1");
            rangeReq.Headers.Range = new RangeHeaderValue(100, 149);
            var rangeRes = await http.SendAsync(rangeReq);
            Assert(rangeRes.StatusCode == HttpStatusCode.PartialContent, $"Expected 206 PartialContent for library video, got {rangeRes.StatusCode}");
            Assert(rangeRes.Headers.CacheControl?.MaxAge == TimeSpan.FromSeconds(3600), "Missing Cache-Control on inline library file");
            byte[] slice = await rangeRes.Content.ReadAsByteArrayAsync();
            Assert(slice.Length == 50 && slice.SequenceEqual(videoBytes[100..150]), "Library Range bytes mismatch");

            // 6. Subfolder streaming ZIP
            var zipRes = await http.GetAsync($"/api/library/{rootId}/zip?path=SciFi");
            Assert(zipRes.IsSuccessStatusCode, "Library folder ZIP failed");
            using (var zs = await zipRes.Content.ReadAsStreamAsync())
            using (var zip = new ZipArchive(zs, ZipArchiveMode.Read))
            {
                Assert(zip.Entries.Count == 1 && zip.GetEntry("trailer_4k.mp4") != null, "Library ZIP contents mismatch");
            }

            // 7. Revoking authorization immediately denies access
            Assert(hub.RemoveLibraryRoot(rootId), "RemoveLibraryRoot failed");
            var afterRevoke = await http.GetAsync($"/api/library/{rootId}/browse");
            Assert(afterRevoke.StatusCode == HttpStatusCode.NotFound, "Revoked library root should return 404");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 13: Feature 4 — History Persistence + End-to-End SHA-256 Verification
    // =========================================================================
    private static async Task TestHistoryPersistenceAndSha256IntegrityAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_F4_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        string historyPath = Path.Combine(tempRoot, "history.json");
        string backupPath = Path.Combine(tempRoot, "backup.json");
        Directory.CreateDirectory(saveDir);

        var settings = new AppSettings { Port = 0, SaveDirectory = saveDir, Pin = "445566", RequirePin = true };
        byte[] payload = Encoding.UTF8.GetBytes("SHA256-End-To-End-Verified-Payload-2026!");
        string validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string badHash = new string('0', 64);

        try
        {
            using (var hub1 = new TransferHub(settings, backupPath, historyPath))
            await using (var server1 = new LanServer(hub1))
            {
                int port = await server1.StartAsync(0);
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
                http.DefaultRequestHeaders.Add("X-AirBridge-Token", "445566");

                // 1. Upload with VALID expectedSha256 -> HTTP 200 + integrityVerified=true
                var initOk = await http.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new { fileName = "verified.dat", totalBytes = payload.Length }), Encoding.UTF8, "application/json"));
                using var docOk = JsonDocument.Parse(await initOk.Content.ReadAsStringAsync());
                string idOk = docOk.RootElement.GetProperty("uploadId").GetString()!;
                await http.PutAsync($"/api/upload/{idOk}/chunk?offset=0&chunkIndex=0", new ByteArrayContent(payload));
                var compOk = await http.PostAsync($"/api/upload/{idOk}/complete",
                    new StringContent(JsonSerializer.Serialize(new { expectedSha256 = validHash }), Encoding.UTF8, "application/json"));
                Assert(compOk.IsSuccessStatusCode, $"Valid SHA-256 complete failed: {compOk.StatusCode}");
                using var compDoc = JsonDocument.Parse(await compOk.Content.ReadAsStringAsync());
                Assert(compDoc.RootElement.GetProperty("integrityVerified").GetBoolean(), "Expected integrityVerified=true");
                Assert(compDoc.RootElement.GetProperty("sha256Hex").GetString() == validHash, "Returned sha256Hex mismatch");

                // 2. Upload with CORRUPTED / mismatched expectedSha256 -> HTTP 422 + file deleted!
                var initBad = await http.PostAsync("/api/upload/init",
                    new StringContent(JsonSerializer.Serialize(new { fileName = "corrupted.dat", totalBytes = payload.Length }), Encoding.UTF8, "application/json"));
                using var docBad = JsonDocument.Parse(await initBad.Content.ReadAsStringAsync());
                string idBad = docBad.RootElement.GetProperty("uploadId").GetString()!;
                await http.PutAsync($"/api/upload/{idBad}/chunk?offset=0&chunkIndex=0", new ByteArrayContent(payload));
                var compBad = await http.PostAsync($"/api/upload/{idBad}/complete",
                    new StringContent(JsonSerializer.Serialize(new { expectedSha256 = badHash }), Encoding.UTF8, "application/json"));
                Assert(compBad.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422 on SHA-256 mismatch, got {compBad.StatusCode}");
                Assert(!File.Exists(Path.Combine(saveDir, "corrupted.dat")), "Corrupted file must not remain on disk");

                // 3. Add clipboard text
                hub1.AddTextMessage("持久化历史记录测试 #2026", "iPhone");
                await server1.StopAsync();
            }

            // 4. Restart TransferHub #2 from same history.json -> received file (with hash) & text must persist!
            using (var hub2 = new TransferHub(settings, backupPath, historyPath))
            {
                var received = hub2.GetReceivedFiles();
                var texts = hub2.GetTextMessages();
                Assert(received.Count == 1 && received[0].FileName == "verified.dat" && received[0].Sha256Hex == validHash && received[0].IntegrityVerified == true,
                    "Persisted received file or SHA-256 metadata lost after restart");
                Assert(texts.Count == 1 && texts[0].Content == "持久化历史记录测试 #2026",
                    "Persisted clipboard text lost after restart");
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 14: Feature 5 — Connection Diagnostics + HTTPS /cert-guide Page
    // =========================================================================
    private static async Task TestDiagnosticsAndHttpsCertGuideAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_F5_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = tempRoot,
            Pin = "135790",
            EnableHttps = true,
            DeviceName = "DiagTest-PC"
        };

        var certSvc = new CertificateService(Path.Combine(tempRoot, "certs"));
        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub, certSvc);
        using var mdns = new MdnsResponderService();

        try
        {
            int httpsPort = await server.StartAsync(19627);
            Assert(server.CertHelperHttpPort == httpsPort + 1, "Expected companion HTTP port for /cert-guide");

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.CertHelperHttpPort}") };
            var guideRes = await http.GetAsync("/cert-guide");
            Assert(guideRes.IsSuccessStatusCode, $"Companion HTTP /cert-guide failed: {guideRes.StatusCode}");
            string html = await guideRes.Content.ReadAsStringAsync();
            Assert(html.Contains("/ca.cer") && html.Contains($"https://127.0.0.1:{httpsPort}/") && html.Contains("DiagTest-PC"),
                "/cert-guide HTML missing expected install guide links or device name");

            var checks = await NetworkDiagnosticsService.RunDiagnosticsAsync(hub, server, mdns, "127.0.0.1");
            Assert(checks.Count >= 4, $"Expected >=4 diagnostic items, got {checks.Count}");
            Assert(checks.Any(c => c.Title.Contains("服务健康度") && c.Severity == DiagnosticSeverity.Ok),
                "Live Kestrel loopback self-check should pass");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 15: Feature 6 — mDNS Peer Radar + Live PC-to-PC SHA-256 Transfer
    // =========================================================================
    private static async Task TestMdnsPeerRadarAndPcToPcTransferAsync()
    {
        // 1. mDNS _airbridge._tcp.local peer announcement & goodbye parsing
        var peerIp = IPAddress.Parse("192.168.1.99");
        byte[] announce = MdnsResponderService.BuildAirBridgePeerAnnouncementPacket(
            "studio-pc.local", "AirBridge-abcd1234._airbridge._tcp.local", "abcd1234", "工作室主机", "https", peerIp, 9527, ttl: 120);
        bool parsed = MdnsResponderService.TryParseAirBridgePeerPacket(announce, announce.Length, out var peer, out bool isBye);
        Assert(parsed && !isBye && peer != null, "Failed to parse _airbridge._tcp.local peer announcement");
        Assert(peer!.InstanceId == "abcd1234" && peer.DeviceName == "工作室主机" && peer.IpAddress == "192.168.1.99" && peer.Port == 9527 && peer.Scheme == "https",
            $"Parsed peer fields mismatch: {peer.DeviceName} {peer.BaseUrl}");

        byte[] goodbye = MdnsResponderService.BuildAirBridgePeerAnnouncementPacket(
            "studio-pc.local", "AirBridge-abcd1234._airbridge._tcp.local", "abcd1234", "工作室主机", "https", peerIp, 9527, ttl: 0);
        bool parsedBye = MdnsResponderService.TryParseAirBridgePeerPacket(goodbye, goodbye.Length, out var byePeer, out bool isGoodbyeFlag);
        Assert(parsedBye && isGoodbyeFlag && byePeer?.InstanceId == "abcd1234", "Failed to parse mDNS peer goodbye packet");

        byte[] ptrQuery = MdnsResponderService.BuildQueryPacket(MdnsResponderService.AirBridgeServiceType, qtype: 12);
        Assert(MdnsResponderService.IsAirBridgePeerQuery(ptrQuery, ptrQuery.Length, "AirBridge-self._airbridge._tcp.local", out _, out _),
            "IsAirBridgePeerQuery should match _airbridge._tcp.local PTR query");

        // 2. Live PC-to-PC transfer using PeerTransferClient -> Target PC LanServer
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_F6_" + Guid.NewGuid().ToString("N"));
        string receiverDir = Path.Combine(tempRoot, "PeerB_Received");
        string sourceFile = Path.Combine(tempRoot, "pc_to_pc_sample.bin");
        Directory.CreateDirectory(receiverDir);

        byte[] sampleBytes = new byte[3 * 1024 * 1024]; // 3 MB random file
        RandomNumberGenerator.Fill(sampleBytes);
        await File.WriteAllBytesAsync(sourceFile, sampleBytes);
        string expectedHash = Convert.ToHexString(SHA256.HashData(sampleBytes)).ToLowerInvariant();

        var peerBSettings = new AppSettings
        {
            Port = 0,
            SaveDirectory = receiverDir,
            Pin = "654321",
            RequirePin = true,
            DeviceName = "Target-Windows-B"
        };

        using var peerBHub = new TransferHub(peerBSettings, Path.Combine(tempRoot, "b_backup.json"), Path.Combine(tempRoot, "b_history.json"));
        await using var peerBServer = new LanServer(peerBHub);

        try
        {
            int peerBPort = await peerBServer.StartAsync(0);
            string targetUrl = $"http://127.0.0.1:{peerBPort}";

            var probe = await PeerTransferClient.ProbePeerAsync(targetUrl, "654321");
            Assert(probe != null && probe!.DeviceName == "Target-Windows-B" && probe.Authenticated, "Peer probe failed");

            // Wrong PIN must be rejected cleanly
            var (wrongOk, _, _) = await PeerTransferClient.SendFileToPeerAsync(targetUrl, "000000", sourceFile, "Sender-A");
            Assert(!wrongOk, "Wrong PIN should fail PC-to-PC send");

            // Valid PIN sends 3 MB file with live progress & end-to-end SHA-256 verification
            double maxPct = 0;
            var (ok, msg, sentSha) = await PeerTransferClient.SendFileToPeerAsync(
                targetUrl, "654321", sourceFile, "Sender-A",
                (pct, _) => { if (pct > maxPct) maxPct = pct; });
            Assert(ok, $"PC-to-PC SendFile failed: {msg}");
            Assert(sentSha == expectedHash && maxPct >= 99.9, "PC-to-PC SHA-256 or progress mismatch");

            string receivedPath = Path.Combine(receiverDir, "pc_to_pc_sample.bin");
            Assert(File.Exists(receivedPath), "Peer B did not save transferred file");
            Assert(SHA256.HashData(await File.ReadAllBytesAsync(receivedPath)).SequenceEqual(SHA256.HashData(sampleBytes)),
                "PC-to-PC received bytes mismatch");
            Assert(peerBHub.GetReceivedFiles().First().IntegrityVerified == true, "Peer B did not record IntegrityVerified=true");

            var (txtOk, txtMsg) = await PeerTransferClient.SendTextToPeerAsync(targetUrl, "654321", "你好 PC-B!", "Sender-A");
            Assert(txtOk, $"PC-to-PC text send failed: {txtMsg}");
            Assert(peerBHub.GetTextMessages().Any(t => t.Content == "你好 PC-B!"), "Peer B missing transferred text");
        }
        finally
        {
            await peerBServer.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 16: Multi-Language (zh / en / ja) Completeness, API Sync & /cert-guide
    // =========================================================================
    private static async Task TestMultiLanguageLocalizationAsync()
    {
        // 1. Normalization & cycle order zh -> en -> ja -> zh
        Assert(LocalizationService.NormalizeLanguage(null) == "zh", "Null language should default to zh");
        Assert(LocalizationService.NormalizeLanguage("en-US") == "en", "en-US should normalize to en");
        Assert(LocalizationService.NormalizeLanguage("ja-JP") == "ja", "ja-JP should normalize to ja");
        Assert(LocalizationService.NormalizeLanguage("jp") == "ja", "jp should normalize to ja");
        Assert(LocalizationService.GetNextLanguage("zh") == "en", "Next after zh must be en");
        Assert(LocalizationService.GetNextLanguage("en") == "ja", "Next after en must be ja");
        Assert(LocalizationService.GetNextLanguage("ja") == "zh", "Next after ja must be zh");

        // 2. Full parity & non-empty check across zh, en, ja dictionaries + placeholder parity
        var zh = LocalizationService.GetDictionary("zh");
        var en = LocalizationService.GetDictionary("en");
        var ja = LocalizationService.GetDictionary("ja");
        Assert(zh.Count >= 120, $"Expected >=120 localization keys, got {zh.Count}");

        foreach (var kv in zh)
        {
            Assert(!string.IsNullOrWhiteSpace(kv.Value), $"zh key '{kv.Key}' is empty");
            Assert(en.TryGetValue(kv.Key, out string? enVal) && !string.IsNullOrWhiteSpace(enVal), $"Missing or empty en key '{kv.Key}'");
            Assert(ja.TryGetValue(kv.Key, out string? jaVal) && !string.IsNullOrWhiteSpace(jaVal), $"Missing or empty ja key '{kv.Key}'");

            for (int p = 0; p < 3; p++)
            {
                string ph = "{" + p;
                bool inZh = kv.Value.Contains(ph, StringComparison.Ordinal);
                Assert(inZh == enVal!.Contains(ph, StringComparison.Ordinal), $"Placeholder {ph} mismatch in en for '{kv.Key}'");
                Assert(inZh == jaVal!.Contains(ph, StringComparison.Ordinal), $"Placeholder {ph} mismatch in ja for '{kv.Key}'");
            }
        }

        // 3. Live ApplyLanguage formatting check (headless safe when Application.Current is null)
        LocalizationService.ApplyLanguage("ja", notify: false);
        Assert(LocalizationService.CurrentLanguage == "ja", "ApplyLanguage(ja) failed");
        Assert(LocalizationService.T("NavLibrary") == "ライブラリ", "Japanese lookup mismatch");
        LocalizationService.ApplyLanguage("en", notify: false);
        Assert(LocalizationService.T("PinCardTitle").Contains("PIN", StringComparison.Ordinal), "English lookup mismatch");
        LocalizationService.ApplyLanguage("zh", notify: false);

        // 4. Live server: /api/auth/status exposes host language + /cert-guide localizes en & ja
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_I18n_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = tempRoot,
            Pin = "123123",
            Language = "ja",
            EnableHttps = true,
            DeviceName = "Tokyo-PC"
        };

        var certSvc = new CertificateService(Path.Combine(tempRoot, "certs"));
        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub, certSvc);

        try
        {
            int httpsPort = await server.StartAsync(19727);
            Assert(server.CertHelperHttpPort == httpsPort + 1, "Expected companion HTTP port");

            var insecureHandler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            };
            using var httpsClient = new HttpClient(insecureHandler) { BaseAddress = new Uri($"https://127.0.0.1:{httpsPort}") };
            var statusRes = await httpsClient.GetAsync("/api/auth/status");
            Assert(statusRes.IsSuccessStatusCode, "/api/auth/status failed");
            string statusJson = await statusRes.Content.ReadAsStringAsync();
            Assert(statusJson.Contains("\"language\":\"ja\""), $"Expected language=ja in /api/auth/status, got: {statusJson}");

            using var httpCompanion = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.CertHelperHttpPort}") };
            string jaGuide = await httpCompanion.GetStringAsync("/cert-guide");
            Assert(jaGuide.Contains("lang=\"ja\"") && jaGuide.Contains("ルート証明書") && jaGuide.Contains("/ca.cer"),
                "Default /cert-guide should render Japanese when host language is ja");

            string enGuide = await httpCompanion.GetStringAsync("/cert-guide?lang=en");
            Assert(enGuide.Contains("lang=\"en\"") && enGuide.Contains("Root CA") && enGuide.Contains("/ca.cer"),
                "/cert-guide?lang=en should render English guide");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }

    // =========================================================================
    // Test 17: Video Transfer Resilience (iOS Chunk Cap, Idempotent Complete, AV Lock)
    // =========================================================================
    private static async Task TestVideoTransferResilienceAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AirBridge_VidRes_" + Guid.NewGuid().ToString("N"));
        string saveDir = Path.Combine(tempRoot, "Received");
        Directory.CreateDirectory(saveDir);

        // Even when host is in Turbo mode (32 MB chunks), an iOS client passing maxChunkSize=4MB must receive 4MB chunks
        var settings = new AppSettings
        {
            Port = 0,
            SaveDirectory = saveDir,
            Pin = "889900",
            RequirePin = true,
            ChunkMode = "turbo"
        };

        byte[] videoBytes = new byte[9 * 1024 * 1024]; // 9 MB -> 3 chunks (4MB + 4MB + 1MB) when capped at 4MB
        RandomNumberGenerator.Fill(videoBytes);
        string expectedSha = Convert.ToHexString(SHA256.HashData(videoBytes)).ToLowerInvariant();

        using var hub = new TransferHub(settings, Path.Combine(tempRoot, "backup.json"), Path.Combine(tempRoot, "history.json"));
        await using var server = new LanServer(hub);

        try
        {
            int port = await server.StartAsync(0);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            http.DefaultRequestHeaders.Add("X-AirBridge-Token", "889900");

            const int iosCap = 2 * 1024 * 1024;
            var initRes = await http.PostAsync("/api/upload/init",
                new StringContent(JsonSerializer.Serialize(new
                {
                    fileName = "4K_Vacation.mov",
                    totalBytes = videoBytes.Length,
                    fileKey = $"4K_Vacation.mov|{videoBytes.Length}|1766999999",
                    maxChunkSize = iosCap
                }), Encoding.UTF8, "application/json"));
            Assert(initRes.IsSuccessStatusCode, "Video init failed");
            using var initDoc = JsonDocument.Parse(await initRes.Content.ReadAsStringAsync());
            string uploadId = initDoc.RootElement.GetProperty("uploadId").GetString()!;
            int chunkSize = initDoc.RootElement.GetProperty("chunkSize").GetInt32();
            int totalChunks = initDoc.RootElement.GetProperty("totalChunks").GetInt32();
            Assert(chunkSize == iosCap && totalChunks == 5, $"Expected 2MB x 5 chunks under iOS cap, got {chunkSize} x {totalChunks}");

            for (int i = 0; i < totalChunks; i++)
            {
                int off = i * chunkSize;
                int len = Math.Min(chunkSize, videoBytes.Length - off);
                // Alternate POST (new iOS Safari path with ?close=1 on retry) and PUT (legacy compatibility)
                HttpResponseMessage chunkRes = (i % 2 == 0)
                    ? await http.PostAsync($"/api/upload/{uploadId}/chunk?offset={off}&chunkIndex={i}&close=1", new ByteArrayContent(videoBytes, off, len))
                    : await http.PutAsync($"/api/upload/{uploadId}/chunk?offset={off}&chunkIndex={i}", new ByteArrayContent(videoBytes, off, len));
                Assert(chunkRes.IsSuccessStatusCode, $"Chunk {i} upload failed: {chunkRes.StatusCode}");
                Assert(chunkRes.Headers.CacheControl?.NoStore == true, $"Chunk {i} missing Cache-Control: no-store");
                if (i % 2 == 0)
                {
                    Assert(chunkRes.Headers.ConnectionClose == true, $"Chunk {i} with ?close=1 should return Connection: close");
                }
            }

            // Simulate Windows Defender briefly holding a read lock on the .part file right at completion
            string partPath = Directory.GetFiles(saveDir, "*.part").Single();
            var avLockTask = Task.Run(async () =>
            {
                using var avHandle = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                await Task.Delay(320);
            });
            await Task.Delay(50);

            var complete1 = await http.PostAsync($"/api/upload/{uploadId}/complete",
                new StringContent(JsonSerializer.Serialize(new { expectedSha256 = expectedSha }), Encoding.UTF8, "application/json"));
            await avLockTask;
            Assert(complete1.IsSuccessStatusCode, $"Complete under transient AV lock failed: {complete1.StatusCode}");

            // Simulate Wi-Fi dropping the /complete HTTP response -> client retries POST /complete on same uploadId!
            var complete2 = await http.PostAsync($"/api/upload/{uploadId}/complete",
                new StringContent(JsonSerializer.Serialize(new { expectedSha256 = expectedSha }), Encoding.UTF8, "application/json"));
            Assert(complete2.IsSuccessStatusCode, $"Idempotent /complete retry failed: {complete2.StatusCode}");
            using var comp2Doc = JsonDocument.Parse(await complete2.Content.ReadAsStringAsync());
            Assert(comp2Doc.RootElement.GetProperty("fileName").GetString() == "4K_Vacation.mov", "Idempotent complete fileName mismatch");
            Assert(comp2Doc.RootElement.GetProperty("savedBytes").GetInt64() == videoBytes.Length, "Idempotent complete bytes mismatch");

            string finalPath = Path.Combine(saveDir, "4K_Vacation.mov");
            Assert(File.Exists(finalPath), "Saved video missing");
            string actualSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(finalPath))).ToLowerInvariant();
            Assert(actualSha == expectedSha, "Saved video SHA-256 mismatch");

            // Test automatic direct-stream fallback (/api/upload/direct) replacing a stalled chunk session
            byte[] directBytes = new byte[3 * 1024 * 1024 + 1337];
            RandomNumberGenerator.Fill(directBytes);
            string directSha = Convert.ToHexString(SHA256.HashData(directBytes)).ToLowerInvariant();

            var stalledInit = await http.PostAsync("/api/upload/init",
                new StringContent(JsonSerializer.Serialize(new
                {
                    fileName = "IMG_7194.mov",
                    totalBytes = directBytes.Length,
                    fileKey = $"IMG_7194.mov|{directBytes.Length}|1766999998",
                    maxChunkSize = iosCap
                }), Encoding.UTF8, "application/json"));
            Assert(stalledInit.IsSuccessStatusCode, "Stalled session init failed");
            using var stalledDoc = JsonDocument.Parse(await stalledInit.Content.ReadAsStringAsync());
            string stalledUploadId = stalledDoc.RootElement.GetProperty("uploadId").GetString()!;

            // Upload only chunk 0 to simulate iOS Safari freezing before chunk 1
            var partialChunk0 = await http.PostAsync($"/api/upload/{stalledUploadId}/chunk?offset=0&chunkIndex=0",
                new ByteArrayContent(directBytes, 0, iosCap));
            Assert(partialChunk0.IsSuccessStatusCode, "Stalled chunk 0 failed");
            Assert(Directory.GetFiles(saveDir, "*.part").Length == 1, "Expected 1 partial .part before direct fallback");

            // Now fall back to POST /api/upload/direct with replaceUploadId + SHA-256 verification
            string directUrl = $"/api/upload/direct?filename=IMG_7194.mov&totalBytes={directBytes.Length}&sha256={directSha}&replaceUploadId={stalledUploadId}&close=1";
            var directRes = await http.PostAsync(directUrl, new ByteArrayContent(directBytes));
            Assert(directRes.IsSuccessStatusCode, $"Direct fallback failed: {directRes.StatusCode} {await directRes.Content.ReadAsStringAsync()}");
            Assert(directRes.Headers.ConnectionClose == true, "Direct fallback with ?close=1 should return Connection: close");

            string directFinalPath = Path.Combine(saveDir, "IMG_7194.mov");
            Assert(File.Exists(directFinalPath), "Direct fallback saved file missing");
            string directActualSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(directFinalPath))).ToLowerInvariant();
            Assert(directActualSha == directSha, "Direct fallback SHA-256 mismatch");
            Assert(Directory.GetFiles(saveDir, "*.part*").Length == 0, "Old stalled .part/.meta files should be cleaned on direct fallback");

            // Verify index.html injects cache-busting ?v= query string on /app.js & /app.css and sets no-store
            var homeRes = await http.GetAsync("/");
            Assert(homeRes.IsSuccessStatusCode, "Home page fetch failed");
            Assert(homeRes.Headers.CacheControl?.NoStore == true, "Home page missing Cache-Control: no-store");
            string homeHtml = await homeRes.Content.ReadAsStringAsync();
            Assert(homeHtml.Contains("/app.js?v=") && homeHtml.Contains("/app.css?v="), "index.html missing cache-busting asset version query");

            // Test dedicated Binary WebSocket Upload Tunnel (/ws/upload/{uploadId}) with fragmented binary delivery + SHA-256!
            const int wsChunkCap = 1 * 1024 * 1024; // 1 MB iOS cap
            byte[] wsVideoBytes = new byte[2 * 1024 * 1024 + 54321]; // 3 chunks (1MB + 1MB + 54KB)
            RandomNumberGenerator.Fill(wsVideoBytes);
            string wsExpectedSha = Convert.ToHexString(SHA256.HashData(wsVideoBytes)).ToLowerInvariant();

            var wsInitRes = await http.PostAsync("/api/upload/init?close=1",
                new StringContent(JsonSerializer.Serialize(new
                {
                    fileName = "iPhone_WS_4K.mov",
                    totalBytes = wsVideoBytes.Length,
                    fileKey = $"iPhone_WS_4K.mov|{wsVideoBytes.Length}|1766999997",
                    maxChunkSize = wsChunkCap
                }), Encoding.UTF8, "application/json"));
            Assert(wsInitRes.IsSuccessStatusCode, "WS upload init failed");
            Assert(wsInitRes.Headers.ConnectionClose == true, "/api/upload/init?close=1 should return Connection: close");
            using var wsInitDoc = JsonDocument.Parse(await wsInitRes.Content.ReadAsStringAsync());
            string wsUploadId = wsInitDoc.RootElement.GetProperty("uploadId").GetString()!;
            int wsChunkSize = wsInitDoc.RootElement.GetProperty("chunkSize").GetInt32();
            int wsTotalChunks = wsInitDoc.RootElement.GetProperty("totalChunks").GetInt32();
            Assert(wsChunkSize == wsChunkCap && wsTotalChunks == 3, $"Expected 1MB x 3 WS chunks, got {wsChunkSize} x {wsTotalChunks}");

            using (var ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/upload/{wsUploadId}?token=889900"), CancellationToken.None);
                byte[] ackBuf = new byte[1024];

                for (int idx = 0; idx < wsTotalChunks; idx++)
                {
                    int off = idx * wsChunkSize;
                    int len = Math.Min(wsChunkSize, wsVideoBytes.Length - off);
                    byte[] frame = new byte[12 + len];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)idx);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(4, 8), (ulong)off);
                    Buffer.BlockCopy(wsVideoBytes, off, frame, 12, len);

                    if (idx == 0)
                    {
                        // Intentionally split the 12-byte header across fragments (5 bytes + rest) to prove fragment safety!
                        await ws.SendAsync(new ArraySegment<byte>(frame, 0, 5), WebSocketMessageType.Binary, false, CancellationToken.None);
                        await ws.SendAsync(new ArraySegment<byte>(frame, 5, frame.Length - 5), WebSocketMessageType.Binary, true, CancellationToken.None);
                    }
                    else
                    {
                        await ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);
                    }

                    var ackRecv = await ws.ReceiveAsync(ackBuf, CancellationToken.None);
                    Assert(ackRecv.MessageType == WebSocketMessageType.Text, $"Expected text ACK for WS chunk {idx}");
                    string ackJson = Encoding.UTF8.GetString(ackBuf, 0, ackRecv.Count);
                    using var ackDoc = JsonDocument.Parse(ackJson);
                    Assert(ackDoc.RootElement.GetProperty("ok").GetBoolean(), $"WS chunk {idx} ACK ok=false: {ackJson}");
                    Assert(ackDoc.RootElement.GetProperty("chunkIndex").GetInt32() == idx, $"WS chunk {idx} ACK index mismatch");
                }

                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }

            var wsComplete = await http.PostAsync($"/api/upload/{wsUploadId}/complete?close=1",
                new StringContent(JsonSerializer.Serialize(new { expectedSha256 = wsExpectedSha }), Encoding.UTF8, "application/json"));
            Assert(wsComplete.IsSuccessStatusCode, $"WS upload complete failed: {wsComplete.StatusCode} {await wsComplete.Content.ReadAsStringAsync()}");
            string wsFinalPath = Path.Combine(saveDir, "iPhone_WS_4K.mov");
            Assert(File.Exists(wsFinalPath), "WS uploaded video missing");
            string wsActualSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(wsFinalPath))).ToLowerInvariant();
            Assert(wsActualSha == wsExpectedSha, "WS uploaded video SHA-256 mismatch");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(tempRoot)) { try { Directory.Delete(tempRoot, true); } catch { } }
        }
    }
}
