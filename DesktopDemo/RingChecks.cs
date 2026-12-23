using System.Diagnostics;
using System.Text.Json;

namespace OpenWalnut.VoiceRing.DesktopDemo;

internal static class RingJson
{
    internal static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    internal static string? Text(this JsonElement value, string key) =>
        value.Field(key) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    internal static bool True(this JsonElement value, string key) => value.Field(key).ValueKind == JsonValueKind.True;
    internal static double? Number(this JsonElement value, string key) =>
        value.Field(key) is { ValueKind: JsonValueKind.Number } field && field.TryGetDouble(out var number)
            ? number : null;
}

internal sealed record CheckRow(string Id, string Status, string? Reason = null, long? DurationMs = null);
internal sealed record CheckDisplay(CheckRow Row, string? Detail = null);
internal sealed record CheckReport(int Schema, string Host, DateTimeOffset StartedAt, DateTimeOffset EndedAt, CheckRow[] Rows);

internal sealed class CheckFailure(string reason, string? message = null) : Exception(message ?? reason)
{
    internal string Reason { get; } = reason;
}

internal sealed class RingChecks(Ring ring)
{
    internal static readonly string[] Steps =
    [
        "initialization", "bluetooth", "connection", "battery", "firmware", "steps", "details",
        "history", "sleep", "clips", "spo2", "heartRate", "temperature"
    ];

    static readonly HashSet<string> VitalChecks = ["spo2", "heartRate", "temperature"];
    static readonly HashSet<string> DeferredChecks = ["history", "sleep", "clips"];
    static readonly HashSet<string> RequiredChecks = ["initialization", "bluetooth", "connection", "battery"];
    readonly List<JsonElement> history = [];
    JsonElement state;

    internal async Task<CheckReport> RunAsync(bool withMeasurements, Action<CheckDisplay> update,
        Action<JsonElement> renderState, CancellationToken cancellation, bool skipRadio = false)
    {
        var started = DateTimeOffset.UtcNow;
        var rows = Steps.ToDictionary(id => id, id => new CheckRow(id, "pending"));
        var blocked = false;
        var recoveriesRemaining = 4;
        var measurementStopFailed = false;
        var order = withMeasurements
            ? Steps.Where(id => !DeferredChecks.Contains(id) && !VitalChecks.Contains(id))
                .Concat(new[] { "heartRate", "temperature", "spo2" }).Concat(Steps.Where(DeferredChecks.Contains))
            : Steps;

        foreach (var id in order)
        {
            var requiresIdleRing = VitalChecks.Contains(id) || id is "history" or "sleep";
            if (cancellation.IsCancellationRequested || (!withMeasurements && VitalChecks.Contains(id))
                || (blocked && id != "clips") || (measurementStopFailed && requiresIdleRing))
            {
                var reason = cancellation.IsCancellationRequested ? "cancelled"
                    : !withMeasurements && VitalChecks.Contains(id) ? "notSelected"
                    : measurementStopFailed ? "stopFailed" : "dependency";
                Set(new CheckRow(id, "skipped", reason));
                continue;
            }

            if (skipRadio && id == "bluetooth")
            {
                Set(new CheckRow(id, "skipped", "offline"));
                continue;
            }

            Set(new CheckRow(id, "running"));
            var watch = Stopwatch.StartNew();
            try
            {
                string? detail;
                try
                {
                    detail = await CheckAsync(id, renderState, cancellation);
                }
                catch (Exception error) when (recoveriesRemaining > 0 && !cancellation.IsCancellationRequested
                    && id is not ("initialization" or "bluetooth" or "connection")
                    && (error is not CheckFailure issue || issue.Reason != "stopFailed"))
                {
                    var snapshot = await ring.CallAsync("state");
                    if (snapshot.True("connected") || snapshot.Text("savedId") is null) throw;
                    recoveriesRemaining--;
                    Set(new CheckRow(id, "running", "reconnecting"));
                    await Task.Delay(750, cancellation);
                    try
                    {
                        await ring.CallAsync("prepare", new { request = true });
                        cancellation.ThrowIfCancellationRequested();
                        state = await ring.CallAsync("reconnect");
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException)
                    {
                        throw new CheckFailure("disconnected");
                    }
                    renderState(state);
                    if (!state.True("connected")) throw new CheckFailure("disconnected");
                    cancellation.ThrowIfCancellationRequested();
                    if (VitalChecks.Contains(id))
                    {
                        try { await ring.CallAsync("stopMeasurement"); }
                        catch { throw new CheckFailure("stopFailed"); }
                    }
                    detail = id == "heartRate"
                        ? await MeasureAsync(ring, id, cancellation, seconds: 10)
                        : await CheckAsync(id, renderState, cancellation);
                }
                cancellation.ThrowIfCancellationRequested();
                Set(new CheckRow(id, "passed", DurationMs: watch.ElapsedMilliseconds), detail);
            }
            catch (OperationCanceledException)
            {
                Set(new CheckRow(id, "skipped", "cancelled", watch.ElapsedMilliseconds));
            }
            catch (CheckFailure error)
            {
                var status = error.Reason switch
                {
                    "noData" or "noSleepSamples" => "noData",
                    "charging" or "dependency" or "selectDevice" => "skipped",
                    _ => "failed"
                };
                Set(new CheckRow(id, status, error.Reason, watch.ElapsedMilliseconds), error.Message);
                if (error.Reason == "stopFailed") measurementStopFailed = true;
            }
            catch (Exception error)
            {
                Set(new CheckRow(id, "failed", "sdkError", watch.ElapsedMilliseconds), error.Message);
            }

            if (RequiredChecks.Contains(id) && rows[id].Status != "passed") blocked = true;
        }

        return new CheckReport(1, "Windows Native", started, DateTimeOffset.UtcNow, Steps.Select(id => rows[id]).ToArray());

        void Set(CheckRow row, string? detail = null)
        {
            rows[row.Id] = row;
            update(new CheckDisplay(row, detail));
        }
    }

    async Task<string?> CheckAsync(string id, Action<JsonElement> renderState, CancellationToken cancellation)
    {
        if (VitalChecks.Contains(id)) return await MeasureAsync(ring, id, cancellation);
        switch (id)
        {
            case "initialization":
                SaveState(await ring.CallAsync("state"));
                if (state.Field("connected").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new CheckFailure("invalidResponse");
                return null;
            case "bluetooth":
                await ring.CallAsync("prepare", new { request = true });
                return null;
            case "connection":
                if (!state.True("connected") && state.Text("savedId") is null)
                    throw new CheckFailure("selectDevice");
                if (!state.True("connected")) SaveState(await ring.CallAsync("reconnect"));
                RequireConnected();
                return null;
            case "battery":
                SaveState(await ring.CallAsync("refresh"));
                RequireConnected();
                return state.Number("battery") switch
                {
                    101 => "Charging",
                    102 => "Charged",
                    >= 0 and <= 100 => $"{state.Number("battery"):0}%",
                    _ => throw new CheckFailure("invalidResponse")
                };
            case "firmware":
                return state.Text("firmware") is { Length: > 0 } firmware ? firmware : throw new CheckFailure("noData");
            case "steps":
                return state.Number("steps") is >= 0 and var steps ? steps.ToString("0") : throw new CheckFailure("noData");
            case "details":
                SaveState(await ring.CallAsync("details"));
                RequireConnected();
                var details = state.Field("details");
                if (details.ValueKind != JsonValueKind.Object) throw new CheckFailure("noData");
                return string.Join(" · ", new[] { details.Text("name"), details.Text("hardware") }
                    .Where(part => !string.IsNullOrEmpty(part)));
            case "history":
                RequireConnected();
                var samples = ReadArray(await ring.CallAsync("syncHistory"));
                if (samples.Any(row => !(row.Number("timestamp") > 0))) throw new CheckFailure("invalidResponse");
                history.Clear();
                history.AddRange(samples);
                return Count(history.Count);
            case "sleep":
                RequireConnected();
                var since = DateTimeOffset.UtcNow.AddDays(-7);
                var cached = history.Count(row => row.Number("timestamp") >= since.ToUnixTimeSeconds()
                    && row.Number("sleep_mode") is not null);
                if (cached > 0) return Count(cached);
                if (state.Number("battery") is 101 or 102) throw new CheckFailure("charging");
                var sleep = ReadArray(await ring.CallAsync("sleep", new { since = since.ToUnixTimeMilliseconds() }));
                if (sleep.Any(row => row.Number("at") is null || row.Field("asleep").ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                    throw new CheckFailure("invalidResponse");
                return Count(sleep.Length, "noSleepSamples");
            case "clips":
                return ReadArray(await ring.CallAsync("clips")).Length.ToString();
            default:
                throw new CheckFailure("invalidResponse");
        }

        void SaveState(JsonElement snapshot)
        {
            state = snapshot;
            renderState(snapshot);
        }

        void RequireConnected()
        {
            if (!state.True("connected")) throw new CheckFailure("disconnected");
        }
    }

    internal static JsonElement[] ReadArray(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : throw new CheckFailure("invalidResponse");

    static string Count(int count, string emptyReason = "noData") =>
        count > 0 ? count.ToString() : throw new CheckFailure(emptyReason);

    internal static async Task<string> MeasureAsync(Ring ring, string kind, CancellationToken cancellation, int seconds = 30)
    {
        for (int attempt = 0; attempt <= 6; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 2 : 5.5), cancellation);
            if (!(await ring.CallAsync("state")).True("connected")) throw new CheckFailure("disconnected");
            var outcome = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Receive(JsonElement evt)
            {
                var value = evt.Field("value");
                if (evt.Text("type") == "vitals" && value.Text("kind") == kind &&
                    (value.True("completed") || value.Text("error") is not null))
                    outcome.TrySetResult(value);
                if (evt.Text("type") == "state" && !value.True("connected"))
                    outcome.TrySetException(new CheckFailure("disconnected"));
            }
            ring.EventReceived += Receive;
            JsonElement result;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                await ring.CallAsync("measure", new { kind, seconds = kind == "temperature" ? 10 : seconds });
                result = await outcome.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellation);
            }
            catch (TimeoutException)
            {
                throw new CheckFailure("noFinal");
            }
            finally
            {
                ring.EventReceived -= Receive;
                if ((await ring.CallAsync("state")).True("connected"))
                {
                    try { await ring.CallAsync("stopMeasurement"); }
                    catch { throw new CheckFailure("stopFailed"); }
                }
            }

            if (result.Text("error") is { } error)
            {
                var busy = result.Text("worn") == "busy" || error.Contains("ring is busy", StringComparison.OrdinalIgnoreCase);
                if (busy && attempt < 6) continue;
                throw new CheckFailure(busy ? "sensorBusy" : "measurementFailed", error);
            }
            var reading = result.Number(kind == "spo2" ? "oxygen" : kind);
            if (reading is null || !double.IsFinite(reading.Value) || reading <= 0 || (kind == "spo2" && reading > 100))
                throw new CheckFailure("noReading");
            return kind switch
            {
                "spo2" => $"{reading:0}%",
                "heartRate" => $"{reading:0} bpm",
                _ => $"{reading / 100:0.00} °C"
            };
        }
        throw new CheckFailure("sensorBusy");
    }
}
