using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AirBridge.Services;

public sealed class NetworkAdapterOption
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public string KindLabel { get; init; } = string.Empty;
    public int PriorityScore { get; init; }

    public string DisplayText => $"{IpAddress}  ({KindLabel} · {Name})";

    public override string ToString() => DisplayText;
}

public static class NetworkService
{
    private static readonly string[] VirtualKeywords =
    {
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v", "vethernet", "wsl",
        "docker", "tailscale", "zerotier", "wireguard", "tap-", "tun", "clash",
        "mihomo", "sing-box", "v2ray", "wintun", "vpn", "nordlynx", "hamachi",
        "radmin", "npcap", "loopback", "bluetooth"
    };

    public static List<NetworkAdapterOption> GetCandidateAdapters()
    {
        var results = new List<NetworkAdapterOption>();

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasIpv4Gateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    byte[] bytes = uni.Address.GetAddressBytes();
                    if (bytes[0] == 127) continue; // loopback
                    if (bytes[0] == 169 && bytes[1] == 254) continue; // APIPA link-local

                    string ip = uni.Address.ToString();
                    string combined = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                    bool isVirtual = VirtualKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal));
                    bool isAppleUsb = combined.Contains("apple mobile device", StringComparison.Ordinal);

                    int score = 0;
                    if (hasIpv4Gateway) score += 50;

                    bool isPrivateLan =
                        bytes[0] == 192 && bytes[1] == 168 ||
                        bytes[0] == 10 ||
                        (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31);

                    // Clash/FakeIP/CGNAT deprioritization
                    bool isFakeOrCgnat =
                        (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) ||
                        (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);

                    if (isPrivateLan) score += 40;
                    if (isFakeOrCgnat) score -= 80;
                    if (isVirtual) score -= 60;

                    string kind;
                    if (isAppleUsb)
                    {
                        kind = "iPhone USB 热点";
                        score += 35;
                    }
                    else if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        kind = "Wi-Fi";
                        score += 30;
                    }
                    else if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                             nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet)
                    {
                        kind = isVirtual ? "虚拟网卡" : "有线局域网";
                        score += isVirtual ? 0 : 25;
                    }
                    else
                    {
                        kind = isVirtual ? "虚拟/VPN" : "局域网";
                    }

                    // Typical home router subnet boost
                    if (bytes[0] == 192 && bytes[1] == 168) score += 10;
                    // iPhone personal hotspot default subnet 172.20.10.x
                    if (bytes[0] == 172 && bytes[1] == 20 && bytes[2] == 10)
                    {
                        kind = "iPhone 热点";
                        score += 20;
                    }

                    results.Add(new NetworkAdapterOption
                    {
                        Name = nic.Name,
                        Description = nic.Description,
                        IpAddress = ip,
                        KindLabel = kind,
                        PriorityScore = score
                    });
                }
            }
        }
        catch
        {
            // Fallback handled below
        }

        results = results
            .GroupBy(x => x.IpAddress)
            .Select(g => g.OrderByDescending(x => x.PriorityScore).First())
            .OrderByDescending(x => x.PriorityScore)
            .ThenBy(x => x.IpAddress, StringComparer.Ordinal)
            .ToList();

        if (results.Count == 0)
        {
            results.Add(new NetworkAdapterOption
            {
                Name = "本地回环",
                Description = "未检测到局域网网卡",
                IpAddress = "127.0.0.1",
                KindLabel = "仅本机",
                PriorityScore = 0
            });
        }

        return results;
    }

    public static bool IsFirewallRuleConfigured(int port)
    {
        try
        {
            string ruleName = $"AirBridge LAN Port {port}";
            var psi = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"advfirewall firewall show rule name=\"{ruleName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            // Drain stdout/stderr asynchronously to prevent OS pipe buffer deadlocks before WaitForExit
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) AddFirewallRuleElevated(int port)
    {
        try
        {
            string tcpRule = $"AirBridge LAN Port {port}";
            string mdnsRule = "AirBridge mDNS UDP 5353";
            string portsArg = port < 65535 ? $"{port},{port + 1}" : $"{port}";
            string cmd = $"/c netsh advfirewall firewall delete rule name=\"{tcpRule}\" >nul 2>&1 & " +
                         $"netsh advfirewall firewall add rule name=\"{tcpRule}\" dir=in action=allow protocol=TCP localport={portsArg} profile=any enable=yes & " +
                         $"netsh advfirewall firewall delete rule name=\"{mdnsRule}\" >nul 2>&1 & " +
                         $"netsh advfirewall firewall add rule name=\"{mdnsRule}\" dir=in action=allow protocol=UDP localport=5353 profile=any enable=yes";

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmd,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return (false, "无法启动管理员权限进程");
            }

            proc.WaitForExit(15000);
            if (proc.ExitCode == 0)
            {
                return (true, $"已放行 Windows 防火墙 TCP {portsArg} 与 mDNS UDP 5353");
            }
            return (false, $"防火墙命令返回错误代码 {proc.ExitCode}");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "已取消管理员授权");
        }
        catch (Exception ex)
        {
            return (false, $"配置防火墙失败: {ex.Message}");
        }
    }
}
