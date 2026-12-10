package com.iptalker.android.service

import android.content.Context
import android.os.Build
import com.iptalker.android.model.AppSettings
import java.util.UUID

class SettingsStore(context: Context) {
    private val prefs = context.getSharedPreferences("iptalker_settings", Context.MODE_PRIVATE)

    fun load(): AppSettings {
        val rawId = prefs.getString("device_id", null)
        val deviceId = try {
            if (rawId != null) UUID.fromString(rawId) else null
        } catch (_: Exception) {
            null
        } ?: UUID.randomUUID().also {
            prefs.edit().putString("device_id", it.toString()).apply()
        }

        val defaultName = Build.MODEL?.replace('|', ' ')?.trim()?.ifEmpty { "Android" } ?: "Android"
        return AppSettings(
            deviceId = deviceId,
            displayName = prefs.getString("display_name", defaultName) ?: defaultName,
            hubIpAddress = prefs.getString("hub_ip", "") ?: "",
            roomSecret = prefs.getString("room_secret", "") ?: "",
            rogerBeepEnabled = prefs.getBoolean("roger_beep", true),
            noiseGateEnabled = prefs.getBoolean("noise_gate", false),
            doNotDisturb = prefs.getBoolean("dnd", false),
            outputVolume = prefs.getFloat("output_volume", 1.0f).coerceIn(0f, 1.5f),
            volumeKeyPtt = prefs.getBoolean("volume_key_ptt", true)
        )
    }

    fun save(settings: AppSettings) {
        prefs.edit()
            .putString("device_id", settings.deviceId.toString())
            .putString("display_name", settings.displayName.replace('|', ' ').trim())
            .putString("hub_ip", settings.hubIpAddress.trim())
            .putString("room_secret", settings.roomSecret)
            .putBoolean("roger_beep", settings.rogerBeepEnabled)
            .putBoolean("noise_gate", settings.noiseGateEnabled)
            .putBoolean("dnd", settings.doNotDisturb)
            .putFloat("output_volume", settings.outputVolume)
            .putBoolean("volume_key_ptt", settings.volumeKeyPtt)
            .apply()
    }
}
