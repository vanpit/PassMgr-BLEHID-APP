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
        }
        return report.ToString().TrimEnd();
    }
}
