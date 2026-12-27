using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AirBridge.Models;

namespace AirBridge.Services;

public enum DiagnosticSeverity
{
    Ok,
    Warning,
    Error
}

public sealed class DiagnosticCheckItem
{
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string Suggestion { get; init; } = string.Empty;
    public DiagnosticSeverity Severity { get; init; }
    public bool CanFixFirewall { get; init; }
}

/// <summary>
/// One-click local connectivity diagnostics inspecting LAN adapters, proxy/VPN interference,
/// Windows Firewall rules, live Kestrel loopback health, mDNS status, Wi-Fi band/PHY speed, and disk health.
/// </summary>
public static class NetworkDiagnosticsService
{
    public static async Task<List<DiagnosticCheckItem>> RunDiagnosticsAsync(
        TransferHub hub,
        LanServer server,
        MdnsResponderService mdns,
        string activeIp)
    {
        return await Task.Run(async () =>
        {
            var results = new List<DiagnosticCheckItem>();
            int port = server.BoundPort > 0 ? server.BoundPort : hub.Settings.Port;

            // 1. LAN Adapter & VPN/Proxy Interference Check
            var adapters = NetworkService.GetCandidateAdapters();
            bool onlyLoopback = adapters.Count == 0 || adapters.All(a => a.IpAddress == "127.0.0.1");
            bool hasVirtualVpn = adapters.Any(a => a.KindLabel.Contains("虚拟", StringComparison.Ordinal) || a.KindLabel.Contains("VPN", StringComparison.Ordinal));

            if (onlyLoopback)
            {
                results.Add(new DiagnosticCheckItem
                {
                    Title = "局域网网卡检测",
                    Detail = "未检测到活跃的局域网 IPv4 地址（当前仅 127.0.0.1）",
                    Suggestion = "请确认电脑已连接 Wi-Fi、网线或 iPhone 个人热点后点击「刷新网卡」。",
                    Severity = DiagnosticSeverity.Error
                });
            }
            else if (hasVirtualVpn)
            {
                var current = adapters.FirstOrDefault(a => a.IpAddress == activeIp) ?? adapters[0];
                results.Add(new DiagnosticCheckItem
                {
                    Title = "局域网网卡与代理/VPN 排查",
                    Detail = $"当前使用 {current.IpAddress} ({current.KindLabel})，同时检测到虚拟网卡/VPN 处于活跃状态",
                    Suggestion = "若手机无法扫码打开，请在 Clash/VPN 客户端开启「绕过局域网」或暂时关闭 TUN 模式。",
                    Severity = DiagnosticSeverity.Warning
                });
            }
            else
            {
                var current = adapters.FirstOrDefault(a => a.IpAddress == activeIp) ?? adapters[0];
                results.Add(new DiagnosticCheckItem
                {
                    Title = "局域网网卡状态",
                    Detail = $"已绑定物理局域网地址 {current.IpAddress} ({current.KindLabel} · {current.Name})",
                    Suggestion = "确保 iPhone 与本机处于同一路由器 Wi-Fi（或电脑连接 iPhone 热点）。",
                    Severity = DiagnosticSeverity.Ok
                });
            }

            // 2. Live Kestrel Local Loopback Self-Check
            bool serverHealthy = false;
            string serverDetail = "服务未启动";
            if (server.IsRunning && port > 0)
            {
                try
                {
                    using var handler = new HttpClientHandler
                    {
                        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                    };
                    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
                    string scheme = server.IsHttpsActive ? "https" : "http";
                    var resp = await http.GetAsync($"{scheme}://127.0.0.1:{port}/api/auth/status");
                    serverHealthy = resp.IsSuccessStatusCode;
                    serverDetail = serverHealthy
                        ? $"{scheme.ToUpperInvariant()} 监听端口 {port} 响应正常（HTTP {(int)resp.StatusCode}）"
                        : $"端口 {port} 返回异常状态码 {(int)resp.StatusCode}";
                }
                catch (Exception ex)
                {
                    serverDetail = $"本地回环探测失败：{ex.Message}";
                }
            }
            results.Add(new DiagnosticCheckItem
            {
                Title = "内嵌传输服务健康度",
                Detail = serverDetail,
                Suggestion = serverHealthy ? "本地传输引擎工作正常，支持无上限大文件流式传输。" : "请在偏好设置中更换端口号并重启服务。",
                Severity = serverHealthy ? DiagnosticSeverity.Ok : DiagnosticSeverity.Error
            });

            // 3. Windows Firewall Check
            bool fwOk = NetworkService.IsFirewallRuleConfigured(port);
            results.Add(new DiagnosticCheckItem
            {
                Title = "Windows 防火墙入站放行",
                Detail = fwOk
                    ? $"已配置放行规则「AirBridge LAN Port {port}」"
                    : $"未检测到端口 {port} 的入站放行规则，iPhone 连接可能被 Windows 防火墙拦截",
                Suggestion = fwOk ? "入站端口已放行，如仍连不上请检查路由器是否开启了「AP 客户端隔离」。" : "点击下方「一键放行防火墙」自动配置 TCP 与 mDNS 规则。",
                Severity = fwOk ? DiagnosticSeverity.Ok : DiagnosticSeverity.Warning,
                CanFixFirewall = !fwOk
            });

            // 4. mDNS (airbridge.local & Multi-PC Radar) Status
            results.Add(new DiagnosticCheckItem
            {
                Title = "mDNS 域名与多电脑雷达 (UDP 5353)",
                Detail = mdns.IsActive
                    ? $"正在广播 {mdns.FullHostName} 与 _airbridge._tcp.local 雷达发现服务"
                    : "mDNS 服务当前未启动（UDP 5353 可能被占用或未连接局域网）",
                Suggestion = mdns.IsActive
                    ? "iPhone 与其他电脑可自动发现本机；若路由器屏蔽组播，可取消勾选固定域名改用直连 IP。"
                    : "尝试点击「刷新网卡」，或直接用局域网 IP 扫码连接。",
                Severity = mdns.IsActive ? DiagnosticSeverity.Ok : DiagnosticSeverity.Warning
            });

            // 5. Wi-Fi Band & PHY Speed Inspection (best-effort via netsh wlan)
            var wifiCheck = ProbeWindowsWifiSpeed();
            if (wifiCheck != null)
            {
                results.Add(wifiCheck);
            }

            // 6. Save Disk Space & Filesystem (FAT32 guard)
            var disk = hub.GetSaveDriveStatus();
            if (disk != null)
            {
                bool isFat32 = string.Equals(disk.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase);
                bool lowSpace = disk.AvailableFreeBytes < 5L * 1024L * 1024L * 1024L;
                results.Add(new DiagnosticCheckItem
                {
                    Title = "接收磁盘空间与格式",
                    Detail = $"目标分区 {disk.DriveName}（{disk.DriveFormat}）剩余可用 {SharedItem.FormatBytes(disk.AvailableFreeBytes)}",
                    Suggestion = isFat32
                        ? "FAT32 不支持超过 4 GB 的单个视频，建议将接收目录改到 NTFS/exFAT 分区。"
                        : (lowSpace ? "剩余空间低于 5 GB，传大视频前建议清理磁盘或切换接收目录。" : "磁盘空间充足，支持 10GB+ 超大文件无损直写。"),
                    Severity = isFat32 || lowSpace ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok
                });
            }

            return results;
        });
    }

    private static DiagnosticCheckItem? ProbeWindowsWifiSpeed()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = "wlan show interfaces",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;

            var sb = new StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            string output = sb.ToString();
            if (string.IsNullOrWhiteSpace(output)) return null;

            // Parse radio type (802.11ax / 802.11ac / 802.11n) & link rates (Mbps)
            var radioMatch = Regex.Match(output, @"802\.11(be|ax|ac|n|g|a)", RegexOptions.IgnoreCase);
            var bandMatch = Regex.Match(output, @"(2\.4\s*GHz|5\s*GHz|6\s*GHz)", RegexOptions.IgnoreCase);
            var rateMatches = Regex.Matches(output, @":\s*(\d+(?:\.\d+)?)\s*(?:Mbps)?\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

            double maxRateMbps = 0;
            foreach (Match m in rateMatches)
            {
                if (double.TryParse(m.Groups[1].Value, out double val) && val >= 20 && val <= 10000)
                {
                    if (val > maxRateMbps) maxRateMbps = val;
                }
            }

            if (!radioMatch.Success && maxRateMbps <= 0) return null;

            string radio = radioMatch.Success ? radioMatch.Value : "Wi-Fi";
            string band = bandMatch.Success ? bandMatch.Value.Replace(" ", "") : string.Empty;
            bool isSlow24 = band.Contains("2.4", StringComparison.OrdinalIgnoreCase) ||
                            radio.Equals("802.11n", StringComparison.OrdinalIgnoreCase) ||
                            radio.Equals("802.11g", StringComparison.OrdinalIgnoreCase) ||
                            (maxRateMbps > 0 && maxRateMbps < 180);

            string rateText = maxRateMbps > 0 ? $" · 协商速率约 {maxRateMbps:0} Mbps" : string.Empty;
            string bandText = string.IsNullOrEmpty(band) ? string.Empty : $" ({band})";

            return new DiagnosticCheckItem
            {
                Title = "当前 Wi-Fi 频段与速率",
                Detail = $"无线协议 {radio}{bandText}{rateText}",
                Suggestion = isSlow24
                    ? "当前可能连接在 2.4GHz 慢速频段，建议电脑与 iPhone 同时切换到 5GHz / Wi-Fi 6 频段以跑满 60–110 MB/s。"
                    : "已处于高速无线链路，适合高速互传 4K 视频与大批原图。",
                Severity = isSlow24 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok
            };
        }
        catch
        {
            return null;
        }
    }
}
