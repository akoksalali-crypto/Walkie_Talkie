using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Handles LAN device discovery (UDP 5000 directed broadcast) and cross-subnet Hub/Relay peer exchange.
/// </summary>
public sealed class NetworkDiscoveryService : IDisposable
{
    public const int DiscoveryPort = 5000;
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<Guid, PeerInfo> _peers = new();
    private readonly ConcurrentDictionary<Guid, RemoteHubClient> _hubRemoteClients = new();
    private readonly ConcurrentDictionary<Guid, ChildHubPeer> _hubChildPeers = new();
    private readonly AudioCrypto _crypto;

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _broadcastTask;
    private Task? _cleanupTask;
    private bool _disposed;

    private Guid _localDeviceId;
    private string _displayName = Environment.MachineName;
    private readonly string _machineName = Environment.MachineName;
    private int _audioPort = 5001;
    private bool _isHubEnabled;
    private string _hubIpAddress = string.Empty;

    public event Action? PeersChanged;
    public event Action<string>? NetworkError;

    private sealed class RemoteHubClient
    {
        public Guid DeviceId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string MachineName { get; set; } = string.Empty;
        public string ReportedIp { get; set; } = string.Empty;
        public int AudioPort { get; set; } = 5001;
        public string RoomTag { get; set; } = "OPEN";
        public IPEndPoint NatEndPoint { get; set; } = null!;
        public DateTime LastSeenUtc { get; set; }
    }

    private sealed class ChildHubPeer
    {
        public Guid DeviceId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string MachineName { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public int AudioPort { get; set; } = 5001;
        public bool IsHub { get; set; }
        public Guid ViaHubId { get; set; }
        public string RoomTag { get; set; } = "OPEN";
        public DateTime LastSeenUtc { get; set; }
    }

    private sealed class HubPeerDto
    {
        public Guid DeviceId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string MachineName { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public int AudioPort { get; set; } = 5001;
        public bool IsHub { get; set; }
    }

    public NetworkDiscoveryService(AudioCrypto crypto)
    {
        _crypto = crypto;
    }

    public void Configure(Guid localDeviceId, string displayName, int audioPort, bool isHubEnabled, string hubIpAddress)
    {
        _localDeviceId = localDeviceId;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Replace('|', ' ').Trim();
        _audioPort = audioPort;
        _isHubEnabled = isHubEnabled;
        _hubIpAddress = hubIpAddress?.Trim() ?? string.Empty;

        if (!_isHubEnabled)
        {
            _hubRemoteClients.Clear();
            _hubChildPeers.Clear();
        }
    }

    public bool TryGetChildHubForPeer(Guid peerId, out Guid childHubId)
    {
        if (_hubChildPeers.TryGetValue(peerId, out var child))
        {
            childHubId = child.ViaHubId;
            return true;
        }
        childHubId = Guid.Empty;
        return false;
    }

    public void Start()
    {
        if (_cts is not null)
            return;

        try
        {
            _udpClient = new UdpClient(AddressFamily.InterNetwork);
            _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            DisableUdpConnReset(_udpClient.Client);
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _udpClient.EnableBroadcast = true;
        }
        catch (Exception ex)
        {
            NetworkError?.Invoke($"Keşif portu ({DiscoveryPort}) dinlenemedi: {ex.Message}");
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _receiveTask = Task.Run(() => ReceiveLoopAsync(token), token);
        _broadcastTask = Task.Run(() => BroadcastLoopAsync(token), token);
        _cleanupTask = Task.Run(() => CleanupLoopAsync(token), token);
    }

    public IReadOnlyList<PeerInfo> GetActivePeers()
    {
        return _peers.Values
            .Select(p => p.Clone())
            .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool TryGetPeer(Guid deviceId, out PeerInfo? peer)
    {
        if (_peers.TryGetValue(deviceId, out var existing))
        {
            peer = existing.Clone();
            return true;
        }
        peer = null;
        return false;
    }

    public void UpdateSpeakerState(IReadOnlyCollection<Guid> speakingDeviceIds)
    {
        var changed = false;
        var activeSet = speakingDeviceIds as ISet<Guid> ?? new HashSet<Guid>(speakingDeviceIds);
        foreach (var kvp in _peers)
        {
            bool shouldSpeak = activeSet.Contains(kvp.Key);
            if (kvp.Value.IsSpeaking != shouldSpeak)
            {
                kvp.Value.IsSpeaking = shouldSpeak;
                changed = true;
            }
        }

        if (changed)
            PeersChanged?.Invoke();
    }

    /// <summary>
    /// Returns all active local IPv4 addresses on physical/virtual LAN and Tailscale adapters (excluding loopback).
    /// </summary>
    public static IReadOnlyList<string> GetLocalLanIps()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                var props = ni.GetIPProperties();
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address))
                        continue;

                    // Include standard non-tunnel adapters plus Tailscale/CGNAT (100.64.0.0/10) tunnel adapters
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel && !IsCgnatAddress(ua.Address))
                        continue;

                    list.Add(ua.Address.ToString());
                }
            }
        }
        catch
        {
            // Ignore enumeration errors
        }
        return list.Distinct().ToList();
    }

    private static bool IsCgnatAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        if (_udpClient is null)
            return;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await _udpClient.ReceiveAsync(token).ConfigureAwait(false);
                var message = Encoding.UTF8.GetString(result.Buffer);
                HandleIncomingMessage(message, result.RemoteEndPoint);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            catch
            {
                // Keep listener alive
            }
        }
    }

    private void HandleIncomingMessage(string message, IPEndPoint remoteEndPoint)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var parts = message.Split('|');
        if (parts.Length < 2)
            return;

        var command = parts[0];
        if (!Guid.TryParse(parts[1], out var senderId) || senderId == Guid.Empty || senderId == _localDeviceId)
            return;

        switch (command)
        {
            case "HELLO":
                HandleHello(parts, senderId, remoteEndPoint);
                break;
            case "BYE":
                HandleBye(senderId);
                break;
            case "HUB_REGISTER":
                HandleHubRegister(parts, senderId, remoteEndPoint);
                break;
            case "HUB_PEERS":
                HandleHubPeers(parts, senderId, remoteEndPoint);
                break;
            case "HUB_UPLINK_PEERS":
                HandleHubUplinkPeers(parts, senderId);
                break;
        }
    }

    private void HandleHello(string[] parts, Guid senderId, IPEndPoint remoteEndPoint)
    {
        // Format: HELLO|<DeviceId>|<DisplayName>|<MachineName>|<AudioPort>|<RoomTag>|<IsHub:0|1>
        if (parts.Length < 6)
            return;

        var roomTag = parts[5];
        if (!string.Equals(roomTag, _crypto.RoomTag, StringComparison.Ordinal))
            return;

        var displayName = parts[2];
        var machineName = parts[3];
        if (!int.TryParse(parts[4], out int audioPort) || audioPort <= 0)
            audioPort = 5001;
        bool isHub = parts.Length >= 7 && parts[6] == "1";

        UpsertPeer(new PeerInfo
        {
            DeviceId = senderId,
            DisplayName = displayName,
            MachineName = machineName,
            IpAddress = remoteEndPoint.Address.ToString(),
            AudioPort = audioPort,
            IsRelayed = false,
            RelayHubIp = null,
            IsHub = isHub,
            LastSeenUtc = DateTime.UtcNow
        }, preferDirectOverRelayed: true);
    }

    private void HandleBye(Guid senderId)
    {
        bool changed = _peers.TryRemove(senderId, out _);
        if (_hubRemoteClients.TryRemove(senderId, out _))
            changed = true;
        if (_hubChildPeers.TryRemove(senderId, out _))
            changed = true;

        foreach (var kvp in _hubChildPeers)
        {
            if (kvp.Value.ViaHubId == senderId)
            {
                _hubChildPeers.TryRemove(kvp.Key, out _);
                if (_peers.TryRemove(kvp.Key, out _))
                    changed = true;
            }
        }

        if (changed)
            PeersChanged?.Invoke();
    }

    private void HandleHubRegister(string[] parts, Guid senderId, IPEndPoint remoteEndPoint)
    {
        if (!_isHubEnabled || parts.Length < 6)
            return;

        var roomTag = parts[5];
        if (!string.Equals(roomTag, _crypto.RoomTag, StringComparison.Ordinal))
            return;

        var displayName = parts[2];
        var machineName = parts[3];
        if (!int.TryParse(parts[4], out int audioPort) || audioPort <= 0)
            audioPort = 5001;

        var now = DateTime.UtcNow;
        _hubRemoteClients.AddOrUpdate(
            senderId,
            _ => new RemoteHubClient
            {
                DeviceId = senderId,
                DisplayName = displayName,
                MachineName = machineName,
                ReportedIp = remoteEndPoint.Address.ToString(),
                AudioPort = audioPort,
                RoomTag = roomTag,
                NatEndPoint = remoteEndPoint,
                LastSeenUtc = now
            },
            (_, existing) =>
            {
                existing.DisplayName = displayName;
                existing.MachineName = machineName;
                existing.ReportedIp = remoteEndPoint.Address.ToString();
                existing.AudioPort = audioPort;
                existing.RoomTag = roomTag;
                existing.NatEndPoint = remoteEndPoint;
                existing.LastSeenUtc = now;
                return existing;
            });

        // Hub sees remote NAT clients directly via relay
        UpsertPeer(new PeerInfo
        {
            DeviceId = senderId,
            DisplayName = displayName,
            MachineName = machineName,
            IpAddress = remoteEndPoint.Address.ToString(),
            AudioPort = audioPort,
            IsRelayed = true,
            RelayHubIp = "127.0.0.1",
            IsHub = false,
            LastSeenUtc = now
        }, preferDirectOverRelayed: false);
    }

    private void HandleHubPeers(string[] parts, Guid hubId, IPEndPoint remoteEndPoint)
    {
        // Format: HUB_PEERS|<HubDeviceId>|<RoomTag>|<Base64Json>
        if (parts.Length < 4)
            return;

        var roomTag = parts[2];
        if (!string.Equals(roomTag, _crypto.RoomTag, StringComparison.Ordinal))
            return;

        List<HubPeerDto>? dtos;
        try
        {
            var jsonBytes = Convert.FromBase64String(parts[3]);
            dtos = JsonSerializer.Deserialize<List<HubPeerDto>>(jsonBytes);
        }
        catch
        {
            return;
        }

        if (dtos is null)
            return;

        var hubIp = !string.IsNullOrWhiteSpace(_hubIpAddress)
            ? _hubIpAddress
            : remoteEndPoint.Address.ToString();
        var now = DateTime.UtcNow;

        foreach (var dto in dtos)
        {
            if (dto.DeviceId == Guid.Empty || dto.DeviceId == _localDeviceId)
                continue;

            // Loop prevention: if this Hub already owns this peer as a downstream client or child peer, ignore echo from uplink
            if (_isHubEnabled && (_hubRemoteClients.ContainsKey(dto.DeviceId) || _hubChildPeers.ContainsKey(dto.DeviceId)))
                continue;

            // If we already see this peer directly via LAN HELLO recently, keep direct P2P
            if (_peers.TryGetValue(dto.DeviceId, out var existing) &&
                !existing.IsRelayed &&
                (now - existing.LastSeenUtc) < TimeSpan.FromSeconds(4))
            {
                continue;
            }

            UpsertPeer(new PeerInfo
            {
                DeviceId = dto.DeviceId,
                DisplayName = dto.DisplayName,
                MachineName = dto.MachineName,
                IpAddress = string.IsNullOrWhiteSpace(dto.IpAddress) ? hubIp : dto.IpAddress,
                AudioPort = dto.AudioPort > 0 ? dto.AudioPort : 5001,
                IsRelayed = true,
                RelayHubIp = hubIp,
                IsHub = dto.IsHub || dto.DeviceId == hubId,
                LastSeenUtc = now
            }, preferDirectOverRelayed: false);
        }
    }

    private void HandleHubUplinkPeers(string[] parts, Guid childHubId)
    {
        // Format: HUB_UPLINK_PEERS|<ChildHubDeviceId>|<RoomTag>|<Base64Json>
        if (!_isHubEnabled || parts.Length < 4)
            return;

        var roomTag = parts[2];
        if (!string.Equals(roomTag, _crypto.RoomTag, StringComparison.Ordinal))
            return;

        List<HubPeerDto>? dtos;
        try
        {
            var jsonBytes = Convert.FromBase64String(parts[3]);
            dtos = JsonSerializer.Deserialize<List<HubPeerDto>>(jsonBytes);
        }
        catch
        {
            return;
        }

        if (dtos is null)
            return;

        var now = DateTime.UtcNow;
        foreach (var dto in dtos)
        {
            if (dto.DeviceId == Guid.Empty || dto.DeviceId == _localDeviceId || dto.DeviceId == childHubId)
                continue;

            // Prefer direct LAN or direct remote client over child-hub relayed path
            if (_hubRemoteClients.ContainsKey(dto.DeviceId))
                continue;
            if (_peers.TryGetValue(dto.DeviceId, out var existing) &&
                !existing.IsRelayed &&
                (now - existing.LastSeenUtc) < TimeSpan.FromSeconds(4))
            {
                continue;
            }

            _hubChildPeers.AddOrUpdate(
                dto.DeviceId,
                _ => new ChildHubPeer
                {
                    DeviceId = dto.DeviceId,
                    DisplayName = dto.DisplayName,
                    MachineName = dto.MachineName,
                    IpAddress = dto.IpAddress,
                    AudioPort = dto.AudioPort > 0 ? dto.AudioPort : 5001,
                    IsHub = dto.IsHub,
                    ViaHubId = childHubId,
                    RoomTag = roomTag,
                    LastSeenUtc = now
                },
                (_, item) =>
                {
                    item.DisplayName = dto.DisplayName;
                    item.MachineName = dto.MachineName;
                    item.IpAddress = dto.IpAddress;
                    item.AudioPort = dto.AudioPort > 0 ? dto.AudioPort : 5001;
                    item.IsHub = dto.IsHub;
                    item.ViaHubId = childHubId;
                    item.RoomTag = roomTag;
                    item.LastSeenUtc = now;
                    return item;
                });

            UpsertPeer(new PeerInfo
            {
                DeviceId = dto.DeviceId,
                DisplayName = dto.DisplayName,
                MachineName = dto.MachineName,
                IpAddress = string.IsNullOrWhiteSpace(dto.IpAddress) ? "0.0.0.0" : dto.IpAddress,
                AudioPort = dto.AudioPort > 0 ? dto.AudioPort : 5001,
                IsRelayed = true,
                RelayHubIp = "127.0.0.1",
                IsHub = dto.IsHub,
                LastSeenUtc = now
            }, preferDirectOverRelayed: false);
        }
    }

    private void UpsertPeer(PeerInfo incoming, bool preferDirectOverRelayed)
    {
        bool changed = false;

        _peers.AddOrUpdate(
            incoming.DeviceId,
            _ =>
            {
                changed = true;
                return incoming;
            },
            (_, existing) =>
            {
                if (!preferDirectOverRelayed && !existing.IsRelayed &&
                    (incoming.LastSeenUtc - existing.LastSeenUtc) < TimeSpan.FromSeconds(4))
                {
                    return existing;
                }

                if (!string.Equals(existing.DisplayName, incoming.DisplayName, StringComparison.Ordinal) ||
                    !string.Equals(existing.IpAddress, incoming.IpAddress, StringComparison.Ordinal) ||
                    existing.IsRelayed != incoming.IsRelayed ||
                    !string.Equals(existing.RelayHubIp, incoming.RelayHubIp, StringComparison.Ordinal) ||
                    existing.IsHub != incoming.IsHub)
                {
                    changed = true;
                }

                existing.DisplayName = incoming.DisplayName;
                existing.MachineName = incoming.MachineName;
                existing.IpAddress = incoming.IpAddress;
                existing.AudioPort = incoming.AudioPort;
                existing.IsRelayed = incoming.IsRelayed;
                existing.RelayHubIp = incoming.RelayHubIp;
                existing.IsHub = incoming.IsHub;
                existing.LastSeenUtc = incoming.LastSeenUtc;
                return existing;
            });

        if (changed)
            PeersChanged?.Invoke();
    }

    private async Task BroadcastLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await SendDiscoveryTickAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore transient send errors
            }

            try
            {
                await Task.Delay(HeartbeatInterval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task SendDiscoveryTickAsync()
    {
        if (_udpClient is null || _localDeviceId == Guid.Empty)
            return;

        var roomTag = _crypto.RoomTag;
        var helloPayload = Encoding.UTF8.GetBytes(
            $"HELLO|{_localDeviceId}|{_displayName}|{_machineName.Replace('|', ' ')}|{_audioPort}|{roomTag}|{(_isHubEnabled ? "1" : "0")}");

        foreach (var broadcastEp in GetDirectedBroadcastEndPoints(DiscoveryPort))
        {
            try
            {
                await _udpClient.SendAsync(helloPayload, helloPayload.Length, broadcastEp).ConfigureAwait(false);
            }
            catch
            {
                // Ignore interface-specific send error
            }
        }

        // Client -> Hub registration (across NAT/subnet)
        if (!string.IsNullOrWhiteSpace(_hubIpAddress) && IPAddress.TryParse(_hubIpAddress, out var hubIp))
        {
            var regPayload = Encoding.UTF8.GetBytes(
                $"HUB_REGISTER|{_localDeviceId}|{_displayName}|{_machineName.Replace('|', ' ')}|{_audioPort}|{roomTag}");
            try
            {
                await _udpClient.SendAsync(regPayload, regPayload.Length, new IPEndPoint(hubIp, DiscoveryPort)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore unreachable hub
            }

            // Child Hub -> Uplink Hub: share local LAN peers and downstream clients
            if (_isHubEnabled)
            {
                await SendHubUplinkPeersAsync(hubIp, roomTag).ConfigureAwait(false);
            }
        }

        // Hub -> Exchange peer lists with both remote NAT clients and local LAN peers
        if (_isHubEnabled)
        {
            await SendHubPeerExchangesAsync(roomTag).ConfigureAwait(false);
        }
    }

    private async Task SendHubPeerExchangesAsync(string roomTag)
    {
        if (_udpClient is null)
            return;

        var localLanPeers = _peers.Values
            .Where(p => !p.IsRelayed)
            .Select(p => new HubPeerDto
            {
                DeviceId = p.DeviceId,
                DisplayName = p.DisplayName,
                MachineName = p.MachineName,
                IpAddress = p.IpAddress,
                AudioPort = p.AudioPort,
                IsHub = p.IsHub
            })
            .ToList();

        var remoteClients = _hubRemoteClients.Values
            .Where(r => string.Equals(r.RoomTag, roomTag, StringComparison.Ordinal))
            .ToList();

        var childPeers = _hubChildPeers.Values
            .Where(c => string.Equals(c.RoomTag, roomTag, StringComparison.Ordinal))
            .ToList();

        var uplinkPeers = !string.IsNullOrWhiteSpace(_hubIpAddress)
            ? _peers.Values
                .Where(p => p.IsRelayed && string.Equals(p.RelayHubIp, _hubIpAddress, StringComparison.Ordinal))
                .Select(p => new HubPeerDto
                {
                    DeviceId = p.DeviceId,
                    DisplayName = p.DisplayName,
                    MachineName = p.MachineName,
                    IpAddress = p.IpAddress,
                    AudioPort = p.AudioPort,
                    IsHub = p.IsHub
                })
                .ToList()
            : new List<HubPeerDto>();

        if (remoteClients.Count == 0 && childPeers.Count == 0 && uplinkPeers.Count == 0)
            return;

        var selfDto = new HubPeerDto
        {
            DeviceId = _localDeviceId,
            DisplayName = _displayName,
            MachineName = _machineName,
            IpAddress = GetLocalLanIps().FirstOrDefault() ?? "0.0.0.0",
            AudioPort = _audioPort,
            IsHub = true
        };

        // 1. Send remote clients + child-hub peers + uplink peers to local LAN via directed broadcast
        var remoteDtos = remoteClients.Select(r => new HubPeerDto
        {
            DeviceId = r.DeviceId,
            DisplayName = r.DisplayName,
            MachineName = r.MachineName,
            IpAddress = r.ReportedIp,
            AudioPort = r.AudioPort,
            IsHub = false
        }).ToList();

        var childDtos = childPeers.Select(c => new HubPeerDto
        {
            DeviceId = c.DeviceId,
            DisplayName = c.DisplayName,
            MachineName = c.MachineName,
            IpAddress = c.IpAddress,
            AudioPort = c.AudioPort,
            IsHub = c.IsHub
        }).ToList();

        var lanDtos = remoteDtos
            .Concat(childDtos)
            .Concat(uplinkPeers)
            .GroupBy(d => d.DeviceId)
            .Select(g => g.First())
            .ToList();

        if (lanDtos.Count > 0)
        {
            var lanExchangePayload = BuildHubPeersPacket(roomTag, lanDtos);
            foreach (var broadcastEp in GetDirectedBroadcastEndPoints(DiscoveryPort))
            {
                try
                {
                    await _udpClient.SendAsync(lanExchangePayload, lanExchangePayload.Length, broadcastEp).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        // 2. Send Hub + local LAN peers + other remote clients + other child-hub peers + uplink peers to each remote client
        foreach (var targetClient in remoteClients)
        {
            var peersForRemote = new List<HubPeerDto> { selfDto };
            peersForRemote.AddRange(localLanPeers);
            peersForRemote.AddRange(remoteDtos.Where(d => d.DeviceId != targetClient.DeviceId));
            peersForRemote.AddRange(childPeers
                .Where(c => c.ViaHubId != targetClient.DeviceId && c.DeviceId != targetClient.DeviceId)
                .Select(c => new HubPeerDto
                {
                    DeviceId = c.DeviceId,
                    DisplayName = c.DisplayName,
                    MachineName = c.MachineName,
                    IpAddress = c.IpAddress,
                    AudioPort = c.AudioPort,
                    IsHub = c.IsHub
                }));
            peersForRemote.AddRange(uplinkPeers.Where(u => u.DeviceId != targetClient.DeviceId));

            var uniquePeers = peersForRemote
                .GroupBy(d => d.DeviceId)
                .Select(g => g.First())
                .ToList();

            var remotePayload = BuildHubPeersPacket(roomTag, uniquePeers);
            try
            {
                await _udpClient.SendAsync(remotePayload, remotePayload.Length, targetClient.NatEndPoint).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private async Task SendHubUplinkPeersAsync(IPAddress uplinkHubIp, string roomTag)
    {
        if (_udpClient is null)
            return;

        // Share only local LAN peers + our own downstream clients/child peers (never echo uplink peers back)
        var peersToPush = _peers.Values
            .Where(p => !p.IsRelayed)
            .Select(p => new HubPeerDto
            {
                DeviceId = p.DeviceId,
                DisplayName = p.DisplayName,
                MachineName = p.MachineName,
                IpAddress = p.IpAddress,
                AudioPort = p.AudioPort,
                IsHub = p.IsHub
            })
            .Concat(_hubRemoteClients.Values
                .Where(r => string.Equals(r.RoomTag, roomTag, StringComparison.Ordinal))
                .Select(r => new HubPeerDto
                {
                    DeviceId = r.DeviceId,
                    DisplayName = r.DisplayName,
                    MachineName = r.MachineName,
                    IpAddress = r.ReportedIp,
                    AudioPort = r.AudioPort,
                    IsHub = false
                }))
            .Concat(_hubChildPeers.Values
                .Where(c => string.Equals(c.RoomTag, roomTag, StringComparison.Ordinal))
                .Select(c => new HubPeerDto
                {
                    DeviceId = c.DeviceId,
                    DisplayName = c.DisplayName,
                    MachineName = c.MachineName,
                    IpAddress = c.IpAddress,
                    AudioPort = c.AudioPort,
                    IsHub = c.IsHub
                }))
            .GroupBy(d => d.DeviceId)
            .Select(g => g.First())
            .ToList();

        if (peersToPush.Count == 0)
            return;

        var json = JsonSerializer.SerializeToUtf8Bytes(peersToPush);
        var b64 = Convert.ToBase64String(json);
        var payload = Encoding.UTF8.GetBytes($"HUB_UPLINK_PEERS|{_localDeviceId}|{roomTag}|{b64}");

        try
        {
            await _udpClient.SendAsync(payload, payload.Length, new IPEndPoint(uplinkHubIp, DiscoveryPort)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private byte[] BuildHubPeersPacket(string roomTag, List<HubPeerDto> peers)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(peers);
        var b64 = Convert.ToBase64String(json);
        return Encoding.UTF8.GetBytes($"HUB_PEERS|{_localDeviceId}|{roomTag}|{b64}");
    }

    private async Task CleanupLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(CleanupInterval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var now = DateTime.UtcNow;
            bool changed = false;

            foreach (var kvp in _peers)
            {
                if ((now - kvp.Value.LastSeenUtc) > PeerTimeout)
                {
                    if (_peers.TryRemove(kvp.Key, out _))
                        changed = true;
                }
            }

            foreach (var kvp in _hubRemoteClients)
            {
                if ((now - kvp.Value.LastSeenUtc) > PeerTimeout)
                {
                    _hubRemoteClients.TryRemove(kvp.Key, out _);
                }
            }

            foreach (var kvp in _hubChildPeers)
            {
                if ((now - kvp.Value.LastSeenUtc) > PeerTimeout)
                {
                    _hubChildPeers.TryRemove(kvp.Key, out _);
                }
            }

            if (changed)
                PeersChanged?.Invoke();
        }
    }

    private static List<IPEndPoint> GetDirectedBroadcastEndPoints(int port)
    {
        var endpoints = new List<IPEndPoint>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var props = ni.GetIPProperties();
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address))
                        continue;

                    var mask = ua.IPv4Mask;
                    if (mask is null || mask.Equals(IPAddress.Any))
                        continue;

                    var ipBytes = ua.Address.GetAddressBytes();
                    var maskBytes = mask.GetAddressBytes();
                    var broadcastBytes = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        broadcastBytes[i] = (byte)(ipBytes[i] | (byte)~maskBytes[i]);
                    }

                    endpoints.Add(new IPEndPoint(new IPAddress(broadcastBytes), port));
                }
            }
        }
        catch
        {
        }

        if (endpoints.Count == 0)
        {
            endpoints.Add(new IPEndPoint(IPAddress.Broadcast, port));
        }

        return endpoints
            .GroupBy(ep => ep.Address.ToString())
            .Select(g => g.First())
            .ToList();
    }

    private static void DisableUdpConnReset(Socket socket)
    {
        const int SIO_UDP_CONNRESET = -1744830452;
        try
        {
            socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null);
        }
        catch
        {
        }
    }

    private void SendByeBestEffort()
    {
        if (_udpClient is null || _localDeviceId == Guid.Empty)
            return;

        try
        {
            var bye = Encoding.UTF8.GetBytes($"BYE|{_localDeviceId}");
            foreach (var ep in GetDirectedBroadcastEndPoints(DiscoveryPort))
            {
                try { _udpClient.Send(bye, bye.Length, ep); } catch { }
            }

            if (!string.IsNullOrWhiteSpace(_hubIpAddress) && IPAddress.TryParse(_hubIpAddress, out var hubIp))
            {
                try { _udpClient.Send(bye, bye.Length, new IPEndPoint(hubIp, DiscoveryPort)); } catch { }
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        SendByeBestEffort();

        try { _cts?.Cancel(); } catch { }
        try { _udpClient?.Close(); _udpClient?.Dispose(); } catch { }
        _cts?.Dispose();
    }
}
