using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.OS;
using PassMgr.Ble;
using Java.Util;

namespace PassMgr.Android;

internal sealed class BleService : Java.Lang.Object, IBleService
{
    private static readonly UUID ServiceId = UUID.FromString("31d584b1-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID CommandId = UUID.FromString("31d584b2-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID EventsId = UUID.FromString("31d584b3-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID CccdId = UUID.FromString("00002902-0000-1000-8000-00805f9b34fb")!;
    private readonly Context _context;
    private readonly object _sync = new();
    private CancellationTokenSource? _run;
    private BluetoothGatt? _gatt;
    private BluetoothGattCharacteristic? _command;
    private GattCallbacks? _callbacks;
    private int _mtu = 23;
    private uint _nextId;
    private bool _sending;
    private TaskCompletionSource<string>? _reply;
    private uint _replyId;
    private uint _activeTypeId;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _protocolExtensionMinor;
    private int _maxCommandBytes = 480;
    private int _maxAssembledCommandBytes = 480;
    private int _maxSequenceActions = QuickActionRules.MaximumSteps;
    private int _maxDelayMs = 5000;
    private int _maxCustomTextBytes = QuickActionRules.MaximumTextBytes;
    private bool _supportsFragmentation;
    private bool _supportsShortcuts;
    private bool _supportsInlineText;
    private HashSet<string> _supportedKeys = new(StringComparer.Ordinal);
    private HashSet<string> _supportedModifiers = new(StringComparer.Ordinal);
    private HashSet<string> _operations = new(StringComparer.Ordinal);
    private HashSet<string> _fragmentationOperations = new(StringComparer.Ordinal);
    private int _maxInlineTextBytes = QuickActionRules.MaximumTextBytes;

    public event Action<string, bool>? StateChanged;
    public string Status { get; private set; } = "Przygotowywanie Bluetooth...";
    public bool IsConnected { get; private set; }

    public BleService(Context context) => _context = context;
    public void SetStatus(string status, bool connected = false)
    {
        Status = status;
        IsConnected = connected;
        StateChanged?.Invoke(status, connected);
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_run is not null) return;
            _run = new CancellationTokenSource();
            _ = RunAsync(_run.Token);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _run?.Cancel();
            _run = null;
            CloseConnection();
        }
        SetStatus("Połączenie zatrzymane — wróć do aplikacji.");
    }

    private void CloseConnection()
    {
        _reply?.TrySetException(new InvalidOperationException("Połączenie przerwane; wynik pisania może być nieznany."));
        _command = null;
        _callbacks?.Disconnected.TrySetResult(true);
        _callbacks = null;
        _gatt?.Disconnect();
        _gatt?.Close();
        _gatt = null;
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var manager = (BluetoothManager?)_context.GetSystemService(Context.BluetoothService);
                var adapter = manager?.Adapter;
                if (adapter is null || !adapter.IsEnabled)
                    throw new InvalidOperationException("Włącz Bluetooth w telefonie.");
                var scanner = adapter.BluetoothLeScanner ?? throw new InvalidOperationException("Skaner BLE jest niedostępny.");
                SetStatus("Wyszukiwanie urządzenia PassMgr...");
                var found = new ScanCallbacks();
                var filters = new List<ScanFilter> { new ScanFilter.Builder()!.SetServiceUuid(new ParcelUuid(ServiceId))!.Build()! };
                scanner.StartScan(filters, new ScanSettings.Builder()!.SetScanMode(global::Android.Bluetooth.LE.ScanMode.LowLatency)!.Build(), found);
                BluetoothDevice device;
                try { device = await found.Found.Task.WaitAsync(TimeSpan.FromSeconds(15), token); }
                finally { scanner.StopScan(found); }

                if (device.BondState != Bond.Bonded)
                {
                    SetStatus("Parowanie BLE: wpisz w telefonie kod z wyświetlacza dongla.");
                    if (device.BondState != Bond.Bonding && !device.CreateBond())
                        throw new InvalidOperationException("Nie udało się rozpocząć parowania BLE.");
                    var deadline = DateTime.UtcNow.AddSeconds(90);
                    while (device.BondState != Bond.Bonded && DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(500, token);
                        if (device.BondState == Bond.None)
                            throw new InvalidOperationException("Parowanie BLE zostało odrzucone lub przerwane.");
                    }
                    if (device.BondState != Bond.Bonded) throw new TimeoutException("Przekroczono czas parowania BLE.");
                }

                SetStatus("Łączenie z donglem...");
                var callbacks = new GattCallbacks(this);
                _callbacks = callbacks;
                var gatt = device.ConnectGatt(_context, false, callbacks, BluetoothTransports.Le)
                    ?? throw new InvalidOperationException("Nie udało się utworzyć połączenia GATT.");
                lock (_sync)
                {
                    if (token.IsCancellationRequested) { gatt.Close(); token.ThrowIfCancellationRequested(); }
                    _gatt = gatt;
                }
                await callbacks.Connected.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
                if (!gatt.DiscoverServices()) throw new InvalidOperationException("Nie udało się wykryć usług GATT.");
                await callbacks.Services.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                var service = gatt.GetService(ServiceId) ?? throw new InvalidOperationException("Brak usługi PassMgr.");
                var command = service.GetCharacteristic(CommandId) ?? throw new InvalidOperationException("Brak charakterystyki poleceń.");
                var events = service.GetCharacteristic(EventsId) ?? throw new InvalidOperationException("Brak charakterystyki zdarzeń.");

                _mtu = 23;
                if (gatt.RequestMtu(517))
                    _mtu = await callbacks.Mtu.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                if (_mtu < 483)
                    throw new InvalidOperationException($"Dongiel uzgodnił zbyt małe MTU ({_mtu}; wymagane 483).");
                if (!gatt.SetCharacteristicNotification(events, true))
                    throw new InvalidOperationException("Nie udało się włączyć powiadomień BLE.");
                var descriptor = events.GetDescriptor(CccdId) ?? throw new InvalidOperationException("Brak deskryptora powiadomień.");
                var enable = BluetoothGattDescriptor.EnableNotificationValue!.ToArray();
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    if (gatt.WriteDescriptor(descriptor, enable) != (int)CurrentBluetoothStatusCodes.Success)
                        throw new InvalidOperationException("Nie udało się zapisać subskrypcji BLE.");
                }
                else
                {
                    descriptor.SetValue(enable);
                    if (!gatt.WriteDescriptor(descriptor)) throw new InvalidOperationException("Nie udało się zapisać subskrypcji BLE.");
                }
                await callbacks.Descriptor.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                lock (_sync) { token.ThrowIfCancellationRequested(); _command = command; }
                SetStatus("Połączono BLE, oczekiwanie na odpowiedź dongla...");
                var deviceId = await ReadInfoAsync(gatt, command, callbacks, token);
                SetStatus($"Połączono z donglem {deviceId}. Skieruj fokus na właściwe okno komputera.", true);
                await callbacks.Disconnected.Task.WaitAsync(token);
                throw new InvalidOperationException("Dongiel rozłączony.");
            }
            catch (System.OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    if (token.IsCancellationRequested) break;
                    CloseConnection();
                }
                SetStatus($"{ex.Message} Ponawianie...");
                try { await Task.Delay(3000, token); }
                catch (System.OperationCanceledException) { break; }
            }
        }
    }

    private async Task<string> ReadInfoAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command, GattCallbacks callback, CancellationToken token)
    {
        var id = NextRequestId();
        var info = await SendRequestAsync(gatt, command, callback, id,
            JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "info" }), token);
        using var document = JsonDocument.Parse(info);
        var root = document.RootElement;
        if (GetCode(root) != "info" ||
            !root.TryGetProperty("deviceId", out var deviceId) || deviceId.ValueKind != JsonValueKind.String ||
            deviceId.GetString() is not { Length: 12 } identifier || !identifier.All(Uri.IsHexDigit) ||
            !root.TryGetProperty("protocolVersion", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
            protocol.GetString()?.StartsWith("1.", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Błędna odpowiedź info od dongla.");

        _protocolExtensionMinor = ReadMinor(root, "protocolExtensionVersion");
        _maxCommandBytes = Math.Min(ReadInt(root, "maxCommandBytes", 480), 480);
        _maxAssembledCommandBytes = ReadInt(root, "maxAssembledCommandBytes",
            _protocolExtensionMinor >= 1 ? QuickActionRules.MaximumCommandBytes : _maxCommandBytes);
        _maxSequenceActions = Math.Min(ReadInt(root, "maxSequenceActions", QuickActionRules.MaximumSteps),
            QuickActionRules.MaximumSteps);
        _maxDelayMs = Math.Min(ReadInt(root, "maxDelayMs", 5000), 5000);
        _maxCustomTextBytes = Math.Min(ReadInt(root, "maxCustomTextBytes", QuickActionRules.MaximumTextBytes),
            QuickActionRules.MaximumTextBytes);
        _supportsFragmentation = ReadBoolean(root, "supportsFragmentation");
        _operations = ReadStringSet(root, "operations");
        _supportsShortcuts = false;
        _supportsInlineText = false;
        _maxInlineTextBytes = QuickActionRules.MaximumTextBytes;
        _supportedKeys.Clear();
        _supportedModifiers.Clear();
        _fragmentationOperations = new HashSet<string>(_operations.Where(x =>
            x is "typeBegin" or "typeChunk" or "typeCommit"), StringComparer.Ordinal);
        if (_protocolExtensionMinor >= 2 && _operations.Contains("capabilities"))
        {
            var capabilities = await SendOperationAsync(gatt, command, callback, "capabilities", token);
            using var capsDocument = JsonDocument.Parse(capabilities);
            var caps = capsDocument.RootElement;
            if (GetCode(caps) != "capabilities") throw new InvalidOperationException("Nieprawidłowa odpowiedź capabilities.");
            _supportsShortcuts = ReadBoolean(caps, "supportsShortcuts");
            _supportsInlineText = ReadBoolean(caps, "supportsInlineText");
            _maxInlineTextBytes = ReadInt(caps, "maxInlineTextBytes", QuickActionRules.MaximumTextBytes);
            _fragmentationOperations = ReadStringSet(caps, "fragmentationOperations");
            _supportedKeys = ReadStringSet(caps, "supportedKeys");
            if (_operations.Contains("macroCapabilities"))
            {
                var macros = await SendOperationAsync(gatt, command, callback, "macroCapabilities", token);
                using var macroDocument = JsonDocument.Parse(macros);
                var macro = macroDocument.RootElement;
                if (GetCode(macro) != "macroCapabilities")
                    throw new InvalidOperationException("Nieprawidłowa odpowiedź macroCapabilities.");
                var ranges = ReadStringSet(macro, "supportedKeyRanges");
                _supportedModifiers = ReadStringSet(macro, "supportedModifiers");
                foreach (var range in ranges)
                {
                    if (range == "A-Z") foreach (var key in "ABCDEFGHIJKLMNOPQRSTUVWXYZ") _supportedKeys.Add(key.ToString());
                    else if (range == "0-9") foreach (var key in "0123456789") _supportedKeys.Add(key.ToString());
                    else if (range == "F1-F12") for (var i = 1; i <= 12; i++) _supportedKeys.Add("F" + i);
                }
            }
            else
                _supportsShortcuts = false;
        }
        return identifier;
    }

    private async Task WriteAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command, GattCallbacks callback, byte[] payload, CancellationToken token)
    {
        await _writeLock.WaitAsync(token);
        try
        {
            callback.Write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                if (gatt.WriteCharacteristic(command, payload, (int)GattWriteType.Default) != (int)CurrentBluetoothStatusCodes.Success)
                    throw new InvalidOperationException("Nie udało się wysłać polecenia BLE.");
            }
            else
            {
                command.WriteType = GattWriteType.Default;
                command.SetValue(payload);
                if (!gatt.WriteCharacteristic(command)) throw new InvalidOperationException("Nie udało się wysłać polecenia BLE.");
            }
            await callback.Write.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        finally { _writeLock.Release(); }
    }

    private uint NextRequestId()
    {
        lock (_sync)
        {
            var id = ++_nextId;
            if (id == 0) id = ++_nextId;
            return id;
        }
    }

    private async Task<string> SendOperationAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, string operation, CancellationToken token)
    {
        var id = NextRequestId();
        return await SendRequestAsync(gatt, command, callback, id,
            JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation }), token);
    }

    private async Task<string> SendRequestAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, uint id, byte[] payload, CancellationToken token)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _replyId = id;
            _reply = reply;
        }
        try
        {
            await WriteAsync(gatt, command, callback, payload, token);
            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        finally { lock (_sync) { if (_reply == reply) _reply = null; } }
    }

    private static string GetCode(JsonElement root)
    {
        var code = root.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        if (code is null) return "nieprawidłowa odpowiedź";
        return root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False
            ? "błąd: " + code : code;
    }

    private static int ReadMinor(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { } version || !version.StartsWith("1.", StringComparison.Ordinal) ||
            !int.TryParse(version.AsSpan(2), out var minor)) return 0;
        return minor;
    }

    private static int ReadInt(JsonElement root, string property, int fallback) =>
        root.TryGetProperty(property, out var value) && value.TryGetInt32(out var number) && number > 0
            ? number : fallback;

    private static bool ReadBoolean(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static HashSet<string> ReadStringSet(JsonElement root, string property)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                    result.Add(text);
        return result;
    }

    public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps)
    {
        if (!IsConnected) return "Połącz dongiel, aby wykonać szybką akcję.";
        try
        {
            if (steps.Count is < 1 || steps.Count > _maxSequenceActions)
                return $"Dongiel obsługuje od 1 do {_maxSequenceActions} kroków.";
            var unsupportedDelay = steps.FirstOrDefault(s =>
                s.Type == QuickActionStepType.Delay && s.DelayMs > _maxDelayMs);
            if (unsupportedDelay is not null)
                return $"Opóźnienie przekracza limit {_maxDelayMs} ms zgłoszony przez dongiel.";
            if (_protocolExtensionMinor < 2 && steps.Any(s => s.Type == QuickActionStepType.Shortcut))
                return "Połączony dongiel nie obsługuje skrótów klawiszowych (wymagany protokół 1.2).";
            if (_protocolExtensionMinor < 2 && steps.Count(s => s.Type == QuickActionStepType.Text) > 1)
                return "Połączony dongiel obsługuje tylko jeden tekst w sekwencji.";
            if (_protocolExtensionMinor < 1 && steps.Any(s => s.Type is QuickActionStepType.Delay or QuickActionStepType.Text))
                return "Opóźnienia i tekst wymagają rozszerzenia protokołu 1.1.";
            if (_protocolExtensionMinor >= 2)
            {
                if (steps.Any(s => s.Type == QuickActionStepType.Shortcut) && !_supportsShortcuts)
                    return "Połączony dongiel nie zgłasza obsługi skrótów klawiszowych.";
                if (steps.Any(s => s.Type == QuickActionStepType.Text) && !_supportsInlineText)
                    return "Połączony dongiel nie zgłasza obsługi tekstu w sekwencji.";
                var oversizedText = steps.FirstOrDefault(s =>
                    s.Type == QuickActionStepType.Text && Encoding.ASCII.GetByteCount(s.Text) > _maxInlineTextBytes);
                if (oversizedText is not null)
                    return $"Tekst przekracza limit {_maxInlineTextBytes} bajtów zgłoszony przez dongiel.";
                var unsupportedKey = steps.FirstOrDefault(s =>
                    (s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) &&
                    !_supportedKeys.Contains(s.Key));
                if (unsupportedKey is not null)
                    return $"Połączony dongiel nie obsługuje klawisza {unsupportedKey.Key}.";
                var unsupportedModifier = steps.Where(s => s.Type == QuickActionStepType.Shortcut)
                    .SelectMany(s => s.Modifiers ?? Array.Empty<string>())
                    .FirstOrDefault(m => !_supportedModifiers.Contains(m));
                if (unsupportedModifier is not null)
                    return $"Połączony dongiel nie obsługuje modyfikatora {unsupportedModifier}.";
            }
            else
            {
                var legacyOversizedText = steps.FirstOrDefault(s =>
                    s.Type == QuickActionStepType.Text && Encoding.ASCII.GetByteCount(s.Text) > _maxCustomTextBytes);
                if (legacyOversizedText is not null)
                    return $"Tekst przekracza limit {_maxCustomTextBytes} bajtów zgłoszony przez dongiel.";
                var unsupportedKey = steps.FirstOrDefault(s =>
                    (s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) &&
                    s.Key is not ("TAB" or "ENTER"));
                if (unsupportedKey is not null)
                    return $"Dongiel nie udostępnia możliwości klawisza {unsupportedKey.Key}; wykonanie zablokowano.";
            }

            var test = Protocol.QuickActionCommand(1, steps, _protocolExtensionMinor);
            var maximumWrite = Math.Min(_maxCommandBytes, _mtu - 3);
            if (test.Length > maximumWrite &&
                (!_supportsFragmentation || !_fragmentationOperations.Contains("typeBegin") ||
                 !_fragmentationOperations.Contains("typeChunk") || !_fragmentationOperations.Contains("typeCommit")))
                return "Polecenie przekracza limit połączenia, a dongiel nie zgłasza obsługi fragmentacji.";
            if (test.Length > _maxAssembledCommandBytes)
                return "Polecenie przekracza limit rozmiaru sekwencji zgłoszony przez dongiel.";
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    public async Task<string> TypeAsync(string username, string password, bool passwordOnly = false)
    {
        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        TaskCompletionSource<string> reply;
        byte[] payload;
        lock (_sync)
        {
            if (_sending || _gatt is null || _command is null || !IsConnected)
                throw new InvalidOperationException("Brak gotowego połączenia BLE albo trwa wysyłanie.");
            gatt = _gatt;
            command = _command;
            var id = ++_nextId;
            if (id == 0) id = ++_nextId;
            payload = Protocol.TypeCommand(id, username, password, _mtu, passwordOnly);
            _replyId = id;
            _reply = reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sending = true;
        }
        try
        {
            var callback = _callbacks ?? throw new InvalidOperationException("Brak obsługi połączenia BLE.");
            await WriteAsync(gatt, command, callback, payload, CancellationToken.None);
            var code = await reply.Task.WaitAsync(TimeSpan.FromSeconds(30 + (username.Length + password.Length + 2) / 2.0));
            var resultCode = GetReplyCode(code);
            return resultCode == "completed" ? "Pisanie zakończone." : $"Dongiel odrzucił lub przerwał polecenie: {resultCode}.";
        }
        catch (TimeoutException)
        {
            lock (_sync) CloseConnection();
            throw new InvalidOperationException("Brak potwierdzenia dongla. Wynik pisania jest nieznany; sprawdź komputer przed ponowieniem.");
        }
        finally
        {
            Array.Clear(payload);
            lock (_sync) { if (_reply == reply) _reply = null; _sending = false; }
        }
    }

    public async Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps)
    {
        var incompatibility = QuickActionCompatibilityError(steps);
        if (incompatibility is not null) throw new InvalidOperationException(incompatibility);

        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        uint id;
        byte[] payload;
        var extension = _protocolExtensionMinor;
        lock (_sync)
        {
            if (_sending || _gatt is null || _command is null || !IsConnected)
                throw new InvalidOperationException("Dongiel jest niedostępny albo trwa inna sekwencja.");
            gatt = _gatt;
            command = _command;
            callback = _callbacks ?? throw new InvalidOperationException("Brak obsługi połączenia BLE.");
            id = ++_nextId;
            if (id == 0) id = ++_nextId;
            payload = Protocol.QuickActionCommand(id, steps, extension);
            _sending = true;
            _activeTypeId = id;
        }

        try
        {
            var maxWrite = Math.Min(_maxCommandBytes, _mtu - 3);
            string response;
            if (payload.Length <= maxWrite)
            {
                response = await SendFinalTypeAsync(gatt, command, callback, id, payload, GetActionTimeout(steps));
            }
            else
            {
                if (payload.Length > _maxAssembledCommandBytes)
                    throw new InvalidOperationException("Polecenie przekracza limit 8192 bajtów.");
                var begin = Protocol.TransferEnvelope(id, "typeBegin", totalBytes: payload.Length);
                var beginResponse = await SendRequestAsync(gatt, command, callback, id, begin, CancellationToken.None);
                if (GetReplyCode(beginResponse) != "upload_started")
                    throw new InvalidOperationException($"Dongiel odrzucił transfer sekwencji: {GetReplyCode(beginResponse)}.");

                var commandJson = Encoding.ASCII.GetString(payload);
                var offset = 0;
                while (offset < commandJson.Length)
                {
                    var chunkLength = Protocol.MaximumChunkLength(id, offset, commandJson, maxWrite);
                    var chunk = Protocol.TransferEnvelope(id, "typeChunk", offset: offset,
                        data: commandJson.Substring(offset, chunkLength));
                    var chunkResponse = await SendRequestAsync(gatt, command, callback, id, chunk, CancellationToken.None);
                    using var chunkDocument = JsonDocument.Parse(chunkResponse);
                    var chunkCode = GetCode(chunkDocument.RootElement);
                    if (chunkCode is "błąd: cancelled" or "cancelled")
                        throw new System.OperationCanceledException("Dongiel anulował szybką akcję.");
                    if (chunkCode != "chunk_received" ||
                        !chunkDocument.RootElement.TryGetProperty("receivedBytes", out var received) ||
                        !received.TryGetInt32(out var acknowledged) || acknowledged != offset + chunkLength)
                        throw new InvalidOperationException($"Dongiel nie potwierdził poprawnego fragmentu sekwencji: {chunkCode}.");
                    offset += chunkLength;
                }

                response = await SendFinalTypeAsync(gatt, command, callback, id,
                    Protocol.TransferEnvelope(id, "typeCommit"), GetActionTimeout(steps));
            }
            var code = GetReplyCode(response);
            return code == "completed" ? "Szybka akcja zakończona." :
                code is "cancelled" or "błąd: cancelled" ? "Szybka akcja anulowana." :
                $"Dongiel odrzucił lub przerwał szybką akcję: {code}.";
        }
        catch (System.OperationCanceledException)
        {
                return "Szybka akcja anulowana.";
        }
        catch (TimeoutException)
        {
            lock (_sync) CloseConnection();
            throw new InvalidOperationException("Brak potwierdzenia dongla. Wynik akcji jest nieznany; sprawdź komputer przed ponowieniem.");
        }
        finally
        {
            Array.Clear(payload);
            lock (_sync) { _activeTypeId = 0; _sending = false; }
        }
    }

    private async Task<string> SendFinalTypeAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, uint id, byte[] payload, TimeSpan timeout)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync) { _replyId = id; _reply = reply; }
        try
        {
            await WriteAsync(gatt, command, callback, payload, CancellationToken.None);
            return await reply.Task.WaitAsync(timeout);
        }
        finally { lock (_sync) { if (_reply == reply) _reply = null; } }
    }

    private static TimeSpan GetActionTimeout(IReadOnlyList<QuickActionStep> steps)
    {
        var delays = steps.Where(s => s.Type == QuickActionStepType.Delay).Sum(s => (long)s.DelayMs);
        var characters = steps.Where(s => s.Type == QuickActionStepType.Text).Sum(s => (long)s.Text.Length);
        var hidActions = steps.Count(s => s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) + characters;
        return TimeSpan.FromMilliseconds(30_000 + delays + hidActions * 500L);
    }

    private static string GetReplyCode(string reply)
    {
        using var document = JsonDocument.Parse(reply);
        return GetCode(document.RootElement);
    }

    public async Task CancelTypingAsync()
    {
        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        uint cancelId;
        lock (_sync)
        {
            if (!_sending || _activeTypeId == 0 || _gatt is null || _command is null || _callbacks is null)
                throw new InvalidOperationException("Nie ma aktywnej szybkiej akcji do anulowania.");
            gatt = _gatt;
            command = _command;
            callback = _callbacks;
            cancelId = ++_nextId;
            if (cancelId == 0) cancelId = ++_nextId;
        }
        await WriteAsync(gatt, command, callback, Protocol.TransferEnvelope(cancelId, "cancel"), CancellationToken.None);
    }

    private void HandleEvent(byte[] value)
    {
        try
        {
            using var json = JsonDocument.Parse(value);
            var root = json.RootElement;
            if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1 ||
                !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetUInt32(out var requestId) ||
                !root.TryGetProperty("code", out var codeValue) || codeValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("ok", out var ok) || (ok.ValueKind != JsonValueKind.True && ok.ValueKind != JsonValueKind.False)) return;
            var code = codeValue.GetString();
            if (code is null || (ok.ValueKind == JsonValueKind.True && code == "accepted")) return;
            lock (_sync) { if (requestId == _replyId) _reply?.TrySetResult(root.GetRawText()); }
        }
        catch (JsonException)
        {
            lock (_sync) _reply?.TrySetException(new InvalidOperationException("Nieprawidłowa odpowiedź dongla; wynik pisania może być nieznany."));
        }
    }

    private sealed class ScanCallbacks : ScanCallback
    {
        public TaskCompletionSource<BluetoothDevice> Found { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void OnScanResult(ScanCallbackType callbackType, ScanResult? result)
        {
            if (result?.Device is { } device) Found.TrySetResult(device);
        }
        public override void OnScanFailed(ScanFailure errorCode) => Found.TrySetException(new InvalidOperationException($"Błąd skanowania BLE: {errorCode}."));
    }

    private sealed class GattCallbacks : BluetoothGattCallback
    {
        private readonly BleService _owner;
        public TaskCompletionSource<bool> Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Services { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Mtu { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Descriptor { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Write { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public GattCallbacks(BleService owner) => _owner = owner;
        private static void Complete(TaskCompletionSource<bool> task, GattStatus status) {
            if (status == GattStatus.Success) task.TrySetResult(true);
            else task.TrySetException(new InvalidOperationException($"Błąd GATT: {status}."));
        }
        public override void OnConnectionStateChange(BluetoothGatt? gatt, GattStatus status, ProfileState newState)
        {
            if (status == GattStatus.Success && newState == ProfileState.Connected) Connected.TrySetResult(true);
            else if (newState == ProfileState.Disconnected || status != GattStatus.Success)
            {
                var error = new InvalidOperationException($"Połączenie BLE przerwane: {status}.");
                Connected.TrySetException(error);
                Services.TrySetException(error);
                Mtu.TrySetException(error);
                Descriptor.TrySetException(error);
                Write.TrySetException(error);
                Disconnected.TrySetResult(true);
                lock (_owner._sync)
                    if (ReferenceEquals(_owner._callbacks, this))
                        _owner._reply?.TrySetException(new InvalidOperationException("Połączenie przerwane; wynik pisania może być nieznany."));
            }
        }
        public override void OnServicesDiscovered(BluetoothGatt? gatt, GattStatus status) => Complete(Services, status);
        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, GattStatus status)
        {
            if (status == GattStatus.Success) Mtu.TrySetResult(mtu);
            else Mtu.TrySetException(new InvalidOperationException($"Nie udało się uzgodnić MTU: {status}."));
        }
        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, GattStatus status) => Complete(Descriptor, status);
        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, GattStatus status) => Complete(Write, status);
        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(33) && ReferenceEquals(_owner._callbacks, this) &&
                characteristic?.Uuid?.Equals(EventsId) == true && characteristic.GetValue() is { } bytes)
                _owner.HandleEvent(bytes);
        }
        public override void OnCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic characteristic, byte[] value)
        {
            if (ReferenceEquals(_owner._callbacks, this) && characteristic.Uuid?.Equals(EventsId) == true)
                _owner.HandleEvent(value);
        }
    }
}
