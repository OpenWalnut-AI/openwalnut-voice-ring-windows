# Windows SDK integration

[Set up](#net-integration-examples) · [Connect](#discover-and-connect-from-a-wpf-window) · [Measure](#measure-and-display-a-reading) · [History](#read-history-and-sleep) · [Recording](#record-a-new-clip-and-replay-it) · [Command reference](./api.md)

## .NET integration examples

Target `net8.0-windows10.0.19041.0` or newer and publish for `win-x64`. Use the NuGet package from the build artifact or reference `VoiceRing/VoiceRing.csproj`. Keep the packaged native DLL available to the app at launch. A self-contained build includes the .NET runtime. For a packaged app, declare the Bluetooth device capability.

### Discover and connect from a WPF window

The SDK provides `JsonElement` replies and emits callbacks from a background worker. Dispatch UI changes with `Dispatcher.BeginInvoke` rather than waiting synchronously from the callback. Keep the same session while the window is open. Connect on selection, then dispose it when the user signs out or leaves the window.

```csharp
using System;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenWalnut.VoiceRing;

public sealed class RingSession : IAsyncDisposable
{
    private Ring? ring;

    public async Task ScanAsync(string accountId, Dispatcher dispatcher, Action<JsonElement> render)
    {
        if (ring is null)
        {
            ring = await Ring.OpenAsync(accountId);
            ring.EventReceived += e => dispatcher.BeginInvoke(new Action(() => render(e)));
        }

        await ring.CallAsync("prepare", new { request = true });
        await ring.CallAsync("scan");
    }

    public async Task<JsonElement> ConnectAsync(string id)
    {
        var session = ring ?? throw new InvalidOperationException("Open a session first.");
        return await session.CallAsync("connect", new { id });
    }

    public async ValueTask DisposeAsync()
    {
        if (ring is not null) await ring.DisposeAsync();
        ring = null;
    }
}
```

Insert or update device rows from `found` events using `value.id`. End the scan indicator on `scanStopped` or `scanError`. After the user selects a device, wait until the connect reply or a `state` event reports `connected: true`. Call `refresh` to show battery, steps and firmware. On the next launch, read `state.savedId`, then call `prepare` followed by `reconnect` if a selection exists. If reconnect fails, offer Scan.

### Measure and display a reading

Use the existing dispatcher event handler while a measurement is active. For example, to start a 30-second heart rate check, call the following on the connected session.

```csharp
await ring.CallAsync("measure", new { kind = "heartRate", seconds = 30 });
```

The reply confirms the start. In the listener, match `type == "vitals"` and `value.kind` to the active measurement. Show `value.progress` when available. When `value.completed` is true, display the reading if valid. Show the SDK error if `value.error` is present. If no terminal event arrives, clear the progress UI and stop the measurement if the link is still active.

| Reading | `kind` | Field in the terminal event |
| --- | --- | --- |
| Heart rate | `heartRate` | `heartRate` in bpm. |
| Blood oxygen | `spo2` | `oxygen` as a percentage. |
| Temperature | `temperature` | `temperature / 100` in °C. |

Call `stopMeasurement` from the Cancel button. Wait until the measurement has ended before starting a history sync, workout or recording.

### Read history and sleep

Call `syncHistory` to download recent samples from the ring and `history` to read the local cache. For sleep, pass a starting timestamp in milliseconds. The ring should be connected, off its charger and idle.

```csharp
using System;
using System.Text.Json;
using System.Threading.Tasks;
using OpenWalnut.VoiceRing;

public static class RingHistory
{
    public static async Task<(JsonElement Samples, JsonElement Sleep)> SyncAsync(Ring ring)
    {
        var samples = await ring.CallAsync("syncHistory");
        var since = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds();
        var sleep = await ring.CallAsync("sleep", new { since });
        if (samples.ValueKind != JsonValueKind.Array || sleep.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Expected sample arrays from the ring.");
        return (samples, sleep);
    }
}
```

History sample `timestamp` is in Unix seconds. Sleep `at` is in Unix milliseconds. Use `DateTimeOffset.FromUnixTimeSeconds` and `DateTimeOffset.FromUnixTimeMilliseconds` respectively. A successful empty response can appear as No data. Display exceptions as errors so the user can retry.

### Record a new clip and replay it

Use these functions with the open session. Call the first only after consent. Keep its return value until the user presses Stop. Avoid issuing new sensor commands while recording is active.

```csharp
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenWalnut.VoiceRing;

public static class RingRecordings
{
    public static async Task<HashSet<string>> StartRecordingAsync(Ring ring, bool consent)
    {
        if (!consent) throw new System.InvalidOperationException("Recording consent required.");

        var previous = await ring.CallAsync("clips");
        var ids = previous.EnumerateArray()
            .Select(clip => clip.GetProperty("id").GetString()!)
            .ToHashSet();
        await ring.CallAsync("startVoiceRecording", new { consent = true });
        return ids;
    }

    public static async Task<bool> StopAndPlayNewClipAsync(Ring ring, HashSet<string> previousIds)
    {
        await ring.CallAsync("stopVoiceRecording");
        var current = await ring.CallAsync("clips");
        foreach (var clip in current.EnumerateArray())
        {
            var id = clip.GetProperty("id").GetString()!;
            if (!previousIds.Contains(id))
            {
                await ring.CallAsync("togglePlayback", new { id });
                return true;
            }
        }
        return false;
    }
}
```

Show an empty-result message when the second function returns false. For replay controls, compare `state.playing` with the selected clip's `path` and keep passing its `id` to `togglePlayback`. Find all command sequences and data units in the [feature guide](./features.md).

See the [command reference](./api.md) for arguments and response schemas.
