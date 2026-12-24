# Windows integration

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

The UI should deduplicate `found` rows by ID and take no action on an unselected device. Check `connected` in the connect reply before enabling controls. Fetch `state` and call `reconnect` when the stored ID is available and the user requests reconnection.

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

Show an empty-result message when the second function returns false. For replay controls, compare `state.playing` with the selected clip's `path` and keep passing its `id` to `togglePlayback`. To implement measurements, use the same dispatcher event handler and select `vitals` with a matching `kind` and a terminal result. Find all command sequences and data units in the [feature guide](./features.md).

See the [command reference](./api.md) for arguments and response schemas.
