# Windows SDK integration

[Setup](#set-up-a-windows-project) · [First connection](#discover-and-connect-from-a-wpf-window) · [Features](#choose-a-feature) · [Troubleshooting](#troubleshoot-on-windows) · [Command reference](./api.md)

## .NET integration examples

### Set up a Windows project

1. Install the .NET 8 SDK and use a Windows x64 machine with a Bluetooth Low Energy adapter. The SDK targets `net8.0-windows10.0.19041.0` and supports Windows 10 version 2004 or later and Windows 11. If you use Visual Studio for WPF, install the **.NET desktop development** workload.
2. Choose how to reference the SDK. For a packaged dependency, download the `.nupkg` from a successful [Windows SDK build](https://github.com/OpenWalnut-AI/openwalnut-voice-ring-windows/actions/workflows/windows.yml), extract the Actions artifact into a local NuGet source folder and install the version shown on the package. You can also reference `VoiceRing/VoiceRing.csproj` from a complete SDK checkout.
3. Build the app for x64. For example, set these properties in an existing WPF project. The runtime identifier selects the SDK's Windows x64 native asset.

```xml
<PropertyGroup>
  <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
  <UseWPF>true</UseWPF>
  <PlatformTarget>x64</PlatformTarget>
  <RuntimeIdentifier>win-x64</RuntimeIdentifier>
</PropertyGroup>
```

4. For an MSIX-packaged app, add `<DeviceCapability Name="bluetooth" />` inside the package manifest's `Capabilities` element. On an unpackaged desktop app, turn on Bluetooth in Windows Settings.
5. Keep the SDK's `owvrcore.dll` with the app's published files. A framework-dependent WPF publish requires the matching x64 .NET Desktop Runtime on the target PC. Use a self-contained publish to include that runtime. Launch the exe from its published folder to check DLL loading before attempting Bluetooth discovery.

```powershell
dotnet publish .\YourApp.csproj -c Release -r win-x64 --self-contained true
```

Keep the QuickJS license with the distribution. The native SDK uses WinRT Bluetooth and Windows media playback and requires no Flutter installation.

### Discover and connect from a WPF window

Keep one session for the signed-in account and attach a handler before discovery. The `EventReceived` callback runs on a serialized background worker. Use `Dispatcher.BeginInvoke` to queue WPF updates and return promptly. Handle UI exceptions on the UI thread and avoid blocking the SDK callback with synchronous waits. Use the discovered ID when the user selects a device row.

```csharp
using System;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenWalnut.VoiceRing;

public sealed class RingSession : IAsyncDisposable
{
    public Ring Client { get; }
    private readonly Action<JsonElement> onEvent;

    private RingSession(Ring ring, Dispatcher dispatcher, Action<JsonElement> render)
    {
        Client = ring;
        onEvent = e => dispatcher.BeginInvoke(new Action(() => render(e)));
        ring.EventReceived += onEvent;
    }

    public static async Task<RingSession> OpenAsync(
        string accountId, Dispatcher dispatcher, Action<JsonElement> render)
    {
        return new RingSession(await Ring.OpenAsync(accountId), dispatcher, render);
    }

    public async Task ScanAsync()
    {
        await Client.CallAsync("prepare", new { request = true });
        await Client.CallAsync("scan");
    }

    public async Task<JsonElement> ConnectAsync(string id)
    {
        var state = await Client.CallAsync("connect", new { id });
        if (state.ValueKind != JsonValueKind.Object ||
            !state.TryGetProperty("connected", out var connected) ||
            connected.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("The ring is not connected.");

        return await Client.CallAsync("refresh");
    }

    public async ValueTask DisposeAsync()
    {
        Client.EventReceived -= onEvent;
        await Client.DisposeAsync();
    }
}
```

Call `OpenAsync` once in your controller, then call `ScanAsync` from the Scan button. Use `ConnectAsync` after a user selects a device. The feature examples take the connected `Ring` as an argument. Pass `session.Client` from this wrapper. Await `DisposeAsync` during sign-out or application teardown. Treat an outstanding scan, connect or disconnect as an active UI operation and avoid issuing a duplicate command.

A discovery event carries the SDK's Windows device ID as a hexadecimal string. Copy the exact ID from each event. The identifier format differs from the CoreBluetooth UUID on macOS.

```json
{
  "type": "found",
  "value": { "id": "112233445566", "name": "OpenWalnut Voice Ring", "rssi": -52 }
}
```

| Event | What to do |
| --- | --- |
| `found` | Insert or update a device row using `value.id`. |
| `scanStopped` | Clear the scan indicator. Offer Scan again if the list is empty. |
| `scanError` | Clear the scan indicator and check Windows Bluetooth settings. |
| `state` | Read `value.connected` and update device controls. Reset measurement or transfer progress on disconnect. |

### Reconnect and handle errors

Opening a session loads the account settings. On a later launch, read `state.savedId`. When it exists, call `prepare` followed by `reconnect`. Confirm `connected` before enabling controls. If reconnect fails, offer a new scan. `disconnect` keeps the saved selection. `forget` removes it and clears saved shortcuts.

`CallAsync` returns a `JsonElement` or throws. Use `ValueKind` and `TryGetProperty` for fields that can be missing. Separate Bluetooth or command failures from successful empty results. Use one device operation at a time and call its stop command when available. Disposing releases Bluetooth and the audio player.

## Choose a feature

| Feature | First call | Expected result |
| --- | --- | --- |
| Heart rate, blood oxygen or temperature | [`measure`](#measure-and-display-a-reading) | A matching terminal `vitals` event. |
| Battery, clock or automatic sampling | [`refresh`, `syncTime` or `interval`](#read-device-information-and-configure-the-ring) | The returned state. |
| Workout heart rate | [`sport`](#show-workout-heart-rate) | Live `state.sport` updates when available. |
| Health history or sleep | [`syncHistory` or `sleep`](#read-history-and-sleep) | A sample array that may be empty. |
| Voice recordings | [`startVoiceRecording`](#record-a-new-clip-and-replay-it) | Recording and waveform events, then a new clip ID if audio was saved. |
| Touch, motion, pinch or HID | [Gesture commands](#use-touch-motion-pinch-and-system-hid) | Event updates or the selected configuration. |

### Measure and display a reading

Wear the ring snugly and keep the hand still. Clear the previous result before starting. Use `progress` in matching `vitals` events when present. Display the start reply as an active check. A matching terminal event supplies a completed reading or an error.

| Reading | `kind` | Example duration | Value in `vitals` |
| --- | --- | --- | --- |
| Heart rate | `heartRate` | 30 seconds | `heartRate` in bpm. |
| Blood oxygen | `spo2` | 30 seconds | `oxygen` as a percentage. |
| Temperature | `temperature` | 10 seconds | `temperature / 100` in °C. |

Use this handler from the WPF dispatcher while a temperature check is active. An empty terminal reading should close the progress UI and show No reading.

```csharp
using System;
using System.Text.Json;
using System.Threading.Tasks;
using OpenWalnut.VoiceRing;

public static class RingMeasurements
{
    public static Task<JsonElement> StartTemperatureAsync(Ring ring) =>
        ring.CallAsync("measure", new { kind = "temperature", seconds = 10 });

    public static void RenderTemperature(JsonElement message,
        Action<double> showReading, Action<string> showError, Action showNoReading)
    {
        if (!IsString(message, "type", "vitals") ||
            !message.TryGetProperty("value", out var reading) ||
            !IsString(reading, "kind", "temperature"))
            return;

        if (reading.TryGetProperty("error", out var error) &&
            error.ValueKind == JsonValueKind.String &&
            error.GetString() is { Length: > 0 } description)
        {
            showError(description);
            return;
        }

        if (!reading.TryGetProperty("completed", out var completed) ||
            completed.ValueKind != JsonValueKind.True)
            return;

        if (reading.TryGetProperty("temperature", out var raw) &&
            raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var value) &&
            double.IsFinite(value) && value > 0)
            showReading(value / 100);
        else
            showNoReading();
    }

    private static bool IsString(JsonElement item, string property, string expected) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() == expected;
}
```

The Cancel button calls `stopMeasurement`. If the check times out, end its progress UI and stop it while the link is still active. Treat a stop failure as an active sensor problem and wait for the ring to become idle before starting other device work. On disconnect, offer reconnection.

### Read device information and configure the ring

Issue these calls once the ring is connected. Use the returned state and subsequent `state` events to update the controls.

| Task | C# options and result |
| --- | --- |
| Battery, firmware and steps | Call `refresh` and read `battery`, `firmware` and `steps`. Battery 101 means charging and 102 means charged. |
| Device details | Call `details` for `state.details.name`, `hardware`, `interval` and `chargingState`. |
| Set the clock | Call `syncTime` before comparing the ring's samples with the PC clock. |
| Set automatic sampling | Call `interval` with `new { seconds = 300 }` for five minutes. Supported values are 0, 60, 300, 600, 1200 and 1800 seconds. Read `details` to confirm the change. |
| Rename and locate | Call `rename` with `new { name = "My Ring" }`. Use 1–11 printable ASCII characters. Call `find` to request LED flashing and vibration where supported. |
| Change the LED | Call `led` with `new { on = true }` or `new { on = false }`. |
| Clear or reset | Ask for confirmation before calling `clearSteps`, `clearHistory` or `factoryReset` with `new { confirm = true }`. Refresh the state after an interruption before offering another attempt. |

### Show workout heart rate

Call `sport` with `new { kind = "running" }` at the beginning of a workout. Walking and swimming are also supported. When a `state` event arrives, read `value.sport.heartRate` and `averageHeartRate` when present. Show a missing reading as unavailable. Stop the live UI when `sport.removed`, `sport.error` or disconnection indicates the stream has ended or failed. Call `stopSport` when the user ends or cancels the workout.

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

| Field | Unit | C# conversion |
| --- | --- | --- |
| History `timestamp` | Unix seconds | `DateTimeOffset.FromUnixTimeSeconds` |
| Sleep or clip `at` | Unix milliseconds | `DateTimeOffset.FromUnixTimeMilliseconds` |

The history response holds up to 80 recent samples, newest first. Deduplicate by account, device and timestamp if persisting them. Read `sleep_stage` when available for awake, light, deep and REM stages. The dedicated sleep result contains `source`, `at` and `asleep`. The SDK provides sleep samples and stages without an overnight vendor score. Show No data for a successful empty response and report exceptions as errors.

### Record a new clip and replay it

The ring captures the audio. Ask the user for recording consent and take a snapshot of the current clip IDs before starting. Keep that snapshot until Stop. Use `state.recording` for the recording indicator, `state.hasAudio` for audio arrival and `levels` for waveform bars. Await Stop to let the SDK finalize the WAV before reading the new list.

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

If no new ID appears, show that the ring did not return a new recording. If both the stop result and a state event trigger the save flow, replay each new ID only once. Pass the ID to `togglePlayback` to start or stop playback. For the play/stop label, compare `state.playing` with the selected clip's `path`. After confirmation pass the ID to `deleteClip`.

The SDK saves 8 kHz mono 16-bit WAV under `%LOCALAPPDATA%\OpenWalnutVoiceRing\owvr_recordings` in an account-specific folder. Recording is capped at one minute and requires at least 240 bytes of BLE payload capacity. On disconnect or automatic stop, check `voiceMessage` and `clips` for a new or partial file. Call `stopMicrophone` if recording has ended but the microphone stays active. Keep paths and audio out of diagnostics.

### Recover a silent ring microphone

Use this only when the ring is connected and idle. Ask for separate consent to restart the ring and change its touch mode to hold-to-record. Supply the width and height in physical pixels of the display the app uses. Convert from WPF device-independent units when necessary.

```csharp
using System.Threading.Tasks;
using OpenWalnut.VoiceRing;

public static class RingRecordingRecovery
{
    public static async Task RecoverAsync(Ring ring, bool consent, int width, int height)
    {
        if (!consent) return;
        await ring.CallAsync("recoverRecording", new { consent = true, width, height });
    }
}
```

Keep the ring's touch surface clear during the restart. Once the call returns, verify `state.connected` and `touchRecordingReady`. Then start a new recording with consent to confirm that audio arrives.

### Use touch, motion, pinch and system HID

| Feature | Usage on Windows |
| --- | --- |
| Touch and contact | Call `startTouch`. Read `touch` for gesture codes and `contact` for position and press state. Use `stopTouch` when leaving the screen or before enabling hold-to-record. |
| Motion | Call `startImu` and read `motion` events with `pitch`, `roll`, `yaw` and `magnitudeG`. Call `recenter` to update the reference and `stopImu` when finished. |
| Pinch | Call `startPinch` with `new { action = "ledBeacon", sensitivity = "medium" }`. Read `pinch.kind` for `single` or `doublePinch`. Use `stopPinch` with `new { keepImu = false }` to release both pinch and its motion stream. |
| System HID | Call `readHid` to inspect the `touchMask` and `gestureMask`. Call `setHid` with `gestures`, a supported `mode` and display dimensions in pixels. Touch mode 4 requires recording consent. Mode 255 turns off the selected category. |

Windows handles Bluetooth HID pairing and key routing. Verify shortcuts in the target app. Use the SDK's touch and motion events to test gesture detection independently. Android-specific pairing commands are unavailable on Windows.

## Troubleshoot on Windows

| Symptom | What to check |
| --- | --- |
| `DllNotFoundException` when opening a session | Verify the x64 target and the native DLL in the package or published folder. If copied manually, keep the DLL beside the application. |
| `BadImageFormatException` at startup | Check that the process and native SDK asset are both x64. For a framework-dependent app, also check the architecture of the installed .NET Desktop Runtime. |
| Scan list is empty | Turn on Bluetooth in **Settings → Bluetooth & devices**, verify the BLE adapter is available, wake the ring and release its connection to other clients. In a packaged host, check the Bluetooth device capability. |
| The saved device will not reconnect | Run `prepare` again, then scan and use the reported Windows ID if reconnect still fails. Keep Bluetooth turned on and the ring nearby during discovery. |
| Measurement times out or returns no reading | Check the active `kind`, `vitals.error` and `state.connected`. Check fit and wait for other device work to finish before retrying. |
| History or sleep is empty | Verify ring time and timestamp units. Take the ring off the charger and wait until it is idle before retrying sleep. |
| Recording creates no new clip | Check `hasAudio`, `voiceMessage` and the IDs before and after Stop. If no audio arrives, use the recovery flow with consent. |
| The clip exists but playback is silent | Check the Windows output device and app volume. Use the clip ID, and check `state.playing` before toggling again. |

## Verify your integration

| Check | Expected result |
| --- | --- |
| Run the CLI with `--test` | The offline session prints `Offline session passed`. |
| Open the x64 desktop demo and connect a physical ring | The scanned device is selectable. The status panel shows battery and firmware when available. |
| Reopen with the same account | Reconnect uses the saved device or the user can scan again. |
| Start and stop a measurement | The progress UI ends on a matching terminal result or cancellation. A disconnect clears the active reading. |
| Sync history twice and query sleep | The app avoids duplicate stored records. Successful empty sleep results display No data. |
| Record and replay with consent | The app saves a new clip and plays it once. |
| Test touch and export a report | Gesture values appear in the UI. The report includes check status, reason and duration without health readings or recordings. |
| Sign out or close the window | The session is disposed and the next account uses its own saved selection and clips. |

Use the [desktop demo](../README.md#windows-desktop-demo) to compare behavior. See the [command reference](./api.md) for payloads and return fields.
