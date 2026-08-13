using System.Runtime.InteropServices;
using System.Windows.Interop;
using LgcViewer.Core;

namespace LgcViewer.App;

internal sealed class ScreenshotHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const int HotkeyId = 0x4C47;

    private readonly HwndSource _messageSource;
    private readonly bool _persistChanges;
    private bool _registered;

    public ScreenshotHotkeyService(
        ScreenshotHotkeyPreferences? initialPreferences = null,
        bool persistChanges = true)
    {
        _persistChanges = persistChanges;
        Preferences = (initialPreferences ?? ScreenshotHotkeySettingsStore.Load()).Normalize();
        var parameters = new HwndSourceParameters("LgcViewerScreenshotHotkeySink")
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x00000080, // WS_EX_TOOLWINDOW
            Width = 1,
            Height = 1,
            PositionX = -32000,
            PositionY = -32000
        };
        _messageSource = new HwndSource(parameters);
        _messageSource.AddHook(WindowMessageHook);

        if (Preferences.Enabled
            && !TryRegister(Preferences.Gesture, out var errorCode))
        {
            // Reflect the actual runtime state without overwriting the user's
            // saved preference; a second LGC process may own the same hotkey.
            Preferences = Preferences with { Enabled = false };
            WarningMessage = CreateConflictMessage(Preferences.Gesture, errorCode);
        }
    }

    public event Action? Pressed;

    public event Action? StateChanged;

    public ScreenshotHotkeyPreferences Preferences { get; private set; }

    public bool IsRegistered => _registered;

    public string? WarningMessage { get; private set; }

    public bool TrySetEnabled(bool enabled, out string? errorMessage)
    {
        if (!enabled)
        {
            Unregister();
            Preferences = Preferences with { Enabled = false };
            WarningMessage = null;
            SavePreferences();
            StateChanged?.Invoke();
            errorMessage = null;
            return true;
        }

        if (!TryRegister(Preferences.Gesture, out var errorCode))
        {
            Preferences = Preferences with { Enabled = false };
            WarningMessage = CreateConflictMessage(Preferences.Gesture, errorCode);
            SavePreferences();
            StateChanged?.Invoke();
            errorMessage = WarningMessage;
            return false;
        }

        Preferences = Preferences with { Enabled = true };
        WarningMessage = null;
        SavePreferences();
        StateChanged?.Invoke();
        errorMessage = null;
        return true;
    }

    public bool TrySetGesture(ScreenshotHotkeyGesture gesture, out string? errorMessage)
    {
        if (!gesture.IsValid)
        {
            errorMessage = "快捷键必须包含 Ctrl、Alt、Shift 或 Win，并再按一个非修饰键。";
            return false;
        }

        if (IsReservedByLgc(gesture))
        {
            errorMessage = "Ctrl+Shift+O 已用于打开纯本地 OCR，请选择其他截图快捷键。";
            return false;
        }

        var previous = Preferences;
        Unregister();
        if (!TryRegister(gesture, out var errorCode))
        {
            if (previous.Enabled)
            {
                TryRegister(previous.Gesture, out _);
            }

            WarningMessage = CreateConflictMessage(gesture, errorCode);
            StateChanged?.Invoke();
            errorMessage = WarningMessage;
            return false;
        }

        if (!previous.Enabled)
        {
            // Probe the proposed combination even while disabled, then release it.
            Unregister();
        }

        Preferences = previous with { Gesture = gesture };
        WarningMessage = null;
        SavePreferences();
        StateChanged?.Invoke();
        errorMessage = null;
        return true;
    }

    public void Dispose()
    {
        Unregister();
        _messageSource.RemoveHook(WindowMessageHook);
        _messageSource.Dispose();
    }

    private bool TryRegister(ScreenshotHotkeyGesture gesture, out int errorCode)
    {
        Unregister();
        _registered = RegisterHotKey(
            _messageSource.Handle,
            HotkeyId,
            (uint)gesture.Modifiers | ModNoRepeat,
            (uint)gesture.VirtualKey);
        errorCode = _registered ? 0 : Marshal.GetLastWin32Error();
        return _registered;
    }

    private void Unregister()
    {
        if (!_registered)
        {
            return;
        }

        UnregisterHotKey(_messageSource.Handle, HotkeyId);
        _registered = false;
    }

    private void SavePreferences()
    {
        if (_persistChanges)
        {
            ScreenshotHotkeySettingsStore.Save(Preferences);
        }
    }

    private IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }

        return IntPtr.Zero;
    }

    private static bool IsReservedByLgc(ScreenshotHotkeyGesture gesture) =>
        gesture.Modifiers == (GlobalHotkeyModifiers.Control | GlobalHotkeyModifiers.Shift)
        && gesture.VirtualKey == 0x4F;

    private static string CreateConflictMessage(ScreenshotHotkeyGesture gesture, int errorCode) =>
        $"无法使用 {gesture.ToDisplayString()}：该组合键可能已被 Windows 或其他软件占用（错误 {errorCode}），请更换。";

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(
        IntPtr windowHandle,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);
}
