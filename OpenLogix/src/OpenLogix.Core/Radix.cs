using System;
using System.Globalization;

namespace OpenLogix.Core;

/// <summary>Display/input radix for data-table word values.</summary>
public enum WordRadix { Dec, Hex, Bin }

/// <summary>
/// Radix formatting/parsing for 16-bit data-table words. Word values live in 0..65535
/// (the editor also accepts -32768..-1 for signed entry, matching the monitor's range rule),
/// so Hex/Bin render the unsigned 16-bit pattern and parse back into the same range.
/// </summary>
public static class Radix
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Format(int value, WordRadix radix) => radix switch
    {
        WordRadix.Dec => value.ToString(Inv),
        WordRadix.Hex => ((uint)value & 0xFFFF).ToString("X4", Inv),
        WordRadix.Bin => Convert.ToString((int)((uint)value & 0xFFFF), 2).PadLeft(16, '0'),
        _ => value.ToString(Inv),
    };

    /// <summary>
    /// Parses <paramref name="text"/> under <paramref name="radix"/>. Accepts the same range the
    /// monitor enforces: -32768..65535 (signed decimal entry; 0..65535 for hex/binary patterns).
    /// </summary>
    public static bool TryParse(string? text, WordRadix radix, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();

        switch (radix)
        {
            case WordRadix.Dec:
                if (!int.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out value)) return false;
                return value >= -32768 && value <= 65535;
            case WordRadix.Hex:
                if (!uint.TryParse(s, NumberStyles.HexNumber, Inv, out var hu) || hu > 0xFFFF) return false;
                value = (int)hu;
                return true;
            case WordRadix.Bin:
                if (s.Length == 0 || s.Length > 16) return false;
                int bv = 0;
                foreach (var ch in s)
                {
                    if (ch is not ('0' or '1')) return false;
                    bv = bv * 2 + (ch - '0');   // manual binary accumulation
                }
                value = bv;
                return true;
            default:
                return false;
        }
    }
}