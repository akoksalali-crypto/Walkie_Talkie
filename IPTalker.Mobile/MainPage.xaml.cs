using System.Collections.ObjectModel;
using System.ComponentModel;
using IPTalker.Mobile.Models;
using IPTalker.Mobile.Services;
using IPTalker.Models;
using IPTalker.Services;

namespace IPTalker.Mobile;

public partial class MainPage : ContentPage
{
    public sealed class PeerRow : INotifyPropertyChanged
    {
        private bool _isSelected;
        public PeerInfo Peer { get; init; } = null!;
        public string Title => Peer.IsSpeaking ? $"🎙️ {Peer.DisplayName}" : Peer.DisplayName;
        public string Subtitle => Peer.IpAddress;
        public string Badge
        {
            get
            {
                if (Peer.IsHub && Peer.IsRelayed) return "HUB • Köprü";
                if (Peer.IsHub) return "HUB";
                if (Peer.IsRelayed) return "Köprü";
                return "LAN";
            }
        }
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class MessageRow
    {
        public string Header { get; init; } = string.Empty;
        public Color HeaderColor { get; init; } = Colors.LightBlue;
        public string Body { get; init; } = string.Empty;
        public string StatusText { get; init; } = string.Empty;
        public bool HasStatus => !string.IsNullOrEmpty(StatusText);
        public Color CardBg { get; init; } = Color.FromArgb("#2C2C3A");
        public Guid TransferId { get; init; }
        public string? SavedFilePath { get; init; }
        public bool CanAccept { get; init; }
        public bool CanOpen { get; init; }
        public bool HasFileActions => CanAccept || CanOpen;
    }

    private readonly MobileSettings _settings;
    private readonly AudioCrypto _crypto;
    private readonly NetworkDiscoveryService _discovery;
    private readonly UdpAudioTransport _transport;
    private readonly ChatService _chat;
    private readonly FileTransferService _fileTransfer;
    private readonly IMobileAudioEngine _audioEngine;

    private readonly ObservableCollection<PeerRow> _peerRows = new();
    private readonly ObservableCollection<MessageRow> _messageRows = new();
    private readonly HashSet<Guid> _selectedPeerIds = new();

    private bool _started;
    private bool _isTransmitting;
    private bool _showingMessagesTab;
    private int _unreadCount;
    private IReadOnlyList<Guid> _activeSpeakers = Array.Empty<Guid>();

    public MainPage(
        MobileSettings settings,
        AudioCrypto crypto,
        NetworkDiscoveryService discovery,
        UdpAudioTransport transport,
        ChatService chat,
        FileTransferService fileTransfer,
        IMobileAudioEngine audioEngine)
    {
        InitializeComponent();
        _settings = settings;
        _crypto = crypto;
        _discovery = discovery;
        _transport = transport;
        _chat = chat;
        _fileTransfer = fileTransfer;
        _audioEngine = audioEngine;

        PeersListView.ItemsSource = _peerRows;
        MessagesListView.ItemsSource = _messageRows;

        WireEvents();
        ApplySettings();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_started)
        {
            _started = true;
            _discovery.Start();
            _transport.Start();
            _fileTransfer.Start();
            _audioEngine.StartPlayback();
            RefreshMessages();
            RefreshDndVisual();
        }
    }

    private void WireEvents()
    {
        _discovery.PeersChanged += () => MainThread.BeginInvokeOnMainThread(RefreshPeers);
        _discovery.NetworkError += msg => MainThread.BeginInvokeOnMainThread(() => _ = DisplayAlert("Ağ Hatası", msg, "Tamam"));
        _transport.TransportError += msg => MainThread.BeginInvokeOnMainThread(() => _ = DisplayAlert("Ses Hatası", msg, "Tamam"));
        _audioEngine.AudioError += msg => MainThread.BeginInvokeOnMainThread(() => _ = DisplayAlert("Ses Cihazı", msg, "Tamam"));
        _fileTransfer.TransferError += msg => MainThread.BeginInvokeOnMainThread(() => _ = DisplayAlert("Dosya Hatası", msg, "Tamam"));

        _transport.PcmAudioReceived += (_, pcm) => _audioEngine.EnqueuePcm16(pcm);
        _audioEngine.PcmCaptured += pcm => _transport.SendPcmFrame(pcm);

        _transport.ActiveSpeakersChanged += ids => MainThread.BeginInvokeOnMainThread(() =>
        {
            _activeSpeakers = ids;
            UpdateBannerAndDot();
        });

        _chat.MessagesChanged += () => MainThread.BeginInvokeOnMainThread(RefreshMessages);
        _chat.IncomingTextNotification += (_, _) => MainThread.BeginInvokeOnMainThread(IncrementUnreadIfNeeded);
        _fileTransfer.IncomingFileOfferNotification += (_, _, _) => MainThread.BeginInvokeOnMainThread(IncrementUnreadIfNeeded);
    }

    private void ApplySettings()
    {
        _crypto.UpdateSecret(_settings.RoomSecret);
        _discovery.Configure(_settings.DeviceId, _settings.DisplayName, _transport.AudioPort, isHubEnabled: false, _settings.HubIpAddress);
        _transport.Configure(_settings.DeviceId, _settings.DoNotDisturb, _settings.HubIpAddress);
        _chat.Configure(_settings.DeviceId, _settings.DisplayName);
        _fileTransfer.Configure(_settings.DeviceId, _settings.DisplayName, isHubEnabled: false, _settings.HubIpAddress);
    }

    private void RefreshPeers()
    {
        var peers = _discovery.GetActivePeers();
        _peerRows.Clear();
        foreach (var peer in peers)
        {
            _peerRows.Add(new PeerRow
            {
                Peer = peer,
                IsSelected = _selectedPeerIds.Contains(peer.DeviceId)
            });
        }
        UpdateBannerAndDot();
    }

    private void RefreshMessages()
    {
        var msgs = _chat.GetMessages();
        _messageRows.Clear();
        foreach (var m in msgs)
        {
            if (m.Kind == ChatMessageKind.Text)
            {
                string prefix = m.IsVoiceTranscript ? "🎙️ " : string.Empty;
                _messageRows.Add(new MessageRow
                {
                    Header = m.IsOutgoing
                        ? $"{prefix}Siz → {m.TargetLabel} • {m.TimestampLocal:HH:mm}"
                        : $"{prefix}{m.SenderName} • {m.TimestampLocal:HH:mm}",
                    HeaderColor = m.IsVoiceTranscript
                        ? Color.FromArgb("#C4B5FD")
                        : (m.IsOutgoing ? Color.FromArgb("#93C5FD") : Color.FromArgb("#86EFAC")),
                    Body = m.Text,
                    CardBg = m.IsVoiceTranscript ? Color.FromArgb("#312E58") : (m.IsOutgoing ? Color.FromArgb("#263858") : Color.FromArgb("#2C2C3A"))
                });
            }
            else
            {
                _messageRows.Add(new MessageRow
                {
                    Header = m.IsOutgoing
                        ? $"Dosya → {m.TargetLabel} • {m.TimestampLocal:HH:mm}"
                        : $"Dosya: {m.SenderName} • {m.TimestampLocal:HH:mm}",
                    HeaderColor = Color.FromArgb("#FDE047"),
                    Body = $"{m.FileName} ({FileTransferService.FormatFileSize(m.FileSize)})",
                    StatusText = m.StatusNote ?? string.Empty,
                    CardBg = m.IsOutgoing ? Color.FromArgb("#26344E") : Color.FromArgb("#2E2E3C"),
                    TransferId = m.TransferId,
                    SavedFilePath = m.SavedFilePath,
                    CanAccept = !m.IsOutgoing && m.TransferState == FileTransferState.Pending,
                    CanOpen = !m.IsOutgoing && m.TransferState == FileTransferState.Completed && !string.IsNullOrEmpty(m.SavedFilePath)
                });
            }
        }

        if (_messageRows.Count > 0)
        {
            MessagesListView.ScrollTo(_messageRows.Count - 1, position: ScrollToPosition.End, animate: false);
        }
    }

    private void IncrementUnreadIfNeeded()
    {
        if (!_showingMessagesTab)
        {
            _unreadCount++;
            BtnTabMessages.Text = $"Mesajlar ({_unreadCount})";
        }
    }

    private IReadOnlyList<PeerInfo> GetSelectedPeers()
    {
        return _peerRows.Where(r => _selectedPeerIds.Contains(r.Peer.DeviceId)).Select(r => r.Peer).ToList();
    }

    private string GetSelectedTargetLabel(IReadOnlyList<PeerInfo> targets)
    {
        if (targets.Count == 1) return targets[0].DisplayName;
        return targets.Count > 1 ? $"{targets.Count} cihaz" : string.Empty;
    }

    private void UpdateBannerAndDot()
    {
        if (_activeSpeakers.Count > 0 && !_settings.DoNotDisturb)
        {
            var names = _activeSpeakers.Select(id => _discovery.TryGetPeer(id, out var p) && p is not null ? p.DisplayName : "Bilinmeyen");
            LblBanner.Text = $"Konuşuyor: {string.Join(", ", names)}";
            LblBanner.TextColor = Color.FromArgb("#FECACA");
            StatusDot.Fill = Color.FromArgb("#EF4444");
            return;
        }

        if (_settings.DoNotDisturb)
        {
            LblBanner.Text = $"Sessiz Mod • {_peerRows.Count} cihaz çevrimiçi";
            LblBanner.TextColor = Color.FromArgb("#A5A5B4");
            StatusDot.Fill = Color.FromArgb("#71717A");
            return;
        }

        int selectedCount = GetSelectedPeers().Count;
        LblBanner.Text = $"Hazır • {_peerRows.Count} cihaz çevrimiçi ({selectedCount} seçili)";
        LblBanner.TextColor = Color.FromArgb("#B4BACD");
        StatusDot.Fill = _isTransmitting ? Color.FromArgb("#3B82F6") : Color.FromArgb("#22C55E");
    }

    private void RefreshDndVisual()
    {
        BtnDnd.BackgroundColor = _settings.DoNotDisturb ? Color.FromArgb("#991B1B") : Color.FromArgb("#30303E");
        BtnDnd.Text = _settings.DoNotDisturb ? "Sessiz ✓" : "Sessiz";
        UpdateBannerAndDot();
    }

    private void OnPeerCheckChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (sender is CheckBox cb && cb.BindingContext is PeerRow row)
        {
            if (e.Value) _selectedPeerIds.Add(row.Peer.DeviceId);
            else _selectedPeerIds.Remove(row.Peer.DeviceId);
            UpdateBannerAndDot();
        }
    }

    private void OnSelectAllClicked(object? sender, EventArgs e)
    {
        foreach (var row in _peerRows)
        {
            _selectedPeerIds.Add(row.Peer.DeviceId);
            row.IsSelected = true;
        }
        UpdateBannerAndDot();
    }

    private void OnClearSelectionClicked(object? sender, EventArgs e)
    {
        _selectedPeerIds.Clear();
        foreach (var row in _peerRows)
            row.IsSelected = false;
        UpdateBannerAndDot();
    }

    private void OnPeersTabClicked(object? sender, EventArgs e)
    {
        _showingMessagesTab = false;
        PeersPanel.IsVisible = true;
        MessagesPanel.IsVisible = false;
        BtnTabPeers.BackgroundColor = Color.FromArgb("#3B82F6");
        BtnTabPeers.TextColor = Colors.White;
        BtnTabMessages.BackgroundColor = Color.FromArgb("#2A2A36");
        BtnTabMessages.TextColor = Color.FromArgb("#BFC3D2");
    }

    private void OnMessagesTabClicked(object? sender, EventArgs e)
    {
        _showingMessagesTab = true;
        _unreadCount = 0;
        BtnTabMessages.Text = "Mesajlar";
        PeersPanel.IsVisible = false;
        MessagesPanel.IsVisible = true;
        BtnTabMessages.BackgroundColor = Color.FromArgb("#3B82F6");
        BtnTabMessages.TextColor = Colors.White;
        BtnTabPeers.BackgroundColor = Color.FromArgb("#2A2A36");
        BtnTabPeers.TextColor = Color.FromArgb("#BFC3D2");
    }

    private async void OnPttPressed(object? sender, EventArgs e)
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Microphone>();
            if (status != PermissionStatus.Granted)
            {
                await DisplayAlert("Mikrofon İzni", "Ses göndermek için mikrofon izni gereklidir.", "Tamam");
                return;
            }
        }

        var targets = GetSelectedPeers();
        if (targets.Count == 0)
        {
            await DisplayAlert("Hedef Seçilmedi", "Lütfen Cihazlar sekmesinden en az bir hedef seçin.", "Tamam");
            return;
        }

        _isTransmitting = true;
        BtnPtt.BackgroundColor = Color.FromArgb("#3B82F6");
        BtnPtt.Text = $"İLETİLİYOR... ({targets.Count} hedef)";
        StatusDot.Fill = Color.FromArgb("#3B82F6");

        _transport.StartTransmitting(targets);
        _audioEngine.StartCapture();
    }

    private void OnPttReleased(object? sender, EventArgs e)
    {
        if (!_isTransmitting)
            return;

        _isTransmitting = false;
        _audioEngine.StopCapture();
        _transport.StopTransmitting();
        BtnPtt.BackgroundColor = Color.FromArgb("#2E2E3A");
        BtnPtt.Text = "BAS VE KONUŞ";
        UpdateBannerAndDot();
    }

    private void OnSendTextClicked(object? sender, EventArgs e)
    {
        var text = TxtMessage.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
            return;

        var targets = GetSelectedPeers();
        var (ok, err) = _chat.SendTextMessage(text, targets, GetSelectedTargetLabel(targets));
        if (!ok && !string.IsNullOrEmpty(err))
        {
            _ = DisplayAlert("Mesaj Gönderilemedi", err, "Tamam");
            return;
        }
        TxtMessage.Text = string.Empty;
    }

    private async void OnSendFileClicked(object? sender, EventArgs e)
    {
        var targets = GetSelectedPeers();
        if (targets.Count == 0)
        {
            await DisplayAlert("Hedef Seçilmedi", "Dosya göndermek için önce en az bir hedef cihaz seçin.", "Tamam");
            return;
        }

        var result = await FilePicker.Default.PickMultipleAsync();
        if (result is null)
            return;

        var paths = result.Select(f => f.FullPath).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).ToList();
        if (paths.Count > 0)
        {
            await _fileTransfer.SendFilesAsync(paths, targets, GetSelectedTargetLabel(targets));
        }
    }

    private void OnAcceptFileClicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is Guid transferId)
            _ = _fileTransfer.AcceptFileAsync(transferId);
    }

    private void OnRejectFileClicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is Guid transferId)
            _fileTransfer.RejectFile(transferId);
    }

    private async void OnShareFileClicked(object? sender, EventArgs e)
    {
        if (sender is Button btn && btn.CommandParameter is string path && File.Exists(path))
        {
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = Path.GetFileName(path),
                File = new ShareFile(path)
            });
        }
    }

    private void OnDndClicked(object? sender, EventArgs e)
    {
        _settings.DoNotDisturb = !_settings.DoNotDisturb;
        _settings.Save();
        ApplySettings();
        RefreshDndVisual();
    }

    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new SettingsPage(_settings, ApplySettings));
    }
}
