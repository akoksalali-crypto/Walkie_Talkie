using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Manages text messaging over UDP 5001 (with ACK/retry and deduplication),
/// persistent message history (messages.jsonl), and the shared Messages feed.
/// </summary>
public sealed class ChatService : IDisposable
{
    public const int MaxHistoryCount = 200;
    public const int MaxTextUtf8Bytes = 900;

    private static readonly JsonSerializerOptions JsonOptions = new();

    private readonly AudioStreamService _audio;
    private readonly NetworkDiscoveryService _discovery;
    private readonly string _historyPath;
    private readonly object _listSync = new();
    private readonly List<ChatMessage> _messages = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _seenMessageIds = new();
    private readonly ConcurrentDictionary<(Guid MsgId, Guid PeerId), byte> _pendingAcks = new();

    private Guid _localDeviceId;
    private string _displayName = Environment.MachineName;
    private bool _disposed;

    public event Action? MessagesChanged;
    public event Action<string, string>? IncomingTextNotification;

    private sealed class TextWireDto
    {
        public Guid MessageId { get; set; }
        public string SenderName { get; set; } = string.Empty;
        public string TargetLabel { get; set; } = string.Empty;
        public long TimestampUtcMs { get; set; }
        public string Text { get; set; } = string.Empty;
        public bool IsVoiceTranscript { get; set; }
    }

    private sealed class TextAckDto
    {
        public Guid MessageId { get; set; }
    }

    public ChatService(string dataDirectory, AudioStreamService audio, NetworkDiscoveryService discovery)
    {
        Directory.CreateDirectory(dataDirectory);
        _historyPath = Path.Combine(dataDirectory, "messages.jsonl");
        _audio = audio;
        _discovery = discovery;

        LoadHistory();
        _audio.ControlPacketReceived += OnControlPacketReceived;
    }

    public void Configure(Guid localDeviceId, string displayName)
    {
        _localDeviceId = localDeviceId;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Trim();
    }

    public IReadOnlyList<ChatMessage> GetMessages()
    {
        lock (_listSync)
        {
            return _messages.Select(m => m.Clone()).ToList();
        }
    }

    public (bool Ok, string? Error) SendTextMessage(
        string text,
        IReadOnlyList<PeerInfo> targets,
        string targetLabel,
        bool isVoiceTranscript = false)
    {
        var clean = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(clean))
            return (false, "Boş mesaj gönderilemez.");

        if (targets.Count == 0)
            return (false, "Mesaj göndermek için en az bir hedef cihaz veya grup seçin.");

        if (Encoding.UTF8.GetByteCount(clean) > MaxTextUtf8Bytes)
        {
            if (isVoiceTranscript)
                clean = TruncateUtf8(clean, MaxTextUtf8Bytes - 3) + "...";
            else
                return (false, $"Mesaj en fazla {MaxTextUtf8Bytes} bayt (yaklaşık 450-900 karakter) olabilir.");
        }

        var msgId = Guid.NewGuid();
        var msg = new ChatMessage
        {
            MessageId = msgId,
            Kind = ChatMessageKind.Text,
            SenderId = _localDeviceId,
            SenderName = _displayName,
            TargetLabel = targetLabel,
            IsOutgoing = true,
            TimestampLocal = DateTime.Now,
            Text = clean,
            IsVoiceTranscript = isVoiceTranscript
        };

        AppendMessageInternal(msg, persistText: true);

        var dto = new TextWireDto
        {
            MessageId = msgId,
            SenderName = _displayName,
            TargetLabel = targetLabel,
            TimestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Text = clean,
            IsVoiceTranscript = isVoiceTranscript
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(dto, JsonOptions);

        foreach (var target in targets)
        {
            _pendingAcks[(msgId, target.DeviceId)] = 1;
        }

        _audio.SendControlPacket(AudioPacketType.TextMessage, payload, targets);

        // Lightweight background retry for peers that haven't ACKed yet
        var targetsSnapshot = targets.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await Task.Delay(350).ConfigureAwait(false);
                    if (_disposed)
                        return;

                    var unacked = targetsSnapshot
                        .Where(t => _pendingAcks.ContainsKey((msgId, t.DeviceId)))
                        .ToList();

                    if (unacked.Count == 0)
                        return;

                    _audio.SendControlPacket(AudioPacketType.TextMessage, payload, unacked);
                }
            }
            catch
            {
            }
            finally
            {
                foreach (var t in targetsSnapshot)
                {
                    _pendingAcks.TryRemove((msgId, t.DeviceId), out _);
                }
            }
        });

        return (true, null);
    }

    public void AddFileMessage(ChatMessage fileMessage)
    {
        AppendMessageInternal(fileMessage, persistText: false);
    }

    public void UpdateFileMessage(Guid transferId, Action<ChatMessage> updater)
    {
        bool updated = false;
        lock (_listSync)
        {
            var existing = _messages.LastOrDefault(m => m.Kind == ChatMessageKind.FileOffer && m.TransferId == transferId);
            if (existing is not null)
            {
                updater(existing);
                updated = true;
            }
        }

        if (updated)
            MessagesChanged?.Invoke();
    }

    public void ClearHistory()
    {
        lock (_listSync)
        {
            _messages.Clear();
            try
            {
                if (File.Exists(_historyPath))
                    File.Delete(_historyPath);
            }
            catch
            {
            }
        }
        MessagesChanged?.Invoke();
    }

    private void OnControlPacketReceived(AudioPacket packet, IPEndPoint remoteEndPoint)
    {
        if (packet.PacketType == AudioPacketType.TextMessage)
        {
            HandleIncomingText(packet, remoteEndPoint);
        }
        else if (packet.PacketType == AudioPacketType.TextAck)
        {
            HandleIncomingAck(packet);
        }
    }

    private void HandleIncomingText(AudioPacket packet, IPEndPoint remoteEndPoint)
    {
        TextWireDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<TextWireDto>(packet.Payload, JsonOptions);
        }
        catch
        {
            return;
        }

        if (dto is null || dto.MessageId == Guid.Empty || string.IsNullOrWhiteSpace(dto.Text))
            return;

        // Always send ACK back (even on duplicate, in case previous ACK was lost)
        SendTextAck(dto.MessageId, packet.SenderId, remoteEndPoint);

        var now = DateTime.UtcNow;
        if (!_seenMessageIds.TryAdd(dto.MessageId, now))
            return;

        PruneSeenMessageIds(now);

        string senderName = dto.SenderName;
        if (_discovery.TryGetPeer(packet.SenderId, out var peer) && peer is not null)
            senderName = peer.DisplayName;
        if (string.IsNullOrWhiteSpace(senderName))
            senderName = remoteEndPoint.Address.ToString();

        var localTime = dto.TimestampUtcMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(dto.TimestampUtcMs).LocalDateTime
            : DateTime.Now;

        var msg = new ChatMessage
        {
            MessageId = dto.MessageId,
            Kind = ChatMessageKind.Text,
            SenderId = packet.SenderId,
            SenderName = senderName,
            TargetLabel = dto.TargetLabel,
            IsOutgoing = false,
            TimestampLocal = localTime,
            Text = dto.Text,
            IsVoiceTranscript = dto.IsVoiceTranscript
        };

        AppendMessageInternal(msg, persistText: true);
        IncomingTextNotification?.Invoke(senderName, dto.IsVoiceTranscript ? $"🎙️ {dto.Text}" : dto.Text);
    }

    private void SendTextAck(Guid messageId, Guid senderId, IPEndPoint remoteEndPoint)
    {
        var ackPayload = JsonSerializer.SerializeToUtf8Bytes(new TextAckDto { MessageId = messageId }, JsonOptions);
        if (_discovery.TryGetPeer(senderId, out var peer) && peer is not null)
        {
            _audio.SendControlPacket(AudioPacketType.TextAck, ackPayload, new[] { peer });
        }
        else
        {
            _audio.SendControlPacketToEndPoint(
                AudioPacketType.TextAck,
                ackPayload,
                new IPEndPoint(remoteEndPoint.Address, AudioStreamService.AudioPort),
                senderId,
                isRelayed: false);
        }
    }

    private void HandleIncomingAck(AudioPacket packet)
    {
        try
        {
            var ack = JsonSerializer.Deserialize<TextAckDto>(packet.Payload, JsonOptions);
            if (ack is not null && ack.MessageId != Guid.Empty)
            {
                _pendingAcks.TryRemove((ack.MessageId, packet.SenderId), out _);
            }
        }
        catch
        {
        }
    }

    private void AppendMessageInternal(ChatMessage message, bool persistText)
    {
        lock (_listSync)
        {
            _messages.Add(message);
            while (_messages.Count > MaxHistoryCount)
            {
                _messages.RemoveAt(0);
            }

            if (persistText && message.Kind == ChatMessageKind.Text)
            {
                try
                {
                    var line = JsonSerializer.Serialize(message, JsonOptions);
                    File.AppendAllText(_historyPath, line + Environment.NewLine);
                }
                catch
                {
                }
            }
        }

        MessagesChanged?.Invoke();
    }

    private void LoadHistory()
    {
        lock (_listSync)
        {
            try
            {
                if (!File.Exists(_historyPath))
                    return;

                var lines = File.ReadAllLines(_historyPath);
                var start = Math.Max(0, lines.Length - MaxHistoryCount);
                for (int i = start; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i]))
                        continue;
                    try
                    {
                        var item = JsonSerializer.Deserialize<ChatMessage>(lines[i], JsonOptions);
                        if (item is not null && item.Kind == ChatMessageKind.Text)
                            _messages.Add(item);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }
    }

    private void PruneSeenMessageIds(DateTime now)
    {
        if (_seenMessageIds.Count < 300)
            return;

        foreach (var kvp in _seenMessageIds)
        {
            if ((now - kvp.Value) > TimeSpan.FromMinutes(10))
                _seenMessageIds.TryRemove(kvp.Key, out _);
        }
    }

    private static string TruncateUtf8(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
            return value;

        int end = value.Length;
        while (end > 0 && Encoding.UTF8.GetByteCount(value.AsSpan(0, end)) > maxBytes)
        {
            end--;
        }
        return value[..end].TrimEnd();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _audio.ControlPacketReceived -= OnControlPacketReceived;
    }
}
