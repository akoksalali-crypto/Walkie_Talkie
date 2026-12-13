using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Handles P2P and Hub-relayed TCP file transfers (port 5002) with UDP 5001 offer/accept signaling,
/// SHA-256 verification, and optional AES-GCM chunk encryption.
/// </summary>
public sealed class FileTransferService : IDisposable
{
    public const int FilePort = 5002;
    private const int ChunkSize = 64 * 1024;
    private const byte Magic0 = 0x49; // 'I'
    private const byte Magic1 = 0x46; // 'F'
    private const int HandshakeSize = 21;

    private enum TcpRole : byte
    {
        DirectDownload = 1,
        RelaySender = 2,
        RelayReceiver = 3
    }

    private sealed class FileOfferDto
    {
        public Guid TransferId { get; set; }
        public string SenderName { get; set; } = string.Empty;
        public string TargetLabel { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string DirectIp { get; set; } = string.Empty;
        public int TcpPort { get; set; } = FilePort;
        public bool UseRelay { get; set; }
        public string? RelayHubIp { get; set; }
    }

    private sealed class FileResponseDto
    {
        public Guid TransferId { get; set; }
        public bool Accepted { get; set; }
    }

    private sealed class OutgoingTransfer
    {
        public Guid TransferId { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public long FileSize { get; init; }
        public PeerInfo TargetPeer { get; init; } = null!;
        public bool UseRelay { get; init; }
        public string? RelayHubIp { get; init; }
        public CancellationTokenSource Cts { get; } = new();
    }

    private sealed class IncomingTransfer
    {
        public Guid TransferId { get; init; }
        public Guid SenderId { get; init; }
        public string SenderName { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public long FileSize { get; init; }
        public string Sha256 { get; init; } = string.Empty;
        public string DirectIp { get; init; } = string.Empty;
        public int TcpPort { get; init; } = FilePort;
        public bool UseRelay { get; init; }
        public string? RelayHubIp { get; init; }
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource<(TcpClient Client, NetworkStream Stream)>? LocalHubSenderTcs { get; set; }
    }

    private sealed class RelayPairSlot
    {
        public TaskCompletionSource<(TcpClient Client, NetworkStream Stream)> SenderTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<(TcpClient Client, NetworkStream Stream)> ReceiverTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> RelayDoneTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly AudioCrypto _crypto;
    private readonly IPacketTransport _audio;
    private readonly NetworkDiscoveryService _discovery;
    private readonly ChatService _chat;

    private readonly ConcurrentDictionary<Guid, OutgoingTransfer> _outgoing = new();
    private readonly ConcurrentDictionary<Guid, IncomingTransfer> _incoming = new();
    private readonly ConcurrentDictionary<Guid, RelayPairSlot> _relaySlots = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    private Guid _localDeviceId;
    private string _displayName = Environment.MachineName;
    private bool _isHubEnabled;
    private string _hubIpAddress = string.Empty;
    private bool _disposed;

    public string DownloadDirectory { get; }

    public event Action<string, string, long>? IncomingFileOfferNotification;
    public event Action<string>? TransferError;

    public FileTransferService(
        AudioCrypto crypto,
        IPacketTransport audio,
        NetworkDiscoveryService discovery,
        ChatService chat,
        string? downloadDirectory = null)
    {
        _crypto = crypto;
        _audio = audio;
        _discovery = discovery;
        _chat = chat;

        if (!string.IsNullOrWhiteSpace(downloadDirectory))
        {
            DownloadDirectory = downloadDirectory;
        }
        else
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            DownloadDirectory = Path.Combine(userProfile, "Downloads", "IPTalker");
        }
        Directory.CreateDirectory(DownloadDirectory);

        _audio.ControlPacketReceived += OnControlPacketReceived;
    }

    public void Configure(Guid localDeviceId, string displayName, bool isHubEnabled, string hubIpAddress = "")
    {
        _localDeviceId = localDeviceId;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Trim();
        _isHubEnabled = isHubEnabled;
        _hubIpAddress = hubIpAddress?.Trim() ?? string.Empty;
    }

    public void Start()
    {
        if (_cts is not null)
            return;

        try
        {
            _listener = new TcpListener(IPAddress.Any, FilePort);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
        }
        catch (Exception ex)
        {
            TransferError?.Invoke($"Dosya paylaşım portu ({FilePort}) açılamadı: {ex.Message}");
            return;
        }

        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
    }

    public async Task SendFilesAsync(IReadOnlyList<string> filePaths, IReadOnlyList<PeerInfo> targets, string targetLabel)
    {
        if (targets.Count == 0)
        {
            TransferError?.Invoke("Dosya göndermek için en az bir hedef cihaz veya grup seçin.");
            return;
        }

        var localIp = NetworkDiscoveryService.GetLocalLanIps().FirstOrDefault() ?? "127.0.0.1";

        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            var fileInfo = new FileInfo(path);
            if (fileInfo.Length <= 0)
            {
                TransferError?.Invoke($"Boş dosya gönderilemez: {fileInfo.Name}");
                continue;
            }

            string sha256;
            try
            {
                sha256 = await ComputeSha256HexAsync(path).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                TransferError?.Invoke($"Dosya okunamadı ({fileInfo.Name}): {ex.Message}");
                continue;
            }

            var safeName = SanitizeFileName(fileInfo.Name);

            foreach (var target in targets)
            {
                var transferId = Guid.NewGuid();
                bool useRelay = target.IsRelayed && !string.IsNullOrWhiteSpace(target.RelayHubIp);

                var outgoing = new OutgoingTransfer
                {
                    TransferId = transferId,
                    FilePath = path,
                    FileName = safeName,
                    FileSize = fileInfo.Length,
                    TargetPeer = target,
                    UseRelay = useRelay,
                    RelayHubIp = target.RelayHubIp
                };
                _outgoing[transferId] = outgoing;

                _chat.AddFileMessage(new ChatMessage
                {
                    MessageId = Guid.NewGuid(),
                    Kind = ChatMessageKind.FileOffer,
                    SenderId = _localDeviceId,
                    SenderName = _displayName,
                    TargetLabel = target.DisplayName,
                    IsOutgoing = true,
                    TimestampLocal = DateTime.Now,
                    TransferId = transferId,
                    FileName = safeName,
                    FileSize = fileInfo.Length,
                    Sha256 = sha256,
                    TransferState = FileTransferState.Pending,
                    StatusNote = "Alıcı onayı bekleniyor...",
                    RemotePeerId = target.DeviceId,
                    UseRelay = useRelay,
                    RelayHubIp = target.RelayHubIp,
                    DirectIp = localIp,
                    TcpPort = FilePort
                });

                var offerDto = new FileOfferDto
                {
                    TransferId = transferId,
                    SenderName = _displayName,
                    TargetLabel = targetLabel,
                    FileName = safeName,
                    FileSize = fileInfo.Length,
                    Sha256 = sha256,
                    DirectIp = localIp,
                    TcpPort = FilePort,
                    UseRelay = useRelay,
                    RelayHubIp = target.RelayHubIp
                };
                var payload = JsonSerializer.SerializeToUtf8Bytes(offerDto);
                _audio.SendControlPacket(AudioPacketType.FileOffer, payload, new[] { target });
            }
        }
    }

    public async Task AcceptFileAsync(Guid transferId)
    {
        if (!_incoming.TryGetValue(transferId, out var transfer))
            return;

        _chat.UpdateFileMessage(transferId, m =>
        {
            m.TransferState = FileTransferState.Transferring;
            m.ProgressPercent = 0;
            m.StatusNote = "Bağlanıyor...";
        });

        SendFileResponse(transfer, accepted: true);

        try
        {
            var destPath = GetUniqueDestinationPath(transfer.FileName);
            var tempPath = destPath + ".part";

            if (transfer.UseRelay && _isHubEnabled && string.Equals(transfer.RelayHubIp, "127.0.0.1", StringComparison.Ordinal))
            {
                // This PC is the Hub and the receiver: wait for remote sender to connect with RelaySender
                var tcs = new TaskCompletionSource<(TcpClient Client, NetworkStream Stream)>(TaskCreationOptions.RunContinuationsAsynchronously);
                transfer.LocalHubSenderTcs = tcs;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(transfer.Cts.Token);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

                var (client, stream) = await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                using (client)
                using (stream)
                {
                    await ReceiveToFileAsync(stream, tempPath, destPath, transfer).ConfigureAwait(false);
                }
            }
            else
            {
                string connectIp = transfer.UseRelay && !string.IsNullOrWhiteSpace(transfer.RelayHubIp)
                    ? transfer.RelayHubIp!
                    : transfer.DirectIp;
                TcpRole role = transfer.UseRelay ? TcpRole.RelayReceiver : TcpRole.DirectDownload;

                using var client = new TcpClient();
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(transfer.Cts.Token);
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                await client.ConnectAsync(connectIp, transfer.TcpPort, connectCts.Token).ConfigureAwait(false);

                using var stream = client.GetStream();
                await WriteHandshakeAsync(stream, role, transfer.TransferId, _crypto.IsEnabled, transfer.Cts.Token).ConfigureAwait(false);
                await ReceiveToFileAsync(stream, tempPath, destPath, transfer).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _chat.UpdateFileMessage(transferId, m =>
            {
                m.TransferState = FileTransferState.Cancelled;
                m.StatusNote = "İptal edildi.";
            });
        }
        catch (Exception ex)
        {
            _chat.UpdateFileMessage(transferId, m =>
            {
                m.TransferState = FileTransferState.Failed;
                m.StatusNote = $"Hata: {ex.Message}";
            });
        }
        finally
        {
            _incoming.TryRemove(transferId, out _);
        }
    }

    public void RejectFile(Guid transferId)
    {
        if (!_incoming.TryRemove(transferId, out var transfer))
            return;

        SendFileResponse(transfer, accepted: false);
        transfer.Cts.Cancel();
        _chat.UpdateFileMessage(transferId, m =>
        {
            m.TransferState = FileTransferState.Rejected;
            m.StatusNote = "Reddedildi.";
        });
    }

    public void CancelTransfer(Guid transferId)
    {
        if (_incoming.TryRemove(transferId, out var inc))
        {
            inc.Cts.Cancel();
        }
        if (_outgoing.TryRemove(transferId, out var outg))
        {
            outg.Cts.Cancel();
        }

        _chat.UpdateFileMessage(transferId, m =>
        {
            m.TransferState = FileTransferState.Cancelled;
            m.StatusNote = "İptal edildi.";
        });
    }

    private void SendFileResponse(IncomingTransfer transfer, bool accepted)
    {
        var dto = new FileResponseDto
        {
            TransferId = transfer.TransferId,
            Accepted = accepted
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(dto);

        if (_discovery.TryGetPeer(transfer.SenderId, out var peer) && peer is not null)
        {
            _audio.SendControlPacket(AudioPacketType.FileResponse, payload, new[] { peer });
        }
        else if (IPAddress.TryParse(transfer.DirectIp, out var ip))
        {
            _audio.SendControlPacketToEndPoint(
                AudioPacketType.FileResponse,
                payload,
                new IPEndPoint(ip, _audio.AudioPort),
                transfer.SenderId,
                transfer.UseRelay);
        }
    }

    private void OnControlPacketReceived(AudioPacket packet, IPEndPoint remoteEndPoint)
    {
        if (packet.PacketType == AudioPacketType.FileOffer)
        {
            HandleIncomingFileOffer(packet, remoteEndPoint);
        }
        else if (packet.PacketType == AudioPacketType.FileResponse)
        {
            HandleIncomingFileResponse(packet);
        }
    }

    private void HandleIncomingFileOffer(AudioPacket packet, IPEndPoint remoteEndPoint)
    {
        FileOfferDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<FileOfferDto>(packet.Payload);
        }
        catch
        {
            return;
        }

        if (dto is null || dto.TransferId == Guid.Empty || dto.FileSize <= 0 || string.IsNullOrWhiteSpace(dto.FileName))
            return;

        if (_incoming.ContainsKey(dto.TransferId))
            return;

        string senderName = dto.SenderName;
        bool isRelayed = dto.UseRelay;
        string? relayHubIp = dto.RelayHubIp;
        string directIp = dto.DirectIp;

        if (_discovery.TryGetPeer(packet.SenderId, out var peer) && peer is not null)
        {
            senderName = peer.DisplayName;
            isRelayed = peer.IsRelayed;
            relayHubIp = peer.RelayHubIp;
            if (!peer.IsRelayed)
                directIp = peer.IpAddress;
        }
        else if (string.IsNullOrWhiteSpace(directIp))
        {
            directIp = remoteEndPoint.Address.ToString();
        }

        var safeName = SanitizeFileName(dto.FileName);
        var transfer = new IncomingTransfer
        {
            TransferId = dto.TransferId,
            SenderId = packet.SenderId,
            SenderName = string.IsNullOrWhiteSpace(senderName) ? remoteEndPoint.Address.ToString() : senderName,
            FileName = safeName,
            FileSize = dto.FileSize,
            Sha256 = dto.Sha256,
            DirectIp = directIp,
            TcpPort = dto.TcpPort > 0 ? dto.TcpPort : FilePort,
            UseRelay = isRelayed && !string.IsNullOrWhiteSpace(relayHubIp),
            RelayHubIp = relayHubIp
        };

        if (!_incoming.TryAdd(dto.TransferId, transfer))
            return;

        _chat.AddFileMessage(new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            Kind = ChatMessageKind.FileOffer,
            SenderId = packet.SenderId,
            SenderName = transfer.SenderName,
            TargetLabel = dto.TargetLabel,
            IsOutgoing = false,
            TimestampLocal = DateTime.Now,
            TransferId = transfer.TransferId,
            FileName = safeName,
            FileSize = dto.FileSize,
            Sha256 = dto.Sha256,
            TransferState = FileTransferState.Pending,
            StatusNote = "Onayınız bekleniyor.",
            RemotePeerId = packet.SenderId,
            UseRelay = transfer.UseRelay,
            RelayHubIp = transfer.RelayHubIp,
            DirectIp = transfer.DirectIp,
            TcpPort = transfer.TcpPort
        });

        IncomingFileOfferNotification?.Invoke(transfer.SenderName, safeName, dto.FileSize);
    }

    private void HandleIncomingFileResponse(AudioPacket packet)
    {
        FileResponseDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<FileResponseDto>(packet.Payload);
        }
        catch
        {
            return;
        }

        if (dto is null || !_outgoing.TryGetValue(dto.TransferId, out var outgoing))
            return;

        if (!dto.Accepted)
        {
            _outgoing.TryRemove(dto.TransferId, out _);
            outgoing.Cts.Cancel();
            _chat.UpdateFileMessage(dto.TransferId, m =>
            {
                m.TransferState = FileTransferState.Rejected;
                m.StatusNote = "Alıcı tarafından reddedildi.";
            });
            return;
        }

        _chat.UpdateFileMessage(dto.TransferId, m =>
        {
            m.TransferState = FileTransferState.Transferring;
            m.ProgressPercent = 0;
            m.StatusNote = "Gönderiliyor...";
        });

        if (outgoing.UseRelay &&
            !string.IsNullOrWhiteSpace(outgoing.RelayHubIp) &&
            !string.Equals(outgoing.RelayHubIp, "127.0.0.1", StringComparison.Ordinal))
        {
            _ = Task.Run(() => PushViaRelayAsync(outgoing));
        }
    }

    private async Task PushViaRelayAsync(OutgoingTransfer outgoing)
    {
        try
        {
            using var client = new TcpClient();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(outgoing.Cts.Token);
            connectCts.CancelAfter(TimeSpan.FromSeconds(15));
            await client.ConnectAsync(outgoing.RelayHubIp!, FilePort, connectCts.Token).ConfigureAwait(false);

            using var stream = client.GetStream();
            await WriteHandshakeAsync(stream, TcpRole.RelaySender, outgoing.TransferId, _crypto.IsEnabled, outgoing.Cts.Token).ConfigureAwait(false);
            await SendFileStreamAsync(stream, outgoing).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _chat.UpdateFileMessage(outgoing.TransferId, m =>
            {
                m.TransferState = FileTransferState.Cancelled;
                m.StatusNote = "İptal edildi.";
            });
        }
        catch (Exception ex)
        {
            _chat.UpdateFileMessage(outgoing.TransferId, m =>
            {
                m.TransferState = FileTransferState.Failed;
                m.StatusNote = $"Aktarım hatası: {ex.Message}";
            });
        }
        finally
        {
            _outgoing.TryRemove(outgoing.TransferId, out _);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        if (_listener is null)
            return;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = Task.Run(() => HandleTcpClientAsync(client, token), token);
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
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient client, CancellationToken serverToken)
    {
        bool ownershipTransferred = false;
        NetworkStream? stream = null;
        try
        {
            stream = client.GetStream();
            var (ok, role, transferId, isEncrypted) = await ReadHandshakeAsync(stream, serverToken).ConfigureAwait(false);
            if (!ok)
                return;

            if (role == TcpRole.DirectDownload)
            {
                if (_outgoing.TryGetValue(transferId, out var outgoing))
                {
                    try
                    {
                        await SendFileStreamAsync(stream, outgoing).ConfigureAwait(false);
                    }
                    finally
                    {
                        _outgoing.TryRemove(transferId, out _);
                    }
                }
                return;
            }

            if (_isHubEnabled)
            {
                if (role == TcpRole.RelaySender && _incoming.TryGetValue(transferId, out var hubIncoming) && hubIncoming.LocalHubSenderTcs is not null)
                {
                    ownershipTransferred = true;
                    hubIncoming.LocalHubSenderTcs.TrySetResult((client, stream));
                    return;
                }

                if (role == TcpRole.RelayReceiver && _outgoing.TryGetValue(transferId, out var hubOutgoing))
                {
                    try
                    {
                        await SendFileStreamAsync(stream, hubOutgoing).ConfigureAwait(false);
                    }
                    finally
                    {
                        _outgoing.TryRemove(transferId, out _);
                    }
                    return;
                }

                await CoordinateHubRelayAsync(role, transferId, client, stream, serverToken).ConfigureAwait(false);
                ownershipTransferred = true;
            }
        }
        catch
        {
        }
        finally
        {
            if (!ownershipTransferred)
            {
                try { stream?.Dispose(); } catch { }
                try { client.Dispose(); } catch { }
            }
        }
    }

    private async Task CoordinateHubRelayAsync(
        TcpRole role,
        Guid transferId,
        TcpClient client,
        NetworkStream stream,
        CancellationToken serverToken)
    {
        IPAddress? uplinkIp = null;
        bool hasUplink = !string.IsNullOrWhiteSpace(_hubIpAddress) && IPAddress.TryParse(_hubIpAddress, out uplinkIp);
        var slot = _relaySlots.GetOrAdd(transferId, _ => new RelayPairSlot());

        if (role == TcpRole.RelayReceiver)
        {
            slot.ReceiverTcs.TrySetResult((client, stream));

            if (hasUplink)
            {
                using var localWaitCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                localWaitCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                bool localSenderArrived = false;
                try
                {
                    await slot.SenderTcs.Task.WaitAsync(localWaitCts.Token).ConfigureAwait(false);
                    localSenderArrived = true;
                }
                catch (OperationCanceledException)
                {
                }

                if (!localSenderArrived && !slot.SenderTcs.Task.IsCompleted)
                {
                    _relaySlots.TryRemove(transferId, out _);
                    slot.RelayDoneTcs.TrySetResult(true);
                    await BridgeToUplinkHubAsync(role, transferId, client, stream, uplinkIp!, serverToken).ConfigureAwait(false);
                    return;
                }
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                await slot.RelayDoneTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
            return;
        }

        // Role == RelaySender coordinates the copy
        try
        {
            slot.SenderTcs.TrySetResult((client, stream));

            if (hasUplink)
            {
                using var localWaitCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                localWaitCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                bool localReceiverArrived = false;
                try
                {
                    await slot.ReceiverTcs.Task.WaitAsync(localWaitCts.Token).ConfigureAwait(false);
                    localReceiverArrived = true;
                }
                catch (OperationCanceledException)
                {
                }

                if (!localReceiverArrived && !slot.ReceiverTcs.Task.IsCompleted)
                {
                    _relaySlots.TryRemove(transferId, out _);
                    slot.RelayDoneTcs.TrySetResult(true);
                    await BridgeToUplinkHubAsync(role, transferId, client, stream, uplinkIp!, serverToken).ConfigureAwait(false);
                    return;
                }
            }

            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            waitCts.CancelAfter(TimeSpan.FromSeconds(30));

            var (_, receiverStream) = await slot.ReceiverTcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
            await stream.CopyToAsync(receiverStream, serverToken).ConfigureAwait(false);
            await receiverStream.FlushAsync(serverToken).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            slot.RelayDoneTcs.TrySetResult(true);
            _relaySlots.TryRemove(transferId, out _);

            if (slot.ReceiverTcs.Task.IsCompletedSuccessfully)
            {
                var (rc, rs) = slot.ReceiverTcs.Task.Result;
                try { rs.Dispose(); } catch { }
                try { rc.Dispose(); } catch { }
            }
            try { stream.Dispose(); } catch { }
            try { client.Dispose(); } catch { }
        }
    }

    private async Task BridgeToUplinkHubAsync(
        TcpRole role,
        Guid transferId,
        TcpClient downstreamClient,
        NetworkStream downstreamStream,
        IPAddress uplinkHubIp,
        CancellationToken serverToken)
    {
        try
        {
            using var uplinkClient = new TcpClient();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            connectCts.CancelAfter(TimeSpan.FromSeconds(15));
            await uplinkClient.ConnectAsync(uplinkHubIp, FilePort, connectCts.Token).ConfigureAwait(false);

            using var uplinkStream = uplinkClient.GetStream();
            await WriteHandshakeAsync(uplinkStream, role, transferId, _crypto.IsEnabled, serverToken).ConfigureAwait(false);

            if (role == TcpRole.RelaySender)
            {
                await downstreamStream.CopyToAsync(uplinkStream, serverToken).ConfigureAwait(false);
                await uplinkStream.FlushAsync(serverToken).ConfigureAwait(false);
            }
            else
            {
                await uplinkStream.CopyToAsync(downstreamStream, serverToken).ConfigureAwait(false);
                await downstreamStream.FlushAsync(serverToken).ConfigureAwait(false);
            }
        }
        catch
        {
        }
        finally
        {
            try { downstreamStream.Dispose(); } catch { }
            try { downstreamClient.Dispose(); } catch { }
        }
    }

    private async Task SendFileStreamAsync(NetworkStream stream, OutgoingTransfer outgoing)
    {
        var ct = outgoing.Cts.Token;
        bool encrypt = _crypto.IsEnabled;

        _chat.UpdateFileMessage(outgoing.TransferId, m =>
        {
            m.TransferState = FileTransferState.Transferring;
            m.StatusNote = "Gönderiliyor...";
        });

        await using var fs = new FileStream(outgoing.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, useAsync: true);
        var buffer = new byte[ChunkSize];
        var lenPrefix = new byte[4];
        long sentBytes = 0;
        int lastReportedPercent = -1;

        while (true)
        {
            int read = await fs.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
            if (read == 0)
                break;

            byte[] frame = encrypt
                ? _crypto.Encrypt(buffer.AsSpan(0, read))
                : buffer.AsSpan(0, read).ToArray();

            BinaryPrimitives.WriteInt32LittleEndian(lenPrefix, frame.Length);
            await stream.WriteAsync(lenPrefix, 0, 4, ct).ConfigureAwait(false);
            await stream.WriteAsync(frame, 0, frame.Length, ct).ConfigureAwait(false);

            sentBytes += read;
            int pct = outgoing.FileSize > 0 ? (int)Math.Min(100, (sentBytes * 100) / outgoing.FileSize) : 100;
            if (pct >= lastReportedPercent + 2 || pct == 100)
            {
                lastReportedPercent = pct;
                _chat.UpdateFileMessage(outgoing.TransferId, m =>
                {
                    m.ProgressPercent = pct;
                    m.StatusNote = $"Gönderiliyor... %{pct}";
                });
            }
        }

        // EOF marker (length = 0)
        BinaryPrimitives.WriteInt32LittleEndian(lenPrefix, 0);
        await stream.WriteAsync(lenPrefix, 0, 4, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        _chat.UpdateFileMessage(outgoing.TransferId, m =>
        {
            m.TransferState = FileTransferState.Completed;
            m.ProgressPercent = 100;
            m.StatusNote = "Gönderildi";
        });
    }

    private async Task ReceiveToFileAsync(NetworkStream stream, string tempPath, string destPath, IncomingTransfer transfer)
    {
        var ct = transfer.Cts.Token;
        bool expectEncrypted = _crypto.IsEnabled;
        var lenPrefix = new byte[4];
        long receivedBytes = 0;
        int lastReportedPercent = -1;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, ChunkSize, useAsync: true))
            {
                while (true)
                {
                    await ReadExactAsync(stream, lenPrefix, 4, ct).ConfigureAwait(false);
                    int chunkLen = BinaryPrimitives.ReadInt32LittleEndian(lenPrefix);
                    if (chunkLen == 0)
                        break;

                    if (chunkLen < 0 || chunkLen > ChunkSize + 256)
                        throw new InvalidDataException("Geçersiz dosya bloğu boyutu.");

                    var frame = new byte[chunkLen];
                    await ReadExactAsync(stream, frame, chunkLen, ct).ConfigureAwait(false);

                    byte[] plain;
                    if (expectEncrypted)
                    {
                        var decrypted = _crypto.Decrypt(frame);
                        if (decrypted is null)
                            throw new CryptographicException("Oda şifresi uyuşmuyor veya veri bozuk.");
                        plain = decrypted;
                    }
                    else
                    {
                        plain = frame;
                    }

                    await fs.WriteAsync(plain, 0, plain.Length, ct).ConfigureAwait(false);
                    hasher.AppendData(plain);
                    receivedBytes += plain.Length;

                    int pct = transfer.FileSize > 0 ? (int)Math.Min(100, (receivedBytes * 100) / transfer.FileSize) : 100;
                    if (pct >= lastReportedPercent + 2 || pct == 100)
                    {
                        lastReportedPercent = pct;
                        _chat.UpdateFileMessage(transfer.TransferId, m =>
                        {
                            m.ProgressPercent = pct;
                            m.StatusNote = $"İndiriliyor... %{pct}";
                        });
                    }
                }
            }

            var actualSha = Convert.ToHexString(hasher.GetHashAndReset());
            if (!string.IsNullOrEmpty(transfer.Sha256) &&
                !string.Equals(actualSha, transfer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("SHA-256 doğrulaması başarısız.");
            }

            File.Move(tempPath, destPath, overwrite: true);
            _chat.UpdateFileMessage(transfer.TransferId, m =>
            {
                m.TransferState = FileTransferState.Completed;
                m.ProgressPercent = 100;
                m.SavedFilePath = destPath;
                m.StatusNote = "İndirme tamamlandı";
            });
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static async Task WriteHandshakeAsync(NetworkStream stream, TcpRole role, Guid transferId, bool isEncrypted, CancellationToken ct)
    {
        var buf = new byte[HandshakeSize];
        buf[0] = Magic0;
        buf[1] = Magic1;
        buf[2] = (byte)role;
        transferId.TryWriteBytes(buf.AsSpan(3, 16));
        buf[19] = isEncrypted ? (byte)1 : (byte)0;
        buf[20] = 0;
        await stream.WriteAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<(bool Ok, TcpRole Role, Guid TransferId, bool IsEncrypted)> ReadHandshakeAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[HandshakeSize];
        await ReadExactAsync(stream, buf, buf.Length, ct).ConfigureAwait(false);
        if (buf[0] != Magic0 || buf[1] != Magic1)
            return (false, default, Guid.Empty, false);

        if (buf[2] < (byte)TcpRole.DirectDownload || buf[2] > (byte)TcpRole.RelayReceiver)
            return (false, default, Guid.Empty, false);

        var id = new Guid(buf.AsSpan(3, 16));
        bool enc = (buf[19] & 1) != 0;
        return (true, (TcpRole)buf[2], id, enc);
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken ct)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer, offset, count - offset, ct).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Bağlantı beklenmedik şekilde kapandı.");
            offset += read;
        }
    }

    private static async Task<string> ComputeSha256HexAsync(string filePath)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static string SanitizeFileName(string rawName)
    {
        var name = Path.GetFileName(rawName);
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return string.IsNullOrWhiteSpace(name) ? "dosya.bin" : name;
    }

    private string GetUniqueDestinationPath(string fileName)
    {
        Directory.CreateDirectory(DownloadDirectory);
        var candidate = Path.Combine(DownloadDirectory, fileName);
        if (!File.Exists(candidate))
            return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(DownloadDirectory, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
        return Path.Combine(DownloadDirectory, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _audio.ControlPacketReceived -= OnControlPacketReceived;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        foreach (var t in _outgoing.Values) t.Cts.Cancel();
        foreach (var t in _incoming.Values) t.Cts.Cancel();
        _cts?.Dispose();
    }
}
