# OpenWalnut Voice Ring for Windows

[Integration examples](docs/integration.md) · [Feature guide](docs/features.md) · [Command reference](docs/api.md)

Native C# SDK for Windows 10 2004+ and Windows 11 x64. Uses .NET 8, WinRT Bluetooth and a protected local protocol runtime. No Flutter installation is needed. Keep the QuickJS license with distributions.

## Windows desktop demo

Extract the Windows x64 native demo ZIP and run `OpenWalnutVoiceRingDemo.exe`. For a local development build, run `dotnet run --project DesktopDemo` with the .NET 8 SDK. Select a ring and connect before starting a test.

**One-click test** offers full checks after confirming the ring is worn, or connection and data checks without measurements. Both modes show individual results and can export a JSON report with outcome, reason and timing. Sleep with no recent samples appears as **No data**. Initiate recording and touch tests separately from the main window. The language picker switches between English and Simplified Chinese.

The full test runs heart rate, temperature and blood oxygen before downloading history. When the ring disconnects, the demo can reconnect to the saved device and retry the interrupted check once, with up to four reconnection attempts per run. An interrupted heart rate check uses a 10-second cycle after reconnection. Each measurement requires a completed reading to pass. If a measurement cannot be stopped, the checks that need an idle ring are skipped and the local recording list can still be checked.

The sleep check first looks for sleep samples from the last seven days in synced history, then tries a dedicated read when the ring can provide one. An empty result appears as **No data**. A skipped row shows its reason, such as measurements excluded, a failed prerequisite, or cancellation.

Download the `OpenWalnut-Voice-Ring-Windows` artifact from a successful Windows SDK run. Open `OpenWalnut-Voice-Ring-Windows-Native-x64.zip` from the artifact and extract the full folder before opening the demo. The ZIP includes the .NET runtime. [Windows SDK builds](https://github.com/OpenWalnut-AI/openwalnut-voice-ring-windows/actions/workflows/windows.yml)

## Build and run the CLI

Install .NET 8 SDK and enable Bluetooth. For a packaged app declare the bluetooth device capability. In PowerShell, run these commands in the repository root.

```powershell
dotnet run --project Demo -- --test
dotnet run --project Demo -- 'prepare={"request":true}' scan wait=15
dotnet run --project Demo -- prepare 'connect={"id":"112233445566"}' refresh syncHistory disconnect
dotnet pack VoiceRing -c Release
```

Use the ID printed by the scanner. Demo accepts an ordered sequence of commands with optional JSON arguments. It prints events and results locally, including identifiers and health data. Keep logs private. The offline check requires no hardware.

## Integrate

Reference VoiceRing/VoiceRing.csproj or install the generated OpenWalnut.VoiceRing NuGet package. Target net8.0-windows10.0.19041.0 or newer, win-x64. Ship owvrcore.dll beside the application. Events run on a serialized worker. Dispatch UI updates to the UI thread and avoid blocking event handlers.

```csharp
using OpenWalnut.VoiceRing;

await using var ring = await Ring.OpenAsync(accountId);
ring.EventReceived += HandleEvent;
await ring.CallAsync("prepare", new { request = true });
await ring.CallAsync("scan");
// Select a device ID from the found events.
await ring.CallAsync("connect", new { id = selectedId });
var status = await ring.CallAsync("refresh");
```

See the [API reference](docs/api.md). CallAsync returns JsonElement and throws on errors. Use one session per account. Disconnect before switching apps. Never start recording or change the touch mode without explicit consent. Check clips after stopping, then use togglePlayback with the new ID. Recordings and settings stay under LocalAppData/OpenWalnutVoiceRing. OS-level keyboard capture and Android pairing commands are excluded.
