using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;

namespace ShowAllBatteries;

public partial class App : System.Windows.Application
{
    private const string DefaultMutexBaseName = @"Local\ShowAllBatteries_SingleInstance_Mutex";
    private const string DefaultActivateEventBaseName = @"Local\ShowAllBatteries_Activate_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWaitRegistration;
    private bool _ownsMutex;

    internal static bool SuppressStartupForTests { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (SuppressStartupForTests)
        {
            return;
        }

        if (e.Args.Any(a => a.Equals("--test-alerts", StringComparison.OrdinalIgnoreCase)))
        {
            int exitCode = RunAlertSelfTests(out string report);
            string outFile = Path.Combine(AppContext.BaseDirectory, "alert_test_output.txt");
            await File.WriteAllTextAsync(outFile, report);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase)))
        {
            await RunDiagnosticsAsync();
            Shutdown(0);
            return;
        }

        string? instanceSuffix = GetArgValue(e.Args, "--instance-key");
        string mutexName = string.IsNullOrWhiteSpace(instanceSuffix)
            ? DefaultMutexBaseName
            : $"{DefaultMutexBaseName}_{instanceSuffix}";
        string eventName = string.IsNullOrWhiteSpace(instanceSuffix)
            ? DefaultActivateEventBaseName
            : $"{DefaultActivateEventBaseName}_{instanceSuffix}";

        // Enforce strictly one running application task at a time on the system
        _singleInstanceMutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
        if (!createdNew)
        {
            // Signal the existing running instance to bring its window to the foreground, then exit immediately
            try
            {
                if (EventWaitHandle.TryOpenExisting(eventName, out var existingEvent))
                {
                    using (existingEvent)
                    {
                        existingEvent.Set();
                    }
                }
            }
            catch
            {
                // Best-effort activation signal
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        _ownsMutex = true;

        bool startMinimized = e.Args.Any(a =>
            a.Equals("--startup", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        var win = new MainWindow(monitor: null, autoStartMonitor: false, createTrayIcon: true);
        MainWindow = win;

        RegisterSingleInstanceActivationListener(eventName, win);

        if (startMinimized)
        {
            // Low Startup Impact: start directly in the system tray without allocating a visible GPU window surface
            win.StartMonitoring(startInForeground: false);
        }
        else
        {
            win.Show();
            win.StartMonitoring(startInForeground: true);
        }

        // Optional automated smoke/startup exit timer (used by E2E performance tests)
        string? exitAfterStr = GetArgValue(e.Args, "--exit-after-ms");
        if (int.TryParse(exitAfterStr, out int exitAfterMs) && exitAfterMs > 0)
        {
            await Task.Delay(exitAfterMs);
            win.ForceExit();
            return;
        }

        // Optional automated visual verification capture (used during verification only)
        string? outDir = GetArgValue(e.Args, "--capture");
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            Directory.CreateDirectory(outDir);
            await Task.Delay(3200);
            SaveWindowPng(win, Path.Combine(outDir, "live_view.png"));

            win.SetPreviewMode(true);
            await Task.Delay(700);
            SaveWindowPng(win, Path.Combine(outDir, "preview_states.png"));

            if (win.OpenDeviceDetailByIndex(0))
            {
                await Task.Delay(400);
                SaveWindowPng(win, Path.Combine(outDir, "detail_good.png"));
            }
            if (win.OpenDeviceDetailByIndex(1))
            {
                await Task.Delay(400);
                SaveWindowPng(win, Path.Combine(outDir, "detail_fair.png"));
            }
            if (win.OpenDeviceDetailByIndex(2))
            {
                await Task.Delay(400);
                SaveWindowPng(win, Path.Combine(outDir, "detail_poor.png"));
            }
            if (win.OpenDeviceDetailByIndex(4))
            {
                await Task.Delay(400);
                SaveWindowPng(win, Path.Combine(outDir, "detail_unavailable.png"));
            }

            win.NavigateBackToAllDevices();
            await Task.Delay(300);
            SaveWindowPng(win, Path.Combine(outDir, "back_to_all_devices.png"));

            // Capture Gentle (<25%) and Stronger Critical (<10%) on-screen notices
            var gentleDev = new DeviceInfo
            {
                Id = "capture:mx4_gentle",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 22,
                IsCharging = false,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4"
            };
            var gentleWin = win.ShowSampleNotice(
                new LowBatteryAlert(gentleDev, 22, LowBatteryAlertSeverity.Gentle, DateTime.UtcNow),
                playSound: false);
            if (gentleWin != null)
            {
                await Task.Delay(550);
                SaveWindowPng(gentleWin, Path.Combine(outDir, "notice_gentle.png"));
                gentleWin.DismissImmediately();
            }

            var criticalDev = new DeviceInfo
            {
                Id = "capture:dav4_critical",
                Name = "Razer DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 7,
                IsCharging = false,
                ConnectionType = ConnectionType.RazerHyperPolling,
                ConnectionLabel = "Razer HyperPolling Dongle",
                IconKey = "deathadder_v4_pro"
            };
            var criticalWin = win.ShowSampleNotice(
                new LowBatteryAlert(criticalDev, 7, LowBatteryAlertSeverity.Critical, DateTime.UtcNow),
                playSound: false);
            if (criticalWin != null)
            {
                await Task.Delay(550);
                SaveWindowPng(criticalWin, Path.Combine(outDir, "notice_critical.png"));
                criticalWin.DismissImmediately();
            }

            win.ForceExit();
        }
    }

    private static int RunAlertSelfTests(out string report)
    {
        var lines = new List<string>();
        int failed = 0;

        void Assert(bool cond, string description)
        {
            lines.Add($"{(cond ? "PASS" : "FAIL")}: {description}");
            if (!cond) failed++;
        }

        var svc = new LowBatteryAlertService();
        var t0 = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

        var mouse = new DeviceInfo
        {
            Id = "test:mx4",
            Name = "MX Master 4",
            State = DeviceConnectionState.Connected,
            BatteryPercent = 25,
            IsCharging = false
        };
        var disconnected = new DeviceInfo
        {
            Id = "test:mx3",
            Name = "MX Master 3",
            State = DeviceConnectionState.Inactive,
            BatteryPercent = 5,
            IsCharging = false
        };
        var noPctKeyboard = new DeviceInfo
        {
            Id = "test:q11",
            Name = "Keychron Q11 Ultra 8K",
            State = DeviceConnectionState.Connected,
            BatteryPercent = null,
            IsCharging = false
        };
        var chargingLow = new DeviceInfo
        {
            Id = "test:airpods",
            Name = "AirPods Max",
            State = DeviceConnectionState.Charging,
            BatteryPercent = 6,
            IsCharging = true
        };

        var all = new[] { mouse, disconnected, noPctKeyboard, chargingLow };

        // 1. At exactly 25%, disconnected at 5%, Keychron null %, and charging at 6% -> ZERO alerts
        var r1 = svc.Evaluate(all, t0);
        Assert(r1.Count == 0, "No alerts for 25% connected, 5% disconnected, null% keyboard, or 6% charging");

        // 2. Drop connected mouse to 24% -> 1 Gentle alert
        mouse.BatteryPercent = 24;
        var r2 = svc.Evaluate(all, t0.AddMinutes(1));
        Assert(r2.Count == 1 && r2[0].Severity == LowBatteryAlertSeverity.Gentle && r2[0].Device == mouse,
            "Gentle alert emitted immediately when connected device drops under 25% (24%)");

        // 3. 59 minutes later at 18% -> still throttled (hourly)
        mouse.BatteryPercent = 18;
        var r3 = svc.Evaluate(all, t0.AddMinutes(60));
        Assert(r3.Count == 0, "No duplicate gentle alert before 1 full hour has elapsed (59 min)");

        // 4. 60 minutes after first gentle alert at 10% (exact 10% is still Gentle, not Critical) -> Gentle alert
        mouse.BatteryPercent = 10;
        var r4 = svc.Evaluate(all, t0.AddMinutes(61));
        Assert(r4.Count == 1 && r4[0].Severity == LowBatteryAlertSeverity.Gentle,
            "Second gentle alert emitted at 60 min; 10% exact stays Gentle (not Critical)");

        // 5. 5 minutes later drops to 9% -> immediate escalation to Critical alert!
        mouse.BatteryPercent = 9;
        var r5 = svc.Evaluate(all, t0.AddMinutes(66));
        Assert(r5.Count == 1 && r5[0].Severity == LowBatteryAlertSeverity.Critical,
            "Immediate escalation to Critical alert when dropping under 10% (9%)");

        // 6. 14 minutes later at 7% -> throttled (every 15 min)
        mouse.BatteryPercent = 7;
        var r6 = svc.Evaluate(all, t0.AddMinutes(80));
        Assert(r6.Count == 0, "No duplicate critical alert before 15 minutes have elapsed (14 min)");

        // 7. 15 minutes after critical alert at 6% -> Critical alert fires again
        mouse.BatteryPercent = 6;
        var r7 = svc.Evaluate(all, t0.AddMinutes(81));
        Assert(r7.Count == 1 && r7[0].Severity == LowBatteryAlertSeverity.Critical,
            "Second critical alert emitted after 15 minutes");

        // 8. Mouse disconnects at 6% -> no alert even after 30 minutes
        mouse.State = DeviceConnectionState.Inactive;
        var r8 = svc.Evaluate(all, t0.AddMinutes(111));
        Assert(r8.Count == 0, "No alert when low-battery device becomes disconnected/inactive");

        // 9. Mouse plugs in to charge at 6%, then later unplugs at 20% -> tracker reset, emits fresh Gentle alert
        mouse.State = DeviceConnectionState.Charging;
        mouse.IsCharging = true;
        var r9 = svc.Evaluate(all, t0.AddMinutes(112));
        Assert(r9.Count == 0, "No alert while charging");

        mouse.State = DeviceConnectionState.Connected;
        mouse.IsCharging = false;
        mouse.BatteryPercent = 20;
        var r10 = svc.Evaluate(all, t0.AddMinutes(115));
        Assert(r10.Count == 1 && r10[0].Severity == LowBatteryAlertSeverity.Gentle,
            "Fresh gentle alert emitted after charging resets prior throttle state");

        lines.Add($"Summary: {lines.Count - failed}/{lines.Count} passed, {failed} failed.");
        report = string.Join(Environment.NewLine, lines);
        return failed == 0 ? 0 : 1;
    }

    private void RegisterSingleInstanceActivationListener(string eventName, MainWindow win)
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            _activateWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, timedOut) =>
                {
                    if (timedOut) return;
                    Dispatcher.BeginInvoke(() => win.RestoreFromTray());
                },
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
            // Ignore if OS denies named event creation
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _activateWaitRegistration?.Unregister(null);
            _activateWaitRegistration = null;
            _activateEvent?.Dispose();
            _activateEvent = null;
            if (_ownsMutex && _singleInstanceMutex != null)
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        catch
        {
            // Ignore cleanup errors on exit
        }

        base.OnExit(e);
    }

    private static async Task RunDiagnosticsAsync()
    {
        using var monitor = new DeviceMonitorService();
        await monitor.RefreshNowAsync();
        // Brief extra wait for passive Apple BLE advertisements to arrive if AirPods Max is nearby
        await Task.Delay(2500);
        await monitor.RefreshNowAsync();

        var lines = new List<string>
        {
            $"Active visible devices: {monitor.Devices.Count} (Total discovered incl. hidden inactive: {monitor.LastDiscoveredDevices.Count}):"
        };
        foreach (var d in monitor.LastDiscoveredDevices)
        {
            string? topUri = DeviceIconResolver.GetImageSourceUri(d.IconKey, isCharging: false);
            string? chgUri = DeviceIconResolver.GetImageSourceUri(d.IconKey, isCharging: true);
            string visTag = d.IsConnectedOrCharging ? "VISIBLE" : "HIDDEN_INACTIVE";
            lines.Add($"  - [{visTag}] {d.Name} | Id={d.Id} | Brand={d.Brand} | Cat={d.Category} | State={d.State} | Battery={(d.BatteryPercent.HasValue ? d.BatteryPercent + "%" : "N/A")} | Charging={d.IsCharging} | Conn={d.ConnectionType} ({d.ConnectionLabel}) | Icon={d.IconKey} | Top={topUri} | Chg={chgUri}");
        }
        var beacons = monitor.GetAppleBeaconDiagnostics();
        if (beacons.Count > 0)
        {
            lines.Add("Apple BLE Beacons:");
            foreach (var b in beacons) lines.Add("  * " + b);
        }

        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        string outFile = Path.Combine(exeDir, "diag_output.txt");
        await File.WriteAllLinesAsync(outFile, lines);
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        int idx = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && idx + 1 < args.Length)
            return args[idx + 1];
        return null;
    }

    private static void SaveWindowPng(Window window, string path)
    {
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        int w = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
        int h = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
        var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(window);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
