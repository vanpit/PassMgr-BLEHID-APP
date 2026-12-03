using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
        TaskCompletionSource<string> reply;
        uint id;
        lock (_sync)
        {
            id = ++_nextId;
            if (id == 0) id = ++_nextId;
            _replyId = id;
            _reply = reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "info" });
            await WriteAsync(gatt, command, callback, payload, token);
            string result;
            try { result = await reply.Task.WaitAsync(TimeSpan.FromSeconds(15), token); }
            catch (TimeoutException) { throw new TimeoutException("Brak odpowiedzi info od dongla"); }
            if (!result.StartsWith("info:", StringComparison.Ordinal))
                throw new InvalidOperationException($"Błędna odpowiedź info: {result}.");
            return result.Substring(5);
        }
        finally { lock (_sync) { if (_reply == reply) _reply = null; } }
    }

    private static async Task WriteAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command, GattCallbacks callback, byte[] payload, CancellationToken token)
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
            return code == "completed" ? "Pisanie zakończone." : $"Dongiel odrzucił lub przerwał polecenie: {code}.";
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
            if (code is null) return;
            if (!ok.GetBoolean()) code = "błąd: " + code;
            else if (code == "accepted") return;
            if (code == "info")
            {
                if (!root.TryGetProperty("deviceId", out var deviceId) || deviceId.ValueKind != JsonValueKind.String ||
                    deviceId.GetString() is not { Length: 12 } identifier ||
                    !identifier.All(Uri.IsHexDigit) ||
                    !root.TryGetProperty("protocolVersion", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
                    protocol.GetString()?.StartsWith("1.", StringComparison.Ordinal) != true)
                    code = "nieprawidłowa odpowiedź info";
                else
                    code = "info:" + identifier;
            }
            lock (_sync) { if (requestId == _replyId) _reply?.TrySetResult(code); }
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
