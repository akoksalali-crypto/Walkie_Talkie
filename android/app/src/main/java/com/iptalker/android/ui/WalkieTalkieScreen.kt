package com.iptalker.android.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.VolumeOff
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.GraphicEq
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.LockOpen
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.NotificationsOff
import androidx.compose.material.icons.filled.Radio
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.iptalker.android.model.AppSettings
import com.iptalker.android.model.PeerInfo
import com.iptalker.android.service.IncomingMessageBanner
import java.util.UUID

private val BodyDark = Color(0xFF14161B)
private val ChassisTop = Color(0xFF272B34)
private val ChassisBottom = Color(0xFF1A1D24)
private val BezelMetal = Color(0xFF3A404D)
private val LcdBg = Color(0xFF132219)
private val LcdBgTx = Color(0xFF281616)
private val LcdText = Color(0xFF92F4A7)
private val LcdTextDim = Color(0xFF4F8A5E)
private val LcdTextTx = Color(0xFFFF9B9B)
private val LedRed = Color(0xFFFF3B30)
private val LedGreen = Color(0xFF22C55E)
private val LedBlue = Color(0xFF38BDF8)
private val LedOff = Color(0xFF2A2E38)
private val AmberAccent = Color(0xFFF59E0B)

@Composable
fun WalkieTalkieScreen(
    settings: AppSettings,
    peers: List<PeerInfo>,
    selectedPeerIds: Set<UUID>,
    isTransmitting: Boolean,
    activeSpeakerNames: List<String>,
    vuLevel: Float,
    lastIncomingMessage: IncomingMessageBanner?,
    localIps: List<String>,
    hasMicPermission: Boolean,
    errorText: String?,
    onDismissMessage: () -> Unit,
    onTogglePeer: (UUID?) -> Unit,
    onPttDown: () -> Unit,
    onPttUp: () -> Unit,
    onToggleDnd: () -> Unit,
    onToggleRoger: () -> Unit,
    onOpenSettings: () -> Unit
) {
    val isReceiving = activeSpeakerNames.isNotEmpty() && !settings.doNotDisturb
    val isEncrypted = settings.roomSecret.isNotBlank()
    val hasHub = settings.hubIpAddress.isNotBlank()
    val effectiveTargets = if (selectedPeerIds.isEmpty()) peers else peers.filter { it.deviceId in selectedPeerIds }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(BodyDark)
            .safeDrawingPadding()
            .padding(horizontal = 14.dp, vertical = 8.dp),
        contentAlignment = Alignment.Center
    ) {
        Column(
            modifier = Modifier.fillMaxSize(),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            // Top Antenna & Rotary Knob Silhouette
            AntennaHeaderBar(
                isTransmitting = isTransmitting,
                isReceiving = isReceiving,
                isOnline = peers.isNotEmpty() || hasHub
            )

            // Main Rugged Radio Chassis
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .shadow(18.dp, RoundedCornerShape(28.dp))
                    .clip(RoundedCornerShape(28.dp))
                    .background(
                        Brush.verticalGradient(
                            colors = listOf(ChassisTop, Color(0xFF1F232B), ChassisBottom)
                        )
                    )
                    .border(
                        width = 2.dp,
                        brush = Brush.verticalGradient(listOf(BezelMetal, Color(0xFF101217))),
                        shape = RoundedCornerShape(28.dp)
                    )
                    .padding(horizontal = 14.dp, vertical = 14.dp)
            ) {
                Column(
                    modifier = Modifier.fillMaxSize(),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.SpaceBetween
                ) {
                    // Brand & Status LEDs Row
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(
                                imageVector = Icons.Default.Radio,
                                contentDescription = null,
                                tint = AmberAccent,
                                modifier = Modifier.size(18.dp)
                            )
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = "IPTALKER",
                                color = Color(0xFFE2E8F0),
                                fontSize = 14.sp,
                                fontWeight = FontWeight.Black,
                                letterSpacing = 2.5.sp
                            )
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = "V1.2",
                                color = Color(0xFF64748B),
                                fontSize = 10.sp,
                                fontFamily = FontFamily.Monospace
                            )
                        }

                        Row(
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            StatusLed(label = "TX", active = isTransmitting, activeColor = LedRed)
                            StatusLed(label = "RX", active = isReceiving, activeColor = LedGreen)
                            StatusLed(label = "AĞ", active = peers.isNotEmpty(), activeColor = LedBlue)
                        }
                    }

                    Spacer(Modifier.height(10.dp))

                    // Backlit Digital LCD Screen
                    RadioLcdPanel(
                        settings = settings,
                        peersCount = peers.size,
                        targetLabel = when {
                            peers.isEmpty() -> "CİHAZ BEKLENİYOR"
                            selectedPeerIds.isEmpty() -> "TÜMÜ (${peers.size})"
                            else -> effectiveTargets.joinToString(", ") { it.displayName }
                                .ifBlank { "TÜMÜ (${peers.size})" }
                        },
                        isTransmitting = isTransmitting,
                        isReceiving = isReceiving,
                        activeSpeakerNames = activeSpeakerNames,
                        isEncrypted = isEncrypted,
                        hasHub = hasHub,
                        vuLevel = vuLevel,
                        lastIncomingMessage = lastIncomingMessage,
                        localIps = localIps,
                        errorText = errorText,
                        onDismissMessage = onDismissMessage
                    )

                    Spacer(Modifier.height(10.dp))

                    // Metallic Speaker Grille
                    SpeakerGrille(
                        isReceiving = isReceiving,
                        isTransmitting = isTransmitting,
                        vuLevel = vuLevel
                    )

                    Spacer(Modifier.height(10.dp))

                    // Channel / Peer Selector Strip
                    Column(modifier = Modifier.fillMaxWidth()) {
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(horizontal = 4.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(
                                text = "KANAL / HEDEF CİHAZ",
                                color = Color(0xFF94A3B8),
                                fontSize = 10.sp,
                                fontWeight = FontWeight.Bold,
                                letterSpacing = 1.2.sp
                            )
                            Text(
                                text = if (hasHub) "KÖPRÜ: ${settings.hubIpAddress}" else "YEREL AĞ (LAN)",
                                color = Color(0xFF64748B),
                                fontSize = 10.sp,
                                fontFamily = FontFamily.Monospace
                            )
                        }
                        Spacer(Modifier.height(6.dp))
                        PeerChannelStrip(
                            peers = peers,
                            selectedPeerIds = selectedPeerIds,
                            onTogglePeer = onTogglePeer
                        )
                    }

                    Spacer(Modifier.height(10.dp))

                    // Tactile Function Buttons Row
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        TactileFunctionButton(
                            modifier = Modifier.weight(1f),
                            label = if (settings.doNotDisturb) "SESSİZ ✓" else "SESSİZ",
                            icon = if (settings.doNotDisturb) Icons.AutoMirrored.Filled.VolumeOff else Icons.Default.NotificationsOff,
                            active = settings.doNotDisturb,
                            activeColor = LedRed,
                            onClick = onToggleDnd
                        )
                        TactileFunctionButton(
                            modifier = Modifier.weight(1f),
                            label = if (settings.rogerBeepEnabled) "ROGER ✓" else "ROGER",
                            icon = Icons.Default.GraphicEq,
                            active = settings.rogerBeepEnabled,
                            activeColor = AmberAccent,
                            onClick = onToggleRoger
                        )
                        TactileFunctionButton(
                            modifier = Modifier.weight(1f),
                            label = "AYARLAR",
                            icon = Icons.Default.Settings,
                            active = false,
                            activeColor = LedBlue,
                            onClick = onOpenSettings
                        )
                    }

                    Spacer(Modifier.height(12.dp))

                    // Giant Tactile Push-To-Talk (PTT) Button
                    PttHardwareButton(
                        isTransmitting = isTransmitting,
                        enabled = peers.isNotEmpty() || !hasMicPermission,
                        hasMicPermission = hasMicPermission,
                        onPressDown = onPttDown,
                        onPressUp = onPttUp
                    )

                    Spacer(Modifier.height(4.dp))

                    Text(
                        text = when {
                            !hasMicPermission -> "Konuşmak için basıp mikrofon izni verin"
                            settings.volumeKeyPtt -> "Basılı tutun veya yan SES TUŞU ile konuşun"
                            else -> "Konuşmak için PTT düğmesine basılı tutun"
                        },
                        color = Color(0xFF64748B),
                        fontSize = 11.sp
                    )
                }
            }
        }
    }
}

@Composable
private fun AntennaHeaderBar(
    isTransmitting: Boolean,
    isReceiving: Boolean,
    isOnline: Boolean
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(26.dp)
            .padding(horizontal = 24.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.Bottom
    ) {
        // Left Antenna Stub
        Box(
            modifier = Modifier
                .width(22.dp)
                .height(26.dp)
                .clip(RoundedCornerShape(topStart = 8.dp, topEnd = 8.dp))
                .background(
                    Brush.horizontalGradient(
                        listOf(Color(0xFF1F222A), Color(0xFF3E4452), Color(0xFF1A1D24))
                    )
                )
                .border(
                    1.dp,
                    if (isTransmitting) LedRed else Color(0xFF2D323E),
                    RoundedCornerShape(topStart = 8.dp, topEnd = 8.dp)
                )
        )

        // Right Dual Knobs Silhouette (Channel + Volume)
        Row(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.Bottom
        ) {
            Box(
                modifier = Modifier
                    .width(28.dp)
                    .height(18.dp)
                    .clip(RoundedCornerShape(topStart = 5.dp, topEnd = 5.dp))
                    .background(
                        Brush.horizontalGradient(
                            listOf(Color(0xFF22262F), Color(0xFF474E5E), Color(0xFF1E222A))
                        )
                    )
            )
            Box(
                modifier = Modifier
                    .width(20.dp)
                    .height(14.dp)
                    .clip(RoundedCornerShape(topStart = 4.dp, topEnd = 4.dp))
                    .background(
                        Brush.horizontalGradient(
                            listOf(Color(0xFF22262F), Color(0xFF474E5E), Color(0xFF1E222A))
                        )
                    )
                    .border(
                        1.dp,
                        if (isReceiving) LedGreen else if (isOnline) Color(0xFF334155) else Color(0xFF1E222A),
                        RoundedCornerShape(topStart = 4.dp, topEnd = 4.dp)
                    )
            )
        }
    }
}

@Composable
private fun StatusLed(label: String, active: Boolean, activeColor: Color) {
    val ledColor by animateColorAsState(
        targetValue = if (active) activeColor else LedOff,
        animationSpec = tween(150),
        label = "led"
    )
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            modifier = Modifier
                .size(9.dp)
                .then(
                    if (active) Modifier.shadow(6.dp, CircleShape, ambientColor = activeColor, spotColor = activeColor)
                    else Modifier
                )
                .clip(CircleShape)
                .background(ledColor)
                .border(1.dp, Color(0xFF0F1115), CircleShape)
        )
        Spacer(Modifier.width(4.dp))
        Text(
            text = label,
            color = if (active) Color(0xFFE2E8F0) else Color(0xFF64748B),
            fontSize = 9.sp,
            fontWeight = FontWeight.Bold,
            fontFamily = FontFamily.Monospace
        )
    }
}

@Composable
private fun RadioLcdPanel(
    settings: AppSettings,
    peersCount: Int,
    targetLabel: String,
    isTransmitting: Boolean,
    isReceiving: Boolean,
    activeSpeakerNames: List<String>,
    isEncrypted: Boolean,
    hasHub: Boolean,
    vuLevel: Float,
    lastIncomingMessage: IncomingMessageBanner?,
    localIps: List<String>,
    errorText: String?,
    onDismissMessage: () -> Unit
) {
    val bgColor by animateColorAsState(
        targetValue = if (isTransmitting) LcdBgTx else LcdBg,
        animationSpec = tween(150),
        label = "lcdBg"
    )
    val mainColor = if (isTransmitting) LcdTextTx else LcdText
    val dimColor = if (isTransmitting) Color(0xFFAA5E5E) else LcdTextDim

    val statusText = when {
        errorText != null -> "HATA: $errorText"
        settings.doNotDisturb -> "SESSİZ MOD (DND)"
        isTransmitting -> "● YAYINDA — KONUŞUYORSUNUZ"
        isReceiving -> "◀ ALINIYOR: ${activeSpeakerNames.joinToString(", ")}"
        peersCount == 0 -> "AĞ TARANIYOR..."
        else -> "HAZIR — DİNLENİYOR"
    }

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(14.dp))
            .background(Color(0xFF0B0D10))
            .padding(4.dp)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(10.dp))
                .background(bgColor)
                .border(1.dp, Color(0xFF283A2F), RoundedCornerShape(10.dp))
                .padding(horizontal = 12.dp, vertical = 10.dp)
        ) {
            // Top LCD indicators
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    text = if (hasHub) "CH-HUB" else "CH-LAN",
                    color = mainColor,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace
                )

                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(
                        imageVector = if (isEncrypted) Icons.Default.Lock else Icons.Default.LockOpen,
                        contentDescription = null,
                        tint = if (isEncrypted) mainColor else dimColor,
                        modifier = Modifier.size(12.dp)
                    )
                    Spacer(Modifier.width(3.dp))
                    Text(
                        text = if (isEncrypted) "AES" else "AÇIK",
                        color = if (isEncrypted) mainColor else dimColor,
                        fontSize = 10.sp,
                        fontFamily = FontFamily.Monospace
                    )
                    Spacer(Modifier.width(10.dp))
                    Text(
                        text = "$peersCount CİHAZ",
                        color = mainColor,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace
                    )
                }
            }

            Spacer(Modifier.height(8.dp))

            // Main Status Line
            Text(
                text = statusText,
                color = mainColor,
                fontSize = 15.sp,
                fontWeight = FontWeight.ExtraBold,
                fontFamily = FontFamily.Monospace,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )

            Spacer(Modifier.height(4.dp))

            // Target & Local IP Line
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    text = "HEDEF: $targetLabel",
                    color = dimColor,
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
                Spacer(Modifier.width(6.dp))
                Text(
                    text = localIps.firstOrNull() ?: "---",
                    color = dimColor,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace
                )
            }

            Spacer(Modifier.height(10.dp))

            // 18-Segment Digital VU Meter
            DigitalVuBar(
                level = vuLevel,
                isTransmitting = isTransmitting
            )

            if (lastIncomingMessage != null) {
                Spacer(Modifier.height(8.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(6.dp))
                        .background(Color(0xFF1F3828))
                        .border(1.dp, AmberAccent.copy(alpha = 0.7f), RoundedCornerShape(6.dp))
                        .clickable(onClick = onDismissMessage)
                        .padding(horizontal = 8.dp, vertical = 5.dp)
                ) {
                    Text(
                        text = "✉ ${lastIncomingMessage.senderName}: ${lastIncomingMessage.text}",
                        color = Color(0xFFFDE68A),
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
        }
    }
}

@Composable
private fun DigitalVuBar(level: Float, isTransmitting: Boolean) {
    val animatedLevel by animateFloatAsState(
        targetValue = level.coerceIn(0f, 1f),
        animationSpec = tween(70),
        label = "vu"
    )
    Canvas(
        modifier = Modifier
            .fillMaxWidth()
            .height(10.dp)
    ) {
        val segments = 18
        val gap = 3.dp.toPx()
        val segW = (size.width - gap * (segments - 1)) / segments
        val litCount = (animatedLevel * segments).toInt()
        for (i in 0 until segments) {
            val isLit = i < litCount
            val segColor = when {
                !isLit -> Color(0xFF1F3327)
                isTransmitting && i >= 14 -> LedRed
                i >= 14 -> Color(0xFFEF4444)
                i >= 10 -> AmberAccent
                else -> LcdText
            }
            drawRoundRect(
                color = segColor,
                topLeft = Offset(i * (segW + gap), 0f),
                size = Size(segW, size.height),
                cornerRadius = CornerRadius(2.dp.toPx(), 2.dp.toPx())
            )
        }
    }
}

@Composable
private fun SpeakerGrille(
    isReceiving: Boolean,
    isTransmitting: Boolean,
    vuLevel: Float
) {
    val accent = when {
        isTransmitting -> LedRed.copy(alpha = 0.25f + vuLevel * 0.45f)
        isReceiving -> LedGreen.copy(alpha = 0.25f + vuLevel * 0.45f)
        else -> Color.Transparent
    }
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .height(54.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(Color(0xFF13151A))
            .border(1.dp, Color(0xFF2B303B), RoundedCornerShape(12.dp))
            .padding(horizontal = 16.dp, vertical = 10.dp),
        contentAlignment = Alignment.Center
    ) {
        Canvas(modifier = Modifier.fillMaxSize()) {
            val rows = 4
            val rowSpacing = size.height / (rows - 1).coerceAtLeast(1)
            for (r in 0 until rows) {
                val y = r * rowSpacing
                drawLine(
                    color = Color(0xFF07080B),
                    start = Offset(0f, y),
                    end = Offset(size.width, y),
                    strokeWidth = 4.dp.toPx()
                )
                drawLine(
                    color = Color(0xFF2E3340),
                    start = Offset(0f, y + 2.dp.toPx()),
                    end = Offset(size.width, y + 2.dp.toPx()),
                    strokeWidth = 1.dp.toPx()
                )
            }
            if (accent != Color.Transparent) {
                drawRoundRect(
                    color = accent,
                    topLeft = Offset(size.width * 0.3f, size.height * 0.35f),
                    size = Size(size.width * 0.4f, size.height * 0.3f),
                    cornerRadius = CornerRadius(6.dp.toPx(), 6.dp.toPx())
                )
            }
        }
    }
}

@Composable
private fun PeerChannelStrip(
    peers: List<PeerInfo>,
    selectedPeerIds: Set<UUID>,
    onTogglePeer: (UUID?) -> Unit
) {
    val scrollState = rememberScrollState()
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .horizontalScroll(scrollState),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        val allSelected = selectedPeerIds.isEmpty()
        ChannelChip(
            title = "TÜMÜ",
            subtitle = "${peers.size} cihaz",
            selected = allSelected,
            speaking = false,
            onClick = { onTogglePeer(null) }
        )

        for (peer in peers) {
            val badge = buildString {
                if (peer.isHub) append("HUB ")
                if (peer.isRelayed) append("Köprü")
                else append(peer.ipAddress)
            }.trim()

            ChannelChip(
                title = peer.displayName,
                subtitle = badge,
                selected = peer.deviceId in selectedPeerIds,
                speaking = peer.isSpeaking,
                onClick = { onTogglePeer(peer.deviceId) }
            )
        }
    }
}

@Composable
private fun ChannelChip(
    title: String,
    subtitle: String,
    selected: Boolean,
    speaking: Boolean,
    onClick: () -> Unit
) {
    val borderColor = when {
        speaking -> LedGreen
        selected -> AmberAccent
        else -> Color(0xFF333946)
    }
    val bgColor = when {
        speaking -> Color(0xFF163022)
        selected -> Color(0xFF2C2518)
        else -> Color(0xFF1A1E26)
    }
    Surface(
        modifier = Modifier.clickable(onClick = onClick),
        shape = RoundedCornerShape(10.dp),
        color = bgColor,
        border = BorderStroke(1.5.dp, borderColor)
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 7.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (speaking) {
                    Icon(
                        imageVector = Icons.AutoMirrored.Filled.VolumeUp,
                        contentDescription = null,
                        tint = LedGreen,
                        modifier = Modifier.size(13.dp)
                    )
                    Spacer(Modifier.width(4.dp))
                }
                Text(
                    text = title,
                    color = Color(0xFFF1F5F9),
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1
                )
            }
            Text(
                text = subtitle,
                color = if (speaking) LedGreen else Color(0xFF94A3B8),
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace,
                maxLines = 1
            )
        }
    }
}

@Composable
private fun TactileFunctionButton(
    modifier: Modifier = Modifier,
    label: String,
    icon: ImageVector,
    active: Boolean,
    activeColor: Color,
    onClick: () -> Unit
) {
    Surface(
        modifier = modifier
            .height(42.dp)
            .clickable(onClick = onClick),
        shape = RoundedCornerShape(10.dp),
        color = if (active) activeColor.copy(alpha = 0.18f) else Color(0xFF1A1E26),
        border = BorderStroke(1.dp, if (active) activeColor else Color(0xFF343A47))
    ) {
        Row(
            modifier = Modifier.fillMaxSize(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.Center
        ) {
            Icon(
                imageVector = icon,
                contentDescription = label,
                tint = if (active) activeColor else Color(0xFFCBD5E1),
                modifier = Modifier.size(15.dp)
            )
            Spacer(Modifier.width(5.dp))
            Text(
                text = label,
                color = if (active) activeColor else Color(0xFFCBD5E1),
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold,
                letterSpacing = 0.6.sp
            )
        }
    }
}

@Composable
private fun PttHardwareButton(
    isTransmitting: Boolean,
    enabled: Boolean,
    hasMicPermission: Boolean,
    onPressDown: () -> Unit,
    onPressUp: () -> Unit
) {
    val haptic = LocalHapticFeedback.current
    val ringElevation by animateDpAsState(
        targetValue = if (isTransmitting) 2.dp else 14.dp,
        animationSpec = tween(90),
        label = "pttElev"
    )
    val buttonBrush = if (isTransmitting) {
        Brush.radialGradient(listOf(Color(0xFFFF5252), Color(0xFFB91C1C), Color(0xFF7F1D1D)))
    } else if (enabled) {
        Brush.radialGradient(listOf(Color(0xFFE05A2B), Color(0xFFB83B18), Color(0xFF6B1E0A)))
    } else {
        Brush.radialGradient(listOf(Color(0xFF374151), Color(0xFF1F2937), Color(0xFF111827)))
    }

    Box(
        modifier = Modifier
            .size(168.dp)
            .shadow(
                elevation = ringElevation,
                shape = CircleShape,
                ambientColor = if (isTransmitting) LedRed else Color.Black,
                spotColor = if (isTransmitting) LedRed else Color.Black
            )
            .clip(CircleShape)
            .background(Color(0xFF101216))
            .border(
                width = 4.dp,
                color = if (isTransmitting) LedRed else Color(0xFF3E4554),
                shape = CircleShape
            )
            .padding(10.dp)
            .pointerInput(enabled, hasMicPermission) {
                awaitEachGesture {
                    awaitFirstDown(requireUnconsumed = false)
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    onPressDown()
                    waitForUpOrCancellation()
                    onPressUp()
                }
            },
        contentAlignment = Alignment.Center
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .clip(CircleShape)
                .background(buttonBrush)
                .border(2.dp, Color.White.copy(alpha = 0.18f), CircleShape),
            contentAlignment = Alignment.Center
        ) {
            // Subtle tactile ridges inside the PTT button
            Canvas(modifier = Modifier.fillMaxSize()) {
                drawCircle(
                    color = Color.Black.copy(alpha = 0.22f),
                    radius = size.minDimension * 0.42f,
                    style = Stroke(width = 2.dp.toPx())
                )
            }
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Icon(
                    imageVector = Icons.Default.Mic,
                    contentDescription = "PTT",
                    tint = Color.White,
                    modifier = Modifier.size(40.dp)
                )
                Spacer(Modifier.height(4.dp))
                Text(
                    text = if (isTransmitting) "YAYINDA" else "BAS & KONUŞ",
                    color = Color.White,
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Black,
                    letterSpacing = 1.4.sp
                )
                Text(
                    text = "PTT",
                    color = Color.White.copy(alpha = 0.72f),
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold
                )
            }
        }
    }
}
