package com.iptalker.android.service

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.util.Base64
import com.iptalker.android.model.PeerInfo
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONArray
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/**
 * UDP 5000 LAN discovery + Hub/Tailscale peer exchange, wire-compatible with Windows IPTalker.
 */
class NetworkDiscoveryService(
    context: Context,
    private val crypto: AudioCrypto
) {
    private val appContext = context.applicationContext
    private val peersMap = ConcurrentHashMap<UUID, PeerInfo>()

    private val _peers = MutableStateFlow<List<PeerInfo>>(emptyList())
    val peers: StateFlow<List<PeerInfo>> = _peers.asStateFlow()

    private val _localIps = MutableStateFlow<List<String>>(emptyList())
    val localIps: StateFlow<List<String>> = _localIps.asStateFlow()

    private val _networkError = MutableStateFlow<String?>(null)
    val networkError: StateFlow<String?> = _networkError.asStateFlow()

    private var scope: CoroutineScope? = null
    private var socket: DatagramSocket? = null
    private var multicastLock: WifiManager.MulticastLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var receiveJob: Job? = null
    private var heartbeatJob: Job? = null
    private var cleanupJob: Job? = null

    @Volatile private var localDeviceId: UUID = UUID.randomUUID()
    @Volatile private var displayName: String = Build.MODEL ?: "Android"
    @Volatile private var hubIpAddress: String = ""
    private val machineName: String = (Build.MODEL ?: "Android").replace('|', ' ')

    fun configure(deviceId: UUID, name: String, hubIp: String) {
        localDeviceId = deviceId
        displayName = name.replace('|', ' ').trim().ifEmpty { machineName }
        hubIpAddress = hubIp.trim()
        refreshLocalIps()
    }

    fun start() {
        if (scope != null) return
        val newScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        scope = newScope

        acquireMulticastLock()
        refreshLocalIps()

        try {
            val s = DatagramSocket(null).apply {
                reuseAddress = true
                broadcast = true
                bind(InetSocketAddress(DISCOVERY_PORT))
            }
            socket = s
            _networkError.value = null
        } catch (ex: Exception) {
            _networkError.value = "Keşif portu ($DISCOVERY_PORT) açılamadı: ${ex.message}"
            return
        }

        receiveJob = newScope.launch { receiveLoop() }
        heartbeatJob = newScope.launch { heartbeatLoop() }
        cleanupJob = newScope.launch { cleanupLoop() }
    }

    fun stop() {
        sendByeBestEffort()
        scope?.cancel()
        scope = null
        try { socket?.close() } catch (_: Exception) {}
        socket = null
        releaseMulticastLock()
    }

    fun setPeerSpeaking(deviceId: UUID, speaking: Boolean) {
        val existing = peersMap[deviceId] ?: return
        if (existing.isSpeaking != speaking) {
            peersMap[deviceId] = existing.copy(isSpeaking = speaking)
            emitPeers()
        }
    }

    fun getPeer(deviceId: UUID): PeerInfo? = peersMap[deviceId]

    fun getActivePeersSnapshot(): List<PeerInfo> = _peers.value

    fun refreshLocalIps() {
        _localIps.value = getLocalIpv4Addresses()
    }

    private suspend fun receiveLoop() {
        val s = socket ?: return
        val buf = ByteArray(16384)
        while (scope?.isActive == true && !s.isClosed) {
            try {
                val packet = DatagramPacket(buf, buf.size)
                s.receive(packet)
                val msg = String(packet.data, packet.offset, packet.length, Charsets.UTF_8)
                val senderIp = packet.address.hostAddress ?: continue
                handleIncomingMessage(msg, senderIp)
            } catch (_: Exception) {
                if (s.isClosed) break
            }
        }
    }

    private fun handleIncomingMessage(message: String, remoteIp: String) {
        val parts = message.split('|')
        if (parts.size < 2) return
        val command = parts[0]
        val senderId = try {
            UUID.fromString(parts[1])
        } catch (_: Exception) {
            return
        }
        if (senderId == localDeviceId) return

        when (command) {
            "HELLO" -> handleHello(parts, senderId, remoteIp)
            "BYE" -> handleBye(senderId)
            "HUB_PEERS" -> handleHubPeers(parts, senderId, remoteIp)
        }
    }

    private fun handleHello(parts: List<String>, senderId: UUID, remoteIp: String) {
        // HELLO|<DeviceId>|<DisplayName>|<MachineName>|<AudioPort>|<RoomTag>|<IsHub:0|1>
        if (parts.size < 6) return
        val roomTag = parts[5]
        if (roomTag != crypto.roomTag) return

        val name = parts[2]
        val machine = parts[3]
        val audioPort = parts[4].toIntOrNull()?.takeIf { it > 0 } ?: AUDIO_PORT
        val isHub = parts.size >= 7 && parts[6] == "1"

        upsertPeer(
            PeerInfo(
                deviceId = senderId,
                displayName = name,
                machineName = machine,
                ipAddress = remoteIp,
                audioPort = audioPort,
                isRelayed = false,
                relayHubIp = null,
                isHub = isHub,
                lastSeenMs = System.currentTimeMillis()
            ),
            preferDirectOverRelayed = true
        )
    }

    private fun handleBye(senderId: UUID) {
        if (peersMap.remove(senderId) != null) {
            emitPeers()
        }
    }

    private fun handleHubPeers(parts: List<String>, hubId: UUID, remoteIp: String) {
        // HUB_PEERS|<HubDeviceId>|<RoomTag>|<Base64Json>
        if (parts.size < 4) return
        if (parts[2] != crypto.roomTag) return

        val jsonStr = try {
            val bytes = Base64.decode(parts[3], Base64.DEFAULT)
            String(bytes, Charsets.UTF_8)
        } catch (_: Exception) {
            return
        }

        val arr = try {
            JSONArray(jsonStr)
        } catch (_: Exception) {
            return
        }

        val effectiveHubIp = hubIpAddress.ifBlank { remoteIp }
        val now = System.currentTimeMillis()

        for (i in 0 until arr.length()) {
            val obj = arr.optJSONObject(i) ?: continue
            val idStr = obj.optString("DeviceId", "")
            val peerId = try {
                UUID.fromString(idStr)
            } catch (_: Exception) {
                continue
            }
            if (peerId == localDeviceId) continue

            val existing = peersMap[peerId]
            if (existing != null && !existing.isRelayed && (now - existing.lastSeenMs) < 4000L) {
                continue
            }

            val ip = obj.optString("IpAddress", "").ifBlank { effectiveHubIp }
            val port = obj.optInt("AudioPort", AUDIO_PORT).takeIf { it > 0 } ?: AUDIO_PORT
            val isHub = obj.optBoolean("IsHub", false) || peerId == hubId

            upsertPeer(
                PeerInfo(
                    deviceId = peerId,
                    displayName = obj.optString("DisplayName", "Cihaz"),
                    machineName = obj.optString("MachineName", ""),
                    ipAddress = ip,
                    audioPort = port,
                    isRelayed = true,
                    relayHubIp = effectiveHubIp,
                    isHub = isHub,
                    lastSeenMs = now
                ),
                preferDirectOverRelayed = false
            )
        }
    }

    private fun upsertPeer(incoming: PeerInfo, preferDirectOverRelayed: Boolean) {
        val existing = peersMap[incoming.deviceId]
        if (existing == null) {
            peersMap[incoming.deviceId] = incoming
            emitPeers()
            return
        }

        if (!preferDirectOverRelayed && !existing.isRelayed && (incoming.lastSeenMs - existing.lastSeenMs) < 4000L) {
            return
        }

        val updated = existing.copy(
            displayName = incoming.displayName,
            machineName = incoming.machineName,
            ipAddress = incoming.ipAddress,
            audioPort = incoming.audioPort,
            isRelayed = incoming.isRelayed,
            relayHubIp = incoming.relayHubIp,
            isHub = incoming.isHub,
            lastSeenMs = incoming.lastSeenMs
        )
        val visualChanged = existing.displayName != updated.displayName ||
            existing.ipAddress != updated.ipAddress ||
            existing.isRelayed != updated.isRelayed ||
            existing.relayHubIp != updated.relayHubIp ||
            existing.isHub != updated.isHub

        peersMap[incoming.deviceId] = updated
        if (visualChanged) {
            emitPeers()
        }
    }

    private suspend fun heartbeatLoop() {
        while (scope?.isActive == true) {
            sendHeartbeatOnce()
            delay(HEARTBEAT_INTERVAL_MS)
        }
    }

    private fun sendHeartbeatOnce() {
        val s = socket ?: return
        if (s.isClosed) return

        val roomTag = crypto.roomTag
        val hello = "HELLO|$localDeviceId|$displayName|$machineName|$AUDIO_PORT|$roomTag|0"
            .toByteArray(Charsets.UTF_8)

        for (bcast in getBroadcastAddresses()) {
            try {
                s.send(DatagramPacket(hello, hello.size, bcast, DISCOVERY_PORT))
            } catch (_: Exception) {
            }
        }

        val hubIp = hubIpAddress
        if (hubIp.isNotBlank()) {
            try {
                val addr = InetAddress.getByName(hubIp)
                val reg = "HUB_REGISTER|$localDeviceId|$displayName|$machineName|$AUDIO_PORT|$roomTag"
                    .toByteArray(Charsets.UTF_8)
                s.send(DatagramPacket(reg, reg.size, addr, DISCOVERY_PORT))
            } catch (_: Exception) {
            }
        }
    }

    private suspend fun cleanupLoop() {
        while (scope?.isActive == true) {
            delay(1000L)
            val now = System.currentTimeMillis()
            var changed = false
            val it = peersMap.entries.iterator()
            while (it.hasNext()) {
                val entry = it.next()
                if (now - entry.value.lastSeenMs > PEER_TIMEOUT_MS) {
                    it.remove()
                    changed = true
                }
            }
            if (changed) emitPeers()
        }
    }

    private fun sendByeBestEffort() {
        val s = socket ?: return
        if (s.isClosed) return
        val bye = "BYE|$localDeviceId".toByteArray(Charsets.UTF_8)
        for (bcast in getBroadcastAddresses()) {
            try { s.send(DatagramPacket(bye, bye.size, bcast, DISCOVERY_PORT)) } catch (_: Exception) {}
        }
        val hubIp = hubIpAddress
        if (hubIp.isNotBlank()) {
            try {
                s.send(DatagramPacket(bye, bye.size, InetAddress.getByName(hubIp), DISCOVERY_PORT))
            } catch (_: Exception) {}
        }
    }

    private fun emitPeers() {
        _peers.value = peersMap.values.sortedBy { it.displayName.lowercase() }
    }

    @Suppress("DEPRECATION")
    private fun acquireMulticastLock() {
        try {
            val wm = appContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager ?: return
            multicastLock = wm.createMulticastLock("IPTalkerDiscoveryLock").apply {
                setReferenceCounted(false)
                acquire()
            }
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "IPTalkerWifiLock").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (_: Exception) {
        }
    }

    private fun releaseMulticastLock() {
        try {
            multicastLock?.takeIf { it.isHeld }?.release()
            multicastLock = null
        } catch (_: Exception) {
        }
        try {
            wifiLock?.takeIf { it.isHeld }?.release()
            wifiLock = null
        } catch (_: Exception) {
        }
    }

    companion object {
        const val DISCOVERY_PORT = 5000
        const val AUDIO_PORT = 5001
        private const val HEARTBEAT_INTERVAL_MS = 2500L
        private const val PEER_TIMEOUT_MS = 8500L

        fun getLocalIpv4Addresses(): List<String> {
            val result = LinkedHashSet<String>()
            try {
                val interfaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
                while (interfaces.hasMoreElements()) {
                    val ni = interfaces.nextElement()
                    if (!ni.isUp || ni.isLoopback) continue
                    for (ia in ni.interfaceAddresses) {
                        val addr = ia.address
                        if (addr is Inet4Address && !addr.isLoopbackAddress) {
                            addr.hostAddress?.let { result.add(it) }
                        }
                    }
                }
            } catch (_: Exception) {
            }
            return result.toList()
        }

        private fun getBroadcastAddresses(): List<InetAddress> {
            val result = LinkedHashSet<InetAddress>()
            try {
                val interfaces = NetworkInterface.getNetworkInterfaces() ?: return listOf(InetAddress.getByName("255.255.255.255"))
                while (interfaces.hasMoreElements()) {
                    val ni = interfaces.nextElement()
                    if (!ni.isUp || ni.isLoopback || ni.isPointToPoint) continue
                    for (ia in ni.interfaceAddresses) {
                        val addr = ia.address
                        if (addr is Inet4Address && !addr.isLoopbackAddress) {
                            ia.broadcast?.let { result.add(it) }
                        }
                    }
                }
            } catch (_: Exception) {
            }
            if (result.isEmpty()) {
                try {
                    result.add(InetAddress.getByName("255.255.255.255"))
                } catch (_: Exception) {
                }
            }
            return result.toList()
        }
    }
}
