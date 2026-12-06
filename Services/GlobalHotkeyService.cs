using System.Runtime.InteropServices;

namespace IPTalker.Services;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL) providing reliable Press & Release Push-to-Talk events.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hookId = IntPtr.Zero;
    private Keys _targetKey = Keys.F9;
    private Keys _targetModifiers = Keys.None;
    private volatile bool _isPressed;
    private volatile bool _isSuspended;
    private bool _disposed;

    public bool IsSuspended
    {
        get => _isSuspended;
        set
        {
            _isSuspended = value;
            if (value && _isPressed)
            {
                _isPressed = false;
                ThreadPool.QueueUserWorkItem(_ => PttReleased?.Invoke());
            }
        }
    }

    public event Action? PttPressed;
    public event Action? PttReleased;

    public GlobalHotkeyService()
    {
        _proc = HookCallback;
    }

    public void Start()
    {
        if (_hookId != IntPtr.Zero)
            return;

        IntPtr hModule = GetModuleHandle(null);
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hModule, 0);
    }

    public void SetHotkey(Keys modifiers, Keys key)
    {
        _targetModifiers = modifiers & Keys.Modifiers;
        _targetKey = key & Keys.KeyCode;
        if (_isPressed)
        {
            _isPressed = false;
            ThreadPool.QueueUserWorkItem(_ => PttReleased?.Invoke());
        }
    }

    public static string FormatHotkey(Keys modifiers, Keys key)
    {
        var parts = new List<string>();
        if ((modifiers & Keys.Control) == Keys.Control) parts.Add("Ctrl");
        if ((modifiers & Keys.Alt) == Keys.Alt) parts.Add("Alt");
        if ((modifiers & Keys.Shift) == Keys.Shift) parts.Add("Shift");
        parts.Add(key.ToString());
        return string.Join(" + ", parts);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_isSuspended && _targetKey != Keys.None)
        {
            int msg = wParam.ToInt32();
            bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var vk = NormalizeKey((Keys)info.vkCode);

                if (isDown)
                {
                    if (!_isPressed && vk == _targetKey && AreModifiersSatisfied(_targetModifiers))
                    {
                        _isPressed = true;
                        ThreadPool.QueueUserWorkItem(_ => PttPressed?.Invoke());
                    }
                }
                else if (isUp && _isPressed)
                {
                    if (vk == _targetKey || IsRequiredModifierReleased(vk, _targetModifiers))
                    {
                        _isPressed = false;
                        ThreadPool.QueueUserWorkItem(_ => PttReleased?.Invoke());
                    }
                }
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static Keys NormalizeKey(Keys key) => key switch
    {
        Keys.LControlKey or Keys.RControlKey => Keys.ControlKey,
        Keys.LShiftKey or Keys.RShiftKey => Keys.ShiftKey,
        Keys.LMenu or Keys.RMenu => Keys.Menu,
        _ => key
    };

    private static bool AreModifiersSatisfied(Keys required)
    {
        bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

        bool needCtrl = (required & Keys.Control) == Keys.Control;
        bool needAlt = (required & Keys.Alt) == Keys.Alt;
        bool needShift = (required & Keys.Shift) == Keys.Shift;

        return ctrlDown == needCtrl && altDown == needAlt && shiftDown == needShift;
    }

    private static bool IsRequiredModifierReleased(Keys releasedVk, Keys required)
    {
        if ((required & Keys.Control) == Keys.Control && releasedVk == Keys.ControlKey) return true;
        if ((required & Keys.Alt) == Keys.Alt && releasedVk == Keys.Menu) return true;
        if ((required & Keys.Shift) == Keys.Shift && releasedVk == Keys.ShiftKey) return true;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        GC.KeepAlive(_proc);
    }
}
