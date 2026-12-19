using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace PassMgr.Ble;

public sealed record TextTransferItem(QuickActionStep Step, int SourceLength, int Position, bool IsAppendedEnter = false);
public sealed record ParsedTextTransfer(IReadOnlyList<TextTransferItem> Items);

public static class TextShortcutParser
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["PAGEUP"] = "PAGE_UP", ["PAGEDOWN"] = "PAGE_DOWN",
        ["UP"] = "ARROW_UP", ["DOWN"] = "ARROW_DOWN",
        ["LEFT"] = "ARROW_LEFT", ["RIGHT"] = "ARROW_RIGHT"
    };

    public static ParsedTextTransfer Parse(string text, bool interpret, CancellationToken cancellationToken = default)
    {
        var invalid = new List<string>();
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var c = text[i];
            if (c is '\r' or '\n' or '\t') continue;
            var decomposedCandidate = i + 1 < text.Length && IsCombiningMark(text[i + 1]);
            if (HidCharacterRules.IsPrintableAscii(c) && !decomposedCandidate) continue;
            if ((c > 127 || decomposedCandidate) &&
                TryGetPolishShortcut(text.AsSpan(i), out _, out var polishLength))
            {
                i += polishLength - 1;
                continue;
            }
            if (HidCharacterRules.IsPrintableAscii(c)) continue;
            var length = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var code = length == 2 ? char.ConvertToUtf32(c, text[i + 1]) : c;
            var display = char.IsControl(c) || char.IsSurrogate(c) && length == 1
                ? "" : $"„{text.Substring(i, length)}” ";
            invalid.Add($"{display}U+{code:X4} (poz. {i + 1})");
            i += length - 1;
        }
        if (invalid.Count != 0)
            throw new ArgumentException("Nieobsługiwane znaki: " + string.Join(", ", invalid) + ". Obsługiwane jest drukowalne ASCII, TAB oraz końce linii.");
        if (text.Length == 0) throw new ArgumentException("Tekst jest pusty.");

        var items = new List<TextTransferItem>();
        for (var i = 0; i < text.Length;)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var position = i + 1;
            if (IsPolishMappingCandidate(text, i) &&
                TryGetPolishShortcut(text.AsSpan(i), out var polishStep, out var polishLength))
            {
                items.Add(new(polishStep, polishLength, position));
                i += polishLength;
            }
            else if (interpret && text.AsSpan(i).StartsWith("{{@SRT:", StringComparison.OrdinalIgnoreCase))
            {
                var end = text.IndexOf("}}", i + 7, StringComparison.Ordinal);
                if (end < 0) throw Error(position, "Niedomknięta sekwencja.");
                var step = ParseCommand(text.Substring(i + 7, end - i - 7), position);
                var length = end + 2 - i;
                items.Add(new(step, length, position));
                i += length;
            }
            else if (text[i] is '\r' or '\n' or '\t')
            {
                var length = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                items.Add(new(new QuickActionStep(QuickActionStepType.Key, text[i] == '\t' ? "TAB" : "ENTER"),
                    length, position));
                i += length;
            }
            else
            {
                items.Add(new(new QuickActionStep(QuickActionStepType.Text, Text: text[i].ToString()), 1, position));
                i++;
            }
        }
        return new ParsedTextTransfer(items);
    }

    private static bool IsPolishMappingCandidate(string text, int index) =>
        text[index] > 127 ||
        index + 1 < text.Length && IsCombiningMark(text[index + 1]);

    private static bool IsCombiningMark(char value) =>
        value is '\u0301' or '\u0307' or '\u0328';

    private static bool TryGetPolishShortcut(ReadOnlySpan<char> source, out QuickActionStep step, out int sourceLength)
    {
        string? key = null;
        var uppercase = false;
        if (source.Length > 0)
        {
            switch (source[0])
            {
                case 'ą': key = "A"; break;
                case 'Ą': key = "A"; uppercase = true; break;
                case 'ć': key = "C"; break;
                case 'Ć': key = "C"; uppercase = true; break;
                case 'ę': key = "E"; break;
                case 'Ę': key = "E"; uppercase = true; break;
                case 'ł': key = "L"; break;
                case 'Ł': key = "L"; uppercase = true; break;
                case 'ń': key = "N"; break;
                case 'Ń': key = "N"; uppercase = true; break;
                case 'ó': key = "O"; break;
                case 'Ó': key = "O"; uppercase = true; break;
                case 'ś': key = "S"; break;
                case 'Ś': key = "S"; uppercase = true; break;
                case 'ź': key = "X"; break;
                case 'Ź': key = "X"; uppercase = true; break;
                case 'ż': key = "Z"; break;
                case 'Ż': key = "Z"; uppercase = true; break;
            }
        }

        sourceLength = 1;
        if (key is null && source.Length > 1)
        {
            var mark = source[1];
            switch ((source[0], mark))
            {
                case ('a', '\u0328'): case ('A', '\u0328'): key = "A"; uppercase = source[0] == 'A'; break;
                case ('c', '\u0301'): case ('C', '\u0301'): key = "C"; uppercase = source[0] == 'C'; break;
                case ('e', '\u0328'): case ('E', '\u0328'): key = "E"; uppercase = source[0] == 'E'; break;
                case ('n', '\u0301'): case ('N', '\u0301'): key = "N"; uppercase = source[0] == 'N'; break;
                case ('o', '\u0301'): case ('O', '\u0301'): key = "O"; uppercase = source[0] == 'O'; break;
                case ('s', '\u0301'): case ('S', '\u0301'): key = "S"; uppercase = source[0] == 'S'; break;
                case ('z', '\u0301'): case ('Z', '\u0301'): key = "X"; uppercase = source[0] == 'Z'; break;
                case ('z', '\u0307'): case ('Z', '\u0307'): key = "Z"; uppercase = source[0] == 'Z'; break;
            }
            if (key is not null) sourceLength = 2;
        }

        step = key is null
            ? new QuickActionStep(QuickActionStepType.Text)
            : new QuickActionStep(QuickActionStepType.Shortcut, key,
                uppercase ? new[] { "RALT", "SHIFT" } : new[] { "RALT" });
        return key is not null;
    }

    private static QuickActionStep ParseCommand(string command, int position)
    {
        var value = command.Trim().ToUpperInvariant();
        if (value.StartsWith("DELAY:", StringComparison.Ordinal))
        {
            if (!int.TryParse(value.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var delay) ||
                delay is < 1 or > 5000)
                throw Error(position, "DELAY wymaga liczby od 1 do 5000 ms.");
            return new QuickActionStep(QuickActionStepType.Delay, DelayMs: delay);
        }
        var parts = value.Split('+').Select(part => part.Trim()).ToArray();
        var key = parts[^1];
        if (Aliases.TryGetValue(key, out var canonical)) key = canonical;
        if (!QuickActionRules.Keys.Contains(key, StringComparer.Ordinal))
            throw Error(position, "Nieznany klawisz lub polecenie.");
        if (parts.Length == 1) return new QuickActionStep(QuickActionStepType.Key, key);
        var modifiers = parts[..^1];
        if (modifiers.Length == 0 ||
            modifiers.Any(m => !QuickActionRules.Modifiers.Contains(m, StringComparer.Ordinal)) ||
            modifiers.Distinct(StringComparer.Ordinal).Count() != modifiers.Length)
            throw Error(position, "Nieobsługiwane lub powtórzone modyfikatory skrótu.");
        return new QuickActionStep(QuickActionStepType.Shortcut, key, modifiers);
    }

    private static ArgumentException Error(int position, string message) =>
        new($"{message} Pozycja: {position}.");
}
