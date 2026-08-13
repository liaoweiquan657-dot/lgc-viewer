namespace LgcViewer.Core;

[Flags]
public enum GlobalHotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Windows = 0x0008
}

public readonly record struct ScreenshotHotkeyGesture(
    GlobalHotkeyModifiers Modifiers,
    int VirtualKey)
{
    public static ScreenshotHotkeyGesture Default { get; } =
        new(GlobalHotkeyModifiers.Control | GlobalHotkeyModifiers.Alt, 0x4F); // Ctrl+Alt+O

    public bool IsValid =>
        Modifiers != GlobalHotkeyModifiers.None
        && VirtualKey is >= 0x01 and <= 0xFE
        && !IsModifierKey(VirtualKey);

    public string ToDisplayString()
    {
        if (!IsValid)
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (Modifiers.HasFlag(GlobalHotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(GlobalHotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(GlobalHotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(GlobalHotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(GetKeyName(VirtualKey));
        return string.Join('+', parts);
    }

    private static bool IsModifierKey(int virtualKey) => virtualKey is
        0x10 or 0x11 or 0x12 or
        0x5B or 0x5C or
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    private static string GetKeyName(int virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39 || virtualKey is >= 0x41 and <= 0x5A)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return $"F{virtualKey - 0x6F}";
        }

        return virtualKey switch
        {
            0x09 => "Tab",
            0x0D => "Enter",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            _ => $"VK_{virtualKey:X2}"
        };
    }
}

public sealed record ScreenshotHotkeyPreferences(
    bool Enabled,
    ScreenshotHotkeyGesture Gesture)
{
    public static ScreenshotHotkeyPreferences Default { get; } =
        new(true, ScreenshotHotkeyGesture.Default);

    public ScreenshotHotkeyPreferences Normalize() =>
        Gesture.IsValid ? this : Default;
}
