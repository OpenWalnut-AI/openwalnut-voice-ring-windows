using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OpenWalnut.VoiceRing.DesktopDemo;

public partial class MainWindow : Window
{
    sealed record Device(string Id, string Name, int Rssi)
    {
        public string Label => $"{Name}  ({Rssi} dBm)";
    }

    sealed record SavedClip(string Id, string Label);
    sealed record CheckListItem(string Title, string Status, string? Detail);

    readonly bool initialize;
    readonly Dictionary<string, Device> devices = [];
    readonly Dictionary<string, CheckDisplay> checks = [];
    Ring? session;
    JsonElement state;
    CheckReport? report;
    CancellationTokenSource? stop;
    Task? work;
    bool busy;
    bool scanning;
    bool testing;
    bool closing;
    bool allowClose;
    bool chinese;

    public MainWindow() : this(true) { }

    internal MainWindow(bool initialize)
    {
        this.initialize = initialize;
        InitializeComponent();
        LanguagePicker.SelectedIndex = 0;
        Render();
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!initialize || session is not null) return;
        Status.Text = Local("Opening SDK…", "正在初始化 SDK…");
        await RunAsync(async () =>
        {
            session = await Ring.OpenAsync("windows-native-demo");
            session.EventReceived += OnRingEvent;
            UpdateState(await session.CallAsync("state"));
            await LoadClipsAsync();
            Status.Text = Local("Ready to scan.", "可以开始扫描。");
        }, requireSession: false);
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (allowClose || !initialize) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        stop?.Cancel();
        Render();
        try
        {
            if (work is { } active)
            {
                try { await active; }
                catch { }
            }
            if (session is not null)
            {
                session.EventReceived -= OnRingEvent;
                await session.DisposeAsync();
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
        finally
        {
            allowClose = true;
            Close();
        }
    }

    async Task RunAsync(Func<Task> operation, bool requireSession = true)
    {
        if (busy || closing || (requireSession && session is null)) return;
        busy = true;
        Render();
        try
        {
            work = operation();
            await work;
        }
        catch (OperationCanceledException)
        {
            Status.Text = Local("Test stopped.", "测试已停止。");
        }
        catch (Exception error)
        {
            Status.Text = ErrorText(error);
        }
        finally
        {
            busy = false;
            work = null;
            Render();
        }
    }

    void OnRingEvent(JsonElement e) => Dispatcher.BeginInvoke(() =>
    {
        if (closing) return;
        var value = e.Field("value");
        switch (e.Text("type"))
        {
            case "state":
                UpdateState(value);
                break;
            case "found" when scanning && value.Text("id") is { } id:
                var previousSelection = (DevicesList.SelectedItem as Device)?.Id;
                devices[id] = new Device(id, value.Text("name") ?? "OpenWalnut Voice Ring", (int)(value.Number("rssi") ?? 0));
                var ordered = devices.Values.OrderByDescending(device => device.Rssi).ToArray();
                DevicesList.ItemsSource = ordered;
                DevicesList.SelectedItem = ordered.FirstOrDefault(device => device.Id == previousSelection);
                break;
            case "scanStopped":
                scanning = false;
                Status.Text = devices.Count == 0
                    ? Local("No rings found. Wake the ring and move it closer.", "没有找到戒指。请唤醒戒指并移近电脑。")
                    : Local("Select a ring to connect.", "请选择要连接的戒指。");
                Render();
                break;
            case "scanError":
                scanning = false;
                Status.Text = Local("Scan failed. Check Windows Bluetooth settings.", "扫描失败。请检查 Windows 蓝牙设置。");
                Render();
                break;
            case "touch":
                Live.Text = Local("Touch event", "触摸事件") + $" · {value.Text("label") ?? value.Number("code")?.ToString()}";
                break;
            case "vitals" when value.Number("progress") is { } progress:
                Live.Text = Label(value.Text("kind") ?? "") + $" · {progress:0}%";
                break;
        }
    });

    void UpdateState(JsonElement value)
    {
        if (value.Field("connected").ValueKind is not (JsonValueKind.False or JsonValueKind.True)) return;
        state = value;
        Render();
    }

    async void OnScan(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (scanning)
        {
            await session!.CallAsync("stopScan");
            scanning = false;
            return;
        }
        devices.Clear();
        DevicesList.ItemsSource = null;
        await session!.CallAsync("prepare", new { request = true });
        scanning = true;
        try
        {
            await session.CallAsync("scan");
            Status.Text = Local("Scanning for nearby rings…", "正在扫描附近的戒指…");
        }
        catch
        {
            scanning = false;
            throw;
        }
    });

    async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (DevicesList.SelectedItem is Device selected) await ConnectAsync(selected.Id);
    }

    async void OnReconnect(object sender, RoutedEventArgs e) => await ConnectAsync(null);

    Task ConnectAsync(string? id) => RunAsync(async () =>
    {
        Status.Text = Local("Connecting…", "正在连接…");
        await session!.CallAsync("prepare", new { request = true });
        var snapshot = id is null ? await session.CallAsync("reconnect") : await session.CallAsync("connect", new { id });
        UpdateState(snapshot);
        scanning = false;
        Status.Text = state.True("connected") ? Local("Ring connected.", "戒指已连接。")
            : Local("The ring did not connect.", "戒指未连接。");
    });

    async void OnDisconnect(object sender, RoutedEventArgs e) =>
        await RunAsync(async () =>
        {
            UpdateState(await session!.CallAsync("disconnect"));
            Status.Text = Local("Ring disconnected.", "戒指已断开。");
        });

    async void OnRefresh(object sender, RoutedEventArgs e) =>
        await RunAsync(async () => UpdateState(await session!.CallAsync("refresh")));

    async void OnHistory(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var rows = RingChecks.ReadArray(await session!.CallAsync("syncHistory"));
        Status.Text = Local($"{rows.Length} history samples synced.", $"已同步 {rows.Length} 条历史记录。");
    });

    async void OnTouch(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        UpdateState(await session!.CallAsync(state.True("touchMonitoring") ? "stopTouch" : "startTouch"));
    });

    async void OnMeasure(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind }) return;
        if (!ConfirmWear()) return;
        await RunAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            stop = cancellation;
            Render();
            try { Live.Text = await RingChecks.MeasureAsync(session!, kind, cancellation.Token); }
            finally { stop = null; }
        });
    }

    async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (state.True("recording"))
        {
            await RunAsync(async () =>
            {
                UpdateState(await session!.CallAsync("stopVoiceRecording"));
                var clips = await LoadClipsAsync();
                var newClip = clips.FirstOrDefault(clip => !previousClips.Contains(clip.Id));
                Status.Text = newClip is null
                    ? Local("The ring did not return a new recording.", "戒指没有返回新的录音。")
                    : Local("Recording saved.", "录音已保存。");
                if (newClip is not null)
                    UpdateState(await session.CallAsync("togglePlayback", new { id = newClip.Id }));
            });
            return;
        }
        var answer = MessageBox.Show(this,
            Local("Use the ring microphone? Audio is saved on this computer.", "使用戒指麦克风？录音会保存在本机。"),
            Local("Recording consent", "录音授权"), MessageBoxButton.OKCancel);
        if (answer != MessageBoxResult.OK) return;
        await RunAsync(async () =>
        {
            previousClips = (await LoadClipsAsync()).Select(clip => clip.Id).ToHashSet();
            UpdateState(await session!.CallAsync("startVoiceRecording", new { consent = true }));
        });
    }

    HashSet<string> previousClips = [];

    async Task<SavedClip[]> LoadClipsAsync()
    {
        var clips = RingChecks.ReadArray(await session!.CallAsync("clips"))
            .Where(row => row.Text("id") is not null)
            .Select(row =>
            {
                var date = row.Number("at") is double ms
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToLocalTime().ToString("g") : Local("Voice clip", "语音片段");
                var duration = row.Number("durationMs") is double durationMs ? $" · {durationMs / 1000:0.0} s" : "";
                return new SavedClip(row.Text("id")!, date + duration);
            }).ToArray();
        ClipsList.ItemsSource = clips;
        return clips;
    }

    async void OnPlay(object sender, RoutedEventArgs e)
    {
        if (ClipsList.SelectedItem is SavedClip selected)
            await RunAsync(async () => UpdateState(await session!.CallAsync("togglePlayback", new { id = selected.Id })));
    }

    async void OnRun(object sender, RoutedEventArgs e)
    {
        var response = MessageBox.Show(this, Local(
            "Wear the ring and leave the charger before running all checks. Choose Yes for measurements or No for connection and data only.",
            "取下充电座并戴好戒指后，选「是」执行全部测试，或选「否」只检查连接和数据。"),
            Local("One-click test", "一键测试"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (response == MessageBoxResult.Cancel) return;
        await RunAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            testing = true;
            stop = cancellation;
            report = null;
            checks.Clear();
            RenderChecks();
            Render();
            try
            {
                report = await new RingChecks(session!).RunAsync(response == MessageBoxResult.Yes, check =>
                {
                    checks[check.Row.Id] = check;
                    RenderChecks();
                }, UpdateState, cancellation.Token);
                Status.Text = cancellation.IsCancellationRequested
                    ? Local("Test stopped.", "测试已停止。")
                    : Local("Test finished.", "测试已完成。");
            }
            finally
            {
                testing = false;
                stop = null;
            }
        });
    }

    void OnStop(object sender, RoutedEventArgs e)
    {
        stop?.Cancel();
        StopButton.IsEnabled = false;
    }

    async void OnExport(object sender, RoutedEventArgs e)
    {
        if (report is not { } current) return;
        var dialog = new SaveFileDialog
        {
            FileName = "voice-ring-checks",
            DefaultExt = ".json",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var json = JsonSerializer.Serialize(current, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            await File.WriteAllTextAsync(dialog.FileName, json);
            Status.Text = Local("Test report saved.", "测试报告已保存。");
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    bool ConfirmWear() => MessageBox.Show(this,
        Local("Take the ring off the charger and wear it before measuring.", "请取下充电座并戴好戒指后再测量。"),
        Local("Start measurement", "开始测量"), MessageBoxButton.OKCancel) == MessageBoxResult.OK;

    void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        chinese = LanguagePicker.SelectedIndex == 1;
        Render();
        RenderChecks();
    }

    void OnDeviceSelected(object sender, SelectionChangedEventArgs e) => Render();
    void OnClipSelected(object sender, SelectionChangedEventArgs e) => Render();

    void Render()
    {
        if (RecordButton is null) return;
        var connected = state.True("connected");
        var recording = state.True("recording");
        var touching = state.True("touchMonitoring");
        var available = session is not null && !busy && !closing;

        Subtitle.Text = Local("Native Windows demo", "Windows 原生测试");
        DeviceGroup.Header = Local("Devices", "设备");
        ChecksGroup.Header = Local("Automatic checks", "自动检查");
        RingGroup.Header = Local("Ring status", "戒指状态");
        MeasurementGroup.Header = Local("Measurements and touch", "测量与触摸");
        RecordingGroup.Header = Local("Voice recordings", "语音录音");
        CheckColumn.Header = Local("Check", "检查项");
        ResultColumn.Header = Local("Result", "结果");
        DetailColumn.Header = Local("Details", "详情");
        Configure(ScanButton, scanning ? Local("Stop scan", "停止扫描") : Local("Scan", "扫描"), available && !connected);
        Configure(ConnectButton, Local("Connect", "连接"), available && !connected && DevicesList.SelectedItem is Device);
        Configure(ReconnectButton, Local("Reconnect", "重连"), available && !connected && state.Text("savedId") is not null);
        Configure(DisconnectButton, Local("Disconnect", "断开"), available && connected && !recording);
        Configure(RunButton, Local("One-click test", "一键测试"), available && !recording && !touching && !scanning);
        Configure(StopButton, testing ? Local("Stop test", "停止测试") : Local("Stop measurement", "停止测量"),
            stop is { IsCancellationRequested: false });
        StopButton.Visibility = stop is null ? Visibility.Collapsed : Visibility.Visible;
        Configure(ExportButton, Local("Export report", "导出报告"), available && report is not null);
        Configure(RefreshButton, Local("Refresh", "刷新"), available && connected && !recording);
        Configure(HistoryButton, Local("Sync history", "同步历史"), available && connected && !recording && !touching);
        Configure(HeartButton, Label("heartRate"), available && connected && !recording && !touching);
        Configure(OxygenButton, Label("spo2"), available && connected && !recording && !touching);
        Configure(TemperatureButton, Label("temperature"), available && connected && !recording && !touching);
        Configure(TouchButton, touching ? Local("Stop touch test", "停止触摸测试") : Local("Test touch", "测试触摸"),
            available && connected && !recording);
        Configure(RecordButton, recording ? Local("Stop and save", "停止并保存") : Local("Record", "录音"),
            available && connected && !touching);
        Configure(PlayButton, Local("Play / Stop", "播放 / 停止"), available && !recording && ClipsList.SelectedItem is SavedClip);
        var battery = state.Number("battery") switch
        {
            101 => Local("Charging", "充电中"),
            102 => Local("Charged", "已充满"),
            >= 0 and <= 100 => $"{state.Number("battery"):0}%",
            _ => "—"
        };
        var steps = state.Number("steps") is double count ? count.ToString("0") : "—";
        var firmware = state.Text("firmware") ?? "—";
        RingSummary.Text = Local(connected ? "Connected" : "Disconnected", connected ? "已连接" : "未连接")
            + "  ·  " + Local("Battery", "电量") + $" {battery}  ·  "
            + Local("Firmware", "固件") + $" {firmware}  ·  " + Local("Steps", "步数") + $" {steps}"
            + (recording ? "  ·  " + Local("Recording", "录音中") : "");
    }

    void RenderChecks()
    {
        if (ResultsList is null) return;
        ResultsList.ItemsSource = RingChecks.Steps.Where(checks.ContainsKey).Select(id =>
        {
            var check = checks[id];
            return new CheckListItem(Label(id), Label(check.Row.Status),
                check.Row.Reason is null ? check.Detail : ReasonLabel(check.Row.Reason, check.Detail));
        }).ToArray();
        var done = checks.Values.Count(c => c.Row.Status is not ("pending" or "running"));
        ChecksProgress.Text = checks.Count > 0 || testing ? $"{done} / {RingChecks.Steps.Length}" : "";
        Progress.Value = done;
        Progress.Visibility = checks.Count > 0 || testing ? Visibility.Visible : Visibility.Collapsed;
    }

    static void Configure(Button button, string text, bool enabled)
    {
        button.Content = text;
        button.IsEnabled = enabled;
    }

    string ErrorText(Exception error) => error is CheckFailure failure ? ReasonLabel(failure.Reason, failure.Message) : error.Message;

    string ReasonLabel(string reason, string? detail) => reason switch
    {
        "selectDevice" => Local("Scan and select a ring first.", "请先扫描并选择戒指。"),
        "reconnecting" => Local("Ring disconnected. Reconnecting…", "戒指已断开，正在重连…"),
        "dependency" => Local("An earlier required check did not pass.", "前置检查未通过。"),
        "notSelected" => Local("Measurement checks were excluded.", "未选择测量测试。"),
        "noData" => Local("No data available.", "暂无数据。"),
        "noSleepSamples" => Local("No sleep samples in the last 7 days. Wear the ring overnight and sync again.", "最近 7 天没有睡眠采样。请佩戴戒指过夜后再次同步。"),
        "charging" => Local("Take the ring off the charger and run the test again.", "请取下正在充电的戒指后重新测试。"),
        "cancelled" => Local("Test stopped.", "测试已停止。"),
        "invalidResponse" => Local("Unexpected SDK response.", "SDK 返回格式无效。"),
        "disconnected" => Local("The ring disconnected.", "戒指已断开。"),
        "noReading" => Local("No valid reading arrived.", "未收到有效读数。"),
        "noFinal" => Local("No final reading arrived.", "未收到最终测量结果。"),
        "sensorBusy" => Local("The ring sensor is busy.", "戒指传感器正忙。"),
        "stopFailed" => Local("The measurement could not be stopped.", "无法停止测量。"),
        _ => detail ?? reason
    };

    string Label(string id) => id switch
    {
        "initialization" => Local("Initialization", "初始化"),
        "bluetooth" => Local("Bluetooth", "蓝牙权限"),
        "connection" => Local("Connection", "设备连接"),
        "battery" => Local("Battery", "电量读取"),
        "firmware" => Local("Firmware", "固件版本"),
        "steps" => Local("Steps", "步数读取"),
        "details" => Local("Device details", "设备信息"),
        "history" => Local("History sync", "历史同步"),
        "sleep" => Local("Sleep history", "睡眠记录"),
        "clips" => Local("Saved recordings", "录音列表"),
        "heartRate" => Local("Heart rate", "心率"),
        "spo2" => Local("Blood oxygen", "血氧"),
        "temperature" => Local("Temperature", "温度"),
        "passed" => Local("Passed", "通过"),
        "failed" => Local("Failed", "失败"),
        "noData" => Local("No data", "无数据"),
        "skipped" => Local("Skipped", "跳过"),
        "running" => Local("Running", "进行中"),
        _ => id
    };

    string Local(string english, string chineseText) => chinese ? chineseText : english;
}
