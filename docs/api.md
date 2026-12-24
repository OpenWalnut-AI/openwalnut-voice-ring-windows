# OpenWalnut Voice Ring desktop API

Follow the [Windows integration examples](./integration.md) and [feature guide](./features.md) for common workflows.

See the [native setup and calling conventions](../README.md). The command names are case sensitive. Supply a JSON object for options. Coordinates and optional recovery dimensions use physical pixels. Send prepare before scanning or reconnecting. A single session owns scanning, connections, audio and settings. Bluetooth permission and the operating system radio must be enabled.

## Command reference

Use an empty object when no arguments are needed. Replace example IDs and dimensions with actual values. A State reply acknowledges the command. For asynchronous work, observe the corresponding events.

| Operation | Example options | Result | Behavior |
| --- | --- | --- | --- |
| `state` | `{}` | State | Read the current session snapshot. |
| `prepare` | `{"request":true}` | State | Check Bluetooth availability. Request permissions only after a user action. |
| `scan` | `{}` | State | Discover devices for up to 15 seconds. Collect found events. |
| `stopScan` | `{}` | State | End discovery early. |
| `connect` | `{"id":"device-id"}` | State | Use the exact ID from a found event. |
| `reconnect` | `{}` | State | Use savedId. Opening a session alone does not reconnect. |
| `disconnect` | `{}` | State | Close the connection and keep the selection. |
| `forget` | `{}` | State | Remove local selection and shortcuts. Audio files remain. |
| `refresh` | `{}` | State | Read battery, steps and firmware. |
| `syncTime` | `{}` | State | Set ring time from the phone. |
| `details` | `{}` | State | Read hardware, device name, charging state and interval. |
| `interval` | `{"seconds":300}` | State | Choose 0, 60, 300, 600, 1200 or 1800 seconds. |
| `rename` | `{"name":"My Ring"}` | State | Use 1–11 printable ASCII characters. |
| `clearSteps` | `{"confirm":true}` | State | Erase hardware step counters after confirmation. |
| `clearHistory` | `{"confirm":true}` | State | Erase device history after confirmation. |
| `factoryReset` | `{"confirm":true}` | State | Restore factory settings after confirmation. |
| `led` | `{"on":true}` | State | Turn the LED on or off. |
| `find` | `{}` | State | Flash the LED and request vibration when supported. |
| `measure` | `{"kind":"heartRate","seconds":30}` | State | Choose heartRate, spo2 or temperature. Default duration is 30 seconds. Subscribe to vitals. |
| `stopMeasurement` | `{}` | State | Cancel an active reading. |
| `sport` | `{"kind":"running"}` | State | Choose walking, running or swimming. Monitor state.sport. |
| `stopSport` | `{}` | State | End the workout. |
| `syncHistory` | `{}` | Sample[] | Fetch hardware samples and return merged recent history. |
| `history` | `{}` | Sample[] | Read cached samples. |
| `sleep` | `{"since":1735689600000}` | SleepPoint[] | Pass Unix milliseconds. Charging, disconnection or a busy ring may yield an empty list. |
| `startVoiceRecording` | `{"consent":true}` | State | Start only after recording consent. |
| `stopVoiceRecording` | `{}` | State | Finalize audio before querying clips. |
| `stopMicrophone` | `{}` | State | Recover if streaming persists after stop. |
| `clips` | `{}` | Clip[] | List recordings for this account. |
| `togglePlayback` | `{"id":"clip-id"}` | State | Use a string ID returned by clips. |
| `deleteClip` | `{"id":"clip-id"}` | State | Ask for confirmation before deleting a recording. |
| `startTouch` | `{}` | State | Subscribe to touch and contact updates. |
| `stopTouch` | `{}` | State | Stop monitoring before using hold shortcuts. |
| `startImu` | `{}` | State | Start orientation updates. |
| `stopImu` | `{}` | State | End orientation updates. |
| `recenter` | `{}` | State | Reset the reference direction. |
| `startPinch` | `{"action":"soundCue","sensitivity":"medium"}` | State | Actions include soundCue (host plays sound), voiceMemo (add consent true), ledBeacon and heartRate. Sensitivity is low, medium (default) or high. |
| `stopPinch` | `{"keepImu":false}` | State | Stop gesture detection. Set keepImu to true to retain motion updates. |
| `readHid` | `{}` | State | Read supported modes and masks before changing settings. |
| `setHid` | `{"gestures":false,"mode":1,"width":1080,"height":1920}` | State | Use display pixels. Touch mode 4 requires consent true. |
| `recoverRecording` | `{"consent":true,"width":1080,"height":1920}` | State | Read touch capabilities, restart, reconnect and enable hold-to-record. Use display pixels. |
| `resetHold` | `{"consent":true,"width":1080,"height":1920}` | State | Restart and reconnect the device to recover hold recording. Use display pixels. |

## Response objects

- **State** includes connected, savedId, battery (0–100 percent, 101 charging, 102 charged), steps, firmware, recording, hasAudio, microphoneLive, voiceMessage, playing, touchRecordingReady, touchMonitoring, imu, pinchListening and led. Device values may be missing or null before refresh.
- **State.hid** exposes touchMode, gestureMode, touchMask and gestureMask. **State.details** includes name, hardware, interval and chargingState. **State.sport** includes kind, since, steps, calories, heartRate, averageHeartRate, removed and error.
- **Sample[]** contains up to 80 recent history entries, newest first. See the field and unit notes below.
- **SleepPoint** contains source, at (Unix milliseconds) and asleep. No overnight score is supplied.
- **Clip** contains id (string), path (private file), at (Unix milliseconds) and durationMs.

## Results and events

All event messages contain type and value. Do not print raw events in production.

- found carries id, name and rssi. scanStopped or scanError terminates discovery. The state event includes connection, battery, live recording, saved shortcuts, HID capabilities and sport status. Check connected before starting work.
- History fields include timestamp in Unix seconds, steps, heart_rate, oxygen, hrv, stress, temperature in hundredths of °C, sport_mode, sleep_mode and sleep_stage. Missing data can be null or absent. Sleep stages are awake, light, deep and rem. These are sampled states without an overnight score. Other event timestamps use Unix milliseconds.
- vitals includes progress, waveform when available, worn state, heartRate, oxygen, hrv, stress, temperature in hundredths of °C, completed and error. A write acknowledgement is not a completed measurement.
- levels carries normalized audio bars. Audio is decoded to 8 kHz mono 16-bit WAV with a one-minute cap. At least 240 payload bytes are needed. The host must display recording status. On interruption check voiceMessage and clips for a partial file. A stored shortcut can arm recording after reconnect. Disable it before withdrawing consent.
- touch codes 0–7 mean hold, single, double, triple, up, down, left and right. contact carries x, y and pressed or null when cleared. motion carries pitch, roll, yaw, magnitudeG and pinchCount. pinch carries kind (single or doublePinch), impulseG and at.
- HID modes 0–3 select short videos, camera, music and slides. Mode 4 selects touch audio or the air photo shortcut depending on gestures. 255 turns the selected category off. Respect the reported capability masks. The OS controls pairing and media key routing.

Account configuration and WAV files are stored in application-private storage. Account hashing separates filenames and does not encrypt files. Never send paths, biometric data or audio to analytics. Close the session before account changes. This distribution does not include any cloud credentials or upload service.
