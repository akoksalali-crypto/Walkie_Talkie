using System.Drawing;
using IPTalker.Models;
using IPTalker.Services;

namespace IPTalker.UI;

/// <summary>
/// Dark-mode settings dialog for audio devices, security room secret,
/// cross-subnet Hub/Relay mode, and offline Whisper Speech-to-Text.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppSettings _workingCopy;
    private readonly WhisperTranscriptionService _transcription;
    private CancellationTokenSource? _downloadCts;

    private TextBox _txtDisplayName = null!;
    private ComboBox _cmbInput = null!;
    private ComboBox _cmbOutput = null!;
    private TrackBar _trkVolume = null!;
    private Label _lblVolumeValue = null!;
    private CheckBox _chkRogerBeep = null!;
    private CheckBox _chkNoiseGate = null!;
    private CheckBox _chkOverlayHud = null!;
    private CheckBox _chkAutoPopup = null!;
    private TextBox _txtRoomSecret = null!;
    private CheckBox _chkShowSecret = null!;
    private CheckBox _chkIsHub = null!;
    private TextBox _txtHubIp = null!;
    private Label _lblLocalIps = null!;

    // Offline STT controls
    private CheckBox _chkSttEnabled = null!;
    private CheckBox _chkSttDictationOnly = null!;
    private ComboBox _cmbSttModel = null!;
    private ComboBox _cmbSttLang = null!;
    private Label _lblSttStatus = null!;
    private Button _btnDownloadModel = null!;
    private Button _btnBrowseModel = null!;

    public AppSettings ResultSettings => _workingCopy;

    public SettingsForm(AppSettings currentSettings, WhisperTranscriptionService transcription)
    {
        _transcription = transcription;
        _workingCopy = new AppSettings
        {
            DeviceId = currentSettings.DeviceId,
            DisplayName = currentSettings.DisplayName,
            HotkeyKey = currentSettings.HotkeyKey,
            HotkeyModifiers = currentSettings.HotkeyModifiers,
            InputDeviceIndex = currentSettings.InputDeviceIndex,
            OutputDeviceIndex = currentSettings.OutputDeviceIndex,
            OutputVolume = currentSettings.OutputVolume,
            RogerBeepEnabled = currentSettings.RogerBeepEnabled,
            DoNotDisturb = currentSettings.DoNotDisturb,
            ShowOverlayHud = currentSettings.ShowOverlayHud,
            AutoPopupOnIncoming = currentSettings.AutoPopupOnIncoming,
            NoiseGateEnabled = currentSettings.NoiseGateEnabled,
            NoiseGateThreshold = currentSettings.NoiseGateThreshold,
            RoomSecret = currentSettings.RoomSecret,
            IsHubEnabled = currentSettings.IsHubEnabled,
            HubIpAddress = currentSettings.HubIpAddress,
            SttEnabled = currentSettings.SttEnabled,
            SttModelPreset = currentSettings.SttModelPreset,
            SttCustomModelPath = currentSettings.SttCustomModelPath,
            SttLanguage = currentSettings.SttLanguage,
            SttDictationOnlyInMessagesTab = currentSettings.SttDictationOnlyInMessagesTab,
            FirewallPrompted = currentSettings.FirewallPrompted
        };

        InitializeUi();
        LoadValues();
    }

    private void InitializeUi()
    {
        Text = "IPTalker Ayarları";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(30, 30, 36);
        ForeColor = Color.FromArgb(240, 240, 245);
        Font = new Font("Segoe UI", 9f);
        AutoScroll = true;

        var screenHeight = Screen.PrimaryScreen?.WorkingArea.Height ?? 800;
        ClientSize = new Size(512, Math.Min(780, Math.Max(560, screenHeight - 60)));

        int y = 16;

        // Section: General & Audio
        AddSectionHeader("Genel ve Ses Ayarları", ref y);

        AddLabel("Görünen Ad:", 18, y + 3);
        _txtDisplayName = CreateDarkTextBox(172, y, 304);
        Controls.Add(_txtDisplayName);
        y += 32;

        AddLabel("Mikrofon (Giriş):", 18, y + 3);
        _cmbInput = CreateDarkComboBox(172, y, 304);
        Controls.Add(_cmbInput);
        y += 32;

        AddLabel("Hoparlör (Çıkış):", 18, y + 3);
        _cmbOutput = CreateDarkComboBox(172, y, 304);
        Controls.Add(_cmbOutput);
        y += 32;

        AddLabel("Gelen Ses Düzeyi:", 18, y + 6);
        _trkVolume = new TrackBar
        {
            AutoSize = false,
            Location = new Point(168, y),
            Size = new Size(252, 32),
            Minimum = 0,
            Maximum = 150,
            TickFrequency = 25,
            BackColor = Color.FromArgb(30, 30, 36)
        };
        _trkVolume.ValueChanged += (_, _) => _lblVolumeValue.Text = $"%{_trkVolume.Value}";
        _lblVolumeValue = new Label
        {
            Location = new Point(426, y + 6),
            Size = new Size(50, 20),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(160, 170, 190)
        };
        Controls.Add(_trkVolume);
        Controls.Add(_lblVolumeValue);
        y += 42;

        _chkRogerBeep = CreateCheckBox("Roger Beep (açılış/kapanış tonu)", 18, y);
        Controls.Add(_chkRogerBeep);
        y += 26;

        _chkNoiseGate = CreateCheckBox("Gürültü Kapısı (arka plan hışırtısını kes)", 18, y);
        Controls.Add(_chkNoiseGate);
        y += 26;

        _chkOverlayHud = CreateCheckBox("Pencere gizliyken konuşan kişi ve mesaj bildirimini göster", 18, y);
        Controls.Add(_chkOverlayHud);
        y += 26;

        _chkAutoPopup = CreateCheckBox("Konuşma veya mesaj gelince pencereyi otomatik aç (Popup)", 18, y);
        Controls.Add(_chkAutoPopup);
        y += 36;

        // Section: Security
        AddSectionHeader("Güvenlik (Opsiyonel AES-GCM Şifreleme)", ref y);

        AddLabel("Oda / Ekip Şifresi:", 18, y + 3);
        _txtRoomSecret = CreateDarkTextBox(172, y, 228);
        _txtRoomSecret.UseSystemPasswordChar = true;
        Controls.Add(_txtRoomSecret);

        _chkShowSecret = CreateCheckBox("Göster", 408, y + 2);
        _chkShowSecret.Width = 72;
        _chkShowSecret.CheckedChanged += (_, _) =>
        {
            _txtRoomSecret.UseSystemPasswordChar = !_chkShowSecret.Checked;
        };
        Controls.Add(_chkShowSecret);
        y += 28;

        var lblSecNote = new Label
        {
            Location = new Point(18, y),
            Size = new Size(458, 34),
            ForeColor = Color.FromArgb(150, 155, 170),
            Font = new Font("Segoe UI", 8f),
            Text = "Boş bırakılırsa şifresiz açık modda çalışır. Şifre yazılırsa yalnız aynı şifreye sahip cihazlar görünür."
        };
        Controls.Add(lblSecNote);
        y += 40;

        // Section: Cross-Subnet Hub / Relay
        AddSectionHeader("Ağ Köprüsü / Hub Modu (Çift & Üçlü / Tailscale)", ref y);

        _chkIsHub = CreateCheckBox("Bu bilgisayarı Köprü (Hub) olarak kullan", 18, y);
        _chkIsHub.CheckedChanged += (_, _) => UpdateHubFieldsState();
        Controls.Add(_chkIsHub);
        y += 26;

        var ips = NetworkDiscoveryService.GetLocalLanIps();
        string ipText = ips.Count > 0 ? string.Join(", ", ips) : "Bulunamadı";
        _lblLocalIps = new Label
        {
            Location = new Point(36, y),
            Size = new Size(340, 20),
            ForeColor = Color.FromArgb(96, 165, 250),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Text = $"Bu PC IP: {ipText}"
        };
        Controls.Add(_lblLocalIps);

        var btnCopyIp = CreateActionButton("IP Kopyala", 386, y - 3, 90, 24, Color.FromArgb(52, 54, 68));
        btnCopyIp.Font = new Font("Segoe UI", 8f);
        btnCopyIp.Click += (_, _) =>
        {
            var firstIp = ips.FirstOrDefault();
            if (!string.IsNullOrEmpty(firstIp))
                Clipboard.SetText(firstIp);
        };
        Controls.Add(btnCopyIp);
        y += 28;

        AddLabel("Üst Köprü (Hub) IP:", 18, y + 3);
        _txtHubIp = CreateDarkTextBox(172, y, 304);
        _txtHubIp.PlaceholderText = "Örn: 192.168.1.10 veya 100.x.x.x";
        Controls.Add(_txtHubIp);
        y += 28;

        var lblHubNote = new Label
        {
            Location = new Point(18, y),
            Size = new Size(458, 36),
            ForeColor = Color.FromArgb(150, 155, 170),
            Font = new Font("Segoe UI", 8f),
            Text = "Ana ağda 'Köprü' açın. Üçlü köprüde (örn. 192.168.3.x + Tailscale) hem 'Köprü' açıp hem Üst Köprü IP olarak ana Hub IP'sini yazabilirsiniz."
        };
        Controls.Add(lblHubNote);
        y += 42;

        // Section: Offline Whisper Speech-to-Text
        AddSectionHeader("Konuşmayı Metne Çevir (Offline Whisper STT)", ref y);

        _chkSttEnabled = CreateCheckBox("Bas-Konuş bitince konuşmayı metne çevir ve Mesajlar'a gönder", 18, y);
        Controls.Add(_chkSttEnabled);
        y += 26;

        _chkSttDictationOnly = CreateCheckBox("Mesajlar sekmesindeyken Bas-Konuş yalnızca metin göndersin (ses gönderme)", 18, y);
        Controls.Add(_chkSttDictationOnly);
        y += 28;

        AddLabel("Whisper Modeli:", 18, y + 3);
        _cmbSttModel = CreateDarkComboBox(172, y, 304);
        _cmbSttModel.Items.AddRange(new object[]
        {
            "Base (~148 MB - Hızlı)",
            "Small Q5 (~190 MB - Yüksek Doğruluk)",
            "Özel Model Dosyası (.bin)"
        });
        _cmbSttModel.SelectedIndexChanged += (_, _) => RefreshSttModelStatus();
        Controls.Add(_cmbSttModel);
        y += 32;

        AddLabel("Tanıma Dili:", 18, y + 3);
        _cmbSttLang = CreateDarkComboBox(172, y, 304);
        _cmbSttLang.Items.AddRange(new object[]
        {
            "tr - Türkçe",
            "auto - Otomatik Algıla",
            "en - İngilizce"
        });
        Controls.Add(_cmbSttLang);
        y += 32;

        _lblSttStatus = new Label
        {
            Location = new Point(18, y + 3),
            Size = new Size(256, 22),
            ForeColor = Color.FromArgb(160, 170, 190),
            Font = new Font("Segoe UI", 8.2f),
            AutoEllipsis = true,
            Text = "Model durumu kontrol ediliyor..."
        };
        Controls.Add(_lblSttStatus);

        _btnDownloadModel = CreateActionButton("Modeli İndir", 282, y, 94, 26, Color.FromArgb(37, 99, 235));
        _btnDownloadModel.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
        _btnDownloadModel.Click += OnDownloadModelClick;
        Controls.Add(_btnDownloadModel);

        _btnBrowseModel = CreateActionButton("Dosya Seç", 382, y, 94, 26, Color.FromArgb(52, 54, 68));
        _btnBrowseModel.Font = new Font("Segoe UI", 8f);
        _btnBrowseModel.Click += OnBrowseModelClick;
        Controls.Add(_btnBrowseModel);
        y += 42;

        // Save / Cancel buttons
        var btnSave = CreateActionButton("Kaydet", 286, y, 92, 34, Color.FromArgb(59, 130, 246));
        btnSave.Click += OnSaveClick;

        var btnCancel = CreateActionButton("İptal", 384, y, 92, 34, Color.FromArgb(58, 58, 72));
        btnCancel.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        Controls.Add(btnSave);
        Controls.Add(btnCancel);

        // Bottom spacer for AutoScroll padding
        Controls.Add(new Panel { Location = new Point(0, y + 44), Size = new Size(10, 12) });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _downloadCts?.Cancel(); } catch { }
        _downloadCts?.Dispose();
        _downloadCts = null;
        base.OnFormClosing(e);
    }

    private void LoadValues()
    {
        _txtDisplayName.Text = _workingCopy.DisplayName;

        var inputs = AudioStreamService.GetInputDeviceNames();
        _cmbInput.Items.Clear();
        if (inputs.Count == 0)
            _cmbInput.Items.Add("(Mikrofon bulunamadı)");
        else
            foreach (var name in inputs) _cmbInput.Items.Add(name);
        _cmbInput.SelectedIndex = Math.Clamp(_workingCopy.InputDeviceIndex, 0, Math.Max(0, _cmbInput.Items.Count - 1));

        var outputs = AudioStreamService.GetOutputDeviceNames();
        _cmbOutput.Items.Clear();
        if (outputs.Count == 0)
            _cmbOutput.Items.Add("(Hoparlör bulunamadı)");
        else
            foreach (var name in outputs) _cmbOutput.Items.Add(name);
        _cmbOutput.SelectedIndex = Math.Clamp(_workingCopy.OutputDeviceIndex, 0, Math.Max(0, _cmbOutput.Items.Count - 1));

        _trkVolume.Value = Math.Clamp((int)Math.Round(_workingCopy.OutputVolume * 100), 0, 150);
        _lblVolumeValue.Text = $"%{_trkVolume.Value}";

        _chkRogerBeep.Checked = _workingCopy.RogerBeepEnabled;
        _chkNoiseGate.Checked = _workingCopy.NoiseGateEnabled;
        _chkOverlayHud.Checked = _workingCopy.ShowOverlayHud;
        _chkAutoPopup.Checked = _workingCopy.AutoPopupOnIncoming;
        _txtRoomSecret.Text = _workingCopy.RoomSecret;
        _chkIsHub.Checked = _workingCopy.IsHubEnabled;
        _txtHubIp.Text = _workingCopy.HubIpAddress;
        UpdateHubFieldsState();

        _chkSttEnabled.Checked = _workingCopy.SttEnabled;
        _chkSttDictationOnly.Checked = _workingCopy.SttDictationOnlyInMessagesTab;
        _cmbSttModel.SelectedIndex = _workingCopy.SttModelPreset switch
        {
            WhisperTranscriptionService.PresetSmallQ5 => 1,
            WhisperTranscriptionService.PresetCustom => 2,
            _ => 0
        };
        _cmbSttLang.SelectedIndex = _workingCopy.SttLanguage switch
        {
            "auto" => 1,
            "en" => 2,
            _ => 0
        };
        RefreshSttModelStatus();
    }

    private string GetSelectedSttPreset() => _cmbSttModel.SelectedIndex switch
    {
        1 => WhisperTranscriptionService.PresetSmallQ5,
        2 => WhisperTranscriptionService.PresetCustom,
        _ => WhisperTranscriptionService.PresetBase
    };

    private string GetSelectedSttLanguage() => _cmbSttLang.SelectedIndex switch
    {
        1 => "auto",
        2 => "en",
        _ => "tr"
    };

    private void RefreshSttModelStatus()
    {
        var preset = GetSelectedSttPreset();
        _btnDownloadModel.Enabled = preset != WhisperTranscriptionService.PresetCustom && _downloadCts is null;

        bool ready = _transcription.IsModelAvailable(preset, _workingCopy.SttCustomModelPath);
        if (ready)
        {
            var path = _transcription.ResolveModelPath(preset, _workingCopy.SttCustomModelPath);
            _lblSttStatus.ForeColor = Color.FromArgb(74, 222, 128);
            _lblSttStatus.Text = $"Model hazır: {Path.GetFileName(path)}";
        }
        else
        {
            _lblSttStatus.ForeColor = Color.FromArgb(251, 191, 36);
            _lblSttStatus.Text = preset == WhisperTranscriptionService.PresetCustom
                ? "Yerel .bin model dosyası seçilmedi."
                : "Model indirilmemiş ('Modeli İndir'e tıklayın).";
        }
    }

    private async void OnDownloadModelClick(object? sender, EventArgs e)
    {
        var preset = GetSelectedSttPreset();
        if (preset == WhisperTranscriptionService.PresetCustom)
            return;

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        _btnDownloadModel.Enabled = false;
        _cmbSttModel.Enabled = false;
        _lblSttStatus.ForeColor = Color.FromArgb(147, 197, 253);

        var progress = new Progress<string>(msg =>
        {
            if (!IsDisposed)
                _lblSttStatus.Text = msg;
        });

        try
        {
            await _transcription.DownloadModelAsync(preset, progress, _downloadCts.Token);
            if (!IsDisposed)
                RefreshSttModelStatus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _lblSttStatus.ForeColor = Color.FromArgb(248, 113, 113);
                _lblSttStatus.Text = "İndirme başarısız.";
                MessageBox.Show(this, $"Model indirilemedi:\n{ex.Message}", "İndirme Hatası",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
            if (!IsDisposed)
            {
                _cmbSttModel.Enabled = true;
                RefreshSttModelStatus();
            }
        }
    }

    private void OnBrowseModelClick(object? sender, EventArgs e)
    {
        using var ofd = new OpenFileDialog
        {
            Title = "GGML Whisper Model Dosyası Seçin",
            Filter = "Whisper GGML Model (*.bin)|*.bin|Tüm Dosyalar (*.*)|*.*"
        };

        bool wasTopMost = TopMost;
        TopMost = false;
        try
        {
            if (ofd.ShowDialog(this) == DialogResult.OK && File.Exists(ofd.FileName))
            {
                _workingCopy.SttCustomModelPath = ofd.FileName;
                _cmbSttModel.SelectedIndex = 2;
                RefreshSttModelStatus();
            }
        }
        finally
        {
            TopMost = wasTopMost;
        }
    }

    private void UpdateHubFieldsState()
    {
        _txtHubIp.Enabled = true;
        _txtHubIp.BackColor = Color.FromArgb(42, 42, 53);
        _txtHubIp.PlaceholderText = _chkIsHub.Checked
            ? "Opsiyonel: Üst Hub IP (Zincir / Üçlü Köprü için)"
            : "Örn: 192.168.1.10 veya 100.x.x.x (Hub IP)";
    }

    private void OnSaveClick(object? sender, EventArgs e)
    {
        var hubIp = _txtHubIp.Text.Trim();
        if (!string.IsNullOrEmpty(hubIp) && !System.Net.IPAddress.TryParse(hubIp, out _))
        {
            MessageBox.Show(this, "Geçerli bir Köprü IP adresi girin (örn. 192.168.1.10 veya 100.69.145.x) veya boş bırakın.",
                "Geçersiz IP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!string.IsNullOrEmpty(hubIp) &&
            NetworkDiscoveryService.GetLocalLanIps().Contains(hubIp, StringComparer.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Üst Köprü IP adresi olarak bu bilgisayarın kendi IP adresini giremezsiniz.",
                "Geçersiz Köprü IP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var sttPreset = GetSelectedSttPreset();
        if (_chkSttEnabled.Checked && !_transcription.IsModelAvailable(sttPreset, _workingCopy.SttCustomModelPath))
        {
            var answer = MessageBox.Show(
                this,
                "Konuşmayı metne çevirme açık ancak seçili Whisper model dosyası henüz hazır değil.\nYine de kaydedilsin mi?",
                "Model Hazır Değil",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return;
        }

        _workingCopy.DisplayName = string.IsNullOrWhiteSpace(_txtDisplayName.Text)
            ? Environment.MachineName
            : _txtDisplayName.Text.Replace('|', ' ').Trim();
        _workingCopy.InputDeviceIndex = Math.Max(0, _cmbInput.SelectedIndex);
        _workingCopy.OutputDeviceIndex = Math.Max(0, _cmbOutput.SelectedIndex);
        _workingCopy.OutputVolume = _trkVolume.Value / 100f;
        _workingCopy.RogerBeepEnabled = _chkRogerBeep.Checked;
        _workingCopy.NoiseGateEnabled = _chkNoiseGate.Checked;
        _workingCopy.ShowOverlayHud = _chkOverlayHud.Checked;
        _workingCopy.AutoPopupOnIncoming = _chkAutoPopup.Checked;
        _workingCopy.RoomSecret = _txtRoomSecret.Text;
        _workingCopy.IsHubEnabled = _chkIsHub.Checked;
        _workingCopy.HubIpAddress = hubIp;
        _workingCopy.SttEnabled = _chkSttEnabled.Checked;
        _workingCopy.SttDictationOnlyInMessagesTab = _chkSttDictationOnly.Checked;
        _workingCopy.SttModelPreset = sttPreset;
        _workingCopy.SttLanguage = GetSelectedSttLanguage();

        DialogResult = DialogResult.OK;
        Close();
    }

    private void AddSectionHeader(string title, ref int y)
    {
        var lbl = new Label
        {
            Location = new Point(16, y),
            Size = new Size(460, 20),
            ForeColor = Color.FromArgb(147, 197, 253),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Text = title
        };
        Controls.Add(lbl);
        y += 24;
    }

    private void AddLabel(string text, int x, int y)
    {
        Controls.Add(new Label
        {
            Location = new Point(x, y),
            Size = new Size(146, 20),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(205, 208, 220),
            Text = text
        });
    }

    private static TextBox CreateDarkTextBox(int x, int y, int width) => new()
    {
        Location = new Point(x, y),
        Size = new Size(width, 24),
        BackColor = Color.FromArgb(42, 42, 53),
        ForeColor = Color.FromArgb(240, 240, 245),
        BorderStyle = BorderStyle.FixedSingle
    };

    private static ComboBox CreateDarkComboBox(int x, int y, int width) => new()
    {
        Location = new Point(x, y),
        Size = new Size(width, 24),
        DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(42, 42, 53),
        ForeColor = Color.FromArgb(240, 240, 245)
    };

    private static CheckBox CreateCheckBox(string text, int x, int y) => new()
    {
        Location = new Point(x, y),
        Size = new Size(454, 22),
        Text = text,
        ForeColor = Color.FromArgb(220, 222, 232),
        FlatStyle = FlatStyle.Flat
    };

    private static Button CreateActionButton(string text, int x, int y, int w, int h, Color backColor) => new()
    {
        Location = new Point(x, y),
        Size = new Size(w, h),
        Text = text,
        FlatStyle = FlatStyle.Flat,
        BackColor = backColor,
        ForeColor = Color.White,
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 }
    };
}
