using System;
using System.Collections.Generic;
using System.Linq;

namespace PassMgr.Ble;

public enum QuickActionStepType
{
    Key,
    Shortcut,
    Delay,
    Text
}

public sealed record QuickActionStep(
    QuickActionStepType Type,
    string Key = "",
    IReadOnlyList<string>? Modifiers = null,
    int DelayMs = 0,
    string Text = "");

public sealed record QuickAction(
    Guid Id,
    string Label,
    int Order,
    IReadOnlyList<QuickActionStep> Steps,
    int FormatVersion = 1);

public static class QuickActionRules
{
    public const int MaximumActions = 5;
    public const int MaximumSteps = 32;
    public const int MaximumTextBytes = 256;
    public const int MaximumCommandBytes = 8192;

    public static readonly string[] Keys =
    {
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "TAB", "ENTER", "ESC", "BACKSPACE", "SPACE", "PAGE_UP", "PAGE_DOWN",
        "HOME", "END", "ARROW_UP", "ARROW_DOWN", "ARROW_LEFT", "ARROW_RIGHT",
        "WIN", "DELETE", "INSERT"
    };

    public static readonly string[] Modifiers = { "CTRL", "ALT", "SHIFT", "WIN", "RALT" };

    public static void Validate(QuickAction action)
    {
        if (action.Id == Guid.Empty) throw new ArgumentException("Id akcji jest nieprawidłowy.");
        if (string.IsNullOrWhiteSpace(action.Label)) throw new ArgumentException("Etykieta akcji nie może być pusta.");
        if (action.Order < 0) throw new ArgumentException("Kolejność akcji jest nieprawidłowa.");
        if (action.FormatVersion != 1) throw new ArgumentException("Nieobsługiwana wersja definicji akcji.");
        if (action.Steps is null || action.Steps.Count is < 1 or > MaximumSteps)
            throw new ArgumentException($"Akcja musi zawierać od 1 do {MaximumSteps} kroków.");

        foreach (var step in action.Steps)
        {
            switch (step.Type)
            {
                case QuickActionStepType.Key:
                    ValidateKey(step.Key);
                    break;
                case QuickActionStepType.Shortcut:
                    ValidateKey(step.Key);
                    if (step.Modifiers is null || step.Modifiers.Count == 0 ||
                        step.Modifiers.Any(m => !Modifiers.Contains(m, StringComparer.Ordinal)) ||
                        step.Modifiers.Distinct(StringComparer.Ordinal).Count() != step.Modifiers.Count)
                        throw new ArgumentException("Skrót musi zawierać unikalne, poprawne modyfikatory.");
                    break;
                case QuickActionStepType.Delay:
                    if (step.DelayMs is < 1 or > 5000)
                        throw new ArgumentException("Opóźnienie musi wynosić od 1 do 5000 ms.");
                    break;
                case QuickActionStepType.Text:
                    if (step.Text.Length > MaximumTextBytes || step.Text.Any(c => !HidCharacterRules.IsPrintableAscii(c)))
                        throw new ArgumentException("Tekst musi zawierać maksymalnie 256 drukowalnych znaków ASCII.");
                    break;
                default:
                    throw new ArgumentException("Nieobsługiwany typ kroku.");
            }
        }
    }

    public static void ValidateKey(string key)
    {
        if (!Keys.Contains(key, StringComparer.Ordinal))
            throw new ArgumentException("Wybierz klawisz obsługiwany przez protokół 1.2.");
    }
}
