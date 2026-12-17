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

        // Apply Windows-synced Fluent Light/Dark theme early (including for perf tests)
        AppSettings? initialSettings = null;
        string? cliTheme = GetArgValue(e.Args, "--theme");
        if (!string.IsNullOrWhiteSpace(cliTheme))
        {
            ThemeManager.Initialize(ThemeManager.ParsePreference(cliTheme));
        }
        else if (SuppressStartupForTests)
        {
            ThemeManager.Initialize(AppThemePreference.System);
        }
        else
        {
            initialSettings = new SettingsService().Load();
            ThemeManager.Initialize(ThemeManager.ParsePreference(initialSettings.ThemeMode));
        }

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

        var win = new MainWindow(
            monitor: null,
            autoStartMonitor: false,
            createTrayIcon: true,
            initialSettings: initialSettings,
            startMinimized: startMinimized);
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
            win.SetShowRecentlyInactiveDevices(true);
            await Task.Delay(700);
            SaveWindowPng(win, Path.Combine(outDir, "preview_states.png"));

            if (win.OpenDeviceDetailByIndex(0))
            {
                await Task.Delay(500);
                SaveWindowPng(win, Path.Combine(outDir, "detail_good.png"));
                win.DetailView?.ScrollToCompanionAlerts();
                await Task.Delay(150);
                SaveWindowPng(win, Path.Combine(outDir, "detail_companion_alerts.png"));
            }
            if (win.OpenDeviceDetailByIndex(1))
            {
                await Task.Delay(500);
                SaveWindowPng(win, Path.Combine(outDir, "detail_fair.png"));
            }
            if (win.OpenDeviceDetailByIndex(6))
            {
                await Task.Delay(500);
                SaveWindowPng(win, Path.Combine(outDir, "detail_poor.png"));
            }
            if (win.OpenDeviceDetailByIndex(3))
            {
                await Task.Delay(500);
                SaveWindowPng(win, Path.Combine(outDir, "detail_unavailable.png"));
            }
            if (win.OpenDeviceDetailByIndex(5))
            {
                await Task.Delay(500);
                SaveWindowPng(win, Path.Combine(outDir, "detail_airpods_pro_3.png"));
            }

            win.NavigateBackToAllDevices();
            await Task.Delay(550);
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

            // Capture Full-Charge ("Ready to unplug") notice
            var fullDev = new DeviceInfo
            {
                Id = "capture:apm_full_sample",
                Name = "Studio AirPods Max",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Charging,
                BatteryPercent = 100,
                IsCharging = true,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_max"
            };
            var fullWin = win.ShowSampleNotice(
                new LowBatteryAlert(fullDev, 100, LowBatteryAlertSeverity.FullCharge, DateTime.UtcNow, ThresholdPercent: 100),
                playSound: false);
            if (fullWin != null)
            {
                await Task.Delay(550);
                SaveWindowPng(fullWin, Path.Combine(outDir, "notice_full_charge.png"));
                fullWin.DismissImmediately();
            }

            // Capture Prolonged Full-Charge ("Unplug to protect battery life") longevity nudge
            var prolongedWin = win.ShowSampleNotice(
                new LowBatteryAlert(fullDev, 100, LowBatteryAlertSeverity.ProlongedFullCharge, DateTime.UtcNow, ThresholdPercent: 100, DwellMinutes: 90),
                playSound: false);
            if (prolongedWin != null)
            {
                await Task.Delay(550);
                SaveWindowPng(prolongedWin, Path.Combine(outDir, "notice_prolonged_charge.png"));
                prolongedWin.DismissImmediately();
            }

            // Capture Settings view
            win.OpenSettings();
            await Task.Delay(500);
            SaveWindowPng(win, Path.Combine(outDir, "settings_view.png"));
            win.NavigateBackToAllDevices();
            await Task.Delay(500);

            // Capture actual rendered 32x32 GDI tray icon samples for visual verification
            SaveTrayPreviewPng(TrayIconStyleKind.RetroCells, 75, TrayIconAlertTier.Normal, false, false, Path.Combine(outDir, "tray_retro_dark.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.RetroCells, 75, TrayIconAlertTier.Normal, false, true, Path.Combine(outDir, "tray_retro_light.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.RetroCells, 15, TrayIconAlertTier.Low, false, false, Path.Combine(outDir, "tray_retro_low.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.FluentSpectrum, 75, TrayIconAlertTier.Normal, false, false, Path.Combine(outDir, "tray_spectrum_dark.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.FluentSpectrum, 75, TrayIconAlertTier.Normal, true, false, Path.Combine(outDir, "tray_spectrum_charging.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.FluentSpectrum, 8, TrayIconAlertTier.Critical, false, true, Path.Combine(outDir, "tray_spectrum_critical_light.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.MonochromeCells, 100, TrayIconAlertTier.Default, false, false, Path.Combine(outDir, "tray_monochrome_dark.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.MonochromeCells, 100, TrayIconAlertTier.Default, false, true, Path.Combine(outDir, "tray_monochrome_light.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.MonochromeCells, 75, TrayIconAlertTier.Normal, true, false, Path.Combine(outDir, "tray_monochrome_charging_dark.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.MonochromeCells, 75, TrayIconAlertTier.Normal, true, true, Path.Combine(outDir, "tray_monochrome_charging_light.png"));
            SaveTrayPreviewPng(TrayIconStyleKind.RetroCells, 75, TrayIconAlertTier.Normal, true, false, Path.Combine(outDir, "tray_retro_charging_dark.png"));

            // Capture Single-Click System Tray Flyout
            win.ToggleTrayFlyout();
            await Task.Delay(350);
            if (win.TrayFlyout != null && win.TrayFlyout.IsVisible)
            {
                SaveWindowPng(win.TrayFlyout, Path.Combine(outDir, "tray_flyout.png"));
                win.TrayFlyout.HideFlyout();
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

        // 11. Fullscreen / DND suppresses alerts without consuming cooldown, then delivers when DND ends
        var dndSvc = new LowBatteryAlertService();
        var dndMouse = new DeviceInfo { Id = "test:dnd", Name = "MX Master 4", State = DeviceConnectionState.Connected, BatteryPercent = 18 };
        var rDndSuppressed = dndSvc.Evaluate(new[] { dndMouse }, t0, suppressDueToFullscreenOrDnd: true);
        Assert(rDndSuppressed.Count == 0, "Low-battery alert suppressed while Fullscreen/DND is active");
        var rDndReleased = dndSvc.Evaluate(new[] { dndMouse }, t0.AddMinutes(2), suppressDueToFullscreenOrDnd: false);
        Assert(rDndReleased.Count == 1 && rDndReleased[0].Severity == LowBatteryAlertSeverity.Gentle,
            "Pending low-battery alert delivered immediately once Fullscreen/DND ends");

        // 12. Full-Charge notification: no startup spam, fires once on reaching target, suppressed during DND, re-arms after unplug
        var fcSvc = new LowBatteryAlertService();
        var alreadyFull = new DeviceInfo { Id = "test:already_full", Name = "Docked Mouse", State = DeviceConnectionState.Charging, IsCharging = true, BatteryPercent = 100 };
        var rFcStartup = fcSvc.Evaluate(new[] { alreadyFull }, t0);
        Assert(rFcStartup.Count == 0, "No full-charge startup spam for device already plugged in at 100%");

        var chargingMouse = new DeviceInfo { Id = "test:fc_mouse", Name = "DeathAdder V4 Pro", State = DeviceConnectionState.Charging, IsCharging = true, BatteryPercent = 94 };
        Assert(fcSvc.Evaluate(new[] { chargingMouse }, t0).Count == 0, "No full-charge alert while still charging below target");

        chargingMouse.BatteryPercent = 100;
        Assert(fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(5), suppressDueToFullscreenOrDnd: true).Count == 0,
            "Full-charge alert deferred while Fullscreen/DND is active");
        var rFcHit = fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(6), suppressDueToFullscreenOrDnd: false);
        Assert(rFcHit.Count == 1 && rFcHit[0].Severity == LowBatteryAlertSeverity.FullCharge,
            "Full-charge alert delivered once Fullscreen/DND ends while still at 100%");
        Assert(fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(10)).Count == 0,
            "Full-charge alert does not repeat during the same charging session");

        // Unplug and recharge to custom 80% target
        var customSettings = AppSettings.CreateDefaults();
        customSettings.GentleThresholdPercent = 30;
        customSettings.CriticalThresholdPercent = 15;
        customSettings.FullChargeTargetPercent = 80;
        fcSvc.ApplySettings(customSettings);

        chargingMouse.State = DeviceConnectionState.Connected;
        chargingMouse.IsCharging = false;
        chargingMouse.BatteryPercent = 72;
        Assert(fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(20)).Count == 0, "Discharging at 72% re-arms full-charge tracking");

        chargingMouse.State = DeviceConnectionState.Charging;
        chargingMouse.IsCharging = true;
        chargingMouse.BatteryPercent = 80;
        var rFcCustom = fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(30));
        Assert(rFcCustom.Count == 1 && rFcCustom[0].Severity == LowBatteryAlertSeverity.FullCharge && rFcCustom[0].ThresholdPercent == 80,
            "Custom 80% charge target triggers FullCharge alert on next charge session");

        // Custom Gentle (30%) and Critical (15%) thresholds
        chargingMouse.State = DeviceConnectionState.Connected;
        chargingMouse.IsCharging = false;
        chargingMouse.BatteryPercent = 28;
        var rCustomGentle = fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(40));
        Assert(rCustomGentle.Count == 1 && rCustomGentle[0].Severity == LowBatteryAlertSeverity.Gentle && rCustomGentle[0].ThresholdPercent == 30,
            "Custom 30% gentle threshold triggers at 28%");

        chargingMouse.BatteryPercent = 14;
        var rCustomCritical = fcSvc.Evaluate(new[] { chargingMouse }, t0.AddMinutes(41));
        Assert(rCustomCritical.Count == 1 && rCustomCritical[0].Severity == LowBatteryAlertSeverity.Critical && rCustomCritical[0].ThresholdPercent == 15,
            "Custom 15% critical threshold escalates immediately at 14%");

        // 12b. Prolonged Full-Charge Longevity Nudge: dwell, unplug reset, snooze, per-device opt-out, DND
        var lonSvc = new LowBatteryAlertService();
        var lonSettings = AppSettings.CreateDefaults();
        lonSettings.FullChargeTargetPercent = 100;
        lonSettings.ProlongedChargeNudgeEnabled = true;
        lonSettings.ProlongedChargeDwellMinutes = 90;
        lonSvc.ApplySettings(lonSettings);

        var lonMouse = new DeviceInfo { Id = "test:lon_mouse", Name = "MX Master 4", State = DeviceConnectionState.Charging, IsCharging = true, BatteryPercent = 96 };
        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0).Count == 0, "No prolonged nudge while charging below target");

        lonMouse.BatteryPercent = 100;
        var rLonFull = lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(10));
        Assert(rLonFull.Count == 1 && rLonFull[0].Severity == LowBatteryAlertSeverity.FullCharge,
            "FullCharge fires when hitting 100%; prolonged nudge does not fire immediately");

        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(99)).Count == 0,
            "Prolonged nudge does not fire at 89 min dwell (< 90 min)");

        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(100), suppressDueToFullscreenOrDnd: true).Count == 0,
            "Prolonged nudge deferred while Fullscreen/DND is active");

        var rLonFire = lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(102), suppressDueToFullscreenOrDnd: false);
        Assert(rLonFire.Count == 1 && rLonFire[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge,
            "Prolonged nudge delivers once Fullscreen/DND ends after dwell elapsed");

        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(140)).Count == 0,
            "Prolonged nudge does not spam within the same charge session");

        lonSvc.SnoozeProlongedChargeNudge(lonMouse, TimeSpan.FromHours(2), t0.AddMinutes(140));
        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(259)).Count == 0,
            "Snoozed prolonged nudge stays quiet before 2 hr expires");
        var rLonSnoozeFire = lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(260));
        Assert(rLonSnoozeFire.Count == 1 && rLonSnoozeFire[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge,
            "Snoozed prolonged nudge fires once 2 hr snooze expires");

        lonMouse.State = DeviceConnectionState.Connected;
        lonMouse.IsCharging = false;
        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(265)).Count == 0, "Unplugging resets dwell state");
        lonMouse.State = DeviceConnectionState.Charging;
        lonMouse.IsCharging = true;
        lonMouse.BatteryPercent = 100;
        lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(270));
        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(330)).Count == 0,
            "Re-plugged device does not fire before fresh 90 min dwell");

        lonSettings.SetProlongedChargeNudgeExcluded(DeviceMonitorService.CanonicalDeviceKey(lonMouse), true);
        lonSvc.ApplySettings(lonSettings);
        Assert(lonSvc.Evaluate(new[] { lonMouse }, t0.AddMinutes(400)).Count == 0,
            "Per-device excluded device never fires prolonged nudge");

        // 10. AirPods Max BLE parser regression checks (byte 5 bit 5 = 0x20 must NOT flip into unused 0x0 high nibble!)
        var apmNormal = BluetoothBatteryProvider.ParseAppleAudioPayload(
            new byte[] { 0x07, 0x19, 0x01, 0x0A, 0x20, 0x00, 0x0A, 0x80 }, 0x0A20);
        Assert(apmNormal.batteryPercent == 100 && !apmNormal.isCharging,
            "AirPods Max byte5=0x00 byte6=0x0A byte7=0x80 parses as 100%, not charging");

        var apmBit5Set = BluetoothBatteryProvider.ParseAppleAudioPayload(
            new byte[] { 0x07, 0x19, 0x01, 0x0A, 0x20, 0x20, 0x0A, 0x80 }, 0x0A20);
        Assert(apmBit5Set.batteryPercent == 100 && !apmBit5Set.isCharging,
            "AirPods Max byte5=0x20 byte6=0x0A byte7=0x80 parses as 100% (not 0%)");

        var apmCharging = BluetoothBatteryProvider.ParseAppleAudioPayload(
            new byte[] { 0x07, 0x19, 0x01, 0x0A, 0x20, 0x20, 0x07, 0x90 }, 0x0A20);
        Assert(apmCharging.batteryPercent == 70 && apmCharging.isCharging,
            "AirPods Max byte5=0x20 byte6=0x07 byte7=0x90 parses as 70%, charging");

        // 11. Manufacturer Hardware-ID & Color-Variant Resolution checks
        var apmSpaceGrayPkt = BluetoothBatteryProvider.ParseAppleAudioPayloadWithColor(
            new byte[] { 0x07, 0x19, 0x01, 0x0A, 0x20, 0x20, 0x08, 0x80, 0x00, 0x09 }, 0x0A20);
        var apmSpaceGray = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, apmSpaceGrayPkt.colorCode);
        Assert(apmSpaceGrayPkt.colorCode == 0x09
               && apmSpaceGray?.ColorName == "Space Gray"
               && apmSpaceGray?.ModelCode == "MGYH3AM (A2096)"
               && apmSpaceGray?.IconVariantKey == "airpods_max:space_gray",
            "Apple AirPods Max Lightning color 0x09 maps to Space Gray (MGYH3AM)");

        var apmSilver = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, 0x06);
        var apmSilverLive0x10 = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, 0x10);
        Assert(apmSilver?.ColorName == "Silver"
               && apmSilver?.ModelCode == "MGYJ3AM (A2096)"
               && apmSilver?.IconVariantKey == "airpods_max:silver"
               && apmSilverLive0x10?.ColorName == "Silver"
               && apmSilverLive0x10?.ModelCode == "MGYJ3AM (A2096)"
               && apmSilverLive0x10?.IconVariantKey == "airpods_max:silver",
            "Apple AirPods Max Lightning color 0x06 and live 0x10 both map to Silver (MGYJ3AM), never Green (MGYN3AM)");

        // Verify Continuity TLV framing rejects standalone Nearby Info (0x10) and extracts concatenated 0x07 0x19
        var nearbyInfoOnly = new byte[] { 0x10, 0x05, 0x01, 0x18, 0x00, 0x00, 0x00 };
        var concatTlv = new byte[7 + 27];
        Array.Copy(nearbyInfoOnly, 0, concatTlv, 0, 7);
        concatTlv[7] = 0x07;
        concatTlv[8] = 0x19;
        concatTlv[9] = 0x01;
        concatTlv[10] = 0x0A;
        concatTlv[11] = 0x20;
        concatTlv[13] = 0x0A;
        concatTlv[14] = 0x90;
        concatTlv[16] = 0x06;
        var extractedFromNearby = BluetoothBatteryProvider.ExtractContinuityProximityPairingFrame(nearbyInfoOnly);
        var extractedFromConcat = BluetoothBatteryProvider.ExtractContinuityProximityPairingFrame(concatTlv);
        Assert(extractedFromNearby == null
               && extractedFromConcat != null
               && extractedFromConcat.Length == 27
               && extractedFromConcat[0] == 0x07
               && extractedFromConcat[9] == 0x06,
            "Apple Continuity TLV parser ignores Nearby Info (0x10) and extracts concatenated Proximity Pairing (0x07 0x19)");

        var apmSkyBlue = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, 0x0B);
        var apmPink = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, 0x04);
        var apmGreen = HardwareIdentityCatalog.ResolveAppleAudio(0x0A20, 0x200A, 0x11);
        Assert(apmSkyBlue?.ModelCode == "MGYL3AM (A2096)"
               && apmPink?.ModelCode == "MGYM3AM (A2096)"
               && apmGreen?.ModelCode == "MGYN3AM (A2096)",
            "Apple AirPods Max Lightning Sky Blue (MGYL3AM), Pink (MGYM3AM), and Green (MGYN3AM) map accurately");

        var apmUsbCMidnight = HardwareIdentityCatalog.ResolveAppleAudio(0x1F20, 0x201F, 0x12);
        var apmUsbCStarlight = HardwareIdentityCatalog.ResolveAppleAudio(0x1F20, 0x201F, 0x13);
        Assert(apmUsbCMidnight?.ModelCode == "MWW43AM (A3184)"
               && apmUsbCMidnight?.IconVariantKey == "airpods_max:midnight"
               && apmUsbCStarlight?.ModelCode == "MWW53AM (A3184)"
               && apmUsbCStarlight?.IconVariantKey == "airpods_max:starlight",
            "Apple AirPods Max USB-C Midnight (MWW43AM) and Starlight (MWW53AM) map accurately");

        var mx4Graphite = HardwareIdentityCatalog.ResolveLogitech(0xB042, 0);
        var mx4PaleGray = HardwareIdentityCatalog.ResolveLogitech(0xB042, 1);
        var mx4Black = HardwareIdentityCatalog.ResolveLogitech(0xB042, 2);
        var mx4Creator = HardwareIdentityCatalog.ResolveLogitech(0xB042, 7);
        Assert(mx4Graphite?.ColorName == "Graphite" && mx4Graphite?.ModelCode == "910-007558"
               && mx4PaleGray?.ColorName == "Pale Gray" && mx4PaleGray?.ModelCode == "910-007559"
               && mx4Black?.ColorName == "Black" && mx4Black?.ModelCode == "910-007560"
               && mx4Creator?.ColorName == "Creator Edition" && mx4Creator?.ModelCode == "MX2400SER",
            "Logitech MX Master 4 PID 0xB042 extendedModel maps Graphite (910-007558), Pale Gray, Black (910-007560), and Creator Edition (MX2400SER)");

        string? spaceGrayTopPng = DeviceIconResolver.GetImageSourceUri("airpods_max:space_gray", isCharging: false);
        string? spaceGray3qPng = DeviceIconResolver.GetImageSourceUri("airpods_max:space_gray", isCharging: true);
        Assert(!string.IsNullOrEmpty(spaceGrayTopPng) && File.Exists(spaceGrayTopPng)
               && !string.IsNullOrEmpty(spaceGray3qPng) && File.Exists(spaceGray3qPng),
            "AirPods Max Space Gray studio top-down and 3/4 charging PNGs render and cache on disk");

        // 12. System Tray Icon Styles (1 epx Segoe Fluent RetroCells, FluentSpectrum, ClassicRainbow)
        var styleSampleDevices = new[]
        {
            new DeviceInfo
            {
                Id = "test:tray1",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 75
            }
        };
        foreach (string styleName in new[] { AppSettings.TrayStyleRetroCells, AppSettings.TrayStyleFluentSpectrum, AppSettings.TrayStyleMonochromeCells, AppSettings.TrayStyleClassicRainbow })
        {
            var stSettings = new AppSettings { DynamicTrayIconEnabled = true, TrayIconStyle = styleName }.Normalize();
            var darkState = TrayIconRenderer.ComputeState(styleSampleDevices, stSettings, isLightTaskbarOverride: false);
            var lightState = TrayIconRenderer.ComputeState(styleSampleDevices, stSettings, isLightTaskbarOverride: true);
            using var darkBmp = TrayIconRenderer.RenderPreviewBitmap(darkState.Style, 75, TrayIconAlertTier.Normal, false, false);
            using var lightBmp = TrayIconRenderer.RenderPreviewBitmap(lightState.Style, 8, TrayIconAlertTier.Critical, false, true);
            Assert(darkBmp.Width == 32 && darkBmp.Height == 32 && lightBmp.Width == 32 && lightBmp.Height == 32
                   && darkState.Style == TrayIconRenderer.ParseStyle(styleName)
                   && lightState.IsLightTaskbar,
                $"Tray icon style '{styleName}' renders 32x32 cleanly in Dark & Light taskbar modes");
        }

        // 13. Passive Apple BLE state-transition hook (fires only on real change + respects 2s cooldown)
        using (var btProv = new BluetoothBatteryProvider())
        {
            var tBase = new DateTime(2026, 12, 14, 4, 0, 0, DateTimeKind.Utc);
            var dischargingPayload = new BluetoothBatteryProvider.ParsedAppleAudioPayload(80, false, 0x06, null, false, null, false, null, false);
            var chargingPayload = new BluetoothBatteryProvider.ParsedAppleAudioPayload(80, true, 0x06, null, false, null, false, null, false);
            bool firstSeen = btProv.RecordAppleBeaconFrame(0x0A20, dischargingPayload, -45, "00", tBase);
            bool dupSteady = btProv.RecordAppleBeaconFrame(0x0A20, dischargingPayload, -46, "00", tBase.AddSeconds(5));
            bool pluggedIn = btProv.RecordAppleBeaconFrame(0x0A20, chargingPayload, -45, "01", tBase.AddSeconds(10));
            bool stormWithinCooldown = btProv.RecordAppleBeaconFrame(0x0A20, dischargingPayload, -45, "00", tBase.AddSeconds(11));
            Assert(firstSeen && !dupSteady && pluggedIn && !stormWithinCooldown,
                "Passive Apple BLE hook triggers on first-seen & charging transitions, ignores steady-state duplicates, and rate-limits bursts");
        }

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

        ThemeManager.Shutdown();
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
            string aliasTag = d.HasCustomAlias ? $" (Alias=\"{d.CustomAlias}\")" : string.Empty;
            lines.Add($"  - [{visTag}] {d.Name}{aliasTag} | Id={d.Id} | Brand={d.Brand} | Cat={d.Category} | Color={d.ColorName ?? "N/A"} | Model={d.HardwareModelCode ?? "N/A"} | State={d.State} | Battery={(d.BatteryPercent.HasValue ? d.BatteryPercent + "%" : "N/A")} | Charging={d.IsCharging} | Conn={d.ConnectionType} ({d.ConnectionLabel}) | Icon={d.IconKey} | Top={topUri} | Chg={chgUri}");
        }
        var beacons = monitor.GetAppleBeaconDiagnostics();
        if (beacons.Count > 0)
        {
            lines.Add("Apple BLE Beacons:");
            foreach (var b in beacons) lines.Add("  * " + b);
        }

        var ioTelemetry = monitor.GetHardwareIoTelemetrySnapshots();
        if (ioTelemetry.Count > 0)
        {
            lines.Add("Hardware I/O Telemetry (Principle 0 Audit):");
            foreach (var snap in ioTelemetry) lines.Add("  * " + snap.FormatDiagnosticLine());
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

    private static void SaveTrayPreviewPng(
        TrayIconStyleKind style,
        int fillPercent,
        TrayIconAlertTier tier,
        bool anyCharging,
        bool isLightTaskbar,
        string path)
    {
        using var bmp = TrayIconRenderer.RenderPreviewBitmap(style, fillPercent, tier, anyCharging, isLightTaskbar);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}
