using System;
using System.Collections.Generic;
using System.Linq;

namespace PassMgr.Ble;

public static class HidCharacterRules
{
    public static bool IsPrintableAscii(char value) => value is >= ' ' and <= '~';

    public static string DescribeUnsupportedCharacters(string value)
    {
        var invalid = new List<string>();
        foreach (var character in value)
        {
            if (IsPrintableAscii(character)) continue;
            var description = character switch
            {
                '\r' => "CR (U+000D)",
                '\n' => "LF (U+000A)",
                '\t' => "TAB (U+0009)",
                _ when char.IsControl(character) || char.IsSurrogate(character) => $"U+{(int)character:X4}",
                _ => $"„{character}” (U+{(int)character:X4})"
            };
            if (!invalid.Contains(description, StringComparer.Ordinal))
                invalid.Add(description);
        }
        return string.Join(", ", invalid);
    }
}
