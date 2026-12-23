using OpenWalnut.VoiceRing;
using System.Text.Json;

var test = args is ["--test"];
await using var ring = await Ring.OpenAsync(test ? "offline" : "demo");
ring.EventReceived += e => Console.WriteLine(e);
if (test)
{
    var state = await ring.CallAsync("state");
    if (state.GetProperty("connected").GetBoolean()) throw new Exception("Unexpected connection");
    if ((await ring.CallAsync("clips")).ValueKind != JsonValueKind.Array) throw new Exception("Missing clips");
    try
    {
        await ring.CallAsync("recoverRecording");
        throw new Exception("Missing consent guard");
    }
    catch (ArgumentException) { }
    await ring.DisposeAsync();
    try
    {
        await ring.CallAsync("state");
        throw new Exception("Session survived disposal");
    }
    catch (ObjectDisposedException) { }
    Console.WriteLine("Offline session passed");
    return;
}
foreach (var arg in args.Length == 0 ? new[] { "state" } : args)
{
    var pair = arg.Split('=', 2);
    if (pair[0] == "wait")
    {
        await Task.Delay(TimeSpan.FromSeconds(int.Parse(pair[1])));
        continue;
    }
    var response = await ring.CallAsync(pair[0], JsonSerializer.Deserialize<JsonElement>(pair.Length == 2 ? pair[1] : "{}"));
    Console.WriteLine(response);
}
