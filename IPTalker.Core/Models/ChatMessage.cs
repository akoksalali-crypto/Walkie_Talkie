namespace IPTalker.Models;

public enum ChatMessageKind
{
    Text = 0,
    FileOffer = 1
}

public enum FileTransferState
{
    Pending = 0,
    Transferring = 1,
    Completed = 2,
    Rejected = 3,
    Failed = 4,
    Cancelled = 5
}

/// <summary>
/// Represents a text message or file transfer card displayed in the Messages feed.
/// </summary>
public sealed class ChatMessage
{
    public Guid MessageId { get; set; } = Guid.NewGuid();
    public ChatMessageKind Kind { get; set; } = ChatMessageKind.Text;
    public Guid SenderId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string TargetLabel { get; set; } = string.Empty;
    public bool IsOutgoing { get; set; }
    public DateTime TimestampLocal { get; set; } = DateTime.Now;
    public string Text { get; set; } = string.Empty;
    public bool IsVoiceTranscript { get; set; }

    // File transfer fields
    public Guid TransferId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public FileTransferState TransferState { get; set; } = FileTransferState.Pending;
    public int ProgressPercent { get; set; }
    public string? SavedFilePath { get; set; }
    public string? StatusNote { get; set; }
    public Guid RemotePeerId { get; set; }
    public bool UseRelay { get; set; }
    public string? RelayHubIp { get; set; }
    public string? DirectIp { get; set; }
    public int TcpPort { get; set; } = 5002;

    public ChatMessage Clone() => new()
    {
        MessageId = MessageId,
        Kind = Kind,
        SenderId = SenderId,
        SenderName = SenderName,
        TargetLabel = TargetLabel,
        IsOutgoing = IsOutgoing,
        TimestampLocal = TimestampLocal,
        Text = Text,
        IsVoiceTranscript = IsVoiceTranscript,
        TransferId = TransferId,
        FileName = FileName,
        FileSize = FileSize,
        Sha256 = Sha256,
        TransferState = TransferState,
        ProgressPercent = ProgressPercent,
        SavedFilePath = SavedFilePath,
        StatusNote = StatusNote,
        RemotePeerId = RemotePeerId,
        UseRelay = UseRelay,
        RelayHubIp = RelayHubIp,
        DirectIp = DirectIp,
        TcpPort = TcpPort
    };
}
