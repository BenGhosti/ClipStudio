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
        return "F9";
    }

    public static uint KeyForLabel(string label)
    {
        foreach (var k in Keys) if (string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase)) return k.Vk;
        return 0x78;
    }

    public static string Format(uint modifiers, uint key)
    {
        var parts = new List<string>();
        if ((modifiers & ModControl) != 0) parts.Add("Strg");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Umschalt");
        if ((modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(LabelForKey(key));
        return string.Join(" + ", parts);
    }
}
