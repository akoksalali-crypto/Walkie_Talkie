using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using IPTalker.Models;
using IPTalker.Services;

namespace IPTalker.UI;

/// <summary>
/// Compact, dark-mode system-tray popup form with peer/group selection, Messages & File Sharing tab,
/// Drag & Drop, hotkey capture, VU meter, and Push-to-Talk button.
/// </summary>
public sealed class MainPopupForm : Form
{
    private enum ActiveTab
    {
        Peers,
        Groups,
        Messages
    }

    private sealed class FileCardControls
    {
        public Panel Card { get; init; } = null!;
        public Label StatusLabel { get; init; } = null!;
        public ProgressBar Progress { get; init; } = null!;
        public FlowLayoutPanel ActionsPanel { get; init; } = null!;
        public ChatMessage LastSnapshot { get; set; } = null!;
    }

    private readonly GroupManager _groupManager;
    private readonly HashSet<Guid> _selectedPeerIds = new();
    private readonly Dictionary<Guid, FileCardControls> _fileCardMap = new();
    private Guid? _activeGroupId;
    private List<PeerInfo> _latestPeers = new();
    private List<string> _incomingSpeakers = new();
    private List<ChatMessage> _latestMessages = new();
    private int _unreadMessages;
    private ActiveTab _currentTab = ActiveTab.Peers;

    private bool _isTransmitting;
    private bool _dictationModeAvailable;
    private bool _isDnd;
    private bool _isCapturingHotkey;
    private bool _suppressItemCheck;
    private float _vuLevel;
    private bool _vuIsTx;
    private bool _dragging;
    private Point _dragStart;

    // UI Controls
    private Panel _headerPanel = null!;
    private Panel _statusDot = null!;
    private Button _btnDnd = null!;
    private Button _btnSettings = null!;
    private Button _btnClose = null!;
    private Label _lblBanner = null!;

    private Button _btnTabPeers = null!;
    private Button _btnTabGroups = null!;
    private Button _btnTabMessages = null!;

    private Panel _peersPanel = null!;
    private Panel _groupsPanel = null!;
    private Panel _messagesPanel = null!;

    private CheckedListBox _chkPeers = null!;
    private ListBox _lstGroups = null!;
    private Label _lblGroupInfo = null!;

    private FlowLayoutPanel _feedPanel = null!;
    private TextBox _txtMessage = null!;

    private Button _btnHotkey = null!;
    private Panel _vuPanel = null!;
    private Button _btnPtt = null!;

    public bool AllowRealClose { get; set; }
    public bool IsMessagesTabActive => Visible && _currentTab == ActiveTab.Messages;

    public event Action? PttHoldStarted;
    public event Action? PttHoldEnded;
    public event Action? SettingsRequested;
    public event Action? DndToggleRequested;
    public event Action<Keys, Keys>? HotkeyChanged;
    public event Action<bool>? HotkeyCaptureStateChanged;

    public event Action<string>? TextMessageSendRequested;
    public event Action<IReadOnlyList<string>>? FilesSendRequested;
    public event Action<Guid>? FileAcceptRequested;
    public event Action<Guid>? FileRejectRequested;
    public event Action<Guid>? FileCancelRequested;
    public event Action? ClearMessagesRequested;

    private sealed class PeerListItem
    {
        public PeerInfo Peer { get; init; } = null!;
        public override string ToString()
        {
            var badges = new List<string>();
            if (Peer.IsSpeaking) badges.Add("KONUŞUYOR");
            if (Peer.IsHub) badges.Add("HUB");
            if (Peer.IsRelayed) badges.Add("Köprü");
            string suffix = badges.Count > 0 ? $" [{string.Join(", ", badges)}]" : string.Empty;
            return $"{Peer.DisplayName}  ({Peer.IpAddress}){suffix}";
        }
    }

    private sealed class GroupListItem
    {
        public TargetGroup Group { get; init; } = null!;
        public int OnlineCount { get; init; }
        public override string ToString() => $"{Group.Name}   ({OnlineCount}/{Group.MemberDeviceIds.Count} çevrimiçi)";
    }

    public MainPopupForm(GroupManager groupManager)
    {
        _groupManager = groupManager;
        InitializeUi();
        RefreshGroupsList();
    }

    private void InitializeUi()
    {
        Text = "IPTalker";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(26, 26, 33);
        ForeColor = Color.FromArgb(240, 240, 245);
        Font = new Font("Segoe UI", 9f);
        Size = new Size(404, 570);
        DoubleBuffered = true;
        KeyPreview = true;
        AllowDrop = true;

        DragEnter += OnFormDragEnter;
        DragDrop += OnFormDragDrop;

        Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(58, 58, 72), 1.5f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        };

        // Header Bar
        _headerPanel = new Panel
        {
            Location = new Point(1, 1),
            Size = new Size(Width - 2, 42),
            BackColor = Color.FromArgb(34, 34, 44)
        };
        _headerPanel.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStart = e.Location;
            }
        };
        _headerPanel.MouseMove += (_, e) =>
        {
            if (_dragging)
                Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
        };
        _headerPanel.MouseUp += (_, _) => _dragging = false;

        _statusDot = new Panel
        {
            Location = new Point(14, 15),
            Size = new Size(12, 12),
            BackColor = Color.FromArgb(34, 34, 44)
        };
        _statusDot.Paint += OnStatusDotPaint;

        var lblTitle = new Label
        {
            Location = new Point(32, 10),
            Size = new Size(180, 22),
            Text = "IPTalker",
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.White
        };
        lblTitle.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) { _dragging = true; _dragStart = new Point(e.X + 32, e.Y + 10); }
        };
        lblTitle.MouseMove += (_, e) =>
        {
            if (_dragging) Location = new Point(Left + e.X + 32 - _dragStart.X, Top + e.Y + 10 - _dragStart.Y);
        };
        lblTitle.MouseUp += (_, _) => _dragging = false;

        _btnDnd = CreateHeaderButton("Sessiz", 254, 8, 58, 26);
        _btnDnd.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
        _btnDnd.Click += (_, _) => DndToggleRequested?.Invoke();

        _btnSettings = CreateHeaderButton("Ayar", 316, 8, 46, 26);
        _btnSettings.Font = new Font("Segoe UI", 8f);
        _btnSettings.Click += (_, _) => SettingsRequested?.Invoke();

        _btnClose = CreateHeaderButton("✕", 366, 8, 28, 26);
        _btnClose.Click += (_, _) => Hide();

        _headerPanel.Controls.Add(_statusDot);
        _headerPanel.Controls.Add(lblTitle);
        _headerPanel.Controls.Add(_btnDnd);
        _headerPanel.Controls.Add(_btnSettings);
        _headerPanel.Controls.Add(_btnClose);
        Controls.Add(_headerPanel);

        // Status / Incoming Speaker Banner
        _lblBanner = new Label
        {
            Location = new Point(12, 50),
            Size = new Size(Width - 24, 28),
            BackColor = Color.FromArgb(36, 36, 46),
            ForeColor = Color.FromArgb(180, 186, 204),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Text = "Hazır • 0 cihaz çevrimiçi"
        };
        Controls.Add(_lblBanner);

        // 3 Tab Buttons (Cihazlar | Gruplar | Mesajlar)
        int tabWidth = (Width - 24 - 8) / 3; // 3 tabs, 4px gap each
        _btnTabPeers = CreateTabButton("Cihazlar", 12, 86, tabWidth, active: true);
        _btnTabPeers.Click += (_, _) => SwitchTab(ActiveTab.Peers);

        _btnTabGroups = CreateTabButton("Gruplar", 12 + tabWidth + 4, 86, tabWidth, active: false);
        _btnTabGroups.Click += (_, _) => SwitchTab(ActiveTab.Groups);

        _btnTabMessages = CreateTabButton("Mesajlar", 12 + (tabWidth + 4) * 2, 86, Width - 12 - (12 + (tabWidth + 4) * 2), active: false);
        _btnTabMessages.Click += (_, _) => SwitchTab(ActiveTab.Messages);

        Controls.Add(_btnTabPeers);
        Controls.Add(_btnTabGroups);
        Controls.Add(_btnTabMessages);

        int contentTop = 122;
        int contentHeight = 278;
        int contentWidth = Width - 24;

        // Peers Tab Panel
        _peersPanel = new Panel
        {
            Location = new Point(12, contentTop),
            Size = new Size(contentWidth, contentHeight),
            BackColor = Color.FromArgb(26, 26, 33)
        };

        _chkPeers = new CheckedListBox
        {
            Location = new Point(0, 0),
            Size = new Size(contentWidth, contentHeight - 36),
            BackColor = Color.FromArgb(35, 35, 45),
            ForeColor = Color.FromArgb(240, 240, 245),
            BorderStyle = BorderStyle.FixedSingle,
            CheckOnClick = true,
            IntegralHeight = false,
            Font = new Font("Segoe UI", 9f)
        };
        _chkPeers.ItemCheck += OnPeerItemCheck;

        var btnSelectAll = CreateSmallButton("Tümünü Seç", 0, contentHeight - 30, 108);
        btnSelectAll.Click += (_, _) => SelectAllPeers();

        var btnClear = CreateSmallButton("Temizle", 114, contentHeight - 30, 86);
        btnClear.Click += (_, _) => ClearPeerSelection();

        var btnCreateGroup = CreateSmallButton("+ Grup Oluştur", 206, contentHeight - 30, contentWidth - 206, Color.FromArgb(46, 94, 175));
        btnCreateGroup.Click += OnCreateGroupClick;

        _peersPanel.Controls.Add(_chkPeers);
        _peersPanel.Controls.Add(btnSelectAll);
        _peersPanel.Controls.Add(btnClear);
        _peersPanel.Controls.Add(btnCreateGroup);
        Controls.Add(_peersPanel);

        // Groups Tab Panel
        _groupsPanel = new Panel
        {
            Location = new Point(12, contentTop),
            Size = new Size(contentWidth, contentHeight),
            BackColor = Color.FromArgb(26, 26, 33),
            Visible = false
        };

        _lstGroups = new ListBox
        {
            Location = new Point(0, 0),
            Size = new Size(contentWidth, contentHeight - 64),
            BackColor = Color.FromArgb(35, 35, 45),
            ForeColor = Color.FromArgb(240, 240, 245),
            BorderStyle = BorderStyle.FixedSingle,
            IntegralHeight = false,
            Font = new Font("Segoe UI", 9.5f)
        };
        _lstGroups.SelectedIndexChanged += OnGroupSelected;

        _lblGroupInfo = new Label
        {
            Location = new Point(0, contentHeight - 60),
            Size = new Size(contentWidth, 22),
            ForeColor = Color.FromArgb(160, 165, 185),
            Font = new Font("Segoe UI", 8f),
            Text = "Tek tıkla grup seçerek gruptaki aktif cihazlara konuşun."
        };

        var btnDeleteGroup = CreateSmallButton("Seçili Grubu Sil", 0, contentHeight - 30, 148, Color.FromArgb(127, 29, 29));
        btnDeleteGroup.Click += OnDeleteGroupClick;

        _groupsPanel.Controls.Add(_lstGroups);
        _groupsPanel.Controls.Add(_lblGroupInfo);
        _groupsPanel.Controls.Add(btnDeleteGroup);
        Controls.Add(_groupsPanel);

        // Messages & File Sharing Tab Panel
        _messagesPanel = new Panel
        {
            Location = new Point(12, contentTop),
            Size = new Size(contentWidth, contentHeight),
            BackColor = Color.FromArgb(26, 26, 33),
            Visible = false
        };

        var lblFeedHint = new Label
        {
            Location = new Point(0, 0),
            Size = new Size(contentWidth - 68, 20),
            ForeColor = Color.FromArgb(150, 156, 174),
            Font = new Font("Segoe UI", 7.8f),
            Text = "Seçili hedeflere mesaj veya sürükle-bırak ile dosya gönderin."
        };

        var btnClearFeed = CreateSmallButton("Temizle", contentWidth - 66, 0, 66, Color.FromArgb(44, 44, 56));
        btnClearFeed.Height = 20;
        btnClearFeed.Font = new Font("Segoe UI", 7.5f);
        btnClearFeed.Click += (_, _) => ClearMessagesRequested?.Invoke();

        _feedPanel = new FlowLayoutPanel
        {
            Location = new Point(0, 24),
            Size = new Size(contentWidth, contentHeight - 60),
            BackColor = Color.FromArgb(32, 32, 42),
            BorderStyle = BorderStyle.FixedSingle,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(6)
        };

        var btnAttach = CreateSmallButton("Dosya", 0, contentHeight - 30, 62, Color.FromArgb(52, 54, 70));
        btnAttach.Height = 28;
        btnAttach.Click += OnAttachFileClick;

        _txtMessage = new TextBox
        {
            Location = new Point(66, contentHeight - 28),
            Size = new Size(contentWidth - 138, 24),
            BackColor = Color.FromArgb(42, 42, 54),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "Mesaj yazın (Enter)..."
        };
        _txtMessage.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                SubmitTextMessage();
            }
        };

        var btnSendMsg = CreateSmallButton("Gönder", contentWidth - 68, contentHeight - 30, 68, Color.FromArgb(59, 130, 246));
        btnSendMsg.Height = 28;
        btnSendMsg.Click += (_, _) => SubmitTextMessage();

        _messagesPanel.Controls.Add(lblFeedHint);
        _messagesPanel.Controls.Add(btnClearFeed);
        _messagesPanel.Controls.Add(_feedPanel);
        _messagesPanel.Controls.Add(btnAttach);
        _messagesPanel.Controls.Add(_txtMessage);
        _messagesPanel.Controls.Add(btnSendMsg);
        Controls.Add(_messagesPanel);

        // Hotkey Selector
        var lblHotkeyTitle = new Label
        {
            Location = new Point(12, 408),
            Size = new Size(125, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(185, 190, 206),
            Text = "Bas-Konuş Tuşu:"
        };

        _btnHotkey = new Button
        {
            Location = new Point(140, 408),
            Size = new Size(Width - 152, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(42, 42, 54),
            ForeColor = Color.FromArgb(147, 197, 253),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Text = "F9"
        };
        _btnHotkey.FlatAppearance.BorderColor = Color.FromArgb(66, 66, 84);
        _btnHotkey.FlatAppearance.BorderSize = 1;
        _btnHotkey.Click += (_, _) => BeginHotkeyCapture();

        Controls.Add(lblHotkeyTitle);
        Controls.Add(_btnHotkey);

        // VU Meter
        _vuPanel = new Panel
        {
            Location = new Point(12, 444),
            Size = new Size(Width - 24, 14),
            BackColor = Color.FromArgb(35, 35, 45)
        };
        _vuPanel.Paint += OnVuPanelPaint;
        Controls.Add(_vuPanel);

        // Large Push-to-Talk Button
        _btnPtt = new Button
        {
            Location = new Point(12, 468),
            Size = new Size(Width - 24, 86),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(46, 46, 58),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
            Text = "BAS VE KONUŞ",
            Cursor = Cursors.Hand
        };
        _btnPtt.FlatAppearance.BorderColor = Color.FromArgb(72, 72, 92);
        _btnPtt.FlatAppearance.BorderSize = 1;
        _btnPtt.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                PttHoldStarted?.Invoke();
        };
        _btnPtt.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                PttHoldEnded?.Invoke();
        };
        _btnPtt.MouseLeave += (_, _) =>
        {
            if (_isTransmitting && (MouseButtons & MouseButtons.Left) == MouseButtons.Left)
                PttHoldEnded?.Invoke();
        };

        Controls.Add(_btnPtt);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowRealClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            CancelHotkeyCapture();
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && _currentTab == ActiveTab.Messages && _unreadMessages > 0)
        {
            _unreadMessages = 0;
            UpdateMessagesTabCaption();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_isCapturingHotkey)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;

            if (e.KeyCode == Keys.Escape)
            {
                CancelHotkeyCapture();
                return;
            }

            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or
                Keys.LControlKey or Keys.RControlKey or Keys.LShiftKey or Keys.RShiftKey or
                Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin)
            {
                return;
            }

            _isCapturingHotkey = false;
            HotkeyCaptureStateChanged?.Invoke(false);
            UpdateHotkeyDisplay(e.Modifiers, e.KeyCode);
            HotkeyChanged?.Invoke(e.Modifiers, e.KeyCode);
            return;
        }

        base.OnKeyDown(e);
    }

    public void PositionNearTray()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    public void UpdatePeers(IReadOnlyList<PeerInfo> peers)
    {
        _latestPeers = peers.ToList();

        if (_activeGroupId.HasValue)
        {
            var grp = _groupManager.GetGroups().FirstOrDefault(g => g.Id == _activeGroupId.Value);
            if (grp is not null)
            {
                _selectedPeerIds.Clear();
                foreach (var id in grp.MemberDeviceIds)
                    _selectedPeerIds.Add(id);
            }
        }

        _suppressItemCheck = true;
        try
        {
            _chkPeers.Items.Clear();
            foreach (var peer in _latestPeers)
            {
                bool isChecked = _selectedPeerIds.Contains(peer.DeviceId);
                _chkPeers.Items.Add(new PeerListItem { Peer = peer }, isChecked);
            }
        }
        finally
        {
            _suppressItemCheck = false;
        }

        RefreshGroupsList();
        UpdateBanner();
    }

    public IReadOnlyList<PeerInfo> GetSelectedTargetPeers()
    {
        return _latestPeers.Where(p => _selectedPeerIds.Contains(p.DeviceId)).ToList();
    }

    public string GetSelectedTargetLabel()
    {
        if (_activeGroupId.HasValue)
        {
            var grp = _groupManager.GetGroups().FirstOrDefault(g => g.Id == _activeGroupId.Value);
            if (grp is not null)
                return grp.Name;
        }

        var selected = GetSelectedTargetPeers();
        if (selected.Count == 1)
            return selected[0].DisplayName;
        return selected.Count > 1 ? $"{selected.Count} cihaz" : string.Empty;
    }

    public void IncrementUnreadIfNotViewingMessages()
    {
        if (Visible && _currentTab == ActiveTab.Messages)
            return;
        _unreadMessages++;
        UpdateMessagesTabCaption();
    }

    public void UpdateMessages(IReadOnlyList<ChatMessage> messages)
    {
        // Fast path: if count matches and all IDs match, update existing file cards in-place without scrolling/flicker
        if (messages.Count == _latestMessages.Count && messages.Count > 0 &&
            messages.Select(m => m.MessageId).SequenceEqual(_latestMessages.Select(m => m.MessageId)))
        {
            _latestMessages = messages.ToList();
            foreach (var msg in _latestMessages)
            {
                if (msg.Kind == ChatMessageKind.FileOffer && _fileCardMap.TryGetValue(msg.TransferId, out var ctrls))
                {
                    if (ctrls.LastSnapshot.TransferState != msg.TransferState ||
                        ctrls.LastSnapshot.ProgressPercent != msg.ProgressPercent ||
                        !string.Equals(ctrls.LastSnapshot.StatusNote, msg.StatusNote, StringComparison.Ordinal))
                    {
                        UpdateFileCardControls(ctrls, msg);
                    }
                }
            }
            return;
        }

        _latestMessages = messages.ToList();
        RebuildMessagesFeed();
    }

    public void UpdateHotkeyDisplay(Keys modifiers, Keys key)
    {
        if (_isCapturingHotkey)
            return;
        _btnHotkey.Text = GlobalHotkeyService.FormatHotkey(modifiers, key);
        _btnHotkey.BackColor = Color.FromArgb(42, 42, 54);
        _btnHotkey.ForeColor = Color.FromArgb(147, 197, 253);
    }

    public void SetDictationModeAvailable(bool available)
    {
        _dictationModeAvailable = available;
        if (!_isTransmitting)
            UpdatePttIdleText();
    }

    public void SetTransmittingState(bool transmitting, int targetCount, bool dictationOnly = false)
    {
        _isTransmitting = transmitting;
        if (transmitting)
        {
            if (dictationOnly)
            {
                _btnPtt.BackColor = Color.FromArgb(124, 58, 237);
                _btnPtt.FlatAppearance.BorderColor = Color.FromArgb(196, 181, 253);
                _btnPtt.Text = $"DİNLENİYOR... (Metin • {targetCount} hedef)";
            }
            else
            {
                _btnPtt.BackColor = Color.FromArgb(59, 130, 246);
                _btnPtt.FlatAppearance.BorderColor = Color.FromArgb(147, 197, 253);
                _btnPtt.Text = $"İLETİLİYOR... ({targetCount} hedef)";
            }
        }
        else
        {
            _btnPtt.BackColor = Color.FromArgb(46, 46, 58);
            _btnPtt.FlatAppearance.BorderColor = Color.FromArgb(72, 72, 92);
            UpdatePttIdleText();
        }
        _statusDot.Invalidate();
        _vuPanel.Invalidate();
    }

    private void UpdatePttIdleText()
    {
        _btnPtt.Text = (_currentTab == ActiveTab.Messages && _dictationModeAvailable)
            ? "BAS VE DİKTE ET (Sadece Metin)"
            : "BAS VE KONUŞ";
    }

    public void SetIncomingSpeakers(IReadOnlyList<string> speakerNames)
    {
        _incomingSpeakers = speakerNames.ToList();
        UpdateBanner();
        _statusDot.Invalidate();
    }

    public void SetDoNotDisturb(bool dnd)
    {
        _isDnd = dnd;
        _btnDnd.BackColor = dnd ? Color.FromArgb(153, 27, 27) : Color.FromArgb(48, 48, 62);
        _btnDnd.Text = dnd ? "Sessiz ✓" : "Sessiz";
        UpdateBanner();
        _statusDot.Invalidate();
    }

    public void UpdateVuLevel(float level, bool isTx)
    {
        _vuLevel = Math.Clamp(level, 0f, 1f);
        _vuIsTx = isTx;
        _vuPanel.Invalidate();
    }

    public void ShowMessagesTab() => SwitchTab(ActiveTab.Messages);

    public void ShowPeersTab() => SwitchTab(ActiveTab.Peers);

    private void SwitchTab(ActiveTab tab)
    {
        _currentTab = tab;
        _peersPanel.Visible = tab == ActiveTab.Peers;
        _groupsPanel.Visible = tab == ActiveTab.Groups;
        _messagesPanel.Visible = tab == ActiveTab.Messages;

        StyleTabButton(_btnTabPeers, tab == ActiveTab.Peers);
        StyleTabButton(_btnTabGroups, tab == ActiveTab.Groups);
        StyleTabButton(_btnTabMessages, tab == ActiveTab.Messages);

        if (tab == ActiveTab.Messages)
        {
            _unreadMessages = 0;
            UpdateMessagesTabCaption();
            ScrollFeedToBottom();
            _txtMessage.Focus();
        }

        if (!_isTransmitting)
            UpdatePttIdleText();
    }

    private void UpdateMessagesTabCaption()
    {
        _btnTabMessages.Text = _unreadMessages > 0 ? $"Mesajlar ({_unreadMessages})" : "Mesajlar";
    }

    private void RebuildMessagesFeed()
    {
        _feedPanel.SuspendLayout();
        try
        {
            _feedPanel.Controls.Clear();
            _fileCardMap.Clear();

            int cardWidth = _feedPanel.ClientSize.Width - 26;
            if (cardWidth < 260) cardWidth = 334;

            if (_latestMessages.Count == 0)
            {
                var emptyLbl = new Label
                {
                    Size = new Size(cardWidth, 40),
                    ForeColor = Color.FromArgb(130, 136, 156),
                    Font = new Font("Segoe UI", 8.5f),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Text = "Henüz mesaj veya dosya paylaşımı yok."
                };
                _feedPanel.Controls.Add(emptyLbl);
                return;
            }

            foreach (var msg in _latestMessages)
            {
                Control card = msg.Kind == ChatMessageKind.Text
                    ? CreateTextCard(msg, cardWidth)
                    : CreateFileCard(msg, cardWidth);
                _feedPanel.Controls.Add(card);
            }
        }
        finally
        {
            _feedPanel.ResumeLayout();
        }

        ScrollFeedToBottom();
    }

    private Control CreateTextCard(ChatMessage msg, int cardWidth)
    {
        Color bg = msg.IsVoiceTranscript
            ? (msg.IsOutgoing ? Color.FromArgb(49, 46, 88) : Color.FromArgb(46, 42, 68))
            : (msg.IsOutgoing ? Color.FromArgb(38, 56, 88) : Color.FromArgb(44, 44, 56));
        var card = new Panel
        {
            Width = cardWidth,
            BackColor = bg,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(8, 6, 8, 6),
            AutoSize = true,
            MaximumSize = new Size(cardWidth, 0),
            MinimumSize = new Size(cardWidth, 44)
        };

        string prefix = msg.IsVoiceTranscript ? "🎙️ " : string.Empty;
        string headerText = msg.IsOutgoing
            ? $"{prefix}Siz → {msg.TargetLabel}  •  {msg.TimestampLocal:HH:mm}"
            : $"{prefix}{msg.SenderName}  •  {msg.TimestampLocal:HH:mm}";

        Color headColor = msg.IsVoiceTranscript
            ? Color.FromArgb(196, 181, 253)
            : (msg.IsOutgoing ? Color.FromArgb(147, 197, 253) : Color.FromArgb(134, 239, 172));

        var lblHead = new Label
        {
            Location = new Point(8, 5),
            Size = new Size(cardWidth - 62, 16),
            ForeColor = headColor,
            Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
            AutoEllipsis = true,
            Text = headerText
        };

        var btnCopy = new Button
        {
            Location = new Point(cardWidth - 52, 3),
            Size = new Size(44, 18),
            Text = "Kopyala",
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 58, 74),
            ForeColor = Color.FromArgb(215, 220, 232),
            Font = new Font("Segoe UI", 6.8f),
            Cursor = Cursors.Hand
        };
        btnCopy.FlatAppearance.BorderSize = 0;
        btnCopy.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(msg.Text))
                Clipboard.SetText(msg.Text);
        };

        var lblBody = new Label
        {
            Location = new Point(8, 24),
            MaximumSize = new Size(cardWidth - 16, 0),
            AutoSize = true,
            ForeColor = Color.FromArgb(240, 240, 245),
            Font = new Font("Segoe UI", 9f),
            Text = msg.Text
        };

        card.Controls.Add(lblHead);
        card.Controls.Add(btnCopy);
        card.Controls.Add(lblBody);
        return card;
    }

    private Control CreateFileCard(ChatMessage msg, int cardWidth)
    {
        Color bg = msg.IsOutgoing ? Color.FromArgb(38, 52, 78) : Color.FromArgb(46, 46, 60);
        var card = new Panel
        {
            Width = cardWidth,
            BackColor = bg,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(8, 6, 8, 6),
            AutoSize = true,
            MaximumSize = new Size(cardWidth, 0),
            MinimumSize = new Size(cardWidth, 72)
        };

        string headerText = msg.IsOutgoing
            ? $"Dosya → {msg.TargetLabel}  •  {msg.TimestampLocal:HH:mm}"
            : $"Dosya: {msg.SenderName}  •  {msg.TimestampLocal:HH:mm}";

        var lblHead = new Label
        {
            Location = new Point(8, 5),
            Size = new Size(cardWidth - 16, 16),
            ForeColor = msg.IsOutgoing ? Color.FromArgb(147, 197, 253) : Color.FromArgb(253, 224, 71),
            Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
            AutoEllipsis = true,
            Text = headerText
        };

        var lblFile = new Label
        {
            Location = new Point(8, 23),
            Size = new Size(cardWidth - 16, 18),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
            AutoEllipsis = true,
            Text = $"{msg.FileName} ({FileTransferService.FormatFileSize(msg.FileSize)})"
        };

        var lblStatus = new Label
        {
            Location = new Point(8, 43),
            Size = new Size(cardWidth - 16, 16),
            ForeColor = Color.FromArgb(185, 192, 212),
            Font = new Font("Segoe UI", 7.8f),
            AutoEllipsis = true,
            Text = msg.StatusNote ?? string.Empty
        };

        var progress = new ProgressBar
        {
            Location = new Point(8, 61),
            Size = new Size(cardWidth - 16, 8),
            Minimum = 0,
            Maximum = 100,
            Value = Math.Clamp(msg.ProgressPercent, 0, 100)
        };

        var actions = new FlowLayoutPanel
        {
            Location = new Point(8, 73),
            Size = new Size(cardWidth - 16, 26),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent
        };

        card.Controls.Add(lblHead);
        card.Controls.Add(lblFile);
        card.Controls.Add(lblStatus);
        card.Controls.Add(progress);
        card.Controls.Add(actions);

        var ctrls = new FileCardControls
        {
            Card = card,
            StatusLabel = lblStatus,
            Progress = progress,
            ActionsPanel = actions,
            LastSnapshot = msg.Clone()
        };
        _fileCardMap[msg.TransferId] = ctrls;
        UpdateFileCardControls(ctrls, msg);
        return card;
    }

    private void UpdateFileCardControls(FileCardControls ctrls, ChatMessage msg)
    {
        ctrls.LastSnapshot = msg.Clone();
        ctrls.StatusLabel.Text = msg.StatusNote ?? string.Empty;
        ctrls.Progress.Value = Math.Clamp(msg.ProgressPercent, 0, 100);
        ctrls.Progress.Visible = msg.TransferState is FileTransferState.Transferring or FileTransferState.Completed;

        ctrls.ActionsPanel.SuspendLayout();
        try
        {
            ctrls.ActionsPanel.Controls.Clear();

            if (!msg.IsOutgoing && msg.TransferState == FileTransferState.Pending)
            {
                var btnAccept = CreateInlineButton("Kabul Et", Color.FromArgb(22, 163, 74));
                btnAccept.Click += (_, _) => FileAcceptRequested?.Invoke(msg.TransferId);
                var btnReject = CreateInlineButton("Reddet", Color.FromArgb(185, 28, 28));
                btnReject.Click += (_, _) => FileRejectRequested?.Invoke(msg.TransferId);
                ctrls.ActionsPanel.Controls.Add(btnAccept);
                ctrls.ActionsPanel.Controls.Add(btnReject);
            }
            else if (msg.TransferState is FileTransferState.Pending or FileTransferState.Transferring)
            {
                var btnCancel = CreateInlineButton("İptal", Color.FromArgb(127, 29, 29));
                btnCancel.Click += (_, _) => FileCancelRequested?.Invoke(msg.TransferId);
                ctrls.ActionsPanel.Controls.Add(btnCancel);
            }
            else if (msg.TransferState == FileTransferState.Completed && !msg.IsOutgoing && !string.IsNullOrWhiteSpace(msg.SavedFilePath))
            {
                var btnOpen = CreateInlineButton("Klasörü Aç", Color.FromArgb(59, 130, 246));
                btnOpen.Click += (_, _) => OpenContainingFolder(msg.SavedFilePath!);
                ctrls.ActionsPanel.Controls.Add(btnOpen);
            }

            ctrls.ActionsPanel.Visible = ctrls.ActionsPanel.Controls.Count > 0;
        }
        finally
        {
            ctrls.ActionsPanel.ResumeLayout();
        }
    }

    private static void OpenContainingFolder(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start("explorer.exe", $"/select,\"{filePath}\"");
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    Process.Start("explorer.exe", $"\"{dir}\"");
            }
        }
        catch
        {
        }
    }

    private void ScrollFeedToBottom()
    {
        if (_feedPanel.Controls.Count == 0)
            return;
        try
        {
            _feedPanel.ScrollControlIntoView(_feedPanel.Controls[_feedPanel.Controls.Count - 1]);
        }
        catch
        {
        }
    }

    private void SubmitTextMessage()
    {
        var text = _txtMessage.Text.Trim();
        if (string.IsNullOrEmpty(text))
            return;

        TextMessageSendRequested?.Invoke(text);
        _txtMessage.Clear();
        _txtMessage.Focus();
    }

    private void OnAttachFileClick(object? sender, EventArgs e)
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Gönderilecek Dosyayı Seçin",
            Multiselect = true
        };

        bool wasTopMost = TopMost;
        TopMost = false;
        try
        {
            if (ofd.ShowDialog(this) == DialogResult.OK && ofd.FileNames.Length > 0)
            {
                FilesSendRequested?.Invoke(ofd.FileNames);
            }
        }
        finally
        {
            TopMost = wasTopMost;
        }
    }

    private void OnFormDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data is not null && e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effect = DragDropEffects.Copy;
    }

    private void OnFormDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            var validFiles = files.Where(File.Exists).ToList();
            if (validFiles.Count > 0)
            {
                SwitchTab(ActiveTab.Messages);
                FilesSendRequested?.Invoke(validFiles);
            }
        }
    }

    private void OnPeerItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_suppressItemCheck || e.Index < 0 || e.Index >= _chkPeers.Items.Count)
            return;

        if (_chkPeers.Items[e.Index] is PeerListItem item)
        {
            _activeGroupId = null;
            if (e.NewValue == CheckState.Checked)
                _selectedPeerIds.Add(item.Peer.DeviceId);
            else
                _selectedPeerIds.Remove(item.Peer.DeviceId);

            if (_lstGroups.SelectedIndex >= 0)
            {
                _lstGroups.SelectedIndexChanged -= OnGroupSelected;
                _lstGroups.ClearSelected();
                _lstGroups.SelectedIndexChanged += OnGroupSelected;
            }
            UpdateBanner();
        }
    }

    private void SelectAllPeers()
    {
        _activeGroupId = null;
        _suppressItemCheck = true;
        try
        {
            _selectedPeerIds.Clear();
            for (int i = 0; i < _chkPeers.Items.Count; i++)
            {
                if (_chkPeers.Items[i] is PeerListItem item)
                    _selectedPeerIds.Add(item.Peer.DeviceId);
                _chkPeers.SetItemChecked(i, true);
            }
        }
        finally
        {
            _suppressItemCheck = false;
        }
        UpdateBanner();
    }

    private void ClearPeerSelection()
    {
        _activeGroupId = null;
        _suppressItemCheck = true;
        try
        {
            _selectedPeerIds.Clear();
            for (int i = 0; i < _chkPeers.Items.Count; i++)
                _chkPeers.SetItemChecked(i, false);
        }
        finally
        {
            _suppressItemCheck = false;
        }
        UpdateBanner();
    }

    private void OnCreateGroupClick(object? sender, EventArgs e)
    {
        if (_selectedPeerIds.Count == 0)
        {
            MessageBox.Show(this, "Grup oluşturmak için önce listeden en az bir cihaz seçin.",
                "Seçim Gerekli", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string? groupName = PromptForGroupName();
        if (string.IsNullOrWhiteSpace(groupName))
            return;

        try
        {
            var created = _groupManager.CreateGroup(groupName, _selectedPeerIds);
            _activeGroupId = created.Id;
            RefreshGroupsList();
            SwitchTab(ActiveTab.Groups);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Grup Oluşturulamadı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnGroupSelected(object? sender, EventArgs e)
    {
        if (_lstGroups.SelectedItem is not GroupListItem item)
            return;

        _activeGroupId = item.Group.Id;
        _selectedPeerIds.Clear();
        foreach (var id in item.Group.MemberDeviceIds)
            _selectedPeerIds.Add(id);

        _suppressItemCheck = true;
        try
        {
            for (int i = 0; i < _chkPeers.Items.Count; i++)
            {
                if (_chkPeers.Items[i] is PeerListItem pItem)
                    _chkPeers.SetItemChecked(i, _selectedPeerIds.Contains(pItem.Peer.DeviceId));
            }
        }
        finally
        {
            _suppressItemCheck = false;
        }

        _lblGroupInfo.Text = $"Seçili grup: {item.Group.Name} ({item.OnlineCount}/{item.Group.MemberDeviceIds.Count} çevrimiçi)";
        UpdateBanner();
    }

    private void OnDeleteGroupClick(object? sender, EventArgs e)
    {
        if (_lstGroups.SelectedItem is not GroupListItem item)
            return;

        if (MessageBox.Show(this, $"\"{item.Group.Name}\" grubunu silmek istiyor musunuz?",
            "Grup Sil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            _groupManager.DeleteGroup(item.Group.Id);
            if (_activeGroupId == item.Group.Id)
                _activeGroupId = null;
            RefreshGroupsList();
        }
    }

    private void RefreshGroupsList()
    {
        var onlineIds = _latestPeers.Select(p => p.DeviceId).ToHashSet();
        var groups = _groupManager.GetGroups();

        _lstGroups.SelectedIndexChanged -= OnGroupSelected;
        try
        {
            _lstGroups.Items.Clear();
            int selectedIdx = -1;
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                int onlineCount = g.MemberDeviceIds.Count(id => onlineIds.Contains(id));
                _lstGroups.Items.Add(new GroupListItem { Group = g, OnlineCount = onlineCount });
                if (_activeGroupId == g.Id)
                    selectedIdx = i;
            }
            if (selectedIdx >= 0)
                _lstGroups.SelectedIndex = selectedIdx;
        }
        finally
        {
            _lstGroups.SelectedIndexChanged += OnGroupSelected;
        }
    }

    private void BeginHotkeyCapture()
    {
        _isCapturingHotkey = true;
        HotkeyCaptureStateChanged?.Invoke(true);
        _btnHotkey.Text = "Tuş kombinasyonuna basın... (Esc: İptal)";
        _btnHotkey.BackColor = Color.FromArgb(67, 56, 202);
        _btnHotkey.ForeColor = Color.White;
    }

    private void CancelHotkeyCapture()
    {
        if (!_isCapturingHotkey)
            return;
        _isCapturingHotkey = false;
        HotkeyCaptureStateChanged?.Invoke(false);
    }

    private void UpdateBanner()
    {
        if (_incomingSpeakers.Count > 0 && !_isDnd)
        {
            _lblBanner.BackColor = Color.FromArgb(90, 28, 34);
            _lblBanner.ForeColor = Color.FromArgb(254, 202, 202);
            _lblBanner.Text = $"Konuşuyor: {string.Join(", ", _incomingSpeakers)}";
            return;
        }

        if (_isDnd)
        {
            _lblBanner.BackColor = Color.FromArgb(46, 46, 56);
            _lblBanner.ForeColor = Color.FromArgb(165, 165, 180);
            _lblBanner.Text = $"Rahatsız Etme (Sessiz) • {_latestPeers.Count} cihaz çevrimiçi";
            return;
        }

        int selectedOnline = GetSelectedTargetPeers().Count;
        _lblBanner.BackColor = Color.FromArgb(36, 36, 46);
        _lblBanner.ForeColor = Color.FromArgb(180, 186, 204);
        _lblBanner.Text = $"Hazır • {_latestPeers.Count} cihaz çevrimiçi ({selectedOnline} seçili)";
    }

    private void OnStatusDotPaint(object? sender, PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color dotColor;
        if (_isDnd)
            dotColor = Color.FromArgb(113, 113, 122);
        else if (_isTransmitting)
            dotColor = Color.FromArgb(59, 130, 246);
        else if (_incomingSpeakers.Count > 0)
            dotColor = Color.FromArgb(239, 68, 68);
        else
            dotColor = Color.FromArgb(34, 197, 94);

        using var brush = new SolidBrush(dotColor);
        e.Graphics.FillEllipse(brush, 1, 1, 10, 10);
    }

    private void OnVuPanelPaint(object? sender, PaintEventArgs e)
    {
        var rect = _vuPanel.ClientRectangle;
        e.Graphics.Clear(Color.FromArgb(35, 35, 45));

        int fillWidth = (int)Math.Round(rect.Width * _vuLevel);
        if (fillWidth > 0)
        {
            Color barColor = _vuIsTx
                ? Color.FromArgb(59, 130, 246)
                : (_incomingSpeakers.Count > 0 ? Color.FromArgb(239, 68, 68) : Color.FromArgb(34, 197, 94));
            using var brush = new SolidBrush(barColor);
            e.Graphics.FillRectangle(brush, 0, 0, fillWidth, rect.Height);
        }

        using var borderPen = new Pen(Color.FromArgb(58, 58, 72));
        e.Graphics.DrawRectangle(borderPen, 0, 0, rect.Width - 1, rect.Height - 1);
    }

    private string? PromptForGroupName()
    {
        using var dlg = new Form
        {
            Text = "Yeni Grup Oluştur",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true,
            StartPosition = FormStartPosition.CenterScreen,
            BackColor = Color.FromArgb(30, 30, 36),
            ForeColor = Color.FromArgb(240, 240, 245),
            ClientSize = new Size(320, 125),
            Font = new Font("Segoe UI", 9f)
        };

        var lbl = new Label { Location = new Point(14, 14), Size = new Size(290, 20), Text = "Grup Adı:" };
        var txt = new TextBox
        {
            Location = new Point(14, 38),
            Size = new Size(290, 24),
            BackColor = Color.FromArgb(42, 42, 54),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        var btnOk = CreateSmallButton("Oluştur", 140, 78, 80, Color.FromArgb(59, 130, 246));
        btnOk.DialogResult = DialogResult.OK;
        var btnCancel = CreateSmallButton("İptal", 224, 78, 80);
        btnCancel.DialogResult = DialogResult.Cancel;

        dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;
        dlg.Shown += (_, _) =>
        {
            dlg.Activate();
            dlg.BringToFront();
        };

        bool wasTopMost = TopMost;
        TopMost = false;
        try
        {
            return dlg.ShowDialog(this) == DialogResult.OK ? txt.Text : null;
        }
        finally
        {
            TopMost = wasTopMost;
        }
    }

    private static Button CreateTabButton(string text, int x, int y, int w, bool active)
    {
        var btn = new Button
        {
            Location = new Point(x, y),
            Size = new Size(w, 30),
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        StyleTabButton(btn, active);
        return btn;
    }

    private static void StyleTabButton(Button btn, bool active)
    {
        btn.BackColor = active ? Color.FromArgb(59, 130, 246) : Color.FromArgb(42, 42, 54);
        btn.ForeColor = active ? Color.White : Color.FromArgb(190, 195, 210);
    }

    private static Button CreateHeaderButton(string text, int x, int y, int w, int h) => new()
    {
        Location = new Point(x, y),
        Size = new Size(w, h),
        Text = text,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(48, 48, 62),
        ForeColor = Color.FromArgb(230, 232, 240),
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 }
    };

    private static Button CreateSmallButton(string text, int x, int y, int w, Color? back = null) => new()
    {
        Location = new Point(x, y),
        Size = new Size(w, 28),
        Text = text,
        FlatStyle = FlatStyle.Flat,
        BackColor = back ?? Color.FromArgb(48, 48, 62),
        ForeColor = Color.White,
        Font = new Font("Segoe UI", 8.5f),
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 }
    };

    private static Button CreateInlineButton(string text, Color back) => new()
    {
        Size = new Size(78, 22),
        Margin = new Padding(0, 0, 6, 0),
        Text = text,
        FlatStyle = FlatStyle.Flat,
        BackColor = back,
        ForeColor = Color.White,
        Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 }
    };
}
