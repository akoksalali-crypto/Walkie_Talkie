package com.iptalker.android.model

import java.util.UUID

data class PeerInfo(
    val deviceId: UUID,
    val displayName: String,
    val machineName: String,
    val ipAddress: String,
    val audioPort: Int = 5001,
    val isRelayed: Boolean = false,
    val relayHubIp: String? = null,
    val isHub: Boolean = false,
    val lastSeenMs: Long = System.currentTimeMillis(),
    val isSpeaking: Boolean = false
)

data class AppSettings(
    val deviceId: UUID,
    val displayName: String,
    val hubIpAddress: String = "",
    val roomSecret: String = "",
    val rogerBeepEnabled: Boolean = true,
    val noiseGateEnabled: Boolean = false,
    val doNotDisturb: Boolean = false,
    val outputVolume: Float = 1.0f,
    val volumeKeyPtt: Boolean = true
)
