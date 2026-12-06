using System.Drawing;

namespace IPTalker.UI;

/// <summary>
/// Non-activating compact HUD overlay showing active speakers or incoming message/file toasts
/// when the main popup is hidden.
/// </summary>
public sealed class SpeakerOverlayForm : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;

    private readonly Label _lblText;
    private readonly Panel _dot;
    private readonly System.Windows.Forms.Timer _toastTimer;

    private Color _accentColor = Color.FromArgb(239, 68, 68);
    private bool _hasActiveSpeakers;
    private bool _toastActive;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    public SpeakerOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 28, 36);
        Size = new Size(310, 44);
        DoubleBuffered = true;

        _dot = new Panel
        {
            BackColor = BackColor,
            Size = new Size(10, 10),
            Location = new Point(14, 17)
        };
        _dot.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Clear(BackColor);
            using var brush = new SolidBrush(_accentColor);
            e.Graphics.FillEllipse(brush, 0, 0, 9, 9);
        };

        _lblText = new Label
        {
            ForeColor = Color.FromArgb(240, 240, 245),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Location = new Point(32, 11),
            Size = new Size(266, 22),
            AutoEllipsis = true,
            Text = string.Empty
        };

        _toastTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toastActive = false;
            if (!_hasActiveSpeakers && Visible)
                Hide();
        };

        Controls.Add(_dot);
        Controls.Add(_lblText);

        Paint += (_, e) =>
        {
            using var pen = new Pen(_accentColor, 1.5f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        };
    }

    public void UpdateSpeakers(IReadOnlyList<string> speakerNames, bool allowShow)
    {
        _hasActiveSpeakers = allowShow && speakerNames.Count > 0;
        if (_hasActiveSpeakers)
        {
            _accentColor = Color.FromArgb(239, 68, 68);
            string joined = string.Join(", ", speakerNames);
            _lblText.Text = $"{joined} konuşuyor...";
            PositionAndShow();
            return;
        }

        if (!_toastActive && Visible)
            Hide();
    }

    public void ShowNotificationToast(string title, string body, int durationMs = 4000)
    {
        if (_hasActiveSpeakers)
            return;

        _toastActive = true;
        _accentColor = Color.FromArgb(59, 130, 246);
        _lblText.Text = string.IsNullOrWhiteSpace(title) ? body : $"{title}: {body}";

        _toastTimer.Stop();
        _toastTimer.Interval = Math.Max(1000, durationMs);
        _toastTimer.Start();

        PositionAndShow();
    }

    private void PositionAndShow()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 14, area.Bottom - Height - 14);
        _dot.Invalidate();
        Invalidate();
        if (!Visible)
            Show();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toastTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
