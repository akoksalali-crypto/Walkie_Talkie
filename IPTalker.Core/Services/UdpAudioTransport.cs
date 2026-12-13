using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Pure .NET 8 UDP 5001 transport for mobile platforms (iOS & Android),
/// implementing IPacketTransport alongside 16kHz Mono PCM audio transmission and reception.
/// </summary>
public sealed class UdpAudioTransport : IPacketTransport, IDisposable
{
    public const int DefaultAudioPort = 5001;

    private readonly AudioCrypto _crypto;
    private readonly NetworkDiscoveryService _discovery;
    private readonly ConcurrentDictionary<Guid, DateTime> _activeSpeakers = new();
    private readonly object _txSync = new();

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _cleanupTask;
    private Task? _keepAliveTask;

    private Guid _localDeviceId;
    private bool _doNotDisturb;
    private string _hubIpAddress = string.Empty;

    private bool _isTransmitting;
    private IReadOnlyList<PeerInfo> _currentTargets = Array.Empty<PeerInfo>();
    private uint _sequenceNumber;
    private bool _disposed;

    public int AudioPort => DefaultAudioPort;

    public bool IsTransmitting
    {
        get { lock (_txSync) return _isTransmitting; }
    }

    public event Action<AudioPacket, IPEndPoint>? ControlPacketReceived;
    public event Action<Guid, byte[]>? PcmAudioReceived;
    public event Action<Guid>? TalkStarted;
    public event Action<Guid>? TalkEnded;
    public event Action<IReadOnlyList<Guid>>? ActiveSpeakersChanged;
    public event Action<string>? TransportError;

    public UdpAudioTransport(AudioCrypto crypto, NetworkDiscoveryService discovery)
    {
        _crypto = crypto;
        _discovery = discovery;
    }

    public void Configure(Guid localDeviceId, bool doNotDisturb, string hubIpAddress)
    {
        _localDeviceId = localDeviceId;
        _doNotDisturb = doNotDisturb;
        _hubIpAddress = hubIpAddress?.Trim() ?? string.Empty;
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
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, DefaultAudioPort));
        }
        catch (Exception ex)
        {
            TransportError?.Invoke($"Ses portu ({DefaultAudioPort}) açılamadı: {ex.Message}");
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _receiveTask = Task.Run(() => ReceiveLoopAsync(token), token);
        _cleanupTask = Task.Run(() => CleanupLoopAsync(token), token);
        _keepAliveTask = Task.Run(() => HubKeepAliveLoopAsync(token), token);
    }

    public void StartTransmitting(IReadOnlyList<PeerInfo> targets)
    {
        if (targets.Count == 0)
            return;

        lock (_txSync)
        {
            _currentTargets = targets;
            _isTransmitting = true;
        }

        uint seq = Interlocked.Increment(ref _sequenceNumber);
        SendPayloadToTargets(AudioPacketType.TalkStart, 0, seq, Array.Empty<byte>(), targets);
    }

    public void StopTransmitting()
    {
        IReadOnlyList<PeerInfo> targets;
        lock (_txSync)
        {
            if (!_isTransmitting)
                return;
            _isTransmitting = false;
            targets = _currentTargets;
        }

        if (targets.Count > 0)
        {
            uint seq = Interlocked.Increment(ref _sequenceNumber);
            SendPayloadToTargets(AudioPacketType.TalkEnd, 0, seq, Array.Empty<byte>(), targets);
        }
    }

    public void SendPcmFrame(ReadOnlySpan<byte> pcm16Bytes)
    {
        if (pcm16Bytes.IsEmpty)
            return;

        IReadOnlyList<PeerInfo> targets;
        lock (_txSync)
        {
            if (!_isTransmitting || _currentTargets.Count == 0)
                return;
            targets = _currentTargets;
        }

        byte flags = 0;
        byte[] payload;
        if (_crypto.IsEnabled)
        {
            flags |= AudioPacket.FlagEncrypted;
            payload = _crypto.Encrypt(pcm16Bytes);
        }
        else
        {
            payload = pcm16Bytes.ToArray();
        }

        uint seq = Interlocked.Increment(ref _sequenceNumber);
        SendPayloadToTargets(AudioPacketType.Audio, flags, seq, payload, targets);
    }

    public void SendControlPacket(
        AudioPacketType packetType,
        byte[] plaintextPayload,
        IReadOnlyList<PeerInfo> targets,
        bool encryptIfEnabled = true)
    {
        if (targets.Count == 0)
            return;

        byte flags = 0;
        byte[] payload = plaintextPayload;
        if (encryptIfEnabled && _crypto.IsEnabled)
        {
            flags |= AudioPacket.FlagEncrypted;
            payload = _crypto.Encrypt(plaintextPayload);
        }

        uint seq = Interlocked.Increment(ref _sequenceNumber);
        SendPayloadToTargets(packetType, flags, seq, payload, targets);
    }

    public void SendControlPacketToEndPoint(
        AudioPacketType packetType,
        byte[] plaintextPayload,
        IPEndPoint endPoint,
        Guid targetId,
        bool isRelayed,
        bool encryptIfEnabled = true)
    {
        if (_udpClient is null || _localDeviceId == Guid.Empty)
            return;

        byte flags = 0;
        byte[] payload = plaintextPayload;
        if (encryptIfEnabled && _crypto.IsEnabled)
        {
            flags |= AudioPacket.FlagEncrypted;
            payload = _crypto.Encrypt(plaintextPayload);
        }

        uint seq = Interlocked.Increment(ref _sequenceNumber);
        Guid effectiveTargetId = Guid.Empty;
        if (isRelayed)
        {
            effectiveTargetId = targetId;
            flags |= AudioPacket.FlagHasTargetRelay;
        }

        try
        {
            var pkt = new AudioPacket
            {
                PacketType = packetType,
                Flags = flags,
                SenderId = _localDeviceId,
                TargetId = effectiveTargetId,
                SequenceNumber = seq,
                Payload = payload
            }.Serialize();
            _udpClient.Send(pkt, pkt.Length, endPoint);
        }
        catch
        {
        }
    }

    private void SendPayloadToTargets(
        AudioPacketType packetType,
        byte baseFlags,
        uint seq,
        byte[] payload,
        IReadOnlyList<PeerInfo> targets)
    {
        if (_udpClient is null || _localDeviceId == Guid.Empty)
            return;

        byte[]? directBytes = null;

        foreach (var target in targets)
        {
            try
            {
                if (target.IsRelayed && !string.IsNullOrWhiteSpace(target.RelayHubIp) && IPAddress.TryParse(target.RelayHubIp, out var hubIp))
                {
                    var pkt = new AudioPacket
                    {
                        PacketType = packetType,
                        Flags = (byte)(baseFlags | AudioPacket.FlagHasTargetRelay),
                        SenderId = _localDeviceId,
                        TargetId = target.DeviceId,
                        SequenceNumber = seq,
                        Payload = payload
                    }.Serialize();
                    _udpClient.Send(pkt, pkt.Length, new IPEndPoint(hubIp, DefaultAudioPort));
                }
                else if (IPAddress.TryParse(target.IpAddress, out var ip))
                {
                    directBytes ??= new AudioPacket
                    {
                        PacketType = packetType,
                        Flags = baseFlags,
                        SenderId = _localDeviceId,
                        TargetId = Guid.Empty,
                        SequenceNumber = seq,
                        Payload = payload
                    }.Serialize();

                    _udpClient.Send(directBytes, directBytes.Length, new IPEndPoint(ip, target.AudioPort));
                }
            }
            catch
            {
            }
        }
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
                ProcessIncomingUdp(result.Buffer, result.RemoteEndPoint);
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
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private void ProcessIncomingUdp(byte[] buffer, IPEndPoint remoteEndPoint)
    {
        if (!AudioPacket.TryDeserialize(buffer, out var packet))
            return;

        if (packet.SenderId == Guid.Empty || packet.SenderId == _localDeviceId || packet.PacketType == AudioPacketType.HubKeepAlive)
            return;

        if (packet.PacketType is AudioPacketType.TextMessage or AudioPacketType.TextAck or AudioPacketType.FileOffer or AudioPacketType.FileResponse)
        {
            byte[]? decodedPayload;
            if (packet.IsEncrypted)
            {
                if (!_crypto.IsEnabled)
                    return;
                decodedPayload = _crypto.Decrypt(packet.Payload);
                if (decodedPayload is null)
                    return;
            }
            else if (_crypto.IsEnabled && packet.PacketType != AudioPacketType.TextAck)
            {
                return;
            }
            else
            {
                decodedPayload = packet.Payload;
            }

            ControlPacketReceived?.Invoke(new AudioPacket
            {
                PacketType = packet.PacketType,
                Flags = packet.Flags,
                SenderId = packet.SenderId,
                TargetId = packet.TargetId,
                SequenceNumber = packet.SequenceNumber,
                Payload = decodedPayload
            }, remoteEndPoint);
            return;
        }

        if (_doNotDisturb)
            return;

        switch (packet.PacketType)
        {
            case AudioPacketType.TalkStart:
                MarkSpeakerActive(packet.SenderId, notifyStart: true);
                break;
            case AudioPacketType.TalkEnd:
                if (_activeSpeakers.TryRemove(packet.SenderId, out _))
                {
                    TalkEnded?.Invoke(packet.SenderId);
                    NotifySpeakers();
                }
                break;
            case AudioPacketType.Audio:
                byte[]? pcm;
                if (packet.IsEncrypted)
                {
                    if (!_crypto.IsEnabled)
                        return;
                    pcm = _crypto.Decrypt(packet.Payload);
                    if (pcm is null || pcm.Length == 0)
                        return;
                }
                else if (_crypto.IsEnabled)
                {
                    return;
                }
                else
                {
                    pcm = packet.Payload;
                }

                if (pcm.Length > 0)
                {
                    MarkSpeakerActive(packet.SenderId, notifyStart: false);
                    PcmAudioReceived?.Invoke(packet.SenderId, pcm);
                }
                break;
        }
    }

    private void MarkSpeakerActive(Guid senderId, bool notifyStart)
    {
        bool isNew = !_activeSpeakers.ContainsKey(senderId);
        _activeSpeakers[senderId] = DateTime.UtcNow;
        if (isNew)
        {
            if (notifyStart)
                TalkStarted?.Invoke(senderId);
            NotifySpeakers();
        }
    }

    private async Task CleanupLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(300, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            var now = DateTime.UtcNow;
            bool changed = false;
            foreach (var kvp in _activeSpeakers)
            {
                if ((now - kvp.Value) > TimeSpan.FromMilliseconds(1200))
                {
                    if (_activeSpeakers.TryRemove(kvp.Key, out _))
                    {
                        TalkEnded?.Invoke(kvp.Key);
                        changed = true;
                    }
                }
            }

            if (changed)
                NotifySpeakers();
        }
    }

    private async Task HubKeepAliveLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_hubIpAddress) &&
                    _udpClient is not null &&
                    _localDeviceId != Guid.Empty &&
                    IPAddress.TryParse(_hubIpAddress, out var hubIp))
                {
                    var keepAlive = new AudioPacket
                    {
                        PacketType = AudioPacketType.HubKeepAlive,
                        SenderId = _localDeviceId,
                        TargetId = Guid.Empty
                    }.Serialize();
                    await _udpClient.SendAsync(keepAlive, keepAlive.Length, new IPEndPoint(hubIp, DefaultAudioPort)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            try { await Task.Delay(2500, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void NotifySpeakers()
    {
        var ids = _activeSpeakers.Keys.ToList();
        _discovery.UpdateSpeakerState(ids);
        ActiveSpeakersChanged?.Invoke(ids);
    }

    private static void DisableUdpConnReset(Socket socket)
    {
        const int SIO_UDP_CONNRESET = -1744830452;
        try { socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopTransmitting();
        try { _cts?.Cancel(); } catch { }
        try { _udpClient?.Close(); _udpClient?.Dispose(); } catch { }
        _cts?.Dispose();
    }
}
