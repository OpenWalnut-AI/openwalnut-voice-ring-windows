using System.Windows;

namespace OpenWalnut.VoiceRing.DesktopDemo;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--test"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await using var ring = await Ring.OpenAsync("windows-desktop-offline");
                var report = await new RingChecks(ring).RunAsync(false, _ => { }, _ => { }, CancellationToken.None, skipRadio: true);
                if (report.Rows.Length != 13 ||
                    report.Rows.Single(r => r.Id == "initialization").Status != "passed" ||
                    report.Rows.Single(r => r.Id == "connection").Status != "skipped" ||
                    report.Rows.Single(r => r.Id == "heartRate").Reason != "notSelected")
                    throw new InvalidOperationException("Unexpected offline test result.");
                var window = new MainWindow(initialize: false);
                window.Show();
                await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (!window.IsLoaded || window.RunButton is null || window.ResultsList is null)
                    throw new InvalidOperationException("Desktop window failed to load.");
                window.Close();
                Shutdown(0);
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine(error);
                Shutdown(1);
            }
            return;
        }
        new MainWindow().Show();
    }
}
