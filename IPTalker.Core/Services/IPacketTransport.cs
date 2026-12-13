using System.Net;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Abstraction for sending and receiving UDP 5001 control/chat/signaling packets across desktop and mobile transports.
/// </summary>
public interface IPacketTransport
{
    int AudioPort { get; }

    event Action<AudioPacket, IPEndPoint>? ControlPacketReceived;

    void SendControlPacket(
        AudioPacketType packetType,
        byte[] plaintextPayload,
        IReadOnlyList<PeerInfo> targets,
        bool encryptIfEnabled = true);

    void SendControlPacketToEndPoint(
        AudioPacketType packetType,
        byte[] plaintextPayload,
        IPEndPoint endPoint,
        Guid targetId,
        bool isRelayed,
        bool encryptIfEnabled = true);
}
