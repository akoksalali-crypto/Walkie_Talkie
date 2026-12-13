using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using IPTalker.Models;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace IPTalker.Services;

/// <summary>
/// Handles low-latency 16kHz 16-bit Mono PCM capture, multi-speaker mixing playback,
/// Roger Beep synthesis, AES-GCM encryption, and Hub audio relaying on UDP 5001.
/// </summary>
public sealed class AudioStreamService : IPacketTransport, IDisposable
{
    public const int AudioPort = 5001;
    int IPacketTransport.AudioPort => AudioPort;
    public const int SampleRate = 16000;
    public const int BitsPerSample = 16;
    public const int Channels = 1;
    public const int BufferMilliseconds = 40;

    private static readonly WaveFormat PcmFormat = new(SampleRate, BitsPerSample, Channels);
    private static readonly WaveFormat MixerFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    private readonly AudioCrypto _crypto;
    private readonly NetworkDiscoveryService _discovery;
    private readonly ConcurrentDictionary<Guid, SenderChannel> _senderChannels = new();
    private readonly ConcurrentDictionary<Guid, IPEndPoint> _hubRemoteAudioEndPoints = new();
    private readonly object _txSync = new();
    private readonly object _playbackSync = new();

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _cleanupTask;
    private Task? _keepAliveTask;

    private WaveInEvent? _waveIn;
    private WaveOutEvent? _waveOut;
    private MixingSampleProvider? _mixer;
    private VolumeSampleProvider? _volumeProvider;

    private Guid _localDeviceId;
    private int _inputDeviceIndex;
    private int _outputDeviceIndex;
    private float _outputVolume = 1.0f;
    private bool _rogerBeepEnabled = true;
    private bool _doNotDisturb;
    private bool _noiseGateEnabled;
    private float _noiseGateThreshold = 0.015f;
    private bool _isHubEnabled;
    private string _hubIpAddress = string.Empty;

    private bool _isTransmitting;
    private bool _sendLiveAudio = true;
    private IReadOnlyList<PeerInfo> _currentTargets = Array.Empty<PeerInfo>();
    private MemoryStream? _txClipBuffer;
    private IReadOnlyList<PeerInfo> _txClipTargets = Array.Empty<PeerInfo>();
    private uint _sequenceNumber;
    private bool _disposed;

    public bool CaptureTranscriptClip { get; set; }

    public bool IsTransmitting
    {
        get { lock (_txSync) return _isTransmitting; }
    }

    public event Action<float>? InputLevelChanged;
    public event Action<float>? OutputLevelChanged;
    public event Action<IReadOnlyList<Guid>>? ActiveSpeakersChanged;
    public event Action<string>? AudioError;
    public event Action<AudioPacket, IPEndPoint>? ControlPacketReceived;
    public event Action<byte[], IReadOnlyList<PeerInfo>>? TransmissionClipCaptured;

    private sealed class SenderChannel
    {
        public Guid SenderId { get; init; }
        public BufferedWaveProvider Buffer { get; init; } = null!;
        public ISampleProvider SampleProvider { get; init; } = null!;
        public DateTime LastPacketUtc { get; set; }
    }

    public AudioStreamService(AudioCrypto crypto, NetworkDiscoveryService discovery)
    {
        _crypto = crypto;
        _discovery = discovery;
    }

    public static IReadOnlyList<string> GetInputDeviceNames()
    {
        var list = new List<string>();
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            try
            {
                list.Add(WaveInEvent.GetCapabilities(i).ProductName);
            }
            catch
            {
                list.Add($"Mikrofon {i + 1}");
            }
        }
        return list;
    }

    public static IReadOnlyList<string> GetOutputDeviceNames()
    {
        var list = new List<string>();
        for (int i = 0; i < WaveOut.DeviceCount; i++)
        {
            try
            {
                list.Add(WaveOut.GetCapabilities(i).ProductName);
            }
            catch
            {
                list.Add($"Hoparlör {i + 1}");
            }
        }
        return list;
    }

    public void Configure(
        Guid localDeviceId,
        int inputDeviceIndex,
        int outputDeviceIndex,
        float outputVolume,
        bool rogerBeepEnabled,
        bool doNotDisturb,
        bool noiseGateEnabled,
        float noiseGateThreshold,
        bool isHubEnabled,
        string hubIpAddress)
    {
        _localDeviceId = localDeviceId;
        bool outputDeviceChanged = _outputDeviceIndex != outputDeviceIndex;
        _inputDeviceIndex = inputDeviceIndex;
        _outputDeviceIndex = outputDeviceIndex;
        _outputVolume = Math.Clamp(outputVolume, 0f, 1.5f);
        _rogerBeepEnabled = rogerBeepEnabled;
        _doNotDisturb = doNotDisturb;
        _noiseGateEnabled = noiseGateEnabled;
        _noiseGateThreshold = noiseGateThreshold;
        _isHubEnabled = isHubEnabled;
        _hubIpAddress = hubIpAddress?.Trim() ?? string.Empty;

        if (!_isHubEnabled)
        {
            _hubRemoteAudioEndPoints.Clear();
        }

        if (_volumeProvider is not null)
        {
            _volumeProvider.Volume = _doNotDisturb ? 0f : _outputVolume;
        }

        if (outputDeviceChanged && _cts is not null)
        {
            ReinitializeOutput();
        }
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
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, AudioPort));
        }
        catch (Exception ex)
        {
            AudioError?.Invoke($"Ses portu ({AudioPort}) açılamadı: {ex.Message}");
            return;
        }

        InitializeOutput();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _receiveTask = Task.Run(() => ReceiveLoopAsync(token), token);
        _cleanupTask = Task.Run(() => CleanupLoopAsync(token), token);
        _keepAliveTask = Task.Run(() => HubKeepAliveLoopAsync(token), token);
    }

    private void InitializeOutput()
    {
        lock (_playbackSync)
        {
            try
            {
                _mixer = new MixingSampleProvider(MixerFormat) { ReadFully = true };
                _volumeProvider = new VolumeSampleProvider(_mixer)
                {
                    Volume = _doNotDisturb ? 0f : _outputVolume
                };

                if (WaveOut.DeviceCount > 0)
                {
                    int deviceIdx = (_outputDeviceIndex >= 0 && _outputDeviceIndex < WaveOut.DeviceCount)
                        ? _outputDeviceIndex
                        : 0;

                    _waveOut = new WaveOutEvent
                    {
                        DeviceNumber = deviceIdx,
                        DesiredLatency = 80,
                        NumberOfBuffers = 3
                    };
                    _waveOut.Init(_volumeProvider);
                    _waveOut.Play();
                }
            }
            catch (Exception ex)
            {
                AudioError?.Invoke($"Hoparlör başlatılamadı: {ex.Message}");
            }
        }
    }

    private void ReinitializeOutput()
    {
        lock (_playbackSync)
        {
            try { _waveOut?.Stop(); } catch { }
            try { _waveOut?.Dispose(); } catch { }
            _waveOut = null;
            _senderChannels.Clear();
        }
        InitializeOutput();
    }

    public bool StartTransmitting(IReadOnlyList<PeerInfo> targets, bool sendLiveAudio = true)
    {
        bool shouldSendTalkStart;
        lock (_txSync)
        {
            if (_isTransmitting)
            {
                _currentTargets = targets;
                return true;
            }

            if (targets.Count == 0)
                return false;

            if (WaveInEvent.DeviceCount == 0)
            {
                AudioError?.Invoke("Aktif mikrofon bulunamadı.");
                return false;
            }

            try
            {
                int deviceIdx = (_inputDeviceIndex >= 0 && _inputDeviceIndex < WaveInEvent.DeviceCount)
                    ? _inputDeviceIndex
                    : 0;

                _sendLiveAudio = sendLiveAudio;
                _currentTargets = targets;
                if (CaptureTranscriptClip || !sendLiveAudio)
                {
                    _txClipBuffer?.Dispose();
                    _txClipBuffer = new MemoryStream();
                    _txClipTargets = targets.ToList();
                }
                else
                {
                    _txClipBuffer?.Dispose();
                    _txClipBuffer = null;
                    _txClipTargets = Array.Empty<PeerInfo>();
                }
                _waveIn = new WaveInEvent
                {
                    DeviceNumber = deviceIdx,
                    WaveFormat = PcmFormat,
                    BufferMilliseconds = BufferMilliseconds
                };
                _waveIn.DataAvailable += OnMicDataAvailable;
                _waveIn.RecordingStopped += OnRecordingStopped;
                _waveIn.StartRecording();
                _isTransmitting = true;
                shouldSendTalkStart = _sendLiveAudio;
            }
            catch (Exception ex)
            {
                CleanupWaveIn();
                AudioError?.Invoke($"Mikrofon başlatılamadı: {ex.Message}");
                return false;
            }
        }

        if (shouldSendTalkStart)
            SendControlPacketToTargets(AudioPacketType.TalkStart);
        return true;
    }

    public void UpdateTargets(IReadOnlyList<PeerInfo> targets)
    {
        lock (_txSync)
        {
            _currentTargets = targets;
        }
    }

    public void StopTransmitting()
    {
        bool wasTransmitting;
        bool wasLiveAudio;
        byte[]? capturedPcm = null;
        IReadOnlyList<PeerInfo> capturedTargets = Array.Empty<PeerInfo>();

        lock (_txSync)
        {
            wasTransmitting = _isTransmitting;
            if (!wasTransmitting)
                return;

            wasLiveAudio = _sendLiveAudio;
            _sendLiveAudio = true;
            _isTransmitting = false;
            CleanupWaveIn();

            if (_txClipBuffer is not null)
            {
                capturedPcm = _txClipBuffer.ToArray();
                capturedTargets = _txClipTargets;
                _txClipBuffer.Dispose();
                _txClipBuffer = null;
                _txClipTargets = Array.Empty<PeerInfo>();
            }
        }

        InputLevelChanged?.Invoke(0f);
        if (wasLiveAudio)
            SendControlPacketToTargets(AudioPacketType.TalkEnd);

        if (capturedPcm is not null &&
            capturedPcm.Length >= 16000 &&
            capturedTargets.Count > 0 &&
            ComputeRms16Bit(capturedPcm) >= 0.008f)
        {
            ThreadPool.QueueUserWorkItem(_ => TransmissionClipCaptured?.Invoke(capturedPcm, capturedTargets));
        }
    }

    private void CleanupWaveIn()
    {
        if (_waveIn is null)
            return;

        try { _waveIn.DataAvailable -= OnMicDataAvailable; } catch { }
        try { _waveIn.RecordingStopped -= OnRecordingStopped; } catch { }
        try { _waveIn.StopRecording(); } catch { }
        try { _waveIn.Dispose(); } catch { }
        _waveIn = null;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            lock (_txSync)
            {
                _isTransmitting = false;
                CleanupWaveIn();
            }
            InputLevelChanged?.Invoke(0f);
            AudioError?.Invoke($"Mikrofon bağlantısı kesildi: {e.Exception.Message}");
        }
    }

    private void OnMicDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
            return;

        IReadOnlyList<PeerInfo> targets;
        bool sendLiveAudio;
        lock (_txSync)
        {
            if (!_isTransmitting || _currentTargets.Count == 0)
                return;
            targets = _currentTargets;
            sendLiveAudio = _sendLiveAudio;

            if (_txClipBuffer is not null && _txClipBuffer.Length + e.BytesRecorded <= 1_920_000)
            {
                _txClipBuffer.Write(e.Buffer, 0, e.BytesRecorded);
            }
        }

        var pcmSpan = e.Buffer.AsSpan(0, e.BytesRecorded);
        float rms = ComputeRms16Bit(pcmSpan);
        InputLevelChanged?.Invoke(Math.Min(1f, rms * 3.2f));

        if (!sendLiveAudio)
            return;

        if (_noiseGateEnabled && rms < _noiseGateThreshold)
            return;

        byte flags = 0;
        byte[] payload;
        if (_crypto.IsEnabled)
        {
            flags |= AudioPacket.FlagEncrypted;
            payload = _crypto.Encrypt(pcmSpan);
        }
        else
        {
            payload = pcmSpan.ToArray();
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
        IPEndPoint destination = endPoint;
        Guid effectiveTargetId = Guid.Empty;

        if (isRelayed)
        {
            effectiveTargetId = targetId;
            if (_isHubEnabled && _hubRemoteAudioEndPoints.TryGetValue(targetId, out var natEp))
            {
                destination = natEp;
            }
            else if (_isHubEnabled &&
                     _discovery.TryGetChildHubForPeer(targetId, out var childHubId) &&
                     _hubRemoteAudioEndPoints.TryGetValue(childHubId, out var childHubEp))
            {
                destination = childHubEp;
                flags |= AudioPacket.FlagHasTargetRelay;
            }
            else
            {
                flags |= AudioPacket.FlagHasTargetRelay;
            }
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
            _udpClient.Send(pkt, pkt.Length, destination);
        }
        catch
        {
        }
    }

    private void SendControlPacketToTargets(AudioPacketType packetType)
    {
        IReadOnlyList<PeerInfo> targets;
        lock (_txSync)
        {
            targets = _currentTargets;
        }

        if (targets.Count == 0)
            return;

        uint seq = Interlocked.Increment(ref _sequenceNumber);
        SendPayloadToTargets(packetType, 0, seq, Array.Empty<byte>(), targets);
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
                if (target.IsRelayed)
                {
                    if (_isHubEnabled && _hubRemoteAudioEndPoints.TryGetValue(target.DeviceId, out var natEp))
                    {
                        // Hub sending directly to a NAT-registered client
                        var pkt = new AudioPacket
                        {
                            PacketType = packetType,
                            Flags = baseFlags,
                            SenderId = _localDeviceId,
                            TargetId = target.DeviceId,
                            SequenceNumber = seq,
                            Payload = payload
                        }.Serialize();
                        _udpClient.Send(pkt, pkt.Length, natEp);
                    }
                    else if (_isHubEnabled &&
                             _discovery.TryGetChildHubForPeer(target.DeviceId, out var childHubId) &&
                             _hubRemoteAudioEndPoints.TryGetValue(childHubId, out var childHubEp))
                    {
                        // Parent Hub forwarding to a peer behind a Child Hub
                        var pkt = new AudioPacket
                        {
                            PacketType = packetType,
                            Flags = (byte)(baseFlags | AudioPacket.FlagHasTargetRelay),
                            SenderId = _localDeviceId,
                            TargetId = target.DeviceId,
                            SequenceNumber = seq,
                            Payload = payload
                        }.Serialize();
                        _udpClient.Send(pkt, pkt.Length, childHubEp);
                    }
                    else if (!string.IsNullOrWhiteSpace(target.RelayHubIp) &&
                             !string.Equals(target.RelayHubIp, "127.0.0.1", StringComparison.Ordinal) &&
                             IPAddress.TryParse(target.RelayHubIp, out var hubIp))
                    {
                        // Client or Child Hub sending via Uplink Hub relay
                        var pkt = new AudioPacket
                        {
                            PacketType = packetType,
                            Flags = (byte)(baseFlags | AudioPacket.FlagHasTargetRelay),
                            SenderId = _localDeviceId,
                            TargetId = target.DeviceId,
                            SequenceNumber = seq,
                            Payload = payload
                        }.Serialize();
                        _udpClient.Send(pkt, pkt.Length, new IPEndPoint(hubIp, AudioPort));
                    }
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
                // Ignore transient send failure per target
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
        if (!AudioPacket.TryPeekRouting(buffer, out var packetType, out var senderId, out var targetId))
            return;

        if (senderId == Guid.Empty || senderId == _localDeviceId)
            return;

        // Hub mode: handle keepalive and forward relayed packets
        if (_isHubEnabled)
        {
            if (packetType == AudioPacketType.HubKeepAlive)
            {
                _hubRemoteAudioEndPoints[senderId] = remoteEndPoint;
                return;
            }

            if (targetId != Guid.Empty && targetId != _localDeviceId)
            {
                ForwardRelayedPacket(buffer, targetId, remoteEndPoint);
                return;
            }
        }
        else if (packetType == AudioPacketType.HubKeepAlive)
        {
            return;
        }

        if (packetType is AudioPacketType.TextMessage or AudioPacketType.TextAck or AudioPacketType.FileOffer or AudioPacketType.FileResponse)
        {
            if (!AudioPacket.TryDeserialize(buffer, out var ctrlPacket))
                return;

            byte[]? decodedPayload;
            if (ctrlPacket.IsEncrypted)
            {
                if (!_crypto.IsEnabled)
                    return;
                decodedPayload = _crypto.Decrypt(ctrlPacket.Payload);
                if (decodedPayload is null)
                    return;
            }
            else if (_crypto.IsEnabled && ctrlPacket.PacketType != AudioPacketType.TextAck)
            {
                return;
            }
            else
            {
                decodedPayload = ctrlPacket.Payload;
            }

            var delivered = new AudioPacket
            {
                PacketType = ctrlPacket.PacketType,
                Flags = ctrlPacket.Flags,
                SenderId = ctrlPacket.SenderId,
                TargetId = ctrlPacket.TargetId,
                SequenceNumber = ctrlPacket.SequenceNumber,
                Payload = decodedPayload
            };
            ControlPacketReceived?.Invoke(delivered, remoteEndPoint);
            return;
        }

        if (_doNotDisturb)
            return;

        if (!AudioPacket.TryDeserialize(buffer, out var packet))
            return;

        switch (packet.PacketType)
        {
            case AudioPacketType.TalkStart:
                EnsureSenderChannel(packet.SenderId, playStartBeep: true);
                break;
            case AudioPacketType.TalkEnd:
                HandleTalkEnd(packet.SenderId);
                break;
            case AudioPacketType.Audio:
                HandleAudioFrame(packet);
                break;
        }
    }

    private void ForwardRelayedPacket(byte[] rawBytes, Guid targetId, IPEndPoint sourceEndPoint)
    {
        if (_udpClient is null)
            return;

        try
        {
            // 1. Direct downstream NAT/Tailscale client
            if (_hubRemoteAudioEndPoints.TryGetValue(targetId, out var remoteEp))
            {
                if (!remoteEp.Equals(sourceEndPoint))
                    _udpClient.Send(rawBytes, rawBytes.Length, remoteEp);
                return;
            }

            // 2. Direct local LAN peer
            if (_discovery.TryGetPeer(targetId, out var peer) &&
                peer is not null &&
                !peer.IsRelayed &&
                IPAddress.TryParse(peer.IpAddress, out var localIp))
            {
                var localEp = new IPEndPoint(localIp, peer.AudioPort);
                if (!localEp.Equals(sourceEndPoint))
                    _udpClient.Send(rawBytes, rawBytes.Length, localEp);
                return;
            }

            // 3. Peer behind a Child Hub (Parent Hub -> Child Hub)
            if (_discovery.TryGetChildHubForPeer(targetId, out var childHubId) &&
                _hubRemoteAudioEndPoints.TryGetValue(childHubId, out var childHubEp))
            {
                if (!childHubEp.Equals(sourceEndPoint))
                    _udpClient.Send(rawBytes, rawBytes.Length, childHubEp);
                return;
            }

            // 4. Peer across Uplink Hub (Child Hub -> Parent Hub)
            if (!string.IsNullOrWhiteSpace(_hubIpAddress) &&
                peer is not null &&
                peer.IsRelayed &&
                string.Equals(peer.RelayHubIp, _hubIpAddress, StringComparison.Ordinal) &&
                IPAddress.TryParse(_hubIpAddress, out var uplinkIp))
            {
                var uplinkEp = new IPEndPoint(uplinkIp, AudioPort);
                if (!uplinkEp.Equals(sourceEndPoint))
                    _udpClient.Send(rawBytes, rawBytes.Length, uplinkEp);
            }
        }
        catch
        {
        }
    }

    private void HandleAudioFrame(AudioPacket packet)
    {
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
            // Enforce room secret when configured
            return;
        }
        else
        {
            pcm = packet.Payload;
        }

        if (pcm.Length == 0)
            return;

        var channel = EnsureSenderChannel(packet.SenderId, playStartBeep: false);
        channel.LastPacketUtc = DateTime.UtcNow;
        channel.Buffer.AddSamples(pcm, 0, pcm.Length);

        float rms = ComputeRms16Bit(pcm);
        OutputLevelChanged?.Invoke(Math.Min(1f, rms * 3.2f));
    }

    private SenderChannel EnsureSenderChannel(Guid senderId, bool playStartBeep)
    {
        bool isNew = false;
        var channel = _senderChannels.GetOrAdd(senderId, id =>
        {
            isNew = true;
            var buffered = new BufferedWaveProvider(PcmFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(400)
            };
            var sampleProvider = new Pcm16BitToSampleProvider(buffered);
            var created = new SenderChannel
            {
                SenderId = id,
                Buffer = buffered,
                SampleProvider = sampleProvider,
                LastPacketUtc = DateTime.UtcNow
            };

            lock (_playbackSync)
            {
                _mixer?.AddMixerInput(sampleProvider);
                if (_waveOut is not null && _waveOut.PlaybackState != PlaybackState.Playing)
                {
                    try { _waveOut.Play(); } catch { }
                }
            }
            return created;
        });

        channel.LastPacketUtc = DateTime.UtcNow;

        if (isNew)
        {
            if (playStartBeep && _rogerBeepEnabled)
                PlayRogerBeep(isStart: true);
            NotifyActiveSpeakers();
        }

        return channel;
    }

    private void HandleTalkEnd(Guid senderId)
    {
        if (_senderChannels.TryRemove(senderId, out var channel))
        {
            lock (_playbackSync)
            {
                _mixer?.RemoveMixerInput(channel.SampleProvider);
            }

            if (_rogerBeepEnabled)
                PlayRogerBeep(isStart: false);

            NotifyActiveSpeakers();
            if (_senderChannels.IsEmpty)
                OutputLevelChanged?.Invoke(0f);
        }
    }

    private void PlayRogerBeep(bool isStart)
    {
        lock (_playbackSync)
        {
            if (_mixer is null || _doNotDisturb)
                return;

            var pcm = isStart
                ? GenerateDualTonePcm(880f, 45, 1175f, 55)
                : GenerateDualTonePcm(1175f, 45, 784f, 60);

            var buffer = new BufferedWaveProvider(PcmFormat)
            {
                ReadFully = false,
                DiscardOnBufferOverflow = true
            };
            buffer.AddSamples(pcm, 0, pcm.Length);
            _mixer.AddMixerInput(new Pcm16BitToSampleProvider(buffer));
        }
    }

    private static byte[] GenerateDualTonePcm(float freq1, int ms1, float freq2, int ms2)
    {
        int samples1 = (SampleRate * ms1) / 1000;
        int samples2 = (SampleRate * ms2) / 1000;
        int totalSamples = samples1 + samples2;
        var bytes = new byte[totalSamples * 2];

        const float amplitude = 0.14f;
        WriteToneSegment(bytes, 0, samples1, freq1, amplitude);
        WriteToneSegment(bytes, samples1, samples2, freq2, amplitude);
        return bytes;
    }

    private static void WriteToneSegment(byte[] bytes, int sampleOffset, int count, float freq, float amplitude)
    {
        int fadeSamples = Math.Min(64, count / 4);
        for (int i = 0; i < count; i++)
        {
            float env = 1f;
            if (i < fadeSamples)
                env = i / (float)fadeSamples;
            else if (i >= count - fadeSamples)
                env = (count - 1 - i) / (float)fadeSamples;

            double t = i / (double)SampleRate;
            short sample = (short)(Math.Sin(2.0 * Math.PI * freq * t) * amplitude * env * short.MaxValue);
            int byteIndex = (sampleOffset + i) * 2;
            bytes[byteIndex] = (byte)(sample & 0xFF);
            bytes[byteIndex + 1] = (byte)((sample >> 8) & 0xFF);
        }
    }

    private async Task CleanupLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(300, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var now = DateTime.UtcNow;
            bool removedAny = false;

            foreach (var kvp in _senderChannels)
            {
                if ((now - kvp.Value.LastPacketUtc) > TimeSpan.FromMilliseconds(1200))
                {
                    if (_senderChannels.TryRemove(kvp.Key, out var removed))
                    {
                        lock (_playbackSync)
                        {
                            _mixer?.RemoveMixerInput(removed.SampleProvider);
                        }
                        removedAny = true;
                    }
                }
            }

            if (removedAny)
            {
                if (_rogerBeepEnabled)
                    PlayRogerBeep(isStart: false);
                NotifyActiveSpeakers();
                if (_senderChannels.IsEmpty)
                    OutputLevelChanged?.Invoke(0f);
            }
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
                    await _udpClient.SendAsync(keepAlive, keepAlive.Length, new IPEndPoint(hubIp, AudioPort)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            try
            {
                await Task.Delay(2500, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void NotifyActiveSpeakers()
    {
        var ids = _senderChannels.Keys.ToList();
        _discovery.UpdateSpeakerState(ids);
        ActiveSpeakersChanged?.Invoke(ids);
    }

    private static float ComputeRms16Bit(ReadOnlySpan<byte> pcm)
    {
        int sampleCount = pcm.Length / 2;
        if (sampleCount == 0)
            return 0f;

        double sumSq = 0;
        for (int i = 0; i < sampleCount * 2; i += 2)
        {
            short sample = (short)(pcm[i] | (pcm[i + 1] << 8));
            double normalized = sample / 32768.0;
            sumSq += normalized * normalized;
        }
        return (float)Math.Sqrt(sumSq / sampleCount);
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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        StopTransmitting();
        try { _cts?.Cancel(); } catch { }
        try { _udpClient?.Close(); _udpClient?.Dispose(); } catch { }

        lock (_playbackSync)
        {
            try { _waveOut?.Stop(); } catch { }
            try { _waveOut?.Dispose(); } catch { }
            _waveOut = null;
        }

        _cts?.Dispose();
    }
}
