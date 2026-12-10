package com.iptalker.android.model

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID

enum class AudioPacketType(val code: Byte) {
    Audio(1),
    TalkStart(2),
    TalkEnd(3),
    HubKeepAlive(4),
    TextMessage(5),
    TextAck(6),
    FileOffer(7),
    FileResponse(8);

    companion object {
        fun fromCode(code: Byte): AudioPacketType? = entries.firstOrNull { it.code == code }
    }
}

/**
 * Binary packet format for UDP 5001 audio and control frames.
 * 100% wire-compatible with Windows IPTalker (41-byte header + payload, .NET Guid mixed-endian).
 */
data class AudioPacket(
    val packetType: AudioPacketType,
    val flags: Byte = 0,
    val senderId: UUID,
    val targetId: UUID = EMPTY_UUID,
    val sequenceNumber: Long = 0L,
    val payload: ByteArray = ByteArray(0)
) {
    val isEncrypted: Boolean get() = (flags.toInt() and FLAG_ENCRYPTED.toInt()) != 0
    val hasTargetRelay: Boolean get() = (flags.toInt() and FLAG_HAS_TARGET_RELAY.toInt()) != 0

    fun serialize(): ByteArray {
        val out = ByteArray(HEADER_SIZE + payload.size)
        out[0] = MAGIC_0
        out[1] = MAGIC_1
        out[2] = CURRENT_VERSION
        out[3] = packetType.code
        out[4] = flags

        writeDotNetGuid(senderId, out, 5)
        writeDotNetGuid(targetId, out, 21)

        // UInt32 little-endian at offset 37
        val seq = sequenceNumber
        out[37] = (seq and 0xFF).toByte()
        out[38] = ((seq ushr 8) and 0xFF).toByte()
        out[39] = ((seq ushr 16) and 0xFF).toByte()
        out[40] = ((seq ushr 24) and 0xFF).toByte()

        if (payload.isNotEmpty()) {
            System.arraycopy(payload, 0, out, HEADER_SIZE, payload.size)
        }
        return out
    }

    companion object {
        const val MAGIC_0: Byte = 0x49 // 'I'
        const val MAGIC_1: Byte = 0x54 // 'T'
        const val CURRENT_VERSION: Byte = 1
        const val HEADER_SIZE = 41

        const val FLAG_ENCRYPTED: Byte = 0x01
        const val FLAG_HAS_TARGET_RELAY: Byte = 0x02

        val EMPTY_UUID: UUID = UUID(0L, 0L)

        fun tryDeserialize(data: ByteArray, length: Int = data.size): AudioPacket? {
            if (length < HEADER_SIZE) return null
            if (data[0] != MAGIC_0 || data[1] != MAGIC_1 || data[2] != CURRENT_VERSION) return null

            val type = AudioPacketType.fromCode(data[3]) ?: return null
            val flags = data[4]
            val senderId = readDotNetGuid(data, 5)
            val targetId = readDotNetGuid(data, 21)

            val seq = (data[37].toLong() and 0xFFL) or
                ((data[38].toLong() and 0xFFL) shl 8) or
                ((data[39].toLong() and 0xFFL) shl 16) or
                ((data[40].toLong() and 0xFFL) shl 24)

            val payloadLen = length - HEADER_SIZE
            val payload = if (payloadLen > 0) data.copyOfRange(HEADER_SIZE, length) else ByteArray(0)

            return AudioPacket(
                packetType = type,
                flags = flags,
                senderId = senderId,
                targetId = targetId,
                sequenceNumber = seq,
                payload = payload
            )
        }

        /**
         * .NET Guid stores first 3 components in little-endian (4B, 2B, 2B) and last 8 bytes big-endian.
         */
        fun writeDotNetGuid(uuid: UUID, dest: ByteArray, offset: Int) {
            val bb = ByteBuffer.allocate(16).order(ByteOrder.BIG_ENDIAN)
            bb.putLong(uuid.mostSignificantBits)
            bb.putLong(uuid.leastSignificantBits)
            val b = bb.array()

            // Reverse first 4 bytes
            dest[offset + 0] = b[3]
            dest[offset + 1] = b[2]
            dest[offset + 2] = b[1]
            dest[offset + 3] = b[0]
            // Reverse next 2 bytes
            dest[offset + 4] = b[5]
            dest[offset + 5] = b[4]
            // Reverse next 2 bytes
            dest[offset + 6] = b[7]
            dest[offset + 7] = b[6]
            // Copy remaining 8 bytes as-is
            System.arraycopy(b, 8, dest, offset + 8, 8)
        }

        fun readDotNetGuid(src: ByteArray, offset: Int): UUID {
            val b = ByteArray(16)
            b[0] = src[offset + 3]
            b[1] = src[offset + 2]
            b[2] = src[offset + 1]
            b[3] = src[offset + 0]
            b[4] = src[offset + 5]
            b[5] = src[offset + 4]
            b[6] = src[offset + 7]
            b[7] = src[offset + 6]
            System.arraycopy(src, offset + 8, b, 8, 8)

            val bb = ByteBuffer.wrap(b).order(ByteOrder.BIG_ENDIAN)
            val msb = bb.long
            val lsb = bb.long
            return UUID(msb, lsb)
        }
    }
}
