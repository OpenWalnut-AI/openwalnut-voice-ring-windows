using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Media.Core;
using Windows.Media.Playback;
using System.Runtime.InteropServices.WindowsRuntime;

namespace OpenWalnut.VoiceRing;

public sealed class Ring : IAsyncDisposable
{
    [DllImport("owvrcore", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr owvr_open();
    [DllImport("owvrcore", CallingConvention = CallingConvention.Cdecl)]
    static extern void owvr_drop(IntPtr context);
    [DllImport("owvrcore", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr owvr_step(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string input);

    readonly TaskFactory queue = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);
    readonly Dictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    readonly Dictionary<string, int> streams = new();
    readonly Dictionary<string, string> values;
    readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenWalnutVoiceRing").Replace('\\', '/');
    readonly string key;
    string Settings => $"{root}/{key}.json";
    string Folder => $"{root}/owvr_recordings/{key}";
    IntPtr core;
    int serial;
    bool closing;
    Timer? timer;
    readonly object closeGate = new();
    Task? close;
    public event Action<JsonElement>? EventReceived;

    Ring(string account)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account))).ToLowerInvariant();
        Directory.CreateDirectory(root);
        values = File.Exists(Settings) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Settings)) ?? new() : new();
        core = owvr_open();
        if (core == IntPtr.Zero) throw new InvalidOperationException("Core unavailable");
    }
    public static async Task<Ring> OpenAsync(string account)
    {
        var ring = new Ring(account);
        try
        {
            await ring.Invoke("open", new { owner = account, key = ring.key, root = ring.root, values = ring.values, phone = "Windows", android = false, life = "resumed" });
            return ring;
        }
        catch { ring.Release(); throw; }
    }
    public async Task<JsonElement> CallAsync(string operation, object? options = null)
    {
        if (operation is "open" or "close") throw new ArgumentException("Reserved operation");
        if (operation == "recoverRecording")
        {
            if (!JsonSerializer.SerializeToElement(options ?? new { }).TryGetProperty("consent", out var consent) || consent.ValueKind != JsonValueKind.True)
                throw new ArgumentException("Recovery requires consent");
            await Invoke("readHid", new { });
            operation = "resetHold";
        }
        return await Invoke(operation, options ?? new { });
    }

    Task<JsonElement> Invoke(string operation, object args) => queue.StartNew(() =>
    {
        ObjectDisposedException.ThrowIf(closing || core == IntPtr.Zero, this);
        var payload = JsonSerializer.SerializeToElement(args);
        if (payload.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected JSON object");
        closing = operation == "close";
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[++serial] = completion;
        Pump(["call", serial, operation, payload]);
        return completion.Task;
    }).Unwrap();

    void Post(params object?[] message) => queue.StartNew(() => Pump(message));
    void Pump(object?[]? message)
    {
        if (core == IntPtr.Zero) return;
        try
        {
            var ptr = owvr_step(core, message == null ? "" : JsonSerializer.Serialize(message));
            var batch = JsonSerializer.Deserialize<JsonElement>(Marshal.PtrToStringUTF8(ptr) ?? throw new InvalidOperationException("Runtime failed"));
            var delay = batch[0].GetInt32();
            timer ??= new Timer(_ => queue.StartNew(() => Pump(null)));
            timer.Change(delay, Timeout.Infinite);
            foreach (var m in batch[1].EnumerateArray())
            {
                switch (m[0].GetString())
                {
                    case "result":
                        if (pending.Remove(m[1].GetInt32(), out var c))
                        {
                            if (m[2].ValueKind == JsonValueKind.Null) c.TrySetResult(m[3]);
                            else c.TrySetException(new InvalidOperationException(m[2].GetString()));
                        }
                        break;
                    case "event": EventReceived?.Invoke(m[1]); break;
                    case "store":
                        var k = m[1].GetString()!;
                        if (m[2].ValueKind == JsonValueKind.Null) values.Remove(k); else values[k] = m[2].GetString()!;
                        File.WriteAllText(Settings + ".tmp", JsonSerializer.Serialize(values));
                        File.Move(Settings + ".tmp", Settings, true);
                        break;
                    case "listen": case "request": _ = Dispatch(m); break;
                }
            }
        }
        catch (Exception error) { Release(error); }
    }
    async Task Dispatch(JsonElement m)
    {
        var id = m[1].GetInt32();
        var op = m[2].GetString()!;
        var listen = m[0].GetString() == "listen";
        try
        {
            if (listen) { streams[op] = id; await Listen(id, op, m[3]); }
            else Post("reply", id, null, await Request(op, m[3]));
        }
        catch
        {
            if (listen) Post("error", id);
            else Post("reply", id, true, null);
        }
    }
    bool Active(string op, int id) => core != IntPtr.Zero && streams.GetValueOrDefault(op) == id;
    BluetoothLEAdvertisementWatcher? watcher;
    BluetoothLEDevice? device;
    readonly List<GattDeviceService> services = new();
    readonly List<GattCharacteristic> channels = new();
    GattCharacteristic? reader;
    Task? subscription;
    MediaPlayer? player;

    async Task Listen(int id, string op, JsonElement a)
    {
        switch (op)
        {
            case "status":
                var adapter = await BluetoothAdapter.GetDefaultAsync();
                var radio = adapter == null ? null : await adapter.GetRadioAsync();
                Post("data", id, adapter == null || !adapter.IsLowEnergySupported ? "unsupported" : radio?.State == RadioState.Off ? "poweredOff" : "ready");
                break;
            case "scan":
                watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
                watcher.Received += (_, e) =>
                {
                    var ad = e.Advertisement;
                    var bytes = new List<int>();
                    if (ad.ManufacturerData.FirstOrDefault() is { } md)
                    {
                        bytes.Add(md.CompanyId & 255); bytes.Add(md.CompanyId >> 8);
                        bytes.AddRange(md.Data.ToArray().Select(b => (int)b));
                    }
                    Post("data", id, new object[] { e.BluetoothAddress.ToString("X12"), ad.LocalName, e.RawSignalStrengthInDBm, "unknown", ad.ServiceUuids.Select(g => g.ToString()).ToArray(), bytes });
                };
                watcher.Stopped += (_, e) => { if (e.Error != BluetoothError.Success) Post("error", id); };
                watcher.Start(); break;
            case "connect":
                var address = Convert.ToUInt64(a[0].GetString(), 16);
                var target = await BluetoothLEDevice.FromBluetoothAddressAsync(address) ?? throw new IOException("Device unavailable");
                if (!Active(op, id)) { target.Dispose(); return; }
                device = target;
                target.ConnectionStatusChanged += (d, _) =>
                {
                    if (d.ConnectionStatus == BluetoothConnectionStatus.Disconnected) Post("data", id, "disconnected");
                };
                // An uncached GATT request initiates the physical Windows connection.
                var result = await target.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                if (!Active(op, id) || result.Status != GattCommunicationStatus.Success)
                {
                    foreach (var service in result.Services) service.Dispose();
                    throw new IOException("Discovery failed");
                }
                services.AddRange(result.Services);
                Post("data", id, "connected");
                break;
            case "notify":
                reader = channels[a.GetInt32()];
                reader.ValueChanged += Received;
                subscription = Subscribe(reader);
                await subscription; break;
            default: throw new NotSupportedException(op);
        }
    }
    static async Task Subscribe(GattCharacteristic characteristic)
    {
        var status = await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
        if (status != GattCommunicationStatus.Success) throw new IOException("Subscription failed");
    }
    void Received(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var frame = e.CharacteristicValue.ToArray().Select(b => (int)b).ToArray();
        queue.StartNew(() => { if (sender == reader && streams.TryGetValue("notify", out var id)) Pump(["data", id, frame]); });
    }
    void Disconnect()
    {
        if (reader != null) reader.ValueChanged -= Received;
        reader = null; subscription = null;
        channels.Clear();
        foreach (var service in services) service.Dispose();
        services.Clear(); device?.Dispose(); device = null;
    }
    async Task<object?> Request(string op, JsonElement a)
    {
        switch (op)
        {
            case "permission":
                // Desktop GATT does not require permission to change the radio state.
                return new[] { true, false };
            case "cancel":
                var kind = streams.FirstOrDefault(x => x.Value == a.GetInt32()).Key;
                if (kind != null) streams.Remove(kind);
                if (kind == "scan") { watcher?.Stop(); watcher = null; }
                if (kind == "connect") Disconnect();
                break;
            case "services":
                var rows = new List<object>();
                var current = device;
                foreach (var service in services.ToArray())
                {
                    var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Cached);
                    if (current != device) throw new IOException("Disconnected");
                    if (result.Status != GattCommunicationStatus.Success) continue;
                    var chars = new List<object>();
                    foreach (var c in result.Characteristics)
                    {
                        var flags = c.CharacteristicProperties;
                        chars.Add(new object[]{c.Uuid.ToString(),flags.HasFlag(GattCharacteristicProperties.Write),
                        flags.HasFlag(GattCharacteristicProperties.WriteWithoutResponse),flags.HasFlag(GattCharacteristicProperties.Notify),channels.Count});
                        channels.Add(c);
                    }
                    rows.Add(new object[] { service.Uuid.ToString(), chars });
                }
                return rows;
            case "mtu": return services.First().Session.MaxPduSize - 3;
            case "write":
                var writer = channels[a[0].GetInt32()];
                if (subscription != null) await subscription;
                var buffer = a[1].EnumerateArray().Select(v => v.GetByte()).ToArray().AsBuffer();
                var mode = a[2].GetBoolean() ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse;
                if (await writer.WriteValueAsync(buffer, mode) != GattCommunicationStatus.Success) throw new IOException("Write failed");
                break;
            case "mkdir": Directory.CreateDirectory(Folder); break;
            case "folder": return Directory.Exists(Folder);
            case "list": return new DirectoryInfo(Folder).GetFiles("*.wav").Select(f => new object[] { Folder + "/" + f.Name, f.Length }).ToArray();
            case "save": File.WriteAllBytes(Clip(a[0]), a[1].GetBytesFromBase64()); break;
            case "rename": File.Move(Clip(a[0]), Clip(a[1])); break;
            case "exists": return File.Exists(Clip(a));
            case "delete": File.Delete(Clip(a)); break;
            case "play":
                player?.Dispose();
                player = new MediaPlayer { Source = MediaSource.CreateFromUri(new Uri(Path.GetFullPath(Clip(a)))) };
                player.MediaEnded += (_, _) => Post("played");
                player.MediaFailed += (_, _) => Post("played");
                player.Play(); break;
            case "stop": player?.Pause(); break;
            default: throw new NotSupportedException(op);
        }
        return null;
    }
    string Clip(JsonElement value)
    {
        string path = value.GetString()!;
        if (path != Folder + "/" + Path.GetFileName(path) || !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^[0-9]+\.wav(\.part)?$") || new FileInfo(path).LinkTarget != null) throw new IOException("Invalid recording");
        return path;
    }
    void Release(Exception? failure = null)
    {
        if (core == IntPtr.Zero) return;
        timer?.Dispose();
        owvr_drop(core); core = IntPtr.Zero;
        foreach (var c in pending.Values) c.TrySetException(failure ?? new ObjectDisposedException(nameof(Ring)));
        pending.Clear(); streams.Clear();
        watcher?.Stop(); player?.Dispose(); Disconnect();
    }
    public ValueTask DisposeAsync()
    {
        lock (closeGate) return new ValueTask(close ??= CloseAsync());
    }
    async Task CloseAsync()
    {
        try { if (core != IntPtr.Zero) await Invoke("close", new { }).WaitAsync(TimeSpan.FromSeconds(12)); }
        finally { await queue.StartNew(() => Release()); }
    }
}
