using System.Text;
using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class CdcDiagnosticsTests
{
    [Fact]
    public void RequestUsesFirmwareEnvelope()
    {
        using var document = JsonDocument.Parse(CdcDiagnostics.Request(42, 7));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal(42, root.GetProperty("id").GetInt32());
        Assert.Equal("cdcDiagnostics", root.GetProperty("op").GetString());
        Assert.Equal(7, root.GetProperty("section").GetInt32());
        Assert.Throws<ArgumentOutOfRangeException>(() => CdcDiagnostics.Request(1, 8));
    }

    [Fact]
    public async Task ReportContinuesAfterErrorsAndMarksBusySnapshotsUnavailable()
    {
        var calls = new List<int>();
        var report = await CdcDiagnostics.ReadReportAsync((section, _) =>
        {
            calls.Add(section);
            if (section == 4) throw new InvalidOperationException("utrata odpowiedzi");
            var fields = section switch
            {
                0 => ",\"uptimeMs\":4294967295,\"loopIterations\":2,\"heapFree\":3,\"heapMin\":4",
                2 => ",\"rxBusy\":true",
                3 => ",\"rxArduinoBytes\":0,\"rxTinyUsbBytes\":1,\"txTinyUsbFree\":2,\"activeRemaining\":3,\"queuesBusy\":true",
                7 => ",\"droppedLogs\":5",
                _ => ""
            };
            return Task.FromResult($"{{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":{section},\"sections\":8{fields}}}");
        }, "Protocol 1.0", new DateTimeOffset(2026, 12, 21, 12, 30, 0, TimeSpan.FromHours(1)), CancellationToken.None, "0.1.0");

        Assert.Equal(Enumerable.Range(0, 8), calls);
        Assert.Contains("Wersja firmware: 0.1.0", report);
        Assert.Contains("2026-12-21 12:30:00 +01:00", report);
        Assert.Contains("uptimeMs: 4294967295", report);
        Assert.Contains("rxBusy: true", report);
        Assert.Contains("expectedBytes: niedostępne", report);
        Assert.Contains("protocolLines: niedostępne", report);
        Assert.Contains("Status: utrata odpowiedzi", report);
        Assert.Contains("droppedLogs: 5", report);
        Assert.Contains("Szczegóły odmowy: niedostępne", report);
    }

    [Theory]
    [InlineData(4100u, 5u, "Nie sprawdzono warunków", "koniec sesji CDC w trakcie ramki")]
    [InlineData(0u, 0u, "Brak zapisanej odmowy BUSY", "nie została ustawiona")]
    public async Task ReportDecodesBootDiagnostics(uint mask, uint cause, string outcome, string source)
    {
        var report = await CdcDiagnostics.ReadReportAsync((section, _) =>
        {
            var fields = section == 5
                ? $",\"bootBusyMask\":{mask},\"bootBusySession\":72,\"bootUnsafeCause\":{cause}" : "";
            return Task.FromResult($"{{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":{section},\"sections\":8{fields}}}");
        }, "test", DateTimeOffset.Now, CancellationToken.None);

        Assert.Contains(outcome, report);
        Assert.Contains(source, report);
        if (mask != 0)
        {
            Assert.Contains("sesja CDC 72", report);
            Assert.Contains("mutex transferu zajęty", report);
            Assert.Contains("zatrzaśnięta blokada usbRxBootUnsafe", report);
        }
    }

    [Fact]
    public async Task UnsupportedFirmwareIsReportedForAllSectionsWithoutFurtherRequests()
    {
        var calls = 0;
        var report = await CdcDiagnostics.ReadReportAsync((_, _) =>
        {
            calls++;
            return Task.FromResult("{\"v\":1,\"id\":1,\"ok\":false,\"code\":\"unsupported_operation\"}");
        }, "Protocol 1.0", DateTimeOffset.Now, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Contains("Diagnostyka nie jest obsługiwana", report);
        Assert.Contains("Sekcja 7", report);
        Assert.Contains("partialExpired: niedostępne", report);
    }

    [Fact]
    public async Task WrongSectionIsReportedAndCancellationStopsReading()
    {
        var calls = 0;
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            CdcDiagnostics.ReadReportAsync((section, _) =>
            {
                calls++;
                if (section == 1) cancellation.Cancel();
                return Task.FromResult("{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":7,\"sections\":8}");
            }, "test", DateTimeOffset.Now, cancellation.Token));
        Assert.Equal(2, calls);
        var report = await CdcDiagnostics.ReadReportAsync((_, _) =>
            Task.FromResult("{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":7,\"sections\":8}"),
            "test", DateTimeOffset.Now, CancellationToken.None);
        Assert.Contains("Nieprawidłowa sekcja odpowiedzi", report);
    }
}
