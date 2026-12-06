using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace IPTalker.UI;

public enum TrayVisualState
{
    Idle,
    Transmitting,
    Receiving,
    DoNotDisturb
}

/// <summary>
/// Generates and caches crisp 32x32 GDI+ system tray icons for each walkie-talkie state.
/// </summary>
public sealed class TrayIconFactory : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly Dictionary<TrayVisualState, Icon> _cache = new();
    private bool _disposed;

    public Icon GetIcon(TrayVisualState state)
    {
        if (_cache.TryGetValue(state, out var existing))
            return existing;

        var created = CreateIcon(state);
        _cache[state] = created;
        return created;
    }

    private static Icon CreateIcon(TrayVisualState state)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color ringColor = state switch
        {
            TrayVisualState.Idle => Color.FromArgb(34, 197, 94),         // Green
            TrayVisualState.Transmitting => Color.FromArgb(59, 130, 246), // Blue
            TrayVisualState.Receiving => Color.FromArgb(239, 68, 68),     // Red
            TrayVisualState.DoNotDisturb => Color.FromArgb(113, 113, 122), // Gray
            _ => Color.FromArgb(34, 197, 94)
        };

        using (var bgBrush = new SolidBrush(Color.FromArgb(26, 26, 34)))
        {
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
        }

        using (var ringPen = new Pen(ringColor, 3f))
        {
            g.DrawEllipse(ringPen, 3, 3, 26, 26);
        }

        // Microphone / radio glyph in center
        using (var glyphBrush = new SolidBrush(Color.White))
        using (var glyphPen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            // Mic capsule
            g.FillRectangle(glyphBrush, 13, 8, 6, 10);
            g.FillEllipse(glyphBrush, 13, 6, 6, 5);
            g.FillEllipse(glyphBrush, 13, 15, 6, 5);

            // Mic cradle & stand
            g.DrawArc(glyphPen, 10, 12, 12, 10, 0, 180);
            g.DrawLine(glyphPen, 16, 22, 16, 25);
            g.DrawLine(glyphPen, 12, 25, 20, 25);
        }

        if (state == TrayVisualState.DoNotDisturb)
        {
            using var slashPen = new Pen(Color.FromArgb(239, 68, 68), 3f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(slashPen, 7, 25, 25, 7);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var icon in _cache.Values)
        {
            icon.Dispose();
        }
        _cache.Clear();
    }
}
