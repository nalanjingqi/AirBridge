using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AirBridge.Services;

public sealed class DiscoveredLanPeer
{
    public string InstanceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = "AirBridge PC";
    public string HostName { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public int Port { get; init; } = 9527;
    public string Scheme { get; init; } = "http";
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;

    public string BaseUrl => $"{Scheme}://{IpAddress}:{Port}";
}

/// <summary>
/// Pure C# RFC 6762 / RFC 6763 mDNS (Bonjour) responder + Multi-PC LAN Radar discovery.
/// Advertises {hostLabel}.local (default: airbridge.local), _http._tcp.local, and _airbridge._tcp.local,
/// and discovers other AirBridge desktop instances on the same LAN.
/// </summary>
public sealed class MdnsResponderService : IDisposable
{
    public const int MdnsPort = 5353;
    public const string AirBridgeServiceType = "_airbridge._tcp.local";
    public static readonly IPAddress MdnsMulticastIp = IPAddress.Parse("224.0.0.251");
    private static readonly IPEndPoint MdnsEndpoint = new(MdnsMulticastIp, MdnsPort);

    private readonly object _lock = new();
    private readonly string _selfInstanceId = Guid.NewGuid().ToString("N")[..8];
    private readonly ConcurrentDictionary<string, DiscoveredLanPeer> _discoveredPeers = new(StringComparer.OrdinalIgnoreCase);

    private string _hostLabel = "airbridge";
    private string _fullHostName = "airbridge.local";
    private string _serviceInstanceName = "AirBridge._http._tcp.local";
    private string _peerInstanceName = "AirBridge._airbridge._tcp.local";
    private string _deviceName = Environment.MachineName;
    private bool _useHttps;
    private IPAddress _advertisedIp = IPAddress.Loopback;
    private int _httpPort = 9527;

    private Socket? _listenSocket;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public bool IsActive { get; private set; }
    public string FullHostName => _fullHostName;
    public string SelfInstanceId => _selfInstanceId;

    public event Action? PeersChanged;

    public List<DiscoveredLanPeer> GetDiscoveredPeers()
    {
        PruneStalePeers();
        return _discoveredPeers.Values
            .OrderBy(p => p.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.IpAddress, StringComparer.Ordinal)
            .ToList();
    }

    public bool Start(string hostLabel, IPAddress advertisedIp, int httpPort, string? deviceName = null, bool useHttps = false)
    {
        Stop();

        lock (_lock)
        {
            _hostLabel = SanitizeHostLabel(hostLabel);
            _fullHostName = $"{_hostLabel}.local";
            _serviceInstanceName = $"AirBridge-{_hostLabel}._http._tcp.local";
            _peerInstanceName = $"AirBridge-{_selfInstanceId}.{AirBridgeServiceType}";
            _deviceName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName.Trim();
            _useHttps = useHttps;
            _advertisedIp = advertisedIp;
            _httpPort = httpPort;
        }

        Socket? sock = null;
        try
        {
            sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.ExclusiveAddressUse = false;
            sock.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);

            JoinMulticastOnAllInterfaces(sock);
            TryJoinMulticastOnInterface(sock, advertisedIp);

            _listenSocket = sock;
            _cts = new CancellationTokenSource();
            IsActive = true;

            _listenTask = Task.Run(() => ListenLoopAsync(sock, _cts.Token));
            _ = Task.Run(() => SendBurstAnnouncementsAsync(_cts.Token));
            _ = Task.Run(() => PeriodicPeerDiscoveryLoopAsync(_cts.Token));
            return true;
        }
        catch
        {
            try { sock?.Dispose(); } catch { }
            IsActive = false;
            return false;
        }
    }

    public void UpdateEndpoint(IPAddress advertisedIp, int httpPort, string? deviceName = null, bool? useHttps = null)
    {
        Socket? sock;
        lock (_lock)
        {
            _advertisedIp = advertisedIp;
            _httpPort = httpPort;
            if (!string.IsNullOrWhiteSpace(deviceName)) _deviceName = deviceName.Trim();
            if (useHttps.HasValue) _useHttps = useHttps.Value;
            sock = _listenSocket;
        }

        if (IsActive && sock != null)
        {
            // Ensure newly connected Wi-Fi / iPhone USB hotspot adapters also join the mDNS multicast group
            TryJoinMulticastOnInterface(sock, advertisedIp);
        }

        if (IsActive && _cts != null && !_cts.IsCancellationRequested)
        {
            _ = Task.Run(() => SendBurstAnnouncementsAsync(_cts.Token));
            TriggerPeerDiscoveryScan();
        }
    }

    public void TriggerPeerDiscoveryScan()
    {
        PruneStalePeers();
        if (!IsActive) return;

        IPAddress ip;
        lock (_lock)
        {
            ip = _advertisedIp;
        }

        try
        {
            byte[] query = BuildQueryPacket(AirBridgeServiceType, qtype: 12, unicastResponse: false);
            SendMulticastOnInterface(query, ip);
        }
        catch
        {
            // Ignore transient send error
        }
    }

    public void Stop()
    {
        if (IsActive)
        {
            SendGoodbye();
        }

        IsActive = false;
        try { _cts?.Cancel(); } catch { }
        try { _listenSocket?.Close(); } catch { }
        try { _listenSocket?.Dispose(); } catch { }
        _listenSocket = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private async Task ListenLoopAsync(Socket sock, CancellationToken ct)
    {
        byte[] buffer = new byte[4096];
        EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await sock.ReceiveFromAsync(buffer, SocketFlags.None, remoteEp, ct);
                if (result.ReceivedBytes < 12) continue;

                ProcessIncomingPacket(buffer, result.ReceivedBytes, (IPEndPoint)result.RemoteEndPoint);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private void ProcessIncomingPacket(byte[] packet, int length, IPEndPoint sender)
    {
        // Check if this is an incoming mDNS response announcing another AirBridge PC peer
        if (length >= 12 && (ReadUInt16(packet, 2) & 0x8000) != 0)
        {
            if (TryParseAirBridgePeerPacket(packet, length, out var peer, out bool isGoodbye) &&
                peer != null &&
                !string.Equals(peer.InstanceId, _selfInstanceId, StringComparison.OrdinalIgnoreCase))
            {
                bool changed = false;
                if (isGoodbye)
                {
                    changed = _discoveredPeers.TryRemove(peer.InstanceId, out _);
                }
                else
                {
                    _discoveredPeers.AddOrUpdate(
                        peer.InstanceId,
                        _ => { changed = true; return peer; },
                        (_, existing) =>
                        {
                            if (!string.Equals(existing.DeviceName, peer.DeviceName, StringComparison.Ordinal) ||
                                !string.Equals(existing.IpAddress, peer.IpAddress, StringComparison.Ordinal) ||
                                existing.Port != peer.Port ||
                                !string.Equals(existing.Scheme, peer.Scheme, StringComparison.Ordinal))
                            {
                                changed = true;
                            }
                            return peer;
                        });
                }

                if (changed)
                {
                    PeersChanged?.Invoke();
                }
            }
            return;
        }

        string targetHost;
        string serviceInstance;
        string peerInstance;
        string deviceName;
        bool useHttps;
        IPAddress ip;
        int port;
        lock (_lock)
        {
            targetHost = _fullHostName;
            serviceInstance = _serviceInstanceName;
            peerInstance = _peerInstanceName;
            deviceName = _deviceName;
            useHttps = _useHttps;
            ip = _advertisedIp;
            port = _httpPort;
        }

        // Handle _airbridge._tcp.local peer radar queries
        if (IsAirBridgePeerQuery(packet, length, peerInstance, out ushort peerTxId, out bool peerUnicast))
        {
            byte[] peerResp = BuildAirBridgePeerAnnouncementPacket(
                targetHost, peerInstance, _selfInstanceId, deviceName, useHttps ? "https" : "http", ip, port,
                ttl: 120, txId: peerUnicast ? peerTxId : (ushort)0);
            try
            {
                if (peerUnicast && sender.Port != 0) _listenSocket?.SendTo(peerResp, sender);
                SendMulticastOnInterface(peerResp, ip);
            }
            catch { }
        }

        if (!TryBuildResponseForQuery(packet, length, targetHost, serviceInstance, ip, port, out byte[]? response, out bool unicastReply))
        {
            return;
        }

        if (response == null) return;

        try
        {
            if (unicastReply && sender.Port != 0)
            {
                _listenSocket?.SendTo(response, sender);
            }
            SendMulticastOnInterface(response, ip);
        }
        catch
        {
            // Ignore transient socket send failures
        }
    }

    private async Task PeriodicPeerDiscoveryLoopAsync(CancellationToken ct)
    {
        try { await Task.Delay(700, ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            TriggerPeerDiscoveryScan();
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch { break; }
        }
    }

    private void PruneStalePeers()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddSeconds(-75);
        bool removed = false;
        foreach (var kv in _discoveredPeers.ToArray())
        {
            if (kv.Value.LastSeenUtc < cutoff && _discoveredPeers.TryRemove(kv.Key, out _))
            {
                removed = true;
            }
        }
        if (removed) PeersChanged?.Invoke();
    }

    private async Task SendBurstAnnouncementsAsync(CancellationToken ct)
    {
        for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                byte[] httpPkt;
                byte[] peerPkt;
                IPAddress ip;
                lock (_lock)
                {
                    ip = _advertisedIp;
                    httpPkt = BuildFullAnnouncementPacket(_fullHostName, _serviceInstanceName, _advertisedIp, _httpPort, ttl: 120);
                    peerPkt = BuildAirBridgePeerAnnouncementPacket(
                        _fullHostName, _peerInstanceName, _selfInstanceId, _deviceName, _useHttps ? "https" : "http", _advertisedIp, _httpPort, ttl: 120);
                }
                SendMulticastOnInterface(httpPkt, ip);
                SendMulticastOnInterface(peerPkt, ip);
            }
            catch
            {
                // Ignore
            }

            try { await Task.Delay(1000, ct); } catch { break; }
        }
    }

    private void SendGoodbye()
    {
        try
        {
            byte[] httpPkt;
            byte[] peerPkt;
            IPAddress ip;
            lock (_lock)
            {
                ip = _advertisedIp;
                httpPkt = BuildFullAnnouncementPacket(_fullHostName, _serviceInstanceName, _advertisedIp, _httpPort, ttl: 0);
                peerPkt = BuildAirBridgePeerAnnouncementPacket(
                    _fullHostName, _peerInstanceName, _selfInstanceId, _deviceName, _useHttps ? "https" : "http", _advertisedIp, _httpPort, ttl: 0);
            }
            SendMulticastOnInterface(httpPkt, ip);
            SendMulticastOnInterface(peerPkt, ip);
        }
        catch
        {
            // Ignore
        }
    }

    private static void TryJoinMulticastOnInterface(Socket sock, IPAddress ifaceIp)
    {
        if (ifaceIp.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ifaceIp))
        {
            return;
        }

        try
        {
            sock.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.AddMembership,
                new MulticastOption(MdnsMulticastIp, ifaceIp));
        }
        catch
        {
            // Already joined on this interface, or adapter does not support multicast
        }
    }

    private static void JoinMulticastOnAllInterfaces(Socket sock)
    {
        bool joinedAny = false;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try
                    {
                        sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                            new MulticastOption(MdnsMulticastIp, uni.Address));
                        joinedAny = true;
                    }
                    catch
                    {
                        // Some virtual adapters reject multicast membership
                    }
                }
            }
        }
        catch { }

        if (!joinedAny)
        {
            try
            {
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                    new MulticastOption(MdnsMulticastIp, IPAddress.Any));
            }
            catch { }
        }
    }

    private static void SendMulticastOnInterface(byte[] payload, IPAddress localIp)
    {
        if (IPAddress.IsLoopback(localIp)) return;

        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sender.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        sender.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        sender.Bind(new IPEndPoint(localIp, 0));
        sender.SendTo(payload, MdnsEndpoint);
    }

    // =========================================================================
    // Pure DNS/mDNS Wire Protocol Parser & Encoder (RFC 1035 / RFC 6762 / 6763)
    // =========================================================================

    internal static bool TryBuildResponseForQuery(
        byte[] packet,
        int length,
        string fullHostName,
        string serviceInstanceName,
        IPAddress ip,
        int httpPort,
        out byte[]? responseBytes,
        out bool preferUnicast)
    {
        responseBytes = null;
        preferUnicast = false;

        if (length < 12) return false;

        ushort txId = ReadUInt16(packet, 0);
        ushort flags = ReadUInt16(packet, 2);
        // Ignore responses (QR=1) or non-standard opcodes
        if ((flags & 0x8000) != 0 || ((flags >> 11) & 0x0F) != 0)
        {
            return false;
        }

        ushort qdCount = ReadUInt16(packet, 4);
        if (qdCount == 0 || qdCount > 32) return false;

        int offset = 12;
        bool wantHostA = false;
        bool wantHttpPtr = false;
        bool wantSrvTxt = false;

        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadDomainName(packet, length, ref offset, out string qname)) return false;
            if (offset + 4 > length) return false;

            ushort qtype = ReadUInt16(packet, offset);
            ushort qclassRaw = ReadUInt16(packet, offset + 2);
            offset += 4;

            bool quBit = (qclassRaw & 0x8000) != 0;
            ushort qclass = (ushort)(qclassRaw & 0x7FFF);
            if (qclass != 1 && qclass != 255) continue;

            if (string.Equals(qname, fullHostName, StringComparison.OrdinalIgnoreCase) &&
                (qtype == 1 || qtype == 255)) // A or ANY
            {
                wantHostA = true;
                if (quBit) preferUnicast = true;
            }
            else if (string.Equals(qname, "_http._tcp.local", StringComparison.OrdinalIgnoreCase) &&
                     (qtype == 12 || qtype == 255)) // PTR or ANY
            {
                wantHttpPtr = true;
                if (quBit) preferUnicast = true;
            }
            else if (string.Equals(qname, serviceInstanceName, StringComparison.OrdinalIgnoreCase) &&
                     (qtype == 33 || qtype == 16 || qtype == 255)) // SRV, TXT, or ANY
            {
                wantSrvTxt = true;
                if (quBit) preferUnicast = true;
            }
        }

        if (!wantHostA && !wantHttpPtr && !wantSrvTxt)
        {
            return false;
        }

        ushort responseId = preferUnicast ? txId : (ushort)0;
        if (wantHttpPtr || wantSrvTxt)
        {
            responseBytes = BuildFullAnnouncementPacket(fullHostName, serviceInstanceName, ip, httpPort, ttl: 120, txId: responseId);
        }
        else
        {
            responseBytes = BuildHostAResponsePacket(fullHostName, ip, ttl: 120, txId: responseId);
        }
        return true;
    }

    internal static byte[] BuildHostAResponsePacket(string fullHostName, IPAddress ip, uint ttl = 120, ushort txId = 0)
    {
        using var ms = new MemoryStream(128);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, 0x8400); // QR=1, AA=1
        WriteUInt16(ms, 0);      // QDCOUNT
        WriteUInt16(ms, 1);      // ANCOUNT
        WriteUInt16(ms, 0);      // NSCOUNT
        WriteUInt16(ms, 0);      // ARCOUNT

        WriteARecord(ms, fullHostName, ip, ttl);
        return ms.ToArray();
    }

    internal static byte[] BuildFullAnnouncementPacket(
        string fullHostName,
        string serviceInstanceName,
        IPAddress ip,
        int httpPort,
        uint ttl = 120,
        ushort txId = 0)
    {
        using var ms = new MemoryStream(256);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, 0x8400); // QR=1, AA=1
        WriteUInt16(ms, 0);      // QDCOUNT
        WriteUInt16(ms, 4);      // ANCOUNT: PTR + SRV + TXT + A
        WriteUInt16(ms, 0);      // NSCOUNT
        WriteUInt16(ms, 0);      // ARCOUNT

        WritePtrRecord(ms, "_http._tcp.local", serviceInstanceName, ttl);
        WriteSrvRecord(ms, serviceInstanceName, fullHostName, (ushort)httpPort, ttl);
        WriteTxtRecord(ms, serviceInstanceName, new[] { "path=/", "app=AirBridge" }, ttl);
        WriteARecord(ms, fullHostName, ip, ttl);

        return ms.ToArray();
    }

    internal static byte[] BuildAirBridgePeerAnnouncementPacket(
        string fullHostName,
        string peerInstanceName,
        string instanceId,
        string deviceName,
        string scheme,
        IPAddress ip,
        int port,
        uint ttl = 120,
        ushort txId = 0)
    {
        using var ms = new MemoryStream(320);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, 0x8400); // QR=1, AA=1
        WriteUInt16(ms, 0);      // QDCOUNT
        WriteUInt16(ms, 4);      // ANCOUNT: PTR + SRV + TXT + A
        WriteUInt16(ms, 0);      // NSCOUNT
        WriteUInt16(ms, 0);      // ARCOUNT

        WritePtrRecord(ms, AirBridgeServiceType, peerInstanceName, ttl);
        WriteSrvRecord(ms, peerInstanceName, fullHostName, (ushort)port, ttl);
        WriteTxtRecord(ms, peerInstanceName, new[]
        {
            $"id={instanceId}",
            $"name={deviceName}",
            $"scheme={scheme}",
            "ver=2"
        }, ttl);
        WriteARecord(ms, fullHostName, ip, ttl);
        return ms.ToArray();
    }

    internal static bool IsAirBridgePeerQuery(byte[] packet, int length, string peerInstanceName, out ushort txId, out bool preferUnicast)
    {
        txId = 0;
        preferUnicast = false;
        if (length < 12) return false;

        txId = ReadUInt16(packet, 0);
        ushort flags = ReadUInt16(packet, 2);
        if ((flags & 0x8000) != 0 || ((flags >> 11) & 0x0F) != 0) return false;

        ushort qdCount = ReadUInt16(packet, 4);
        if (qdCount == 0 || qdCount > 32) return false;

        int offset = 12;
        bool matched = false;
        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadDomainName(packet, length, ref offset, out string qname)) return false;
            if (offset + 4 > length) return false;
            ushort qtype = ReadUInt16(packet, offset);
            ushort qclassRaw = ReadUInt16(packet, offset + 2);
            offset += 4;

            bool qu = (qclassRaw & 0x8000) != 0;
            if ((string.Equals(qname, AirBridgeServiceType, StringComparison.OrdinalIgnoreCase) && (qtype == 12 || qtype == 255)) ||
                (string.Equals(qname, peerInstanceName, StringComparison.OrdinalIgnoreCase) && (qtype == 33 || qtype == 16 || qtype == 255)))
            {
                matched = true;
                if (qu) preferUnicast = true;
            }
        }
        return matched;
    }

    internal static bool TryParseAirBridgePeerPacket(
        byte[] packet,
        int length,
        out DiscoveredLanPeer? peer,
        out bool isGoodbye)
    {
        peer = null;
        isGoodbye = false;
        if (length < 12) return false;

        ushort flags = ReadUInt16(packet, 2);
        if ((flags & 0x8000) == 0) return false; // Must be response

        ushort qdCount = ReadUInt16(packet, 4);
        ushort anCount = ReadUInt16(packet, 6);
        ushort nsCount = ReadUInt16(packet, 8);
        ushort arCount = ReadUInt16(packet, 10);

        int offset = 12;
        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadDomainName(packet, length, ref offset, out _)) return false;
            if (offset + 4 > length) return false;
            offset += 4;
        }

        string? ptrInstance = null;
        string? srvTarget = null;
        int srvPort = 0;
        string? txtId = null;
        string? txtName = null;
        string txtScheme = "http";
        var aRecords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool sawZeroTtl = false;

        int totalRr = anCount + nsCount + arCount;
        for (int i = 0; i < totalRr && offset < length; i++)
        {
            if (!TryReadDomainName(packet, length, ref offset, out string name)) break;
            if (offset + 10 > length) break;

            ushort type = ReadUInt16(packet, offset);
            offset += 4; // skip type + class
            uint ttl = ReadUInt32(packet, offset);
            offset += 4;
            ushort rdLen = ReadUInt16(packet, offset);
            offset += 2;
            if (offset + rdLen > length) break;

            int rdataStart = offset;
            if (type == 12 && string.Equals(name, AirBridgeServiceType, StringComparison.OrdinalIgnoreCase))
            {
                int p = rdataStart;
                if (TryReadDomainName(packet, length, ref p, out string inst))
                {
                    ptrInstance = inst;
                    if (ttl == 0) sawZeroTtl = true;
                }
            }
            else if (type == 33 && name.EndsWith(AirBridgeServiceType, StringComparison.OrdinalIgnoreCase))
            {
                if (rdLen > 6)
                {
                    srvPort = ReadUInt16(packet, rdataStart + 4);
                    int p = rdataStart + 6;
                    if (TryReadDomainName(packet, length, ref p, out string target))
                    {
                        srvTarget = target;
                    }
                    if (ttl == 0) sawZeroTtl = true;
                }
            }
            else if (type == 16 && name.EndsWith(AirBridgeServiceType, StringComparison.OrdinalIgnoreCase))
            {
                int p = rdataStart;
                int end = rdataStart + rdLen;
                while (p < end)
                {
                    int segLen = packet[p++];
                    if (p + segLen > end) break;
                    string kv = Encoding.UTF8.GetString(packet, p, segLen);
                    p += segLen;
                    int eq = kv.IndexOf('=');
                    if (eq > 0)
                    {
                        string k = kv[..eq];
                        string v = kv[(eq + 1)..];
                        if (k.Equals("id", StringComparison.OrdinalIgnoreCase)) txtId = v;
                        else if (k.Equals("name", StringComparison.OrdinalIgnoreCase)) txtName = v;
                        else if (k.Equals("scheme", StringComparison.OrdinalIgnoreCase)) txtScheme = v;
                    }
                }
            }
            else if (type == 1 && rdLen == 4)
            {
                string ipStr = new IPAddress(new ReadOnlySpan<byte>(packet, rdataStart, 4)).ToString();
                aRecords[name] = ipStr;
            }

            offset = rdataStart + rdLen;
        }

        if (string.IsNullOrWhiteSpace(ptrInstance) && string.IsNullOrWhiteSpace(txtId))
        {
            return false;
        }

        string instanceId = !string.IsNullOrWhiteSpace(txtId) ? txtId! : (ptrInstance ?? string.Empty);
        if (string.IsNullOrWhiteSpace(instanceId)) return false;

        string? resolvedIp = null;
        if (!string.IsNullOrWhiteSpace(srvTarget) && aRecords.TryGetValue(srvTarget, out var matchedIp))
        {
            resolvedIp = matchedIp;
        }
        else if (aRecords.Count > 0)
        {
            resolvedIp = aRecords.Values.First();
        }

        if (sawZeroTtl)
        {
            isGoodbye = true;
            peer = new DiscoveredLanPeer { InstanceId = instanceId };
            return true;
        }

        if (string.IsNullOrWhiteSpace(resolvedIp) || srvPort <= 0)
        {
            return false;
        }

        peer = new DiscoveredLanPeer
        {
            InstanceId = instanceId,
            DeviceName = string.IsNullOrWhiteSpace(txtName) ? (srvTarget ?? resolvedIp) : txtName!,
            HostName = srvTarget ?? string.Empty,
            IpAddress = resolvedIp,
            Port = srvPort,
            Scheme = txtScheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "https" : "http",
            LastSeenUtc = DateTimeOffset.UtcNow
        };
        return true;
    }

    internal static byte[] BuildQueryPacket(string domainName, ushort qtype = 1, bool unicastResponse = false, ushort txId = 0)
    {
        using var ms = new MemoryStream(64);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, 0x0000); // Standard query
        WriteUInt16(ms, 1);      // QDCOUNT
        WriteUInt16(ms, 0);
        WriteUInt16(ms, 0);
        WriteUInt16(ms, 0);

        WriteDomainName(ms, domainName);
        WriteUInt16(ms, qtype);
        WriteUInt16(ms, (ushort)(0x0001 | (unicastResponse ? 0x8000 : 0)));
        return ms.ToArray();
    }

    private static void WriteARecord(Stream s, string hostName, IPAddress ip, uint ttl)
    {
        byte[] addr = ip.MapToIPv4().GetAddressBytes();
        WriteDomainName(s, hostName);
        WriteUInt16(s, 1);      // TYPE A
        WriteUInt16(s, 0x8001); // CLASS IN + cache-flush bit
        WriteUInt32(s, ttl);
        WriteUInt16(s, 4);
        s.Write(addr, 0, 4);
    }

    private static void WritePtrRecord(Stream s, string serviceType, string instanceName, uint ttl)
    {
        byte[] rdata = EncodeDomainNameBytes(instanceName);
        WriteDomainName(s, serviceType);
        WriteUInt16(s, 12);     // TYPE PTR
        WriteUInt16(s, 0x0001); // CLASS IN (shared record, no cache-flush)
        WriteUInt32(s, ttl);
        WriteUInt16(s, (ushort)rdata.Length);
        s.Write(rdata, 0, rdata.Length);
    }

    private static void WriteSrvRecord(Stream s, string instanceName, string targetHost, ushort port, uint ttl)
    {
        byte[] targetBytes = EncodeDomainNameBytes(targetHost);
        WriteDomainName(s, instanceName);
        WriteUInt16(s, 33);     // TYPE SRV
        WriteUInt16(s, 0x8001); // CLASS IN + cache-flush
        WriteUInt32(s, ttl);
        WriteUInt16(s, (ushort)(6 + targetBytes.Length));
        WriteUInt16(s, 0);      // Priority
        WriteUInt16(s, 0);      // Weight
        WriteUInt16(s, port);   // Port
        s.Write(targetBytes, 0, targetBytes.Length);
    }

    private static void WriteTxtRecord(Stream s, string instanceName, string[] kvPairs, uint ttl)
    {
        using var rdata = new MemoryStream();
        foreach (string kv in kvPairs)
        {
            byte[] b = Encoding.UTF8.GetBytes(kv);
            rdata.WriteByte((byte)Math.Min(255, b.Length));
            rdata.Write(b, 0, Math.Min(255, b.Length));
        }
        byte[] bytes = rdata.ToArray();
        WriteDomainName(s, instanceName);
        WriteUInt16(s, 16);     // TYPE TXT
        WriteUInt16(s, 0x8001); // CLASS IN + cache-flush
        WriteUInt32(s, ttl);
        WriteUInt16(s, (ushort)bytes.Length);
        s.Write(bytes, 0, bytes.Length);
    }

    internal static bool TryReadDomainName(byte[] packet, int length, ref int offset, out string name)
    {
        name = string.Empty;
        var labels = new List<string>();
        int pos = offset;
        bool jumped = false;
        int safety = 0;

        while (pos < length && safety++ < 64)
        {
            byte len = packet[pos];
            if (len == 0)
            {
                pos++;
                if (!jumped) offset = pos;
                name = string.Join('.', labels);
                return labels.Count > 0;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= length) return false;
                int ptr = ((len & 0x3F) << 8) | packet[pos + 1];
                if (ptr >= length) return false;
                if (!jumped) offset = pos + 2;
                pos = ptr;
                jumped = true;
            }
            else if ((len & 0xC0) == 0)
            {
                pos++;
                if (pos + len > length) return false;
                labels.Add(Encoding.UTF8.GetString(packet, pos, len));
                pos += len;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    private static byte[] EncodeDomainNameBytes(string name)
    {
        using var ms = new MemoryStream();
        WriteDomainName(ms, name);
        return ms.ToArray();
    }

    private static void WriteDomainName(Stream s, string name)
    {
        foreach (string label in name.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            byte[] b = Encoding.UTF8.GetBytes(label);
            s.WriteByte((byte)b.Length);
            s.Write(b, 0, b.Length);
        }
        s.WriteByte(0);
    }

    public static string SanitizeHostLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "airbridge";
        var sb = new StringBuilder();
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
            {
                sb.Append(c);
            }
        }
        string cleaned = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(cleaned) ? "airbridge" : cleaned[..Math.Min(cleaned.Length, 32)];
    }

    private static ushort ReadUInt16(byte[] buf, int idx) => (ushort)((buf[idx] << 8) | buf[idx + 1]);

    private static uint ReadUInt32(byte[] buf, int idx) =>
        ((uint)buf[idx] << 24) | ((uint)buf[idx + 1] << 16) | ((uint)buf[idx + 2] << 8) | buf[idx + 3];

    private static void WriteUInt16(Stream s, ushort val)
    {
        s.WriteByte((byte)(val >> 8));
        s.WriteByte((byte)(val & 0xFF));
    }

    private static void WriteUInt32(Stream s, uint val)
    {
        s.WriteByte((byte)(val >> 24));
        s.WriteByte((byte)((val >> 16) & 0xFF));
        s.WriteByte((byte)((val >> 8) & 0xFF));
        s.WriteByte((byte)(val & 0xFF));
    }
}
