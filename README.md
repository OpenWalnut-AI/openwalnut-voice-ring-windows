# OpenWalnut Voice Ring for Windows

Native C# SDK for Windows 10 2004+ and Windows 11 x64. Uses .NET 8, WinRT Bluetooth and a protected local protocol runtime. No Flutter installation is needed. Keep the QuickJS license with distributions.

## Build and run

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
