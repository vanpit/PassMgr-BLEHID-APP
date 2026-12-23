using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public static class CdcDiagnostics
{
    private static readonly string[][] Fields =
    {
        new[] { "uptimeMs", "loopIterations", "heapFree", "heapMin" },
        new[] { "dtr", "session", "observedSession", "txFaulted", "txConnected", "txPaused" },
        new[] { "rxBusy", "parser", "enabled", "pending", "drain", "discard", "expectedBytes", "receivedBytes", "pendingBytes" },
        new[] { "rxArduinoBytes", "rxTinyUsbBytes", "txTinyUsbFree", "activeRemaining", "queuesBusy", "protocolLines", "diagnosticLines" },
        new[] { "pingReceived", "pongGenerated", "ackGenerated", "nakGenerated" },
        new[] { "overflowEvents", "interrupted", "parserTimeouts" },
        new[] { "queueFull", "unavailable", "shortWrites", "zeroWrites", "expired", "cancelled" },
        new[] { "droppedLogs", "flushDeferred", "clearDeferred", "invalidLines", "partialExpired" }
    };

    // Bit positions are defined in the firmware's CDC diagnostics documentation.
    private static readonly string[] BootBusyReasons =
    {
        "mutex CPU zajęty", "trwa komenda BLE", "mutex transferu zajęty", "mutex RX zajęty",
        "bootloader już zażądany", "trwa wpisywanie HID", "zadanie HID w kolejce",
        "trwa składanie fragmentów", "odbiór USB włączony", "wiadomość RX oczekuje na odbiór",
        "parser poza stanem nagłówka", "niepełny nagłówek RX", "zatrzaśnięta blokada usbRxBootUnsafe"
    };

    private static void AppendBootDiagnostics(StringBuilder report, JsonElement root)
    {
        report.AppendLine("Zdalny bootloader:");
        if (!TryReadUInt(root, "bootBusyMask", out var mask))
        {
            report.AppendLine("  Szczegóły odmowy: niedostępne.");
            return;
        }

        if (mask == 0)
        {
            report.AppendLine("  Brak zapisanej odmowy BUSY od uruchomienia.");
        }
        else
        {
            var session = TryReadUInt(root, "bootBusySession", out var number)
                ? number.ToString(CultureInfo.InvariantCulture) : "niedostępna";
            report.AppendLine($"  Ostatnia odmowa: sesja CDC {session}, bootBusyMask=0x{mask:X}.");
            for (var bit = 0; bit < BootBusyReasons.Length; ++bit)
                if ((mask & (1u << bit)) != 0)
                    report.AppendLine("  - " + BootBusyReasons[bit]);
            var unknown = mask & ~((1u << BootBusyReasons.Length) - 1);
            if (unknown != 0)
                report.AppendLine($"  - Nieznane bity: 0x{unknown:X}.");
            if ((mask & 0xFu) != 0)
                report.AppendLine("  Nie sprawdzono warunków za miejscem odmowy.");
        }

        var cause = TryReadUInt(root, "bootUnsafeCause", out var value) ? value switch
        {
            0 => "nie została ustawiona",
            1 => "za długi nagłówek ramki RX",
            2 => "niepoprawny nagłówek lub długość ramki RX",
            3 => "timeout niepełnej ramki RX",
            4 => "przepełnienie RX",
            5 => "koniec sesji CDC w trakcie ramki",
            _ => $"nieznana przyczyna ({value})"
        } : "niedostępna";
        report.AppendLine("  Pierwsza przyczyna usbRxBootUnsafe: " + cause + ".");
    }

    private static bool TryReadUInt(JsonElement root, string name, out uint value)
    {
        value = 0;
        return root.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Number &&
               item.TryGetUInt32(out value);
    }

    public static byte[] Request(uint id, int section)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (section is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(section));
        return JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "cdcDiagnostics", section });
    }

    public static async Task<string> ReadReportAsync(
        Func<int, CancellationToken, Task<string>> readSection, string protocolVersion,
        DateTimeOffset readAt, CancellationToken cancellationToken, string? firmwareVersion = null)
    {
        var report = new StringBuilder();
        report.AppendLine("Diagnostyka CDC");
        report.AppendLine("Wersja firmware: " + (firmwareVersion ?? "niedostępna (firmware nie podaje wersji)"));
        report.AppendLine("Wersje protokołu: " + protocolVersion);
        report.AppendLine("Data i godzina odczytu: " + readAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        report.AppendLine("Sekcje są próbkowane osobno.");
        string? unsupported = null;
        for (var section = 0; section < Fields.Length; section++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            report.AppendLine().AppendLine($"Sekcja {section}");
            JsonElement root = default;
            string? error = unsupported;
            if (error is null)
            {
                try
                {
                    using var document = JsonDocument.Parse(await readSection(section, cancellationToken));
                    root = document.RootElement.Clone();
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty("ok", out var ok) ||
                        ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        !root.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException("Nieprawidłowa odpowiedź diagnostyczna.");
                    if (ok.ValueKind == JsonValueKind.False)
                    {
                        var reason = code.GetString();
                        error = reason == "unsupported_operation"
                            ? "Diagnostyka nie jest obsługiwana przez to firmware."
                            : "Błąd dongla: " + reason;
                        if (reason == "unsupported_operation") unsupported = error;
                    }
                    else if (code.GetString() != "cdcDiagnostics" ||
                             !root.TryGetProperty("v", out var version) || !version.TryGetInt32(out var v) || v != 1 ||
                             !root.TryGetProperty("section", out var actual) || !actual.TryGetInt32(out var n) || n != section ||
                             !root.TryGetProperty("sections", out var count) || !count.TryGetInt32(out var total) || total != 8)
                        throw new InvalidOperationException("Nieprawidłowa sekcja odpowiedzi diagnostycznej.");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            if (error is not null) report.AppendLine("Status: " + error);
            foreach (var field in Fields[section])
            {
                var value = "niedostępne";
                if (error is null && root.TryGetProperty(field, out var item))
                    value = item.ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number
                        ? item.GetRawText() : "nieprawidłowa wartość";
                report.AppendLine(field + ": " + value);
            }
            if (section == 5 && error is null) AppendBootDiagnostics(report, root);
        }
        return report.ToString().TrimEnd();
    }
}
