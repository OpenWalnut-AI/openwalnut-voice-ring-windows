# Use the Voice Ring SDK

This guide describes the command and event flow shared by the OpenWalnut Voice Ring SDKs. Follow your platform's integration guide to open a session and translate each example into its call signature.

## Session and device discovery

1. Open one session for the current account and register the event handler before scanning. Use the same account ID across launches to retain that account's saved ring and recordings.
2. After the user selects **Scan**, call `prepare` with `{"request":true}`, then call `scan`. For a permission check that should avoid requesting access, use `{"request":false}` where the host supports it. A successful call acknowledges scan startup.
3. Collect `found` events as they arrive. Add or update each row by `value.id`, and display `value.name` and optional signal strength. An ID is opaque and belongs to the current platform. Discover again when moving a saved selection to another host.
4. When the user selects a row, call `connect` with `{"id":"<id from found>"}`. Enable device actions when the returned state or a `state` event reports `connected: true`. Listen for `scanStopped` or `scanError` to clear scan progress. Call `stopScan` to cancel discovery.

Use `reconnect` after `prepare` when `state.savedId` is available. Opening a session and scanning are separate operations. Use `disconnect` to release the connection while retaining the saved ring. Use `forget` to remove the saved selection and its local shortcut settings. Before signing out or changing accounts, stop active tasks and await the platform's close operation.

Read `state` for a snapshot. Subscribe to `state` events for asynchronous changes. Show action failures from the command reply and asynchronous failures from the relevant event. Register handlers before issuing commands, serialize hardware operations and ignore callbacks from sessions your UI has already released.

## Device information and settings

| What to do | Command and options | What to expect |
| --- | --- | --- |
| Refresh battery, firmware and steps | `refresh` with `{}` | `battery` values 0–100 are percentages, 101 means charging and 102 means charged. Missing values are unavailable. |
| Read name, hardware and schedule | `details` with `{}` | Read `state.details.name`, `hardware`, `interval` and `chargingState` when present. |
| Align the ring clock to the host | `syncTime` with `{}` | Useful before comparing recent measurements or sleep dates. Invoke deliberately, then check future records. |
| Change periodic measurement interval | `interval` with `{"seconds":300}` | Supported values are 0, 60, 300, 600, 1200 and 1800 seconds. Zero disables periodic measurement. Read `details` again to confirm. |
| Change the BLE display name | `rename` with `{"name":"My Ring"}` | Use 1–11 printable ASCII characters. A subsequent scan may show the updated name. |
| Test the light or locate the ring | `led` with `{"on":true}` or `find` with `{}` | Turn the LED off after testing. The find operation requests light and vibration where supported by the firmware. |

For `clearSteps`, `clearHistory` and `factoryReset`, show a distinct confirmation that names the data or settings affected. Send `{"confirm":true}` only after approval. If the operation fails or the connection drops, refresh the state and confirm with the user before retrying.

## Spot measurements and workout heart rate

1. Ask the user to wear the ring snugly and take it off the charger. Finish any recording, workout or history transfer before starting.
2. Register a `vitals` handler. Call `measure` with `{"kind":"heartRate","seconds":30}` for heart rate, `{"kind":"spo2","seconds":30}` for blood oxygen or `{"kind":"temperature","seconds":10}` for a short temperature check.
3. Match events to the requested `kind`. Render `progress` as 0–100 when available. Mark the check complete only after `completed: true` and a valid reading for that kind. Use `heartRate` in bpm, `oxygen` as a percentage and `temperature / 100` as °C. A successful `measure` reply means the start command was accepted.
4. On cancellation, call `stopMeasurement`. If the ring reports busy, let the previous cycle finish before trying again. When disconnected, reconnect to the selected ring before restarting the check. Preserve the failure reason from `vitals.error`. A timeout with partial progress remains an incomplete measurement.

For an app workout, start the ring workout with `sport` and `{"kind":"running"}`. The supported kinds are `walking`, `running` and `swimming`. Read `state.sport.heartRate` and `averageHeartRate` as updates arrive. Treat missing readings as unavailable and respond to `removed`, `error` and disconnection. Call `stopSport` when the app workout ends, including its early exit path. Keep one active workout or spot check at a time.

## History and sleep

Use `syncHistory` to fetch recent samples from the ring and `history` to read the SDK's cached samples. The response is an array ordered newest first, with up to 80 recent entries. Convert sample `timestamp` from Unix **seconds** and temperature from hundredths of a degree. Keep nullable fields nullable. When persisting or uploading to your own service, account-scope records and deduplicate repeated syncs for the same device and sample timestamp.

Call `sleep` with `since` as Unix **milliseconds**. For the last seven days, subtract `7 * 24 * 60 * 60 * 1000` from the current Unix time in milliseconds. The response includes `source`, `at` in milliseconds and `asleep`. When available, `sleep_stage` in the history array provides individual stage labels. Render sleep samples separately from overnight summaries. The SDK exposes samples and stages without a vendor sleep score.

Read sleep while the ring is connected, off the charger and idle. An empty result can occur when the time window contains no samples or when a transfer or sensor operation is in progress. Finish the other operation and retry once if appropriate. Display **No data** when an idle ring returns no sleep samples in the selected window.

## Recording, saving and playback

1. Read `clips` and keep the current clip IDs. Ask for recording consent through a user action.
2. Call `startVoiceRecording` with `{"consent":true}`. Observe `state.recording`, `state.hasAudio` and `levels` for the recording indicator, arrival of audio and waveform bars.
3. On the user's stop action, await `stopVoiceRecording` and read `clips` again. Find a clip whose ID was absent before recording. If none exists, explain that no new audio was saved.
4. To play the new clip, call `togglePlayback` with `{"id":"<new clip ID>"}`. Call it again with the same ID to stop playback. In `state`, `playing` contains the local file path while audio is playing, so compare it with `clip.path` to render the play or stop label. After user confirmation, `deleteClip` accepts the clip ID.

Clips expose `id`, `path`, `at` in milliseconds and optional `durationMs`. The SDK decodes received audio to 8 kHz mono 16-bit WAV, stores it locally and caps a recording at one minute. Recording requires a BLE payload capacity of at least 240 bytes. On disconnect, reconnect to the same account and check `voiceMessage` and `clips` for a partial recording. If the microphone remains active after stopping, use `stopMicrophone`.

Use `recoverRecording` only for a connected, idle ring after the user approves restarting it and changing the touch mode to hold-to-record. Provide `consent: true` and the actual display `width` and `height` in pixels. Wait for the recovery to finish, then start a fresh recording with consent. Keep audio and local paths out of diagnostic exports.

## Touch, motion, pinch and HID

| Feature | Start or configure | Observe and stop |
| --- | --- | --- |
| Touch and contact | `startTouch` | `touch` reports code and label. `contact` reports position and pressed state, or `null` when cleared. Use `stopTouch` before changing to hold recording. |
| Motion | `startImu` | `motion` reports pitch, roll, yaw and acceleration magnitude in g. Use `recenter` to reset the reference, then `stopImu` to release the stream. |
| Pinch | `startPinch` with `{"action":"ledBeacon","sensitivity":"medium"}` | `pinch` reports `single` or `doublePinch`. Use `stopPinch` with `{"keepImu":false}` to stop pinch and release its motion stream. |
| HID setup | `readHid`, then `setHid` | Inspect the `touchMask` or `gestureMask` first. Send `gestures`, a supported `mode` and display pixel `width` and `height`. Mode 255 turns the chosen category off. |

Touch codes 0–7 mean hold, single, double, triple, up, down, left and right. Pinch actions also include `soundCue`, `heartRate` and `voiceMemo`. Sensitivity can be `low`, `medium` or `high`. Voice memo actions and hold-to-record require recording consent. `pairSnap` and `snapSettings` require an Android host with the corresponding native bridge. For other platforms, verify OS-level HID behavior separately from the SDK's touch and motion events.

## Handle common failures

| Symptom | What to check |
| --- | --- |
| No rings in the scan list | Check the app's Bluetooth permission, wake the ring and release its connection in other apps. Try `reconnect` when the same host has a saved ring. |
| A device command fails or times out | Check `state.connected`, stop the current operation if it is still active and offer an explicit retry. Refresh before repeating a setting change. |
| Measurement is busy or has no final reading | Finish the prior operation, adjust the fit and retry after the sensor is idle. Use the terminal event and its error to decide the result. |
| History or sleep is empty | Verify the clock and date range. Wait for other work to finish and check again with the ring off the charger. |
| Recording stops with no new clip | Check the recording consent, transport payload capacity and `hasAudio`. Compare the clip list before and after the run before offering playback. |
| A gesture does not trigger a system shortcut | Verify the reported HID capability mask, current mode and OS pairing. Use `touch`, `motion` or `pinch` events to test app-side detection directly. |
