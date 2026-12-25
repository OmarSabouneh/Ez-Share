using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace EzShare.Services;

public class DeviceInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("os")]
    public string Os { get; set; } = "windows";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 53318;

    [JsonPropertyName("supportsTrust")]
    public bool SupportsTrust { get; set; }

    [JsonIgnore]
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
}

public class NetworkAdapterInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "LAN";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("subnetMask")]
    public string SubnetMask { get; set; } = "";

    [JsonPropertyName("broadcastIp")]
    public string BroadcastIp { get; set; } = "";

    [JsonPropertyName("hasGateway")]
    public bool HasGateway { get; set; }

    [JsonPropertyName("isDefaultRoute")]
    public bool IsDefaultRoute { get; set; }

    [JsonPropertyName("isSelected")]
    public bool IsSelected { get; set; }

    [JsonIgnore]
    public int Score { get; set; }
}

public class IgnoredAdapterInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = "";

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";
}

public class NetworkStatusInfo
{
    [JsonPropertyName("activeAdapter")]
    public NetworkAdapterInfo? ActiveAdapter { get; set; }

    [JsonPropertyName("availableAdapters")]
    public List<NetworkAdapterInfo> AvailableAdapters { get; set; } = new();

    [JsonPropertyName("ignoredAdapters")]
    public List<IgnoredAdapterInfo> IgnoredAdapters { get; set; } = new();
}

public class DiscoveryService : IDisposable
{
    public const int DiscoveryPort = 53317;
    public const string ProtocolTag = "EZSHARE_V1";

    // IANA IF_TYPE_PROP_VIRTUAL (53) used by Wintun, WireGuard, OpenVPN DCO, Windscribe, etc.
    private const int IfTypePropVirtual = 53;

    private static readonly string[] IgnoredAdapterKeywords =
    {
        // Gaming / Mesh / Virtual LAN VPNs
        "radmin", "hamachi", "logmein", "zerotier", "tailscale", "parsec",
        "playit", "tunngle", "evolve", "gameranger", "yggdrasil", "nebula",
        // Commercial & Protocol VPNs
        "vpn", "wireguard", "wintun", "windtun", "windscribe", "openvpn",
        "tap-windows", "tap-", "wintap", "nordlynx", "nordvpn", "proton",
        "mullvad", "surfshark", "expressvpn", "cyberghost", "cisco", "anyconnect",
        "fortinet", "fortissl", "palo alto", "globalprotect", "softether",
        "cloudflare", "warp", "hotspot shield", "private internet", "adguard",
        "kaspersky", "secureline", "bitdefender", "outline", "shadowsocks",
        "ikev2", "l2tp", "pptp", "sstp", "wan miniport",
        // Virtualization, Containers, Loopbacks & Non-LAN Adapters
        "virtual", "vethernet", "wsl", "vmware", "virtualbox", "vbox",
        "hyper-v", "docker", "podman", "qemu", "npcap", "wi-fi direct",
        "wifi direct", "bluetooth", "teredo", "isatap", "6to4",
        "kernel debug", "km-test", "loopback", "pseudo"
    };

    public string DeviceId { get; }
    public string DeviceName { get; }

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, DeviceInfo> _discoveredDevices = new();
    private readonly TrustedDeviceStore? _trustedDevices;
    private int _receiverPort = 53318;
    private int _standbyPort = 53318;
    private string? _preferredAdapterId;

    public bool IsReceiving { get; private set; }
    public bool IsTrustedStandby { get; private set; }
    public bool IsSearching { get; private set; }

    public event Action<List<DeviceInfo>>? DevicesUpdated;
    public event Action<NetworkStatusInfo>? NetworkStatusChanged;

    public DiscoveryService(string? deviceId = null, string? deviceName = null, TrustedDeviceStore? trustedDevices = null)
    {
        DeviceId = deviceId ?? $"win_{Environment.MachineName}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
        DeviceName = deviceName ?? Environment.MachineName;
        _trustedDevices = trustedDevices;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();

        try
        {
            _udpClient = new UdpClient();
            _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _udpClient.EnableBroadcast = true;

            NetworkChange.NetworkAddressChanged += OnSystemNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnSystemNetworkAvailabilityChanged;

            Task.Run(() => ListenLoopAsync(_cts.Token));
            Task.Run(() => CleanupLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"UDP Start error: {ex.Message}");
        }
    }

    private void OnSystemNetworkChanged(object? sender, EventArgs e)
    {
        NotifyNetworkChanged();
    }

    private void OnSystemNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        NotifyNetworkChanged();
    }

    public void NotifyNetworkChanged()
    {
        try
        {
            var status = GetNetworkStatus(_preferredAdapterId);
            NetworkStatusChanged?.Invoke(status);
        }
        catch { }
    }

    public NetworkStatusInfo SetPreferredAdapter(string? adapterId)
    {
        _preferredAdapterId = string.IsNullOrWhiteSpace(adapterId) ? null : adapterId;
        var status = GetNetworkStatus(_preferredAdapterId);
        NetworkStatusChanged?.Invoke(status);
        return status;
    }

    public NetworkStatusInfo GetCurrentNetworkStatus()
    {
        return GetNetworkStatus(_preferredAdapterId);
    }

    public string GetActiveLocalIp()
    {
        return GetNetworkStatus(_preferredAdapterId).ActiveAdapter?.Ip ?? "127.0.0.1";
    }

    public void SetReceiverReady(bool isReady, int httpPort = 53318)
    {
        IsReceiving = isReady;
        _receiverPort = httpPort;
    }

    public void SetTrustedStandby(bool enabled, int httpPort = 53318)
    {
        IsTrustedStandby = enabled;
        _standbyPort = httpPort;
    }

    public void StartSearching()
    {
        IsSearching = true;
        _discoveredDevices.Clear();
        DevicesUpdated?.Invoke(new List<DeviceInfo>());

        Task.Run(async () =>
        {
            int[] burstDelaysMs = { 200, 350, 700 };
            int attempt = 0;
            while (IsSearching && _cts != null && !_cts.Token.IsCancellationRequested)
            {
                SendProbe();
                int delay = attempt < burstDelaysMs.Length ? burstDelaysMs[attempt] : 1500;
                attempt++;
                try
                {
                    await Task.Delay(delay, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    public void StopSearching()
    {
        IsSearching = false;
    }

    private void SendProbe()
    {
        if (_udpClient == null) return;

        var probe = new
        {
            protocol = ProtocolTag,
            action = "DISCOVER_RECEIVERS",
            sender = new
            {
                id = DeviceId,
                name = DeviceName,
                os = "windows"
            }
        };

        var json = JsonSerializer.Serialize(probe);
        var bytes = Encoding.UTF8.GetBytes(json);

        var broadcastEndpoints = GetValidBroadcastEndPoints(_preferredAdapterId);
        foreach (var ep in broadcastEndpoints)
        {
            try
            {
                _udpClient.Send(bytes, bytes.Length, ep);
            }
            catch { }
        }
    }

    private async Task ListenLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _udpClient != null)
        {
            try
            {
                var result = await _udpClient.ReceiveAsync();
                var remoteIp = result.RemoteEndPoint.Address;

                // Drop any packets arriving from ignored VPN / virtual IP ranges (Hamachi, Radmin, etc.)
                if (IsIgnoredRemoteIp(remoteIp))
                    continue;

                var json = Encoding.UTF8.GetString(result.Buffer);

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("protocol", out var proto) || proto.GetString() != ProtocolTag)
                    continue;

                if (!root.TryGetProperty("action", out var actionElem))
                    continue;

                var action = actionElem.GetString();

                // 1. If we are in "Receive" mode OR in "Trusted Standby" for a saved device
                if (action == "DISCOVER_RECEIVERS" && (IsReceiving || IsTrustedStandby))
                {
                    string senderId = "";
                    if (root.TryGetProperty("sender", out var senderElem) &&
                        senderElem.TryGetProperty("id", out var sid))
                    {
                        senderId = sid.GetString() ?? "";
                    }

                    if (senderId == DeviceId)
                    {
                        continue; // skip self
                    }

                    bool allowedToReply = IsReceiving ||
                                          (IsTrustedStandby && _trustedDevices != null && _trustedDevices.IsTrusted(senderId));
                    if (!allowedToReply)
                    {
                        continue; // stay completely invisible to unknown devices during standby
                    }

                    // Pick the local LAN IP on the exact same subnet as the requester (or active LAN adapter)
                    var matchingIp = GetMatchingLocalIpForRemote(remoteIp, _preferredAdapterId);
                    int activePort = IsReceiving ? _receiverPort : _standbyPort;

                    var reply = new
                    {
                        protocol = ProtocolTag,
                        action = "RECEIVER_READY",
                        device = new
                        {
                            id = DeviceId,
                            name = DeviceName,
                            os = "windows",
                            ip = matchingIp,
                            port = activePort,
                            supportsTrust = true
                        }
                    };

                    var replyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply));
                    await _udpClient.SendAsync(replyBytes, replyBytes.Length, result.RemoteEndPoint);
                }
                // 2. If we are searching and got a RECEIVER_READY response
                else if (action == "RECEIVER_READY" && IsSearching)
                {
                    if (root.TryGetProperty("device", out var devElem))
                    {
                        var dev = JsonSerializer.Deserialize<DeviceInfo>(devElem.GetRawText());
                        if (dev != null && dev.Id != DeviceId)
                        {
                            // Always prefer the actual physical UDP packet source IP over the self-reported IP
                            // (protects against older peers accidentally advertising a Radmin/Hamachi/VPN IP)
                            var packetIp = remoteIp.ToString();
                            if (!string.IsNullOrEmpty(packetIp) && packetIp != "127.0.0.1" && packetIp != "0.0.0.0")
                            {
                                dev.Ip = packetIp;
                            }
                            dev.LastSeen = DateTime.UtcNow;

                            _discoveredDevices[dev.Id] = dev;
                            DevicesUpdated?.Invoke(_discoveredDevices.Values.ToList());
                        }
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task CleanupLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2000, token);
                var now = DateTime.UtcNow;
                var changed = false;

                foreach (var kvp in _discoveredDevices.ToList())
                {
                    if ((now - kvp.Value.LastSeen).TotalSeconds > 4.5)
                    {
                        if (_discoveredDevices.TryRemove(kvp.Key, out _))
                        {
                            changed = true;
                        }
                    }
                }

                if (changed)
                {
                    DevicesUpdated?.Invoke(_discoveredDevices.Values.ToList());
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public static string GetLocalIpAddress()
    {
        return GetNetworkStatus(null).ActiveAdapter?.Ip ?? "127.0.0.1";
    }

    public static NetworkStatusInfo GetNetworkStatus(string? preferredAdapterId = null)
    {
        var result = new NetworkStatusInfo();

        try
        {
            var defaultRouteIp = ProbeDefaultRouteIp();

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                var ipProps = ni.GetIPProperties();
                var ipv4Unicasts = ipProps.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address))
                    .ToList();

                if (ipv4Unicasts.Count == 0)
                    continue;

                // Check adapter-level VPN / Virtual exclusion
                string? adapterIgnoreReason = GetAdapterIgnoreReason(ni);

                foreach (var unicast in ipv4Unicasts)
                {
                    var ipStr = unicast.Address.ToString();
                    string? ipIgnoreReason = GetIpIgnoreReason(unicast.Address);

                    if (adapterIgnoreReason != null || ipIgnoreReason != null)
                    {
                        result.IgnoredAdapters.Add(new IgnoredAdapterInfo
                        {
                            Name = ni.Name,
                            Description = ni.Description,
                            Ip = ipStr,
                            Reason = adapterIgnoreReason ?? ipIgnoreReason ?? "Ignored virtual/VPN network"
                        });
                        continue;
                    }

                    var hasGateway = ipProps.GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any));

                    var isDefaultRoute = defaultRouteIp != null && unicast.Address.Equals(defaultRouteIp);
                    var maskStr = unicast.IPv4Mask?.ToString() ?? "255.255.255.0";
                    var broadcastStr = ComputeBroadcastAddress(unicast.Address, unicast.IPv4Mask);
                    var adapterType = ClassifyAdapterType(ni);

                    int score = 0;
                    if (isDefaultRoute) score += 1000;
                    if (hasGateway) score += 500;
                    score += GetPrivateIpScore(unicast.Address);
                    if (adapterType == "Wi-Fi" || adapterType == "Ethernet") score += 100;

                    result.AvailableAdapters.Add(new NetworkAdapterInfo
                    {
                        Id = ni.Id,
                        Name = ni.Name,
                        Description = ni.Description,
                        Type = adapterType,
                        Ip = ipStr,
                        SubnetMask = maskStr,
                        BroadcastIp = broadcastStr,
                        HasGateway = hasGateway,
                        IsDefaultRoute = isDefaultRoute,
                        Score = score
                    });
                }
            }

            result.AvailableAdapters = result.AvailableAdapters
                .OrderByDescending(a => a.Score)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            NetworkAdapterInfo? selected = null;
            if (!string.IsNullOrWhiteSpace(preferredAdapterId))
            {
                selected = result.AvailableAdapters.FirstOrDefault(a =>
                    string.Equals(a.Id, preferredAdapterId, StringComparison.OrdinalIgnoreCase));
            }

            selected ??= result.AvailableAdapters.FirstOrDefault();

            if (selected != null)
            {
                selected.IsSelected = true;
                result.ActiveAdapter = selected;
            }
        }
        catch { }

        return result;
    }

    private static string? GetAdapterIgnoreReason(NetworkInterface ni)
    {
        int rawType = (int)ni.NetworkInterfaceType;
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
            ni.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
            ni.NetworkInterfaceType == NetworkInterfaceType.Slip ||
            rawType == IfTypePropVirtual)
        {
            return "Virtual / VPN Tunnel Adapter";
        }

        var combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();
        foreach (var keyword in IgnoredAdapterKeywords)
        {
            if (combined.Contains(keyword))
            {
                if (keyword is "radmin" or "hamachi" or "logmein" or "zerotier" or "tailscale" or "vpn" or "wireguard" or "wintun" or "windtun" or "windscribe" or "openvpn" or "nordlynx" or "nordvpn" or "proton" or "mullvad" or "surfshark" or "expressvpn")
                    return "VPN / Virtual LAN Adapter";
                return "Virtual / Non-LAN Adapter";
            }
        }

        return null;
    }

    private static string? GetIpIgnoreReason(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return "Non-IPv4";

        var b = ip.GetAddressBytes();
        if (b[0] == 127)
            return "Loopback";
        if (b[0] == 169 && b[1] == 254)
            return "Link-Local (APIPA 169.254.x.x)";
        if (b[0] == 25)
            return "Hamachi VPN Range (25.x.x.x)";
        if (b[0] == 26)
            return "Radmin VPN Range (26.x.x.x)";
        if (b[0] == 100 && (b[1] & 0xC0) == 64)
            return "CGNAT / Tailscale Range (100.64.x.x)";

        return null;
    }

    private static bool IsIgnoredRemoteIp(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return true;

        if (GetIpIgnoreReason(ip) != null)
            return true;

        // Also check if the remote IP belongs to an ignored adapter's subnet (and not a valid LAN adapter's subnet)
        try
        {
            var status = GetNetworkStatus(null);
            foreach (var valid in status.AvailableAdapters)
            {
                if (IsSameSubnet(ip, valid.Ip, valid.SubnetMask))
                    return false;
            }

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || GetAdapterIgnoreReason(ni) == null)
                    continue;

                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask != null)
                    {
                        if (IsSameSubnet(ip, u.Address.ToString(), u.IPv4Mask.ToString()))
                            return true;
                    }
                }
            }
        }
        catch { }

        return false;
    }

    private static string GetMatchingLocalIpForRemote(IPAddress remoteIp, string? preferredAdapterId)
    {
        var status = GetNetworkStatus(preferredAdapterId);
        foreach (var adapter in status.AvailableAdapters)
        {
            if (IsSameSubnet(remoteIp, adapter.Ip, adapter.SubnetMask))
                return adapter.Ip;
        }
        return status.ActiveAdapter?.Ip ?? "127.0.0.1";
    }

    private static bool IsSameSubnet(IPAddress remoteIp, string localIpStr, string maskStr)
    {
        if (!IPAddress.TryParse(localIpStr, out var localIp) || !IPAddress.TryParse(maskStr, out var mask))
            return false;

        var r = remoteIp.GetAddressBytes();
        var l = localIp.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (r.Length != 4 || l.Length != 4 || m.Length != 4)
            return false;

        for (int i = 0; i < 4; i++)
        {
            if ((r[i] & m[i]) != (l[i] & m[i]))
                return false;
        }
        return true;
    }

    private static IPAddress? ProbeDefaultRouteIp()
    {
        foreach (var target in new[] { "8.8.8.8", "1.1.1.1" })
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                // UDP Connect does not send any network traffic; it queries the OS routing table for the outbound interface.
                socket.Connect(target, 65530);
                if (socket.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
                {
                    return ep.Address;
                }
            }
            catch { }
        }
        return null;
    }

    private static int GetPrivateIpScore(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b[0] == 192 && b[1] == 168) return 200;
        if (b[0] == 10) return 150;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return 150;
        return 0;
    }

    private static string ClassifyAdapterType(NetworkInterface ni)
    {
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            return "Wi-Fi";

        var nameDesc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
        if (nameDesc.Contains("wi-fi") || nameDesc.Contains("wifi") || nameDesc.Contains("wireless") || nameDesc.Contains("802.11"))
            return "Wi-Fi";

        if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
            ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
            ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
            nameDesc.Contains("ethernet") || nameDesc.Contains("lan"))
            return "Ethernet";

        return "LAN";
    }

    private static string ComputeBroadcastAddress(IPAddress ip, IPAddress? mask)
    {
        if (mask == null) return "255.255.255.255";
        var ipBytes = ip.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var broadcastBytes = new byte[ipBytes.Length];
        for (int i = 0; i < ipBytes.Length; i++)
        {
            broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        }
        return new IPAddress(broadcastBytes).ToString();
    }

    private static List<IPEndPoint> GetValidBroadcastEndPoints(string? preferredAdapterId)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var endpoints = new List<IPEndPoint>();

        try
        {
            var status = GetNetworkStatus(preferredAdapterId);

            // If user explicitly chose an adapter, prioritize only its subnet broadcast
            var targetAdapters = !string.IsNullOrWhiteSpace(preferredAdapterId) && status.ActiveAdapter != null
                ? new List<NetworkAdapterInfo> { status.ActiveAdapter }
                : status.AvailableAdapters;

            foreach (var adapter in targetAdapters)
            {
                if (!string.IsNullOrWhiteSpace(adapter.BroadcastIp) &&
                    IPAddress.TryParse(adapter.BroadcastIp, out var bcastIp) &&
                    seen.Add(adapter.BroadcastIp))
                {
                    endpoints.Add(new IPEndPoint(bcastIp, DiscoveryPort));
                }
            }

            // Include global 255.255.255.255 only if the active adapter is also the OS default route
            // (or as a fallback if no valid subnet broadcast could be computed)
            if (endpoints.Count == 0 || (status.ActiveAdapter?.IsDefaultRoute == true))
            {
                if (seen.Add("255.255.255.255"))
                {
                    endpoints.Add(new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
                }
            }
        }
        catch { }

        if (endpoints.Count == 0)
        {
            endpoints.Add(new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
        }

        return endpoints;
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnSystemNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnSystemNetworkAvailabilityChanged;
        _cts?.Cancel();
        IsSearching = false;
        IsReceiving = false;
        _udpClient?.Dispose();
        _discoveredDevices.Clear();
    }
}
