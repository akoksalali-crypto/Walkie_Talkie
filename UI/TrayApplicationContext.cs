using IPTalker.Models;
using IPTalker.Services;

namespace IPTalker.UI;

/// <summary>
/// ApplicationContext hosting the System Tray icon, context menu, background services, and popup form.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly GroupManager _groupManager;
    private readonly AudioCrypto _crypto;
    private readonly NetworkDiscoveryService _discovery;
    private readonly AudioStreamService _audio;
    private readonly GlobalHotkeyService _hotkey;
    private readonly ChatService _chatService;
    private readonly FileTransferService _fileTransfer;
    private readonly WhisperTranscriptionService _transcription;
    private readonly TrayIconFactory _iconFactory;

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _dndMenuItem;
    private readonly ToolStripMenuItem _startupMenuItem;
    private readonly MainPopupForm _popupForm;
    private readonly SpeakerOverlayForm _overlayForm;

    private IReadOnlyList<Guid> _activeSpeakerIds = Array.Empty<Guid>();
    private bool _exiting;
    private bool _isSettingsOpen;

    public TrayApplicationContext(EventWaitHandle showSignal)
    {
        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        _groupManager = new GroupManager(_settingsStore.DataDirectory);
        _crypto = new AudioCrypto(_settings.RoomSecret);
        _discovery = new NetworkDiscoveryService(_crypto);
        _audio = new AudioStreamService(_crypto, _discovery);
        _hotkey = new GlobalHotkeyService();
        _chatService = new ChatService(_settingsStore.DataDirectory, _audio, _discovery);
        _fileTransfer = new FileTransferService(_crypto, _audio, _discovery, _chatService);
        _transcription = new WhisperTranscriptionService(_settingsStore.DataDirectory);
        _iconFactory = new TrayIconFactory();

        _popupForm = new MainPopupForm(_groupManager);
        _overlayForm = new SpeakerOverlayForm();

        // Force handle creation so BeginInvoke works even before the popup is shown
        _ = _popupForm.Handle;

        // Tray context menu
        var menu = new ContextMenuStrip();
        var toggleItem = new ToolStripMenuItem("Aç / Gizle", null, (_, _) => TogglePopup());
        toggleItem.Font = new System.Drawing.Font(toggleItem.Font, System.Drawing.FontStyle.Bold);

        _dndMenuItem = new ToolStripMenuItem("Rahatsız Etme (Sessiz)", null, (_, _) => ToggleDnd())
        {
            Checked = _settings.DoNotDisturb
        };
        var settingsItem = new ToolStripMenuItem("Ayarlar...", null, (_, _) => OpenSettings());
        var firewallItem = new ToolStripMenuItem("Güvenlik Duvarı İzni Ver", null, (_, _) => RunFirewallSetup(interactive: true));
        _startupMenuItem = new ToolStripMenuItem("Windows ile Başlat", null, (_, _) => ToggleStartup())
        {
            Checked = StartupHelper.IsEnabled()
        };
        var exitItem = new ToolStripMenuItem("Çıkış", null, (_, _) => ExitApplication());

        menu.Items.Add(toggleItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_dndMenuItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(firewallItem);
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _iconFactory.GetIcon(_settings.DoNotDisturb ? TrayVisualState.DoNotDisturb : TrayVisualState.Idle),
            Text = "IPTalker - Yerel Ağ Telsizi",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                TogglePopup();
        };

        WireEvents();
        ApplySettingsToServices();

        _discovery.Start();
        _audio.Start();
        _fileTransfer.Start();
        _hotkey.Start();

        _popupForm.UpdateHotkeyDisplay(_settings.HotkeyModifiers, _settings.HotkeyKey);
        _popupForm.SetDoNotDisturb(_settings.DoNotDisturb);
        _popupForm.UpdateMessages(_chatService.GetMessages());

        // Listen for second-instance launch signal to pop open the UI
        ThreadPool.RegisterWaitForSingleObject(
            showSignal,
            (_, _) => BeginOnUi(ShowPopup),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        // First-run firewall check (non-blocking after startup)
        BeginOnUi(CheckFirewallOnFirstRun);
    }

    private void WireEvents()
    {
        _discovery.PeersChanged += () => BeginOnUi(() =>
        {
            var peers = _discovery.GetActivePeers();
            _popupForm.UpdatePeers(peers);
            RefreshSpeakerUi();
        });

        _discovery.NetworkError += msg => BeginOnUi(() => ShowBalloonError("Ağ Hatası", msg));
        _audio.AudioError += msg => BeginOnUi(() => ShowBalloonError("Ses Hatası", msg));

        _audio.InputLevelChanged += level => BeginOnUi(() =>
        {
            if (_audio.IsTransmitting)
                _popupForm.UpdateVuLevel(level, isTx: true);
        });

        _audio.OutputLevelChanged += level => BeginOnUi(() =>
        {
            if (!_audio.IsTransmitting)
                _popupForm.UpdateVuLevel(level, isTx: false);
        });

        _audio.ActiveSpeakersChanged += ids => BeginOnUi(() =>
        {
            bool hadSpeakers = _activeSpeakerIds.Count > 0;
            _activeSpeakerIds = ids;
            if (!hadSpeakers && ids.Count > 0 && _settings.AutoPopupOnIncoming && !_settings.DoNotDisturb && !_isSettingsOpen)
            {
                ShowPopup();
            }
            RefreshSpeakerUi();
            UpdateTrayIconState();
        });

        _hotkey.PttPressed += () => BeginOnUi(StartPushToTalk);
        _hotkey.PttReleased += () => BeginOnUi(StopPushToTalk);

        _popupForm.PttHoldStarted += StartPushToTalk;
        _popupForm.PttHoldEnded += StopPushToTalk;
        _popupForm.SettingsRequested += OpenSettings;
        _popupForm.DndToggleRequested += ToggleDnd;
        _popupForm.HotkeyCaptureStateChanged += capturing =>
        {
            _hotkey.IsSuspended = capturing;
            if (!capturing)
                _popupForm.UpdateHotkeyDisplay(_settings.HotkeyModifiers, _settings.HotkeyKey);
        };
        _popupForm.HotkeyChanged += (mods, key) =>
        {
            _settings.HotkeyModifiers = mods;
            _settings.HotkeyKey = key;
            _settingsStore.Save(_settings);
            _hotkey.SetHotkey(mods, key);
        };
        _popupForm.VisibleChanged += (_, _) => RefreshSpeakerUi();

        _chatService.MessagesChanged += () => BeginOnUi(() =>
        {
            _popupForm.UpdateMessages(_chatService.GetMessages());
        });

        _chatService.IncomingTextNotification += (senderName, text) => BeginOnUi(() =>
        {
            if (_settings.AutoPopupOnIncoming && !_settings.DoNotDisturb && !_isSettingsOpen)
            {
                _popupForm.ShowMessagesTab();
                ShowPopup();
            }
            else
            {
                _popupForm.IncrementUnreadIfNotViewingMessages();
                if (!_popupForm.Visible && _settings.ShowOverlayHud && !_settings.DoNotDisturb)
                {
                    _overlayForm.ShowNotificationToast(senderName, text);
                }
            }
        });

        _fileTransfer.IncomingFileOfferNotification += (senderName, fileName, fileSize) => BeginOnUi(() =>
        {
            if (_settings.AutoPopupOnIncoming && !_settings.DoNotDisturb && !_isSettingsOpen)
            {
                _popupForm.ShowMessagesTab();
                ShowPopup();
            }
            else
            {
                _popupForm.IncrementUnreadIfNotViewingMessages();
                if (!_popupForm.Visible && _settings.ShowOverlayHud && !_settings.DoNotDisturb)
                {
                    _overlayForm.ShowNotificationToast(senderName, $"Dosya: {fileName} ({FileTransferService.FormatFileSize(fileSize)})");
                }
            }
        });

        _fileTransfer.TransferError += msg => BeginOnUi(() => ShowBalloonError("Dosya Paylaşımı", msg));

        _popupForm.TextMessageSendRequested += text =>
        {
            var targets = _popupForm.GetSelectedTargetPeers();
            var label = _popupForm.GetSelectedTargetLabel();
            var (ok, err) = _chatService.SendTextMessage(text, targets, label);
            if (!ok && !string.IsNullOrEmpty(err))
            {
                ShowBalloonError("Mesaj Gönderilemedi", err);
            }
        };

        _popupForm.FilesSendRequested += files =>
        {
            var targets = _popupForm.GetSelectedTargetPeers();
            if (targets.Count == 0)
            {
                ShowBalloonError("Dosya Gönderilemedi", "Önce en az bir hedef cihaz veya grup seçin.");
                return;
            }
            var label = _popupForm.GetSelectedTargetLabel();
            _ = _fileTransfer.SendFilesAsync(files, targets, label);
        };

        _popupForm.FileAcceptRequested += transferId => _ = _fileTransfer.AcceptFileAsync(transferId);
        _popupForm.FileRejectRequested += transferId => _fileTransfer.RejectFile(transferId);
        _popupForm.FileCancelRequested += transferId => _fileTransfer.CancelTransfer(transferId);
        _popupForm.ClearMessagesRequested += () => _chatService.ClearHistory();

        _audio.TransmissionClipCaptured += (pcm, targets) =>
        {
            var label = _popupForm.IsHandleCreated ? _popupForm.GetSelectedTargetLabel() : string.Empty;
            _transcription.Enqueue(pcm, targets, label);
        };

        _transcription.TranscriptionCompleted += (text, targets, label) => BeginOnUi(() =>
        {
            var effectiveLabel = string.IsNullOrWhiteSpace(label)
                ? (targets.Count == 1 ? targets[0].DisplayName : $"{targets.Count} cihaz")
                : label;
            _chatService.SendTextMessage(text, targets, effectiveLabel, isVoiceTranscript: true);
        });

        _transcription.TranscriptionError += msg => BeginOnUi(() => ShowBalloonError("Konuşma Metni (STT)", msg));
    }

    private void ApplySettingsToServices()
    {
        _crypto.UpdateSecret(_settings.RoomSecret);
        _discovery.Configure(
            _settings.DeviceId,
            _settings.DisplayName,
            AudioStreamService.AudioPort,
            _settings.IsHubEnabled,
            _settings.HubIpAddress);

        _audio.Configure(
            _settings.DeviceId,
            _settings.InputDeviceIndex,
            _settings.OutputDeviceIndex,
            _settings.OutputVolume,
            _settings.RogerBeepEnabled,
            _settings.DoNotDisturb,
            _settings.NoiseGateEnabled,
            _settings.NoiseGateThreshold,
            _settings.IsHubEnabled,
            _settings.HubIpAddress);

        _hotkey.SetHotkey(_settings.HotkeyModifiers, _settings.HotkeyKey);
        _chatService.Configure(_settings.DeviceId, _settings.DisplayName);
        _fileTransfer.Configure(_settings.DeviceId, _settings.DisplayName, _settings.IsHubEnabled, _settings.HubIpAddress);
        _transcription.Configure(_settings.SttEnabled, _settings.SttModelPreset, _settings.SttCustomModelPath, _settings.SttLanguage);
        bool sttReady = _settings.SttEnabled && _transcription.IsModelAvailable();
        _audio.CaptureTranscriptClip = sttReady;
        _popupForm.SetDictationModeAvailable(sttReady && _settings.SttDictationOnlyInMessagesTab);
    }

    private void StartPushToTalk()
    {
        var targets = _popupForm.GetSelectedTargetPeers();
        if (targets.Count == 0)
        {
            if (_popupForm.Visible)
            {
                _notifyIcon.ShowBalloonTip(1800, "IPTalker", "Konuşmak için önce en az bir hedef cihaz veya grup seçin.", ToolTipIcon.Info);
            }
            return;
        }

        bool dictationOnly = _popupForm.IsMessagesTabActive &&
                             _settings.SttEnabled &&
                             _settings.SttDictationOnlyInMessagesTab &&
                             _transcription.IsModelAvailable();

        if (_audio.StartTransmitting(targets, sendLiveAudio: !dictationOnly))
        {
            _popupForm.SetTransmittingState(true, targets.Count, dictationOnly);
            UpdateTrayIconState();
        }
    }

    private void StopPushToTalk()
    {
        if (!_audio.IsTransmitting)
            return;

        _audio.StopTransmitting();
        _popupForm.SetTransmittingState(false, 0);
        _popupForm.UpdateVuLevel(0f, isTx: false);
        UpdateTrayIconState();
    }

    private void RefreshSpeakerUi()
    {
        var names = new List<string>();
        foreach (var id in _activeSpeakerIds)
        {
            if (_discovery.TryGetPeer(id, out var peer) && peer is not null)
                names.Add(peer.DisplayName);
            else
                names.Add("Bilinmeyen");
        }

        _popupForm.SetIncomingSpeakers(names);

        bool allowOverlay = !_popupForm.Visible && _settings.ShowOverlayHud && !_settings.DoNotDisturb;
        _overlayForm.UpdateSpeakers(names, allowOverlay);
    }

    private void UpdateTrayIconState()
    {
        TrayVisualState state;
        if (_settings.DoNotDisturb)
            state = TrayVisualState.DoNotDisturb;
        else if (_audio.IsTransmitting)
            state = TrayVisualState.Transmitting;
        else if (_activeSpeakerIds.Count > 0)
            state = TrayVisualState.Receiving;
        else
            state = TrayVisualState.Idle;

        _notifyIcon.Icon = _iconFactory.GetIcon(state);
    }

    private void TogglePopup()
    {
        if (_popupForm.Visible)
            _popupForm.Hide();
        else
            ShowPopup();
    }

    private void ShowPopup()
    {
        if (!_popupForm.Visible)
        {
            _popupForm.PositionNearTray();
            _popupForm.Show();
        }
        _popupForm.BringToFront();
        _popupForm.Activate();
    }

    private void ToggleDnd()
    {
        _settings.DoNotDisturb = !_settings.DoNotDisturb;
        _settingsStore.Save(_settings);
        _dndMenuItem.Checked = _settings.DoNotDisturb;
        _popupForm.SetDoNotDisturb(_settings.DoNotDisturb);
        ApplySettingsToServices();
        RefreshSpeakerUi();
        UpdateTrayIconState();
    }

    private void OpenSettings()
    {
        if (_isSettingsOpen)
            return;

        _isSettingsOpen = true;
        _hotkey.IsSuspended = true;
        bool wasTopMost = _popupForm.TopMost;
        _popupForm.TopMost = false;
        try
        {
            using var dlg = new SettingsForm(_settings, _transcription);
            dlg.Shown += (_, _) =>
            {
                dlg.Activate();
                dlg.BringToFront();
            };
            var owner = _popupForm.Visible ? (IWin32Window)_popupForm : null;
            if (dlg.ShowDialog(owner) == DialogResult.OK)
            {
                var updated = dlg.ResultSettings;
                _settings.DisplayName = updated.DisplayName;
                _settings.InputDeviceIndex = updated.InputDeviceIndex;
                _settings.OutputDeviceIndex = updated.OutputDeviceIndex;
                _settings.OutputVolume = updated.OutputVolume;
                _settings.RogerBeepEnabled = updated.RogerBeepEnabled;
                _settings.NoiseGateEnabled = updated.NoiseGateEnabled;
                _settings.ShowOverlayHud = updated.ShowOverlayHud;
                _settings.AutoPopupOnIncoming = updated.AutoPopupOnIncoming;
                _settings.RoomSecret = updated.RoomSecret;
                _settings.IsHubEnabled = updated.IsHubEnabled;
                _settings.HubIpAddress = updated.HubIpAddress;
                _settings.SttEnabled = updated.SttEnabled;
                _settings.SttModelPreset = updated.SttModelPreset;
                _settings.SttCustomModelPath = updated.SttCustomModelPath;
                _settings.SttLanguage = updated.SttLanguage;
                _settings.SttDictationOnlyInMessagesTab = updated.SttDictationOnlyInMessagesTab;

                _settingsStore.Save(_settings);
                ApplySettingsToServices();
                RefreshSpeakerUi();
            }
        }
        finally
        {
            _popupForm.TopMost = wasTopMost;
            _hotkey.IsSuspended = false;
            _isSettingsOpen = false;
        }
    }

    private void ToggleStartup()
    {
        bool target = !StartupHelper.IsEnabled();
        if (StartupHelper.SetEnabled(target))
        {
            _startupMenuItem.Checked = target;
        }
        else
        {
            ShowBalloonError("Başlangıç Ayarı", "Windows başlangıç kaydı güncellenemedi.");
        }
    }

    private void CheckFirewallOnFirstRun()
    {
        if (_settings.FirewallPrompted)
            return;

        _settings.FirewallPrompted = true;
        _settingsStore.Save(_settings);

        if (!FirewallHelper.AreRulesPresent())
        {
            RunFirewallSetup(interactive: false);
        }
    }

    private void RunFirewallSetup(bool interactive)
    {
        if (!interactive && FirewallHelper.AreRulesPresent())
            return;

        var (success, message) = FirewallHelper.AddFirewallRules();
        if (interactive)
        {
            MessageBox.Show(message, "Güvenlik Duvarı", MessageBoxButtons.OK,
                success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        else if (!success)
        {
            _notifyIcon.ShowBalloonTip(3000, "IPTalker Güvenlik Duvarı", message, ToolTipIcon.Warning);
        }
    }

    private void ShowBalloonError(string title, string message)
    {
        _notifyIcon.ShowBalloonTip(3000, title, message, ToolTipIcon.Warning);
    }

    private void BeginOnUi(Action action)
    {
        if (_exiting || _popupForm.IsDisposed || !_popupForm.IsHandleCreated)
            return;

        try
        {
            _popupForm.BeginInvoke(action);
        }
        catch
        {
        }
    }

    private void ExitApplication()
    {
        if (_exiting)
            return;
        _exiting = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();

        _hotkey.Dispose();
        _transcription.Dispose();
        _fileTransfer.Dispose();
        _chatService.Dispose();
        _audio.Dispose();
        _discovery.Dispose();

        _overlayForm.Close();
        _overlayForm.Dispose();

        _popupForm.AllowRealClose = true;
        _popupForm.Close();
        _popupForm.Dispose();

        _iconFactory.Dispose();
        ExitThread();
    }
}
