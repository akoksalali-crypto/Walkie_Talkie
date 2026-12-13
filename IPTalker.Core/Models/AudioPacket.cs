using System.Buffers.Binary;

namespace IPTalker.Models;

public enum AudioPacketType : byte
{
    Audio = 1,
    TalkStart = 2,
    TalkEnd = 3,
    HubKeepAlive = 4,
    TextMessage = 5,
    TextAck = 6,
    FileOffer = 7,
    FileResponse = 8
}

/// <summary>
/// Binary packet format for UDP 5001 audio and control frames.
/// 41-byte header + payload (fits well within Ethernet 1472-byte UDP MTU).
/// </summary>
public sealed class AudioPacket
{
    public const byte Magic0 = 0x49; // 'I'
    public const byte Magic1 = 0x54; // 'T'
    public const byte CurrentVersion = 1;
    public const int HeaderSize = 41;

    public const byte FlagEncrypted = 0x01;
    public const byte FlagHasTargetRelay = 0x02;

    public AudioPacketType PacketType { get; init; }
    public byte Flags { get; init; }
    public Guid SenderId { get; init; }
    public Guid TargetId { get; init; }
    public uint SequenceNumber { get; init; }
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    public bool IsEncrypted => (Flags & FlagEncrypted) != 0;
    public bool HasTargetRelay => (Flags & FlagHasTargetRelay) != 0;

    public byte[] Serialize()
    {
        var payloadLen = Payload?.Length ?? 0;
        var buffer = new byte[HeaderSize + payloadLen];
        buffer[0] = Magic0;
        buffer[1] = Magic1;
        buffer[2] = CurrentVersion;
        buffer[3] = (byte)PacketType;
        buffer[4] = Flags;

        SenderId.TryWriteBytes(buffer.AsSpan(5, 16));
        TargetId.TryWriteBytes(buffer.AsSpan(21, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(37, 4), SequenceNumber);

        if (payloadLen > 0)
        {
            Buffer.BlockCopy(Payload!, 0, buffer, HeaderSize, payloadLen);
        }

        return buffer;
    }

    public static bool TryDeserialize(ReadOnlySpan<byte> data, out AudioPacket packet)
    {
        packet = default!;
        if (data.Length < HeaderSize)
            return false;

        if (data[0] != Magic0 || data[1] != Magic1 || data[2] != CurrentVersion)
            return false;

        byte rawType = data[3];
        if (rawType < (byte)AudioPacketType.Audio || rawType > (byte)AudioPacketType.FileResponse)
            return false;

        var senderId = new Guid(data.Slice(5, 16));
        var targetId = new Guid(data.Slice(21, 16));
        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(37, 4));
        var payload = data.Length > HeaderSize ? data.Slice(HeaderSize).ToArray() : Array.Empty<byte>();

        packet = new AudioPacket
        {
            PacketType = (AudioPacketType)rawType,
            Flags = data[4],
            SenderId = senderId,
            TargetId = targetId,
            SequenceNumber = seq,
            Payload = payload
        };
        return true;
    }

    /// <summary>
    /// Reads the TargetId directly from raw packet bytes without full deserialization (used by Hub relay).
    /// </summary>
    public static bool TryPeekRouting(ReadOnlySpan<byte> data, out AudioPacketType packetType, out Guid senderId, out Guid targetId)
    {
        packetType = default;
        senderId = Guid.Empty;
        targetId = Guid.Empty;

        if (data.Length < HeaderSize || data[0] != Magic0 || data[1] != Magic1 || data[2] != CurrentVersion)
            return false;

        byte rawType = data[3];
        if (rawType < (byte)AudioPacketType.Audio || rawType > (byte)AudioPacketType.FileResponse)
            return false;

        packetType = (AudioPacketType)rawType;
        senderId = new Guid(data.Slice(5, 16));
        targetId = new Guid(data.Slice(21, 16));
        return true;
    }
}
