using System.Globalization;

namespace ClipStudio.App;

internal static class HotkeyHelper
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;

    public static readonly (string Label, uint Vk)[] Keys = BuildKeys();

    private static (string, uint)[] BuildKeys()
    {
        var list = new List<(string, uint)>();
        for (uint i = 0; i < 12; i++) list.Add(($"F{i + 1}", 0x70 + i));
        for (char c = 'A'; c <= 'Z'; c++) list.Add((c.ToString(), (uint)c));
        for (char c = '0'; c <= '9'; c++) list.Add((c.ToString(), (uint)c));
        return list.ToArray();
    }

    public static string LabelForKey(uint vk)
    {
        foreach (var k in Keys) if (k.Vk == vk) return k.Label;
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1); // F1..F24
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
        if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
        return (System.Windows.Forms.Keys)vk switch
        {
            System.Windows.Forms.Keys.Space => "Space",
            System.Windows.Forms.Keys.Enter => "Enter",
            System.Windows.Forms.Keys.Tab => "Tab",
            System.Windows.Forms.Keys.Back => "Backspace",
            System.Windows.Forms.Keys.Insert => "Insert",
            System.Windows.Forms.Keys.Home => "Home",
            System.Windows.Forms.Keys.End => "End",
            System.Windows.Forms.Keys.PageUp => "Page Up",
            System.Windows.Forms.Keys.PageDown => "Page Down",
            System.Windows.Forms.Keys.Pause => "Pause",
            System.Windows.Forms.Keys.Scroll => "Scroll Lock",
            System.Windows.Forms.Keys.PrintScreen => "Print Screen",
            System.Windows.Forms.Keys.Oemtilde => "`",
            System.Windows.Forms.Keys.OemMinus => "-",
            System.Windows.Forms.Keys.Oemplus => "+",
            System.Windows.Forms.Keys.OemOpenBrackets => "[",
            System.Windows.Forms.Keys.OemCloseBrackets => "]",
            System.Windows.Forms.Keys.OemPipe => "\\",
            System.Windows.Forms.Keys.OemSemicolon => ";",
            System.Windows.Forms.Keys.OemQuotes => "'",
            System.Windows.Forms.Keys.Oemcomma => ",",
            System.Windows.Forms.Keys.OemPeriod => ".",
            System.Windows.Forms.Keys.OemQuestion => "/",
            System.Windows.Forms.Keys.Multiply => "Num *",
            System.Windows.Forms.Keys.Add => "Num +",
            System.Windows.Forms.Keys.Subtract => "Num -",
            System.Windows.Forms.Keys.Decimal => "Num .",
            System.Windows.Forms.Keys.Divide => "Num /",
            System.Windows.Forms.Keys.MediaPlayPause => "Media Play/Pause",
            System.Windows.Forms.Keys.MediaStop => "Media Stop",
            System.Windows.Forms.Keys.MediaNextTrack => "Media Next",
            System.Windows.Forms.Keys.MediaPreviousTrack => "Media Prev",
            System.Windows.Forms.Keys.VolumeMute => "Volume Mute",
            System.Windows.Forms.Keys.VolumeDown => "Volume Down",
            System.Windows.Forms.Keys.VolumeUp => "Volume Up",
            _ => ((System.Windows.Forms.Keys)vk).ToString()
        };
    }

    public static uint KeyForLabel(string label)
    {
        foreach (var k in Keys) if (string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase)) return k.Vk;
        return 0x78;
    }

    public static string Format(uint modifiers, uint key)
    {
        var parts = new List<string>();
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(LabelForKey(key));
        return string.Join(" + ", parts);
    }
}
