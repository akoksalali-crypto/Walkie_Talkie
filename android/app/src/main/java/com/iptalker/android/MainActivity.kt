package com.iptalker.android

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import com.iptalker.android.model.AppSettings
import com.iptalker.android.service.AudioCrypto
import com.iptalker.android.service.AudioStreamService
import com.iptalker.android.service.NetworkDiscoveryService
import com.iptalker.android.service.SettingsStore
import com.iptalker.android.ui.SettingsDialog
import com.iptalker.android.ui.WalkieTalkieScreen
import kotlinx.coroutines.launch
import java.util.UUID

class MainActivity : ComponentActivity() {

    private lateinit var settingsStore: SettingsStore
    private lateinit var crypto: AudioCrypto
    private lateinit var discovery: NetworkDiscoveryService
    private lateinit var audio: AudioStreamService

    private var settings by mutableStateOf<AppSettings?>(null)
    private var selectedPeerIds by mutableStateOf<Set<UUID>>(emptySet())
    private var showSettings by mutableStateOf(false)
    private var hasMicPermission by mutableStateOf(false)

    private val micPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        hasMicPermission = granted
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        enableWakeOnLockScreen()

        hasMicPermission = ContextCompat.checkSelfPermission(
            this,
            Manifest.permission.RECORD_AUDIO
        ) == PackageManager.PERMISSION_GRANTED

        settingsStore = SettingsStore(this)
        val loaded = settingsStore.load()
        settings = loaded

        crypto = AudioCrypto(loaded.roomSecret)
        discovery = NetworkDiscoveryService(this, crypto)
        audio = AudioStreamService(crypto, discovery)

        applySettings(loaded)
        discovery.start()
        audio.start()

        lifecycleScope.launch {
            audio.wakeUpEvents.collect {
                if (settings?.doNotDisturb != true) {
                    wakeUpDevice()
                }
            }
        }

        if (!hasMicPermission) {
            micPermissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
        }

        setContent {
            val currentSettings = settings ?: return@setContent
            val peers by discovery.peers.collectAsState()
            val localIps by discovery.localIps.collectAsState()
            val isTransmitting by audio.isTransmitting.collectAsState()
            val activeSpeakers by audio.activeSpeakerNames.collectAsState()
            val vuLevel by audio.vuLevel.collectAsState()
            val lastMessage by audio.lastIncomingMessage.collectAsState()
            val netErr by discovery.networkError.collectAsState()
            val audioErr by audio.audioError.collectAsState()

            WalkieTalkieScreen(
                settings = currentSettings,
                peers = peers,
                selectedPeerIds = selectedPeerIds,
                isTransmitting = isTransmitting,
                activeSpeakerNames = activeSpeakers,
                vuLevel = vuLevel,
                lastIncomingMessage = lastMessage,
                localIps = localIps,
                hasMicPermission = hasMicPermission,
                errorText = audioErr ?: netErr,
                onDismissMessage = { audio.clearIncomingMessage() },
                onTogglePeer = { id ->
                    selectedPeerIds = if (id == null) {
                        emptySet()
                    } else if (id in selectedPeerIds) {
                        selectedPeerIds - id
                    } else {
                        selectedPeerIds + id
                    }
                },
                onPttDown = { startPtt() },
                onPttUp = { audio.stopTransmit() },
                onToggleDnd = {
                    val updated = currentSettings.copy(doNotDisturb = !currentSettings.doNotDisturb)
                    updateSettings(updated)
                },
                onToggleRoger = {
                    val updated = currentSettings.copy(rogerBeepEnabled = !currentSettings.rogerBeepEnabled)
                    updateSettings(updated)
                },
                onOpenSettings = {
                    discovery.refreshLocalIps()
                    showSettings = true
                }
            )

            if (showSettings) {
                SettingsDialog(
                    current = currentSettings,
                    localIps = localIps,
                    onDismiss = { showSettings = false },
                    onSave = { updated ->
                        updateSettings(updated)
                        showSettings = false
                    }
                )
            }
        }
    }

    override fun onKeyDown(keyCode: Int, event: KeyEvent?): Boolean {
        val current = settings
        if (current?.volumeKeyPtt == true &&
            !showSettings &&
            (keyCode == KeyEvent.KEYCODE_VOLUME_DOWN || keyCode == KeyEvent.KEYCODE_VOLUME_UP)
        ) {
            if (event?.repeatCount == 0) {
                startPtt()
            }
            return true
        }
        return super.onKeyDown(keyCode, event)
    }

    override fun onKeyUp(keyCode: Int, event: KeyEvent?): Boolean {
        val current = settings
        if (current?.volumeKeyPtt == true &&
            (keyCode == KeyEvent.KEYCODE_VOLUME_DOWN || keyCode == KeyEvent.KEYCODE_VOLUME_UP)
        ) {
            audio.stopTransmit()
            return true
        }
        return super.onKeyUp(keyCode, event)
    }

    override fun onDestroy() {
        super.onDestroy()
        audio.stop()
        discovery.stop()
    }

    @Suppress("DEPRECATION")
    private fun enableWakeOnLockScreen() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O_MR1) {
            setShowWhenLocked(true)
            setTurnScreenOn(true)
        } else {
            window.addFlags(
                WindowManager.LayoutParams.FLAG_SHOW_WHEN_LOCKED or
                    WindowManager.LayoutParams.FLAG_TURN_SCREEN_ON
            )
        }
    }

    @Suppress("DEPRECATION")
    private fun wakeUpDevice() {
        try {
            val pm = getSystemService(Context.POWER_SERVICE) as? PowerManager
            if (pm != null && !pm.isInteractive) {
                val wl = pm.newWakeLock(
                    PowerManager.SCREEN_BRIGHT_WAKE_LOCK or
                        PowerManager.ACQUIRE_CAUSES_WAKEUP or
                        PowerManager.ON_AFTER_RELEASE,
                    "IPTalker:IncomingMessageWake"
                )
                wl.acquire(8000L)
            }
        } catch (_: Exception) {
        }

        try {
            val vibrator = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                (getSystemService(Context.VIBRATOR_MANAGER_SERVICE) as? VibratorManager)?.defaultVibrator
            } else {
                getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
            }
            vibrator?.vibrate(VibrationEffect.createOneShot(220L, VibrationEffect.DEFAULT_AMPLITUDE))
        } catch (_: Exception) {
        }
    }

    private fun startPtt() {
        if (!hasMicPermission) {
            micPermissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
            return
        }
        val allPeers = discovery.getActivePeersSnapshot()
        val targets = if (selectedPeerIds.isEmpty()) {
            allPeers
        } else {
            allPeers.filter { it.deviceId in selectedPeerIds }
        }
        if (targets.isNotEmpty()) {
            audio.startTransmit(targets)
        }
    }

    private fun updateSettings(updated: AppSettings) {
        settings = updated
        settingsStore.save(updated)
        applySettings(updated)
    }

    private fun applySettings(s: AppSettings) {
        crypto.updateSecret(s.roomSecret)
        discovery.configure(s.deviceId, s.displayName, s.hubIpAddress)
        audio.configure(
            deviceId = s.deviceId,
            hubIp = s.hubIpAddress,
            rogerBeep = s.rogerBeepEnabled,
            noiseGate = s.noiseGateEnabled,
            dnd = s.doNotDisturb,
            volume = s.outputVolume
        )
    }
}
