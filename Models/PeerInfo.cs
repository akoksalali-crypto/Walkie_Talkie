namespace IPTalker.Models;

/// <summary>
/// Represents an active peer discovered on the LAN or via a cross-subnet Hub.
/// </summary>
public sealed class PeerInfo
{
    public Guid DeviceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public int AudioPort { get; set; } = 5001;
    public bool IsRelayed { get; set; }
    public string? RelayHubIp { get; set; }
    public bool IsHub { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public bool IsSpeaking { get; set; }

    public PeerInfo Clone() => new()
    {
        DeviceId = DeviceId,
        DisplayName = DisplayName,
        MachineName = MachineName,
        IpAddress = IpAddress,
        AudioPort = AudioPort,
        IsRelayed = IsRelayed,
        RelayHubIp = RelayHubIp,
        IsHub = IsHub,
        LastSeenUtc = LastSeenUtc,
        IsSpeaking = IsSpeaking
    };
}
