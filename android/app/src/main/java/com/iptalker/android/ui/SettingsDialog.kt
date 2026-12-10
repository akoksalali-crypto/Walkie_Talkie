package com.iptalker.android.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.iptalker.android.model.AppSettings
import kotlin.math.roundToInt

@Composable
fun SettingsDialog(
    current: AppSettings,
    localIps: List<String>,
    onDismiss: () -> Unit,
    onSave: (AppSettings) -> Unit
) {
    var displayName by remember { mutableStateOf(current.displayName) }
    var hubIp by remember { mutableStateOf(current.hubIpAddress) }
    var roomSecret by remember { mutableStateOf(current.roomSecret) }
    var rogerBeep by remember { mutableStateOf(current.rogerBeepEnabled) }
    var noiseGate by remember { mutableStateOf(current.noiseGateEnabled) }
    var volumeKeyPtt by remember { mutableStateOf(current.volumeKeyPtt) }
    var outputVolume by remember { mutableFloatStateOf(current.outputVolume) }

    val fieldColors = OutlinedTextFieldDefaults.colors(
        focusedTextColor = Color(0xFFF1F5F9),
        unfocusedTextColor = Color(0xFFE2E8F0),
        focusedBorderColor = Color(0xFFF59E0B),
        unfocusedBorderColor = Color(0xFF475569),
        focusedLabelColor = Color(0xFFF59E0B),
        unfocusedLabelColor = Color(0xFF94A3B8)
    )

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = Color(0xFF1D212A),
        titleContentColor = Color(0xFFF8FAFC),
        title = {
            Text(
                text = "Telsiz Ayarları",
                fontWeight = FontWeight.Bold,
                fontSize = 18.sp
            )
        },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text(
                    text = "Bu Cihaz IP: ${localIps.joinToString(", ").ifBlank { "Bulunamadı" }}",
                    color = Color(0xFF38BDF8),
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace
                )

                OutlinedTextField(
                    value = displayName,
                    onValueChange = { displayName = it },
                    label = { Text("Görünen Ad (Çağrı Kodu)") },
                    singleLine = true,
                    colors = fieldColors,
                    modifier = Modifier.fillMaxWidth()
                )

                OutlinedTextField(
                    value = hubIp,
                    onValueChange = { hubIp = it },
                    label = { Text("Köprü (Hub) IP — LAN veya Tailscale") },
                    placeholder = { Text("Örn: 192.168.1.10 veya 100.69.145.x", color = Color(0xFF64748B)) },
                    singleLine = true,
                    colors = fieldColors,
                    modifier = Modifier.fillMaxWidth()
                )

                OutlinedTextField(
                    value = roomSecret,
                    onValueChange = { roomSecret = it },
                    label = { Text("Oda / Ekip Şifresi (AES-GCM, opsiyonel)") },
                    singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    colors = fieldColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Column(modifier = Modifier.fillMaxWidth()) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Text("Hoparlör Sesi", color = Color(0xFFCBD5E1), fontSize = 13.sp)
                        Text(
                            "%${(outputVolume * 100).roundToInt()}",
                            color = Color(0xFFF59E0B),
                            fontSize = 13.sp,
                            fontFamily = FontFamily.Monospace
                        )
                    }
                    Slider(
                        value = outputVolume,
                        onValueChange = { outputVolume = it },
                        valueRange = 0f..1.5f,
                        colors = SliderDefaults.colors(
                            thumbColor = Color(0xFFF59E0B),
                            activeTrackColor = Color(0xFFF59E0B)
                        )
                    )
                }

                SettingSwitchRow(
                    label = "Roger Beep (açılış/kapanış tonu)",
                    checked = rogerBeep,
                    onCheckedChange = { rogerBeep = it }
                )

                SettingSwitchRow(
                    label = "Gürültü Kapısı (arka plan sesini kes)",
                    checked = noiseGate,
                    onCheckedChange = { noiseGate = it }
                )

                SettingSwitchRow(
                    label = "Yan Ses Tuşu ile Bas-Konuş (PTT)",
                    checked = volumeKeyPtt,
                    onCheckedChange = { volumeKeyPtt = it }
                )

                Spacer(Modifier.height(4.dp))
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    onSave(
                        current.copy(
                            displayName = displayName.replace('|', ' ').trim().ifBlank { current.displayName },
                            hubIpAddress = hubIp.trim(),
                            roomSecret = roomSecret,
                            rogerBeepEnabled = rogerBeep,
                            noiseGateEnabled = noiseGate,
                            volumeKeyPtt = volumeKeyPtt,
                            outputVolume = outputVolume
                        )
                    )
                },
                colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFF59E0B), contentColor = Color(0xFF111827))
            ) {
                Text("Kaydet", fontWeight = FontWeight.Bold)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text("İptal", color = Color(0xFF94A3B8))
            }
        }
    )
}

@Composable
private fun SettingSwitchRow(
    label: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(
            text = label,
            color = Color(0xFFCBD5E1),
            fontSize = 13.sp,
            modifier = Modifier.weight(1f)
        )
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}
