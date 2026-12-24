using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public static class Protocol
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int ReadExtensionMinor(JsonElement info)
    {
        if (!info.TryGetProperty("protocolExtensionVersion", out var value) ||
            value.ValueKind != JsonValueKind.String)
            return 0;
        return ReadExtensionMinor(value.GetString());
    }

    public static int ReadExtensionMinor(string? version)
    {
        if (version is null || !version.StartsWith("1.", StringComparison.Ordinal) ||
            !int.TryParse(version.AsSpan(2), out var minor)) return 0;
        return minor;
    }

    public static async Task<KeyIntervalCapabilities> ReadKeyIntervalCapabilitiesAsync(
        Func<string, Task<string?>> sendOperation)
    {
        var response = await sendOperation("keyIntervalCapabilities");
        if (response is null) return KeyIntervalCapabilities.Legacy;
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("code", out var error) && error.ValueKind == JsonValueKind.String &&
            error.GetString() == "unsupported_operation")
            return KeyIntervalCapabilities.Legacy;

        if (!root.TryGetProperty("ok", out ok) || ok.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String ||
            code.GetString() != "keyIntervalCapabilities" ||
            !root.TryGetProperty("minKeyIntervalMs", out var minimum) ||
            minimum.ValueKind != JsonValueKind.Number || !minimum.TryGetInt32(out var min) ||
            !root.TryGetProperty("defaultKeyIntervalMs", out var defaultValue) ||
            defaultValue.ValueKind != JsonValueKind.Number || !defaultValue.TryGetInt32(out var defaultMs) ||
            !root.TryGetProperty("maxKeyIntervalMs", out var maximum) ||
            maximum.ValueKind != JsonValueKind.Number || !maximum.TryGetInt32(out var max) ||
            min < 1 || min > defaultMs || defaultMs > max || max > ushort.MaxValue)
            throw new InvalidOperationException("Nieprawidłowa odpowiedź keyIntervalCapabilities.");
        return new KeyIntervalCapabilities(min, defaultMs, max)
        {
            SupportsMaxSpeed = root.TryGetProperty("supportsMaxSpeed", out var supportsMaxSpeed) &&
                supportsMaxSpeed.ValueKind == JsonValueKind.True
        };
    }

    public static async Task<(IReadOnlyList<string> Keys, IReadOnlyList<string> Modifiers,
        string? FirmwareVersion, string? CdcProtocolVersion,
        bool LedStatusConfigurable, bool LedStatusSupported)> ReadMacroCapabilitiesAsync(
        int protocolExtensionMinor, Func<string, Task<string>> sendOperation)
    {
        if (protocolExtensionMinor < 2) return (Array.Empty<string>(), Array.Empty<string>(), null, null, false, false);

        // Early firmware 1.2 versions omitted macroCapabilities from info.operations.
        // Query it based on the protocol extension version for backward compatibility.
        var response = await sendOperation("macroCapabilities");
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("code", out var code) || code.GetString() != "macroCapabilities")
            throw new InvalidOperationException("Dongiel odrzucił macroCapabilities: " +
                (root.TryGetProperty("code", out var error) && error.ValueKind == JsonValueKind.String
                    ? error.GetString() : "nieprawidłowa odpowiedź") + ".");

        var keys = new List<string>();
        foreach (var range in root.GetProperty("supportedKeyRanges").EnumerateArray())
        {
            switch (range.GetString())
            {
                case "A-Z": keys.AddRange("ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(c => c.ToString())); break;
                case "0-9": keys.AddRange("0123456789".Select(c => c.ToString())); break;
                case "F1-F12": keys.AddRange(Enumerable.Range(1, 12).Select(i => "F" + i)); break;
            }
        }
        var modifiers = root.GetProperty("supportedModifiers").EnumerateArray()
            .Select(m => m.GetString() ?? throw new InvalidOperationException("Nieprawidłowy modyfikator dongla."))
            .ToArray();
        return (keys, modifiers, ReadVersion("firmwareVersion"), ReadVersion("cdcProtocolVersion"),
            ReadCapability("ledStatusConfigurable"), ReadCapability("ledStatusSupported"));

        bool ReadCapability(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        string? ReadVersion(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
    }

    public static byte[] TypeCommand(uint id, string username, string password, int mtu, bool passwordOnly = false)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (!passwordOnly && (username.Length > 96 || username.Any(c => !HidCharacterRules.IsPrintableAscii(c))))
            throw new ArgumentException("Użytkownik musi zawierać maksymalnie 96 znaków ASCII (spacje i znaki drukowalne).");
        if (password.Length > 256 || password.Any(c => !HidCharacterRules.IsPrintableAscii(c)))
            throw new ArgumentException("Hasło musi zawierać maksymalnie 256 znaków ASCII (spacje i znaki drukowalne).");

        var bytes = passwordOnly
            ? JsonSerializer.SerializeToUtf8Bytes(new
            {
                v = 1, id, op = "type", password,
                sequence = new object[] { new { field = "password" } }
            }, JsonOptions)
            : JsonSerializer.SerializeToUtf8Bytes(new
            {
                v = 1, id, op = "type", username, password,
                sequence = new object[] { new { field = "username" }, new { key = "TAB" }, new { field = "password" }, new { key = "ENTER" } }
            }, JsonOptions);
        if (bytes.Length > 480 || bytes.Length > mtu - 3)
            throw new ArgumentException("Polecenie jest zbyt długie dla połączenia BLE. Skróć dane i spróbuj ponownie.");
        return bytes;
    }

    public static byte[] QuickActionCommand(
        uint id,
        IReadOnlyList<QuickActionStep> steps,
        int protocolExtensionMinor = 2,
        int mtu = 517)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (steps is null || steps.Count is < 1 or > QuickActionRules.MaximumSteps)
            throw new ArgumentException($"Sekwencja musi zawierać od 1 do {QuickActionRules.MaximumSteps} kroków.");

        var textSteps = steps.Count(s => s.Type == QuickActionStepType.Text);
        if (protocolExtensionMinor < 2 && textSteps > 1)
            throw new ArgumentException("Ten dongiel obsługuje tylko jeden krok tekstowy w sekwencji.");
        if (protocolExtensionMinor < 2 && steps.Any(s => s.Type == QuickActionStepType.Shortcut))
            throw new ArgumentException("Skróty klawiszowe wymagają protokołu 1.2.");
        if (protocolExtensionMinor < 1 && steps.Any(s => s.Type is QuickActionStepType.Delay or QuickActionStepType.Text))
            throw new ArgumentException("Opóźnienia i tekst wymagają rozszerzenia protokołu 1.1.");

        var sequence = new List<object>(steps.Count);
        string? customText = null;
        foreach (var step in steps)
        {
            switch (step.Type)
            {
                case QuickActionStepType.Key:
                    QuickActionRules.ValidateKey(step.Key);
                    sequence.Add(new { key = step.Key });
                    break;
                case QuickActionStepType.Shortcut:
                    QuickActionRules.ValidateKey(step.Key);
                    if (step.Modifiers is null || step.Modifiers.Count == 0 ||
                        step.Modifiers.Any(m => !QuickActionRules.Modifiers.Contains(m, StringComparer.Ordinal)) ||
                        step.Modifiers.Distinct(StringComparer.Ordinal).Count() != step.Modifiers.Count)
                        throw new ArgumentException("Skrót musi zawierać unikalne, poprawne modyfikatory.");
                    sequence.Add(new { shortcut = new { modifiers = step.Modifiers, key = step.Key } });
                    break;
                case QuickActionStepType.Delay:
                    if (step.DelayMs is < 1 or > 5000)
                        throw new ArgumentException("Opóźnienie musi wynosić od 1 do 5000 ms.");
                    sequence.Add(new { delay = step.DelayMs });
                    break;
                case QuickActionStepType.Text:
                    if (step.Text.Length > QuickActionRules.MaximumTextBytes || step.Text.Any(c => !HidCharacterRules.IsPrintableAscii(c)))
                        throw new ArgumentException("Tekst musi zawierać maksymalnie 256 drukowalnych znaków ASCII.");
                    if (protocolExtensionMinor < 2)
                    {
                        customText = step.Text;
                        sequence.Add(new { field = "customtext" });
                    }
                    else
                        sequence.Add(new { text = step.Text });
                    break;
                default:
                    throw new ArgumentException("Nieobsługiwany typ kroku.");
            }
        }

        object request = customText is null
            ? new { v = 1, id, op = "type", sequence }
            : new { v = 1, id, op = "type", customtext = customText, sequence };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
        if (bytes.Length > QuickActionRules.MaximumCommandBytes)
            throw new ArgumentException("Zserializowane polecenie przekracza limit 8192 bajtów.");
        if (mtu < 4) throw new ArgumentOutOfRangeException(nameof(mtu));
        return bytes;
    }

    public static byte[] TransferEnvelope(uint id, string operation, int totalBytes = 0, int offset = 0, string? data = null)
    {
        if (operation == "typeBegin")
            return JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation, totalBytes }, JsonOptions);
        if (operation == "typeChunk")
            return JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation, offset, data }, JsonOptions);
        if (operation == "typeCommit" || operation == "cancel")
            return JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation }, JsonOptions);
        throw new ArgumentException("Nieznana operacja transferu.", nameof(operation));
    }

    public static byte[] TextCommand(uint id, IReadOnlyList<QuickActionStep> steps, int extension)
    {
        var text = steps.FirstOrDefault(s => s.Type == QuickActionStepType.Text)?.Text;
        var field = extension >= 1 ? "customtext" : "password";
        var sequence = steps.Select(s => s.Type switch
        {
            QuickActionStepType.Text => (object)new { field },
            QuickActionStepType.Key => new { key = s.Key },
            QuickActionStepType.Shortcut => new { shortcut = new { modifiers = s.Modifiers, key = s.Key } },
            QuickActionStepType.Delay => new { delay = s.DelayMs },
            _ => throw new ArgumentException("Nieobsługiwany typ kroku.")
        }).ToArray();
        var request = new Dictionary<string, object> { ["v"] = 1, ["id"] = id, ["op"] = "type" };
        if (text is not null) request[field] = text;
        request["sequence"] = sequence;
        return JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
    }

    public static int MaximumChunkLength(uint id, int offset, string command, int maximumWriteBytes)
    {
        var low = 1;
        var high = Math.Min(command.Length - offset, maximumWriteBytes);
        var best = 0;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var envelope = TransferEnvelope(id, "typeChunk", offset: offset, data: command.Substring(offset, middle));
            if (envelope.Length <= maximumWriteBytes)
            {
                best = middle;
                low = middle + 1;
            }
            else high = middle - 1;
        }
        if (best == 0) throw new ArgumentException("MTU nie wystarcza do wysłania fragmentu polecenia.");
        return best;
    }
}
