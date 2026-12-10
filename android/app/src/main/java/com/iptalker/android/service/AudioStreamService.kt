package com.iptalker.android.service

import android.annotation.SuppressLint
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.AudioTrack
import android.media.MediaRecorder
import com.iptalker.android.model.AudioPacket
import com.iptalker.android.model.AudioPacketType
import com.iptalker.android.model.PeerInfo
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.PI
import kotlin.math.sin
import kotlin.math.sqrt

data class IncomingMessageBanner(
    val id: String,
    val senderName: String,
    val text: String,
    val isFile: Boolean = false,
    val receivedAtMs: Long = System.currentTimeMillis()
)

/**
 * Low-latency UDP 5001 walkie-talkie audio engine (16 kHz / 16-bit PCM / Mono / 40 ms frames).
 * Wire-compatible with Windows IPTalker (including AES-GCM and Hub/Tailscale relay).
 */
class AudioStreamService(
    private val crypto: AudioCrypto,
    private val discovery: NetworkDiscoveryService
) {
    private val seqGen = AtomicLong(0L)
    private val activeSpeakersMap = ConcurrentHashMap<UUID, Long>()
    private val seenMessageIds = ConcurrentHashMap<String, Long>()

    private val _isTransmitting = MutableStateFlow(false)
    val isTransmitting: StateFlow<Boolean> = _isTransmitting.asStateFlow()

    private val _activeSpeakerNames = MutableStateFlow<List<String>>(emptyList())
    val activeSpeakerNames: StateFlow<List<String>> = _activeSpeakerNames.asStateFlow()

    private val _vuLevel = MutableStateFlow(0f)
    val vuLevel: StateFlow<Float> = _vuLevel.asStateFlow()

    private val _audioError = MutableStateFlow<String?>(null)
    val audioError: StateFlow<String?> = _audioError.asStateFlow()

    private val _lastIncomingMessage = MutableStateFlow<IncomingMessageBanner?>(null)
    val lastIncomingMessage: StateFlow<IncomingMessageBanner?> = _lastIncomingMessage.asStateFlow()

    private val _wakeUpEvents = MutableSharedFlow<String>(extraBufferCapacity = 8)
    val wakeUpEvents: SharedFlow<String> = _wakeUpEvents.asSharedFlow()

    fun clearIncomingMessage() {
        _lastIncomingMessage.value = null
    }

    private var scope: CoroutineScope? = null
    private var socket: DatagramSocket? = null
    private var audioTrack: AudioTrack? = null
    private var txJob: Job? = null

    @Volatile private var localDeviceId: UUID = UUID.randomUUID()
    @Volatile private var hubIpAddress: String = ""
    @Volatile private var rogerBeepEnabled: Boolean = true
    @Volatile private var noiseGateEnabled: Boolean = false
    @Volatile private var doNotDisturb: Boolean = false
    @Volatile private var outputVolume: Float = 1.0f
    @Volatile private var currentTargets: List<PeerInfo> = emptyList()

    fun configure(
        deviceId: UUID,
        hubIp: String,
        rogerBeep: Boolean,
        noiseGate: Boolean,
        dnd: Boolean,
        volume: Float
    ) {
        localDeviceId = deviceId
        hubIpAddress = hubIp.trim()
        rogerBeepEnabled = rogerBeep
        noiseGateEnabled = noiseGate
        doNotDisturb = dnd
        outputVolume = volume.coerceIn(0f, 1.5f)
    }

    fun start() {
        if (scope != null) return
        val newScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        scope = newScope

        try {
            val s = DatagramSocket(null).apply {
                reuseAddress = true
                bind(InetSocketAddress(AUDIO_PORT))
            }
            socket = s
            _audioError.value = null
        } catch (ex: Exception) {
            _audioError.value = "Ses portu ($AUDIO_PORT) açılamadı: ${ex.message}"
            return
        }

        initAudioTrack()

        newScope.launch { receiveLoop() }
        newScope.launch { keepAliveLoop() }
        newScope.launch { speakerCleanupLoop() }
    }

    fun stop() {
        stopTransmit()
        scope?.cancel()
        scope = null
        try { socket?.close() } catch (_: Exception) {}
        socket = null
        releaseAudioTrack()
    }

    @SuppressLint("MissingPermission")
    fun startTransmit(targets: List<PeerInfo>) {
        if (_isTransmitting.value) return
        if (targets.isEmpty()) return

        currentTargets = targets
        _isTransmitting.value = true

        if (rogerBeepEnabled) {
            playToneAsync(freqHz = 1150.0, durationMs = 55)
        }

        val currentScope = scope ?: return
        txJob = currentScope.launch {
            sendControlPacket(AudioPacketType.TalkStart, targets)

            val minBuf = AudioRecord.getMinBufferSize(
                SAMPLE_RATE,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT
            ).coerceAtLeast(FRAME_BYTES * 2)

            val recorder = try {
                AudioRecord(
                    MediaRecorder.AudioSource.VOICE_COMMUNICATION,
                    SAMPLE_RATE,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT,
                    minBuf
                )
            } catch (ex: Exception) {
                _audioError.value = "Mikrofon açılamadı: ${ex.message}"
                _isTransmitting.value = false
                return@launch
            }

            if (recorder.state != AudioRecord.STATE_INITIALIZED) {
                recorder.release()
                _audioError.value = "Mikrofon başlatılamadı (izinleri kontrol edin)."
                _isTransmitting.value = false
                return@launch
            }

            val pcmBuffer = ByteArray(FRAME_BYTES)
            try {
                recorder.startRecording()
                while (isActive && _isTransmitting.value) {
                    var offset = 0
                    while (offset < FRAME_BYTES && isActive && _isTransmitting.value) {
                        val read = recorder.read(pcmBuffer, offset, FRAME_BYTES - offset)
                        if (read <= 0) break
                        offset += read
                    }
                    if (offset < FRAME_BYTES) continue

                    val rms = computeRms(pcmBuffer)
                    _vuLevel.value = (rms * 4.5f).coerceIn(0f, 1f)

                    if (noiseGateEnabled && rms < NOISE_GATE_THRESHOLD) {
                        continue
                    }

                    var baseFlags: Byte = 0
                    val payload = if (crypto.isEnabled) {
                        baseFlags = AudioPacket.FLAG_ENCRYPTED
                        crypto.encrypt(pcmBuffer)
                    } else {
                        pcmBuffer.copyOf()
                    }

                    val seq = seqGen.incrementAndGet()
                    sendPayloadToTargets(AudioPacketType.Audio, baseFlags, seq, payload, currentTargets)
                }
            } finally {
                try { recorder.stop() } catch (_: Exception) {}
                recorder.release()
                sendControlPacket(AudioPacketType.TalkEnd, currentTargets)
                _vuLevel.value = 0f
                if (rogerBeepEnabled) {
                    playToneAsync(freqHz = 880.0, durationMs = 70)
                }
            }
        }
    }

    fun stopTransmit() {
        if (!_isTransmitting.value) return
        _isTransmitting.value = false
        txJob = null
    }

    private fun initAudioTrack() {
        try {
            val minBuf = AudioTrack.getMinBufferSize(
                SAMPLE_RATE,
                AudioFormat.CHANNEL_OUT_MONO,
                AudioFormat.ENCODING_PCM_16BIT
            ).coerceAtLeast(FRAME_BYTES * 3)

            val track = AudioTrack.Builder()
                .setAudioAttributes(
                    AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_MEDIA)
                        .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                        .build()
                )
                .setAudioFormat(
                    AudioFormat.Builder()
                        .setSampleRate(SAMPLE_RATE)
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                        .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                        .build()
                )
                .setBufferSizeInBytes(minBuf)
                .setTransferMode(AudioTrack.MODE_STREAM)
                .build()

            track.play()
            audioTrack = track
        } catch (ex: Exception) {
            _audioError.value = "Hoparlör başlatılamadı: ${ex.message}"
        }
    }

    private fun releaseAudioTrack() {
        try {
            audioTrack?.stop()
            audioTrack?.release()
        } catch (_: Exception) {
        }
        audioTrack = null
    }

    private suspend fun receiveLoop() {
        val s = socket ?: return
        val buf = ByteArray(4096)
        while (scope?.isActive == true && !s.isClosed) {
            try {
                val dp = DatagramPacket(buf, buf.size)
                s.receive(dp)
                val packet = AudioPacket.tryDeserialize(dp.data, dp.length) ?: continue
                if (packet.senderId == AudioPacket.EMPTY_UUID || packet.senderId == localDeviceId) continue
                if (doNotDisturb) continue

                when (packet.packetType) {
                    AudioPacketType.TalkStart -> {
                        val wasEmpty = activeSpeakersMap.isEmpty()
                        activeSpeakersMap[packet.senderId] = System.currentTimeMillis()
                        discovery.setPeerSpeaking(packet.senderId, true)
                        emitSpeakers()
                        if (wasEmpty) {
                            _wakeUpEvents.tryEmit("TALK")
                            if (rogerBeepEnabled) {
                                playToneAsync(freqHz = 1050.0, durationMs = 45)
                            }
                        }
                    }
                    AudioPacketType.Audio -> {
                        handleIncomingAudio(packet)
                    }
                    AudioPacketType.TalkEnd -> {
                        if (activeSpeakersMap.remove(packet.senderId) != null) {
                            discovery.setPeerSpeaking(packet.senderId, false)
                            emitSpeakers()
                            if (activeSpeakersMap.isEmpty() && !_isTransmitting.value) {
                                _vuLevel.value = 0f
                            }
                            if (rogerBeepEnabled) {
                                playToneAsync(freqHz = 780.0, durationMs = 65)
                            }
                        }
                    }
                    AudioPacketType.TextMessage -> {
                        handleIncomingTextMessage(packet, dp.address)
                    }
                    AudioPacketType.FileOffer -> {
                        handleIncomingFileOffer(packet, dp.address)
                    }
                    else -> Unit
                }
            } catch (_: Exception) {
                if (s.isClosed) break
            }
        }
    }

    private fun handleIncomingAudio(packet: AudioPacket) {
        val pcm: ByteArray = if (packet.isEncrypted) {
            if (!crypto.isEnabled) return
            crypto.decrypt(packet.payload) ?: return
        } else {
            if (crypto.isEnabled) return
            packet.payload
        }
        if (pcm.isEmpty()) return

        activeSpeakersMap[packet.senderId] = System.currentTimeMillis()
        discovery.setPeerSpeaking(packet.senderId, true)
        emitSpeakers()

        val scaled = applyVolume(pcm, outputVolume)
        if (!_isTransmitting.value) {
            _vuLevel.value = (computeRms(scaled) * 4.5f).coerceIn(0f, 1f)
        }

        try {
            audioTrack?.write(scaled, 0, scaled.size)
        } catch (_: Exception) {
        }
    }

    private fun handleIncomingTextMessage(packet: AudioPacket, remoteAddress: InetAddress) {
        val rawBytes: ByteArray = if (packet.isEncrypted) {
            if (!crypto.isEnabled) return
            crypto.decrypt(packet.payload) ?: return
        } else {
            if (crypto.isEnabled) return
            packet.payload
        }

        val json = try {
            JSONObject(String(rawBytes, Charsets.UTF_8))
        } catch (_: Exception) {
            return
        }

        val msgId = json.optString("MessageId", "").trim()
        val text = json.optString("Text", "").trim()
        if (msgId.isEmpty() || text.isEmpty()) return

        // Always send TextAck back so Windows sender stops retrying
        sendTextAck(msgId, packet.senderId, remoteAddress)

        val now = System.currentTimeMillis()
        if (seenMessageIds.putIfAbsent(msgId, now) != null) return
        if (seenMessageIds.size > 200) {
            seenMessageIds.entries.removeIf { now - it.value > 600_000L }
        }

        val senderName = discovery.getPeer(packet.senderId)?.displayName
            ?: json.optString("SenderName", "").ifBlank { remoteAddress.hostAddress ?: "Bilinmeyen" }
        val isTranscript = json.optBoolean("IsVoiceTranscript", false)
        val displayText = if (isTranscript) "🎙 $text" else text

        _lastIncomingMessage.value = IncomingMessageBanner(
            id = msgId,
            senderName = senderName,
            text = displayText,
            isFile = false,
            receivedAtMs = now
        )
        _wakeUpEvents.tryEmit("TEXT:$senderName")
        playAlertChimeAsync()
    }

    private fun handleIncomingFileOffer(packet: AudioPacket, remoteAddress: InetAddress) {
        val rawBytes: ByteArray = if (packet.isEncrypted) {
            if (!crypto.isEnabled) return
            crypto.decrypt(packet.payload) ?: return
        } else {
            if (crypto.isEnabled) return
            packet.payload
        }

        val json = try {
            JSONObject(String(rawBytes, Charsets.UTF_8))
        } catch (_: Exception) {
            return
        }

        val transferId = json.optString("TransferId", "").trim()
        val fileName = json.optString("FileName", "Dosya").trim()
        if (transferId.isEmpty()) return

        val now = System.currentTimeMillis()
        if (seenMessageIds.putIfAbsent("file:$transferId", now) != null) return

        val senderName = discovery.getPeer(packet.senderId)?.displayName
            ?: json.optString("SenderName", "").ifBlank { remoteAddress.hostAddress ?: "Bilinmeyen" }

        _lastIncomingMessage.value = IncomingMessageBanner(
            id = transferId,
            senderName = senderName,
            text = "Dosya: $fileName",
            isFile = true,
            receivedAtMs = now
        )
        _wakeUpEvents.tryEmit("FILE:$senderName")
        playAlertChimeAsync()
    }

    private fun sendTextAck(messageId: String, senderId: UUID, fallbackAddress: InetAddress) {
        val s = socket ?: return
        if (s.isClosed) return

        val ackJson = """{"MessageId":"$messageId"}""".toByteArray(Charsets.UTF_8)
        var baseFlags: Byte = 0
        val payload = if (crypto.isEnabled) {
            baseFlags = AudioPacket.FLAG_ENCRYPTED
            crypto.encrypt(ackJson)
        } else {
            ackJson
        }
        val seq = seqGen.incrementAndGet()

        val peer = discovery.getPeer(senderId)
        if (peer != null) {
            sendPayloadToTargets(AudioPacketType.TextAck, baseFlags, seq, payload, listOf(peer))
        } else {
            try {
                val pkt = AudioPacket(
                    packetType = AudioPacketType.TextAck,
                    flags = baseFlags,
                    senderId = localDeviceId,
                    targetId = AudioPacket.EMPTY_UUID,
                    sequenceNumber = seq,
                    payload = payload
                ).serialize()
                s.send(DatagramPacket(pkt, pkt.size, fallbackAddress, AUDIO_PORT))
            } catch (_: Exception) {
            }
        }
    }

    private fun playAlertChimeAsync() {
        scope?.launch {
            playToneSync(freqHz = 1240.0, durationMs = 70)
            delay(45L)
            playToneSync(freqHz = 1560.0, durationMs = 90)
        }
    }

    private fun playToneSync(freqHz: Double, durationMs: Int) {
        val sampleCount = (SAMPLE_RATE * durationMs) / 1000
        val pcm = ByteArray(sampleCount * 2)
        val amp = 0.22 * outputVolume.coerceAtMost(1.0f)
        for (i in 0 until sampleCount) {
            val env = if (i < 60) i / 60.0 else if (i > sampleCount - 60) (sampleCount - i) / 60.0 else 1.0
            val sample = (sin(2.0 * PI * freqHz * i / SAMPLE_RATE) * Short.MAX_VALUE * amp * env)
                .toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
            pcm[i * 2] = (sample and 0xFF).toByte()
            pcm[i * 2 + 1] = ((sample shr 8) and 0xFF).toByte()
        }
        try {
            audioTrack?.write(pcm, 0, pcm.size)
        } catch (_: Exception) {
        }
    }

    private suspend fun keepAliveLoop() {
        while (scope?.isActive == true) {
            val hub = hubIpAddress
            val s = socket
            if (hub.isNotBlank() && s != null && !s.isClosed) {
                try {
                    val pkt = AudioPacket(
                        packetType = AudioPacketType.HubKeepAlive,
                        senderId = localDeviceId
                    ).serialize()
                    s.send(DatagramPacket(pkt, pkt.size, InetAddress.getByName(hub), AUDIO_PORT))
                } catch (_: Exception) {
                }
            }
            delay(2500L)
        }
    }

    private suspend fun speakerCleanupLoop() {
        while (scope?.isActive == true) {
            delay(400L)
            val now = System.currentTimeMillis()
            var changed = false
            val it = activeSpeakersMap.entries.iterator()
            while (it.hasNext()) {
                val entry = it.next()
                if (now - entry.value > 1500L) {
                    it.remove()
                    discovery.setPeerSpeaking(entry.key, false)
                    changed = true
                }
            }
            if (changed) {
                emitSpeakers()
                if (activeSpeakersMap.isEmpty() && !_isTransmitting.value) {
                    _vuLevel.value = 0f
                }
            }
        }
    }

    private fun sendControlPacket(type: AudioPacketType, targets: List<PeerInfo>) {
        val seq = seqGen.incrementAndGet()
        sendPayloadToTargets(type, 0, seq, ByteArray(0), targets)
    }

    private fun sendPayloadToTargets(
        type: AudioPacketType,
        baseFlags: Byte,
        seq: Long,
        payload: ByteArray,
        targets: List<PeerInfo>
    ) {
        val s = socket ?: return
        if (s.isClosed) return

        var directBytes: ByteArray? = null
        for (target in targets) {
            try {
                if (target.isRelayed && !target.relayHubIp.isNullOrBlank()) {
                    val pkt = AudioPacket(
                        packetType = type,
                        flags = (baseFlags.toInt() or AudioPacket.FLAG_HAS_TARGET_RELAY.toInt()).toByte(),
                        senderId = localDeviceId,
                        targetId = target.deviceId,
                        sequenceNumber = seq,
                        payload = payload
                    ).serialize()
                    val hubAddr = InetAddress.getByName(target.relayHubIp)
                    s.send(DatagramPacket(pkt, pkt.size, hubAddr, AUDIO_PORT))
                } else {
                    if (directBytes == null) {
                        directBytes = AudioPacket(
                            packetType = type,
                            flags = baseFlags,
                            senderId = localDeviceId,
                            targetId = AudioPacket.EMPTY_UUID,
                            sequenceNumber = seq,
                            payload = payload
                        ).serialize()
                    }
                    val addr = InetAddress.getByName(target.ipAddress)
                    s.send(DatagramPacket(directBytes, directBytes.size, addr, target.audioPort))
                }
            } catch (_: Exception) {
            }
        }
    }

    private fun emitSpeakers() {
        val names = activeSpeakersMap.keys.map { id ->
            discovery.getPeer(id)?.displayName ?: "Bilinmeyen"
        }
        _activeSpeakerNames.value = names
    }

    private fun playToneAsync(freqHz: Double, durationMs: Int) {
        scope?.launch {
            val sampleCount = (SAMPLE_RATE * durationMs) / 1000
            val pcm = ByteArray(sampleCount * 2)
            val amp = 0.16 * outputVolume.coerceAtMost(1.0f)
            for (i in 0 until sampleCount) {
                val env = if (i < 60) i / 60.0 else if (i > sampleCount - 60) (sampleCount - i) / 60.0 else 1.0
                val sample = (sin(2.0 * PI * freqHz * i / SAMPLE_RATE) * Short.MAX_VALUE * amp * env)
                    .toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
                pcm[i * 2] = (sample and 0xFF).toByte()
                pcm[i * 2 + 1] = ((sample shr 8) and 0xFF).toByte()
            }
            try {
                audioTrack?.write(pcm, 0, pcm.size)
            } catch (_: Exception) {
            }
        }
    }

    private fun applyVolume(pcm: ByteArray, volume: Float): ByteArray {
        if (volume in 0.98f..1.02f) return pcm
        val out = ByteArray(pcm.size)
        var i = 0
        while (i + 1 < pcm.size) {
            val low = pcm[i].toInt() and 0xFF
            val high = pcm[i + 1].toInt() shl 8
            val sample = (high or low).toShort().toInt()
            val scaled = (sample * volume).toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
            out[i] = (scaled and 0xFF).toByte()
            out[i + 1] = ((scaled shr 8) and 0xFF).toByte()
            i += 2
        }
        return out
    }

    private fun computeRms(pcm: ByteArray): Float {
        if (pcm.size < 2) return 0f
        var sumSq = 0.0
        val count = pcm.size / 2
        var i = 0
        while (i + 1 < pcm.size) {
            val low = pcm[i].toInt() and 0xFF
            val high = pcm[i + 1].toInt() shl 8
            val sample = (high or low).toShort() / 32768.0
            sumSq += sample * sample
            i += 2
        }
        return sqrt(sumSq / count).toFloat()
    }

    companion object {
        const val AUDIO_PORT = 5001
        const val SAMPLE_RATE = 16000
        const val FRAME_BYTES = 1280 // 40 ms @ 16 kHz, 16-bit, mono
        private const val NOISE_GATE_THRESHOLD = 0.015f
    }
}
