using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ShowAllBatteries;
using ShowAllBatteries.Controls;
using ShowAllBatteries.Models;
using ShowAllBatteries.Services;

namespace ShowAllBatteries.PerfTests;

internal static class Program
{
    private const double MaxOpenAndScanBudgetMs = 50.0;
    private const double MaxDetailNavBudgetMs = 50.0;
    private const double MaxStartupCpuBudgetMs = 500.0;
    private const double MaxMemoryGrowthMb = 8.0;

    private sealed record TestResult(string Name, bool Passed, string MetricSummary, string? Error = null);

    private sealed class SimulatedDeviceProvider : IDeviceProvider
    {
        private int _pollCount;

        public List<DeviceInfo> NextDevices { get; set; } = new();
        public int PollCount => Volatile.Read(ref _pollCount);

        public Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _pollCount);
            // Clone devices per poll just like real hardware providers produce fresh DeviceInfo snapshots
            var snapshot = new List<DeviceInfo>(NextDevices.Count);
            foreach (var d in NextDevices)
            {
                snapshot.Add(new DeviceInfo
                {
                    Id = d.Id,
                    Name = d.Name,
                    Brand = d.Brand,
                    Category = d.Category,
                    State = d.State,
                    BatteryPercent = d.BatteryPercent,
                    IsCharging = d.IsCharging,
                    LeftBatteryPercent = d.LeftBatteryPercent,
                    IsLeftCharging = d.IsLeftCharging,
                    RightBatteryPercent = d.RightBatteryPercent,
                    IsRightCharging = d.IsRightCharging,
                    CaseBatteryPercent = d.CaseBatteryPercent,
                    IsCaseCharging = d.IsCaseCharging,
                    ConnectionType = d.ConnectionType,
                    ConnectionLabel = d.ConnectionLabel,
                    IconKey = d.IconKey,
                    ColorName = d.ColorName,
                    HardwareModelCode = d.HardwareModelCode,
                    StatusDetail = d.StatusDetail,
                    RelativeMaxCapacityPercent = d.RelativeMaxCapacityPercent,
                    ChargeCycleCount = d.ChargeCycleCount,
                    DesignedCycleCount = d.DesignedCycleCount,
                    ReportedBatteryHealth = d.ReportedBatteryHealth,
                    SortPriority = d.SortPriority,
                    LastSeenUtc = d.LastSeenUtc,
                    LastUpdated = DateTime.UtcNow
                });
            }
            return Task.FromResult<IReadOnlyList<DeviceInfo>>(snapshot);
        }

        public void Dispose() { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string? appExePath = GetArgValue(args, "--app-exe");
        if (string.IsNullOrWhiteSpace(appExePath))
        {
            // Fallback to the sibling build output when run standalone
            string candidate = Path.Combine(AppContext.BaseDirectory, "ShowAllBatteries.exe");
            if (File.Exists(candidate)) appExePath = candidate;
        }

        // Boot real WPF Application + App.xaml frozen resources without executing App.OnStartup or App.Run()
        ShowAllBatteries.App.SuppressStartupForTests = true;
        var wpfApp = new ShowAllBatteries.App();
        wpfApp.InitializeComponent();

        // Warm up WPF static templates, converters, and JIT once before timing gates
        WarmUpWpfPipeline();

        var results = new List<TestResult>();

        RunTest(results, "1. Inactive Device Filtering & Live Connect/Disconnect", TestInactiveDeviceFiltering);
        RunTest(results, "2. Peak Scale (10 Connected Devices, 3 Charging) < 50ms", () => TestScaleWorkload(totalConnected: 10, chargingCount: 3));
        RunTest(results, "3. 1-Year Growth Scale (15 Connected, 5 Charging) < 50ms", () => TestScaleWorkload(totalConnected: 15, chargingCount: 5));
        RunTest(results, "4. Single-Device Detail Navigation & Animation Pause", TestSingleDeviceDetailNavigation);
        RunTest(results, "5. GPU Hygiene & Adaptive Background Polling (15 Dev / 5 Chg)", TestGpuHygieneAndAdaptivePolling);
        RunTest(results, "6. Tray Restore / Window Open Latency < 50ms", TestWindowOpenAndTrayRestoreLatency);
        RunTest(results, "7. Steady-State Memory Stability (20 Polls + 15 Detail Cycles)", TestSteadyStateMemoryStability);
        RunTest(results, "8. Settings Persistence, Dynamic Tray Icon, Flyout & Alert Gates", TestSettingsFlyoutAndAlerts);
        RunTest(results, "9. Battery History Persistence, Discharge ETA & Chart Ranges", TestBatteryHistoryAndDischargeEta);
        RunTest(results, "10. Companion App Alert Detection, 1-Click Mute & New-Device Banner", TestCompanionAppAlertSilencing);
        RunTest(results, "11. AirPods Pro 3 BLE Multi-Component (L/R/Case) & Hardware Identity", TestAirPodsPro3MultiComponent);
        RunTest(results, "12. Sleep/Wake Coalescing, Zero Steady-State Overhead & Sleep-Gap History", TestSleepWakeCoalescingAndHistoryContinuity);
        RunTest(results, "13. Custom Device Aliases Persistence, UI Propagation & Hardware Isolation", TestCustomDeviceAliases);
        RunTest(results, "14. Recently Inactive Devices Toggle, Hydration & Strict Guardrails < 50ms", TestRecentlyInactiveDevicesAndGuardrails);
        RunTest(results, "15. Adaptive 4-Edge Taskbar & Muelle Top-Bar Flyout Positioning", TestAdaptiveTaskbarAndFlyoutPositioning);
        RunTest(results, "16. Monochrome Cells Icon, Restricted-Tray Detection & Settings Gating", TestMonochromeIconAndRestrictedTrayGating);
        RunTest(results, "17. Inline Battery Strip Latency (< 50ms), Fullscreen Auto-Hide & GPU Hygiene", TestInlineBatteryStripLatencyAndGpuHygiene);
        RunTest(results, "18. Keychron HID Guardrails (Zero 0xFF60 Spam, Cache Persistence & Rate Limits)", TestKeychronHidGuardrails);
        RunTest(results, "19. All-Provider Principle 0 I/O Budgets (Razer, Logitech, BLE & Bounded Backoff)", TestAllProviderPrinciple0IoBudgets);

        if (!string.IsNullOrWhiteSpace(appExePath) && File.Exists(appExePath))
        {
            RunTest(results, "20. Low Startup Impact (Real Process Launch)", () => TestRealProcessStartupImpact(appExePath));
            RunTest(results, "21. Single-Instance Enforcement (Real Process)", () => TestSingleInstanceEnforcement(appExePath));
            RunTest(results, "22. Logitech Bolt Wake Recovery, Dual-Slot Dedup & Contention Resilience", TestLogitechBoltWakeAndContentionRecovery);
            RunTest(results, "23. Steady-State Soak CPU (< 1%), 100% Pulse Stop & Memory/Handle Hygiene", () => TestSteadyStateSoakCpuMemoryAndPulseHygiene(appExePath));
        }
        else
        {
            RunTest(results, "22. Logitech Bolt Wake Recovery, Dual-Slot Dedup & Contention Resilience", TestLogitechBoltWakeAndContentionRecovery);
            results.Add(new TestResult(
                "20-21, 23. Real Process Startup, Single-Instance & Steady-State Soak",
                false,
                "App executable not found",
                $"Pass --app-exe <path> (resolved '{appExePath ?? "<null>"}')"));
        }

        RunTest(results, "24. Prolonged Full-Charge Longevity Nudge (Dwell, Snooze, Opt-Out, DND & Aliases)", TestProlongedFullChargeLongevityNudge);
        RunTest(results, "25. Mini-HUD Multi-Monitor Clamping, Activity-Ring Island & GPU Hygiene", TestMiniHudMultiMonitorClampingAndDeviceClicks);

        PrintReport(results);

        bool allPassed = results.All(r => r.Passed);
        return allPassed ? 0 : 1;
    }

    private static void RunTest(List<TestResult> results, string name, Func<string> testBody)
    {
        try
        {
            string summary = testBody();
            results.Add(new TestResult(name, true, summary));
        }
        catch (Exception ex)
        {
            results.Add(new TestResult(name, false, "FAILED", ex.Message));
        }
    }

    private static void WarmUpWpfPipeline()
    {
        // Warm up all bundled device icon templates (both Charging and Standard poses + grayscale) + charging DetailView once before timing UI layout gates
        ShowAllBatteries.Converters.DeviceImageMultiConverter.ResolveBitmap("airpods_pro_3", isInactive: false, DeviceArtworkPose.Standard);
        ShowAllBatteries.Converters.DeviceImageMultiConverter.ResolveBitmap("airpods_pro_3", isInactive: true, DeviceArtworkPose.Standard);
        var devices = BuildSimulatedDevices(6, 6, 1);
        var provider = new SimulatedDeviceProvider { NextDevices = devices };
        using var monitor = new DeviceMonitorService(new[] { provider }, TimeSpan.FromSeconds(1), hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);
            if (monitor.Devices.Count > 0)
            {
                win.OpenDeviceDetail(monitor.Devices[0]);
                PumpWpfLayout(win);
                win.NavigateBackToAllDevices();
                PumpWpfLayout(win);
            }
            foreach (var d in devices)
            {
                if (d.State == DeviceConnectionState.Charging)
                {
                    d.IsCharging = false;
                    d.State = DeviceConnectionState.Connected;
                }
            }
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestInactiveDeviceFiltering()
    {
        var provider = new SimulatedDeviceProvider { NextDevices = BuildSimulatedDevices(connectedCount: 10, chargingCount: 3, inactiveCount: 5) };
        using var monitor = new DeviceMonitorService(new[] { provider }, activeToInactiveGracePeriod: TimeSpan.FromMilliseconds(50), hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            var t0 = DateTime.UtcNow;
            monitor.RefreshNowAsync(t0).GetAwaiter().GetResult();
            PumpWpfLayout(win);

            Assert(monitor.LastDiscoveredDevices.Count == 15, $"Expected 15 discovered devices, got {monitor.LastDiscoveredDevices.Count}");
            Assert(monitor.Devices.Count == 10, $"Expected exactly 10 active visible devices (5 inactive hidden), got {monitor.Devices.Count}");
            Assert(monitor.Devices.All(d => !d.IsInactive), "No inactive devices should be present in visible Devices collection");

            var cards = FindVisualChildren<DeviceCardControl>(win.DevicesListControl);
            Assert(cards.Count == 10, $"Expected 10 rendered DeviceCardControls, got {cards.Count}");

            // Connect one of the previously inactive devices -> should appear immediately on screen
            var target = provider.NextDevices.First(d => d.State == DeviceConnectionState.Inactive);
            target.State = DeviceConnectionState.Connected;
            target.BatteryPercent = 84;

            var swConnect = Stopwatch.StartNew();
            monitor.RefreshNowAsync(t0.AddSeconds(1)).GetAwaiter().GetResult();
            PumpWpfLayout(win);
            swConnect.Stop();

            Assert(monitor.Devices.Count == 11, $"Expected 11 visible devices after connect, got {monitor.Devices.Count}");
            var liveTarget = monitor.Devices.FirstOrDefault(d => d.Id == target.Id);
            Assert(liveTarget != null, "Newly connected device did not appear on screen");

            // Open single-device detail view on it, then transition it back to Inactive past grace period -> disappears & returns to All Devices
            win.OpenDeviceDetail(liveTarget!);
            PumpWpfLayout(win);
            Assert(win.SelectedDevice == liveTarget, "Detail view should be open on newly connected device");

            target.State = DeviceConnectionState.Inactive;
            target.BatteryPercent = null;
            monitor.RefreshNowAsync(t0.AddSeconds(5)).GetAwaiter().GetResult();
            PumpWpfLayout(win);

            Assert(monitor.Devices.Count == 10, $"Expected 10 visible devices after disconnect past grace period, got {monitor.Devices.Count}");
            Assert(win.SelectedDevice == null, "Window should automatically return to All Devices when inspected device becomes inactive");

            return $"10/15 active shown (5 inactive hidden), live connect appear={swConnect.Elapsed.TotalMilliseconds:F2} ms, clean auto-hide & detail close";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestScaleWorkload(int totalConnected, int chargingCount)
    {
        var provider = new SimulatedDeviceProvider
        {
            NextDevices = BuildSimulatedDevices(connectedCount: totalConnected, chargingCount: chargingCount, inactiveCount: 4)
        };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            var swOpenAndScan = Stopwatch.StartNew();
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);
            swOpenAndScan.Stop();

            // Measure steady-state scan + sync + layout latency (average of 5 consecutive scans with battery ticks)
            double totalSteadyMs = 0;
            const int steadyIterations = 5;
            for (int iter = 0; iter < steadyIterations; iter++)
            {
                foreach (var d in provider.NextDevices.Where(x => x.IsCharging))
                {
                    d.BatteryPercent = Math.Min(99, (d.BatteryPercent ?? 50) + 1);
                }

                var sw = Stopwatch.StartNew();
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);
                sw.Stop();
                totalSteadyMs += sw.Elapsed.TotalMilliseconds;
            }
            double avgSteadyMs = totalSteadyMs / steadyIterations;

            Assert(monitor.Devices.Count == totalConnected, $"Expected {totalConnected} active devices, got {monitor.Devices.Count}");
            int actualCharging = monitor.Devices.Count(d => d.IsChargingState);
            Assert(actualCharging == chargingCount, $"Expected {chargingCount} charging devices, got {actualCharging}");
            Assert(monitor.Devices.Where(d => d.IsChargingState).All(d => !string.IsNullOrWhiteSpace(d.ChargingEtaTooltip)),
                "All charging devices must compute an ETA tooltip");

            Assert(swOpenAndScan.Elapsed.TotalMilliseconds < MaxOpenAndScanBudgetMs,
                $"Initial open + scan took {swOpenAndScan.Elapsed.TotalMilliseconds:F2} ms (budget < {MaxOpenAndScanBudgetMs} ms)");
            Assert(avgSteadyMs < MaxOpenAndScanBudgetMs,
                $"Steady scan + UI sync avg took {avgSteadyMs:F2} ms (budget < {MaxOpenAndScanBudgetMs} ms)");

            return $"open+scan={swOpenAndScan.Elapsed.TotalMilliseconds:F2} ms, steady-avg={avgSteadyMs:F2} ms (< {MaxOpenAndScanBudgetMs} ms)";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestSingleDeviceDetailNavigation()
    {
        var provider = new SimulatedDeviceProvider { NextDevices = BuildSimulatedDevices(connectedCount: 15, chargingCount: 5, inactiveCount: 3) };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);

            var chargingDev = monitor.Devices.First(d => d.IsChargingState);
            var normalDev = monitor.Devices.First(d => !d.IsChargingState);

            // Open single charging device
            var swOpen = Stopwatch.StartNew();
            win.OpenDeviceDetail(chargingDev);
            PumpWpfLayout(win);
            swOpen.Stop();

            Assert(win.SelectedDevice == chargingDev, "SelectedDevice mismatch");
            Assert(win.DetailView != null && win.DetailView.IsVisible, "DetailView should be lazily created and visible");
            Assert(win.DetailView!.IsChargingAnimationActive, "Charging device detail view should animate halo");

            var cardsWhileInDetail = FindVisualChildren<DeviceCardControl>(win.DevicesListControl);
            int activeCardAnimsInDetail = cardsWhileInDetail.Count(c => c.IsChargingAnimationActive);
            Assert(activeCardAnimsInDetail == 0,
                $"All Devices cards must pause animations while Detail View is open, found {activeCardAnimsInDetail} active");

            // Navigate back to All Devices
            var swBack = Stopwatch.StartNew();
            win.NavigateBackToAllDevices();
            PumpWpfLayout(win);
            swBack.Stop();

            Assert(win.SelectedDevice == null, "SelectedDevice should be null after back navigation");
            Assert(!win.DetailView.IsChargingAnimationActive, "DetailView animation must stop when collapsed");

            // Open single non-charging device -> ZERO animations anywhere!
            win.OpenDeviceDetail(normalDev);
            PumpWpfLayout(win);
            Assert(!win.DetailView.IsChargingAnimationActive, "Non-charging device detail view must not animate");

            // Verify Device View mouse-wheel (standard -120, high-res smooth -15, scroll-up +120, Win32 WM_MOUSEWHEEL) & keyboard scrolling
            var detailSv = win.DetailView.ContentScrollViewer;
            Assert(detailSv.ScrollableHeight > 0, $"Expected scrollable DeviceDetailView, got ScrollableHeight={detailSv.ScrollableHeight:F1}");
            var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            Assert(hwnd != IntPtr.Zero, "Expected valid MainWindow HWND for WM_MOUSEWHEEL verification");

            const uint WmMouseWheel = 0x020A;
            double v0 = detailSv.VerticalOffset;
            SendMessage(hwnd, WmMouseWheel, (IntPtr)(unchecked((short)-120) << 16), IntPtr.Zero);
            PumpWpfLayout(win);
            double v1 = detailSv.VerticalOffset;
            Assert(v1 > v0, $"WM_MOUSEWHEEL (-120) did not scroll DeviceDetailView ({v0:F1} -> {v1:F1})");

            SendMessage(hwnd, WmMouseWheel, (IntPtr)(unchecked((short)-15) << 16), IntPtr.Zero);
            PumpWpfLayout(win);
            double v2 = detailSv.VerticalOffset;
            Assert(v2 > v1 && (v2 - v1) < (v1 - v0),
                $"High-res WM_MOUSEWHEEL (-15) should scroll proportionally ({v1:F1} -> {v2:F1}, full notch was {v1 - v0:F1})");

            SendMessage(hwnd, WmMouseWheel, (IntPtr)(unchecked((short)120) << 16), IntPtr.Zero);
            PumpWpfLayout(win);
            double v3 = detailSv.VerticalOffset;
            Assert(v3 < v2, $"WM_MOUSEWHEEL (+120) did not scroll DeviceDetailView back up ({v2:F1} -> {v3:F1})");

            win.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            });
            PumpWpfLayout(win);
            double v4 = detailSv.VerticalOffset;
            Assert(v4 > v3, $"WPF PreviewMouseWheel (-120) did not scroll DeviceDetailView ({v3:F1} -> {v4:F1})");

            win.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(win)!,
                Environment.TickCount,
                System.Windows.Input.Key.PageDown)
            {
                RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
            });
            PumpWpfLayout(win);
            Assert(detailSv.VerticalOffset > v4,
                $"Keyboard PageDown did not scroll DeviceDetailView ({v4:F1} -> {detailSv.VerticalOffset:F1})");

            Assert(swOpen.Elapsed.TotalMilliseconds < MaxDetailNavBudgetMs,
                $"Detail open took {swOpen.Elapsed.TotalMilliseconds:F2} ms (budget < {MaxDetailNavBudgetMs} ms)");
            Assert(swBack.Elapsed.TotalMilliseconds < MaxDetailNavBudgetMs,
                $"Detail back took {swBack.Elapsed.TotalMilliseconds:F2} ms (budget < {MaxDetailNavBudgetMs} ms)");

            return $"open={swOpen.Elapsed.TotalMilliseconds:F2} ms, back={swBack.Elapsed.TotalMilliseconds:F2} ms, 0 hidden animations, wheel+key scroll OK";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestGpuHygieneAndAdaptivePolling()
    {
        var provider = new SimulatedDeviceProvider { NextDevices = BuildSimulatedDevices(connectedCount: 15, chargingCount: 5, inactiveCount: 5) };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            monitor.Start(startInForeground: true);
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);

            var cards = FindVisualChildren<DeviceCardControl>(win.DevicesListControl);
            Assert(cards.Count == 15, $"Expected 15 visible cards, got {cards.Count}");

            // 1. Verify NO card content surface has a DropShadowEffect wrapping animated descendants
            int cardsWithSurfaceEffect = cards.Count(c => c.CardSurfaceHasEffect);
            Assert(cardsWithSurfaceEffect == 0, $"Found {cardsWithSurfaceEffect} cards with DropShadowEffect on content border!");
            // Verify DetailView is lazily NOT instantiated yet before opening a device!
            Assert(win.DetailView == null, "DeviceDetailView should be lazily unallocated until first device is clicked");

            // 2. Verify ONLY the 5 charging cards animate (10 non-charging cards have 0 animations)
            int animatingCards = cards.Count(c => c.IsChargingAnimationActive);
            Assert(animatingCards == 5, $"Expected exactly 5 animating charging cards, got {animatingCards}");
            Assert(ChargingPulseController.DesiredFrameRate <= 12, $"Expected <= 12 FPS halo cap, got {ChargingPulseController.DesiredFrameRate}");

            // Open detail view once to verify zero GPU DropShadowEffects anywhere inside DeviceDetailView, then return
            win.OpenDeviceDetail(monitor.Devices[0]);
            PumpWpfLayout(win);
            Assert(win.DetailView != null && !win.DetailView.HeroSurfaceHasEffect, "DeviceDetailView hero content border must not have DropShadowEffect!");
            int detailEffects = FindVisualChildren<System.Windows.Controls.Border>(win.DetailView!).Count(b => b.Effect != null);
            Assert(detailEffects == 0, $"DeviceDetailView must have 0 GPU DropShadowEffects on cards, found {detailEffects}");
            win.NavigateBackToAllDevices();
            PumpWpfLayout(win);
            Assert(!win.DetailView!.IsChargingAnimationActive, "Collapsed DetailView must not animate");

            // 3. Foreground polling interval should be 5s
            Assert(monitor.CurrentPollInterval == DeviceMonitorService.ForegroundPollInterval,
                $"Expected foreground poll interval {DeviceMonitorService.ForegroundPollInterval}, got {monitor.CurrentPollInterval}");

            // 4. Hide window to system tray -> ALL animations stop & polling throttles to 30s
            win.Hide();
            PumpWpfLayout(win);

            int animatingWhenHidden = cards.Count(c => c.IsChargingAnimationActive);
            Assert(animatingWhenHidden == 0, $"Expected 0 animations when hidden in tray, got {animatingWhenHidden}");
            Assert(monitor.CurrentPollInterval == DeviceMonitorService.BackgroundPollInterval,
                $"Expected background poll interval {DeviceMonitorService.BackgroundPollInterval}, got {monitor.CurrentPollInterval}");

            return $"5/15 charging @ {ChargingPulseController.DesiredFrameRate}fps, 0 wrapper DropShadows, 0 hidden anims, poll 5s->30s";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestWindowOpenAndTrayRestoreLatency()
    {
        var provider = new SimulatedDeviceProvider { NextDevices = BuildSimulatedDevices(connectedCount: 15, chargingCount: 5, inactiveCount: 0) };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);

            // Hide to tray, then time RestoreFromTray() + layout
            win.Hide();
            PumpWpfLayout(win);

            var swRestore = Stopwatch.StartNew();
            win.RestoreFromTray();
            PumpWpfLayout(win);
            swRestore.Stop();

            Assert(win.IsVisible, "Window should be visible after RestoreFromTray");
            Assert(swRestore.Elapsed.TotalMilliseconds < MaxOpenAndScanBudgetMs,
                $"Tray restore took {swRestore.Elapsed.TotalMilliseconds:F2} ms (budget < {MaxOpenAndScanBudgetMs} ms)");

            // Close the first window before timing standalone single-instance fresh MainWindow construction
            // (take settled min of 2 opens so a single OS DPMS 20 Hz VSync boundary tick cannot flake a clean build)
            win.CloseForTest();

            double bestFreshOpenMs = double.MaxValue;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var swCtor = Stopwatch.StartNew();
                using var defaultMonitor = new DeviceMonitorService();
                var freshWin = new MainWindow(defaultMonitor, autoStartMonitor: false, createTrayIcon: false)
                {
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                freshWin.Show();
                PumpWpfLayout(freshWin);
                swCtor.Stop();
                freshWin.CloseForTest();
                bestFreshOpenMs = Math.Min(bestFreshOpenMs, swCtor.Elapsed.TotalMilliseconds);
                if (bestFreshOpenMs < MaxOpenAndScanBudgetMs) break;
            }

            Assert(bestFreshOpenMs < MaxOpenAndScanBudgetMs,
                $"Fresh window open took {bestFreshOpenMs:F2} ms (budget < {MaxOpenAndScanBudgetMs} ms)");

            return $"tray-restore={swRestore.Elapsed.TotalMilliseconds:F2} ms, fresh-open={bestFreshOpenMs:F2} ms (< {MaxOpenAndScanBudgetMs} ms)";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestSteadyStateMemoryStability()
    {
        var provider = new SimulatedDeviceProvider { NextDevices = BuildSimulatedDevices(connectedCount: 15, chargingCount: 5, inactiveCount: 5) };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = CreateOffscreenWindow(monitor);
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);

            ForceGc();
            long beforeBytes = GC.GetTotalMemory(true);

            // 20 poll cycles + 15 single-device detail open/close transitions
            for (int cycle = 0; cycle < 20; cycle++)
            {
                foreach (var d in provider.NextDevices)
                {
                    if (d.IsCharging && d.BatteryPercent.HasValue)
                        d.BatteryPercent = 20 + ((d.BatteryPercent.Value + cycle) % 80);
                }

                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);

                if (cycle < monitor.Devices.Count)
                {
                    win.OpenDeviceDetail(monitor.Devices[cycle]);
                    PumpWpfLayout(win);
                    win.NavigateBackToAllDevices();
                    PumpWpfLayout(win);
                }
            }

            ForceGc();
            long afterBytes = GC.GetTotalMemory(true);
            double deltaMb = (afterBytes - beforeBytes) / (1024.0 * 1024.0);

            Assert(deltaMb < MaxMemoryGrowthMb,
                $"Managed heap grew by {deltaMb:F2} MB over 20 poll + 15 detail cycles (budget < {MaxMemoryGrowthMb} MB)");

            return $"heap-delta={deltaMb:+0.00;-0.00;0.00} MB (managed={afterBytes / (1024.0 * 1024.0):F1} MB)";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestSettingsFlyoutAndAlerts()
    {
        // 1. Settings JSON round-trip & normalization
        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sab_settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempSettingsPath);
            var custom = new AppSettings
            {
                DynamicTrayIconEnabled = true,
                LowBatteryNoticesEnabled = true,
                GentleThresholdPercent = 30,
                CriticalThresholdPercent = 12,
                GentleCooldownMinutes = 30,
                CriticalCooldownMinutes = 5,
                FullChargeNoticesEnabled = true,
                FullChargeTargetPercent = 85,
                SuppressAlertsInFullscreen = true,
                PlayCriticalAlertSound = false
            };
            Assert(svc.Save(custom), "SettingsService.Save failed");
            var loaded = svc.Load();
            Assert(loaded.GentleThresholdPercent == 30 && loaded.CriticalThresholdPercent == 12 && loaded.FullChargeTargetPercent == 85,
                "SettingsService round-trip mismatch");

            // 2. Dynamic Tray Icon state & rendering
            var devices = BuildSimulatedDevices(connectedCount: 4, chargingCount: 1, inactiveCount: 0);
            devices[1].BatteryPercent = 10; // below custom critical 12%
            var critState = TrayIconRenderer.ComputeState(devices, loaded);
            Assert(critState.DynamicEnabled && critState.Tier == TrayIconAlertTier.Critical && critState.AnyCharging,
                $"Expected Critical dynamic tray state, got {critState}");
            var (renderedIcon, hIcon) = TrayIconRenderer.RenderIcon(critState);
            Assert(renderedIcon != null && hIcon != IntPtr.Zero, "Failed to render dynamic tray icon");
            renderedIcon!.Dispose();
            DestroyIcon(hIcon);

            // 3. Lazy instantiation of SettingsView & TrayFlyoutWindow + UI open latency
            var provider = new SimulatedDeviceProvider { NextDevices = devices };
            using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
            var win = new MainWindow(monitor, autoStartMonitor: false, createTrayIcon: false, initialSettings: loaded, settingsService: svc)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            try
            {
                win.Show();
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);

                Assert(win.SettingsPanelView == null, "SettingsView must be lazily unallocated at startup");
                Assert(win.TrayFlyout == null, "TrayFlyoutWindow must be lazily unallocated at startup");

                var swSettings = Stopwatch.StartNew();
                win.OpenSettings();
                PumpWpfLayout(win);
                swSettings.Stop();
                Assert(win.IsSettingsOpen && win.SettingsPanelView != null, "SettingsView did not open");
                win.NavigateBackToAllDevices();
                PumpWpfLayout(win);

                // Reset static thresholds back to default after test
                DeviceInfo.ConfigureThresholds(AppSettings.DefaultGentleThresholdPercent, AppSettings.DefaultCriticalThresholdPercent);

                return $"settings-roundtrip=OK, tray-icon=Critical/render OK, settings-open={swSettings.Elapsed.TotalMilliseconds:F1} ms (lazy)";
            }
            finally
            {
                win.CloseForTest();
            }
        }
        finally
        {
            try { if (File.Exists(tempSettingsPath)) File.Delete(tempSettingsPath); } catch { }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    private static string TestBatteryHistoryAndDischargeEta()
    {
        string tempHistoryPath = Path.Combine(Path.GetTempPath(), $"sab_history_test_{Guid.NewGuid():N}.json");
        try
        {
            var t0 = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
            var dev = new DeviceInfo
            {
                Id = "hist:mx4",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Charging,
                IsCharging = true,
                BatteryPercent = 100
            };

            // Simulate 2 charge cycles + realistic ~1% / hr discharge over 24 hours
            using (var writer = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath))
            {
                // Charge session 1 at t0
                writer.RecordReading(dev, t0);

                // Discharging for 4 days (~1%/hr -> drops 96% -> 20% in 76h)
                dev.State = DeviceConnectionState.Connected;
                dev.IsCharging = false;
                dev.BatteryPercent = 96;
                writer.RecordReading(dev, t0.AddHours(4));
                dev.BatteryPercent = 20;
                writer.RecordReading(dev, t0.AddHours(80));

                // Charge session 2 at t0 + 81h
                dev.State = DeviceConnectionState.Charging;
                dev.IsCharging = true;
                dev.BatteryPercent = 100;
                writer.RecordReading(dev, t0.AddHours(81));

                // Discharging over next 20 hours (100% -> 80% = 1.0%/hr -> ~80 hrs = ~3.3 days left)
                dev.State = DeviceConnectionState.Connected;
                dev.IsCharging = false;
                for (int h = 1; h <= 20; h++)
                {
                    dev.BatteryPercent = 100 - h;
                    writer.RecordReading(dev, t0.AddHours(81 + h));
                }

                // Duplicate sample 1 minute later should be deduplicated
                writer.RecordReading(dev, t0.AddHours(101).AddMinutes(1));
                writer.Flush();
            }

            // Reload from disk in a fresh service instance
            using var reader = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath);
            DateTime nowUtc = t0.AddHours(101);
            var samples24h = reader.GetSamples(dev, BatteryHistoryRange.Hours24, nowUtc);
            var samples7d = reader.GetSamples(dev, BatteryHistoryRange.Days7, nowUtc);
            var insights = reader.GetInsights(dev, nowUtc);

            Assert(samples24h.Count >= 18, $"Expected >= 18 samples in 24H window, got {samples24h.Count}");
            Assert(samples7d.Count > samples24h.Count, "7D window should include earlier charge cycle samples");
            Assert(insights.DrainPercentPerHour is > 0.85 and < 1.15,
                $"Expected observed drain rate ~1.0%/hr, got {insights.DrainPercentPerHour:F3}%/hr");
            Assert(!string.IsNullOrWhiteSpace(insights.DischargeEtaText) && insights.DischargeEtaText.Contains("days left"),
                $"Expected multi-day discharge ETA, got '{insights.DischargeEtaText}'");
            Assert(insights.LastChargedUtc.HasValue, "Expected LastChargedUtc to be recorded");
            Assert(insights.AverageHoursBetweenCharges is > 70 and < 90,
                $"Expected ~81h charge cadence, got {insights.AverageHoursBetweenCharges:F1}h");

            // Render detail view with history chart and switch ranges (24H -> 7D -> 30D)
            var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { dev } };
            using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true, historyService: reader);
            var win = CreateOffscreenWindow(monitor);
            try
            {
                win.Show();
                monitor.RefreshNowAsync(nowUtc).GetAwaiter().GetResult();
                PumpWpfLayout(win);

                var swChart = Stopwatch.StartNew();
                win.OpenDeviceDetail(monitor.Devices[0]);
                PumpWpfLayout(win);
                win.DetailView!.SelectHistoryRange(BatteryHistoryRange.Days7);
                PumpWpfLayout(win);
                win.DetailView!.SelectHistoryRange(BatteryHistoryRange.Days30);
                PumpWpfLayout(win);
                swChart.Stop();

                Assert(swChart.Elapsed.TotalMilliseconds < MaxDetailNavBudgetMs * 2,
                    $"Detail + 3 chart range renders took {swChart.Elapsed.TotalMilliseconds:F1} ms");

                return $"disk-roundtrip=OK ({samples7d.Count} pts), drain={insights.DrainPercentPerHour:F2}%/hr, ETA='{insights.DischargeEtaText}', 3-range render={swChart.Elapsed.TotalMilliseconds:F1} ms";
            }
            finally
            {
                win.CloseForTest();
            }
        }
        finally
        {
            try { if (File.Exists(tempHistoryPath)) File.Delete(tempHistoryPath); } catch { }
        }
    }

    private static string TestRealProcessStartupImpact(string appExePath)
    {
        string instanceKey = $"perf_startup_{Guid.NewGuid():N}";
        var psi = new ProcessStartInfo
        {
            FileName = appExePath,
            Arguments = $"--startup --instance-key {instanceKey} --exit-after-ms 1500",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        EnsureDotNetRoot(psi);

        var swWall = Stopwatch.StartNew();
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch ShowAllBatteries.exe");

        double peakWorkingSetMb = 0;
        double lastCpuMs = 0;
        while (!proc.WaitForExit(150))
        {
            try
            {
                proc.Refresh();
                peakWorkingSetMb = Math.Max(peakWorkingSetMb, proc.WorkingSet64 / (1024.0 * 1024.0));
                lastCpuMs = proc.TotalProcessorTime.TotalMilliseconds;
            }
            catch
            {
                // Process may have exited between check and Refresh
            }

            if (swWall.Elapsed.TotalSeconds > 10)
            {
                proc.Kill(entireProcessTree: true);
                throw new TimeoutException("Process did not exit within 10s during startup impact test");
            }
        }

        try { lastCpuMs = Math.Max(lastCpuMs, proc.TotalProcessorTime.TotalMilliseconds); } catch { }

        Assert(proc.ExitCode == 0, $"Expected exit code 0, got {proc.ExitCode}");
        Assert(lastCpuMs < MaxStartupCpuBudgetMs,
            $"Startup CPU time was {lastCpuMs:F1} ms (Low Startup Impact budget < {MaxStartupCpuBudgetMs} ms)");

        return $"startup-cpu={lastCpuMs:F0} ms (< {MaxStartupCpuBudgetMs} ms), peak-WS={peakWorkingSetMb:F1} MB (Low Impact)";
    }

    private static string TestSingleInstanceEnforcement(string appExePath)
    {
        string instanceKey = $"perf_single_{Guid.NewGuid():N}";
        Process? first = null;
        Process? second = null;
        try
        {
            var psi1 = new ProcessStartInfo
            {
                FileName = appExePath,
                Arguments = $"--startup --instance-key {instanceKey} --exit-after-ms 8000",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            EnsureDotNetRoot(psi1);
            first = Process.Start(psi1) ?? throw new InvalidOperationException("Failed to start primary instance");

            // Give primary instance time to acquire the named Mutex
            Thread.Sleep(700);
            Assert(!first.HasExited, "Primary instance exited unexpectedly before secondary launch");

            var swSecond = Stopwatch.StartNew();
            var psi2 = new ProcessStartInfo
            {
                FileName = appExePath,
                Arguments = $"--instance-key {instanceKey}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            EnsureDotNetRoot(psi2);
            second = Process.Start(psi2) ?? throw new InvalidOperationException("Failed to start secondary instance");

            bool exited = second.WaitForExit(3000);
            swSecond.Stop();

            Assert(exited, "Secondary instance did not exit promptly when primary instance was already running");
            Assert(second.ExitCode == 0, $"Secondary instance exited with code {second.ExitCode} instead of 0");
            Assert(!first.HasExited, "Primary instance should remain the single active task");

            return $"2nd instance rejected & exited in {swSecond.Elapsed.TotalMilliseconds:F0} ms (1 active task enforced)";
        }
        finally
        {
            try { if (second is { HasExited: false }) second.Kill(true); } catch { }
            try { if (first is { HasExited: false }) first.Kill(true); } catch { }
            second?.Dispose();
            first?.Dispose();
        }
    }

    private sealed class SimulatedCompanionBackend : ICompanionNotificationBackend
    {
        private readonly HashSet<string> _installedTokens = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _mutedByAppId = new(StringComparer.OrdinalIgnoreCase);

        public SimulatedCompanionBackend(params string[] installedTokens)
        {
            foreach (var t in installedTokens) _installedTokens.Add(t);
        }

        public IReadOnlyList<string> GetExistingNotificationAppIds() => _mutedByAppId.Keys.ToList();

        public bool IsAppMuted(IReadOnlyList<string> appIds) =>
            appIds.Count > 0 && appIds.All(id => _mutedByAppId.TryGetValue(id, out bool m) && m);

        public bool SetAppMuted(IReadOnlyList<string> appIds, bool muted, out string? errorMessage)
        {
            errorMessage = null;
            foreach (var id in appIds)
            {
                _mutedByAppId[id] = muted;
            }
            return true;
        }

        public bool IsInstalled(
            IEnumerable<string> directoryOrFileCandidates,
            IEnumerable<string> uninstallNameTokens,
            IEnumerable<string> processNameTokens,
            out string? launchExePath)
        {
            launchExePath = null;
            foreach (var token in uninstallNameTokens.Concat(processNameTokens))
            {
                if (_installedTokens.Any(x => x.Contains(token, StringComparison.OrdinalIgnoreCase) || token.Contains(x, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private static string TestCompanionAppAlertSilencing()
    {
        var backend = new SimulatedCompanionBackend("Logi Options+", "Razer Synapse");
        var companionSvc = new CompanionAlertService(backend);

        var mx4 = new DeviceInfo
        {
            Id = "comp:mx4",
            Name = "MX Master 4",
            Brand = "Logitech",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 78,
            ConnectionType = ConnectionType.LogiBolt,
            ConnectionLabel = "Logi Bolt Receiver",
            IconKey = "mx_master_4"
        };
        var btAirpods = new DeviceInfo
        {
            Id = "comp:apm",
            Name = "AirPods Max",
            Brand = "Apple",
            Category = DeviceCategory.Headphones,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 91,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            IconKey = "airpods_max"
        };

        var logiSources = companionSvc.DetectForDevice(mx4);
        Assert(logiSources.Any(s => s.DisplayName == "Logi Options+" && !s.IsMuted),
            "Expected unmuted Logi Options+ companion source for Logitech device");

        var btSources = companionSvc.DetectForDevice(btAirpods);
        Assert(btSources.Any(s => s.DisplayName == "Windows Bluetooth Alerts" && !s.IsMuted),
            "Expected unmuted Windows Bluetooth Alerts source for Bluetooth device");

        var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { mx4 } };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
        var win = new MainWindow(
            monitor,
            autoStartMonitor: false,
            createTrayIcon: false,
            companionAlertService: companionSvc)
        {
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);

            // Newly detected Logitech device with unmuted Logi Options+ should surface the Dashboard InfoBar
            Assert(win.IsCompanionBannerVisible, "Expected duplicate-alert banner when newly detected device has unmuted Logi Options+");

            // Open Device Detail View -> verify companion card lists Logi Options+
            win.OpenDeviceDetail(monitor.Devices[0]);
            PumpWpfLayout(win);

            Assert(win.DetailView != null && win.DetailView.CompanionSources.Count == 1,
                $"Expected 1 companion source in DeviceDetailView, got {win.DetailView?.CompanionSources.Count ?? 0}");

            var src = win.DetailView!.CompanionSources[0];
            Assert(companionSvc.SetSourceMuted(src, muted: true, out _), "Failed to mute Logi Options+");
            Assert(src.IsMuted && backend.IsAppMuted(src.NotificationAppIds), "Companion source should now be muted");

            win.RefreshCompanionBanner(onlyCheckNewDevices: false);
            PumpWpfLayout(win);
            Assert(!win.IsCompanionBannerVisible, "Dashboard banner should disappear once all companion apps for the device are muted");

            // Reversibility check: re-enable notifications cleanly
            Assert(companionSvc.SetSourceMuted(src, muted: false, out _), "Failed to re-enable Logi Options+");
            Assert(!src.IsMuted && !backend.IsAppMuted(src.NotificationAppIds), "Companion source should cleanly re-enable");

            return "detected Logi Options+ & Windows BT, banner shown -> 1-click muted -> banner cleared -> reversible OK";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestAirPodsPro3MultiComponent()
    {
        // 1. Hardware catalog resolution from Windows PnP PID 0x2027 & Apple BLE model 0x2720
        var byPid = HardwareIdentityCatalog.ResolveAppleAudio(null, 0x2027, null);
        Assert(byPid != null && byPid.DisplayModelName == "AirPods Pro 3" && byPid.IconVariantKey == "airpods_pro_3",
            $"Expected AirPods Pro 3 catalog match for PnP PID 0x2027, got {byPid}");

        // 2. Normal orientation (data[5] bit 5 = 1): Left=90% (hi=9), Right=80% (lo=8), Case=70% charging (flags=0x4, case=7)
        byte[] pktNormal = new byte[27];
        pktNormal[0] = 0x07;
        pktNormal[1] = 0x19;
        pktNormal[3] = 0x27;
        pktNormal[4] = 0x20;
        pktNormal[5] = 0x20; // bit 5 set -> normal orientation
        pktNormal[6] = 0x98; // Left=9 (90%), Right=8 (80%)
        pktNormal[7] = 0x47; // Case charging (0x4) + Case=7 (70%)
        var normal = BluetoothBatteryProvider.ParseAppleAudioPayloadFull(pktNormal, 0x2720);
        Assert(normal.LeftBatteryPercent == 90 && !normal.IsLeftCharging
               && normal.RightBatteryPercent == 80 && !normal.IsRightCharging
               && normal.CaseBatteryPercent == 70 && normal.IsCaseCharging
               && normal.BatteryPercent == 80 && !normal.IsCharging,
            $"Unexpected normal AirPods Pro 3 decode: {normal}");

        // 3. Flipped orientation (data[5] bit 5 = 0): Left=60% (lo=6) charging (bit 1), Right=100% (hi=10), Case=50%
        byte[] pktFlipped = new byte[27];
        pktFlipped[0] = 0x07;
        pktFlipped[1] = 0x19;
        pktFlipped[3] = 0x27;
        pktFlipped[4] = 0x20;
        pktFlipped[5] = 0x00; // flipped orientation
        pktFlipped[6] = 0xA6; // hi=10 (Right=100%), lo=6 (Left=60%)
        pktFlipped[7] = 0x25; // bit 1 = Left charging in flipped mode, Case=5 (50%)
        var flipped = BluetoothBatteryProvider.ParseAppleAudioPayloadFull(pktFlipped, 0x2720);
        Assert(flipped.LeftBatteryPercent == 60 && flipped.IsLeftCharging
               && flipped.RightBatteryPercent == 100 && !flipped.IsRightCharging
               && flipped.CaseBatteryPercent == 50 && !flipped.IsCaseCharging
               && flipped.BatteryPercent == 60 && flipped.IsCharging,
            $"Unexpected flipped AirPods Pro 3 decode: {flipped}");

        // 4. Verify DeviceInfo sub-battery formatting & bundled standard + charging artwork URIs
        var dev = new DeviceInfo
        {
            Id = "test:app3",
            Name = "AirPods Pro 3",
            Brand = "Apple",
            Category = DeviceCategory.Headphones,
            State = DeviceConnectionState.Connected,
            BatteryPercent = normal.BatteryPercent,
            LeftBatteryPercent = normal.LeftBatteryPercent,
            RightBatteryPercent = normal.RightBatteryPercent,
            CaseBatteryPercent = normal.CaseBatteryPercent,
            IsCaseCharging = normal.IsCaseCharging,
            ConnectionType = ConnectionType.Bluetooth,
            ConnectionLabel = "Bluetooth",
            IconKey = "airpods_pro_3"
        };
        Assert(dev.HasSubBatteries && dev.SubBatteryCompactSummary == "L 90% · R 80% · Case 70%⚡",
            $"Unexpected sub-battery summary: '{dev.SubBatteryCompactSummary}'");

        string? stdUri = DeviceIconResolver.GetImageSourceUri("airpods_pro_3", DeviceArtworkPose.Standard);
        string? chgUri = DeviceIconResolver.GetImageSourceUri("airpods_pro_3", DeviceArtworkPose.Charging);
        string? detUri = DeviceIconResolver.GetImageSourceUri("airpods_pro_3", DeviceArtworkPose.Detail);
        Assert(!string.IsNullOrEmpty(stdUri) && stdUri.EndsWith("/airpods_pro_3.png", StringComparison.OrdinalIgnoreCase)
               && !string.IsNullOrEmpty(chgUri) && chgUri.EndsWith("/airpods_pro_3_charging.png", StringComparison.OrdinalIgnoreCase)
               && !string.IsNullOrEmpty(detUri) && detUri.EndsWith("/airpods_pro_3_detail.png", StringComparison.OrdinalIgnoreCase)
               && !stdUri.Equals(chgUri, StringComparison.OrdinalIgnoreCase)
               && !chgUri.Equals(detUri, StringComparison.OrdinalIgnoreCase),
            $"AirPods Pro 3 3-pose artwork URIs invalid: std='{stdUri}', chg='{chgUri}', det='{detUri}'");

        // Devices that share one 3/4 view across Charging and Detail must fall back cleanly
        string? mxChgUri = DeviceIconResolver.GetImageSourceUri("mx_master_4", DeviceArtworkPose.Charging);
        string? mxDetUri = DeviceIconResolver.GetImageSourceUri("mx_master_4", DeviceArtworkPose.Detail);
        Assert(!string.IsNullOrEmpty(mxChgUri) && string.Equals(mxChgUri, mxDetUri, StringComparison.OrdinalIgnoreCase),
            $"Expected MX Master 4 Detail pose to fall back to Charging 3/4 URI: chg='{mxChgUri}', det='{mxDetUri}'");

        return "PID 0x2027/BLE 0x2720 OK, L/R/Case normal+flipped decode OK, 3-pose studio artwork & sub-battery summary OK";
    }

    private static string TestSleepWakeCoalescingAndHistoryContinuity()
    {
        // 1. Verify production debounce/wake constants
        Assert(DeviceMonitorService.DefaultWakeRefreshDelay == TimeSpan.FromSeconds(2),
            $"Expected 2s default wake refresh delay, got {DeviceMonitorService.DefaultWakeRefreshDelay}");
        Assert(DeviceMonitorService.DefaultHardwareChangeDebounce == TimeSpan.FromMilliseconds(700),
            $"Expected 700ms default hardware debounce, got {DeviceMonitorService.DefaultHardwareChangeDebounce}");

        // 2. Verify zero steady-state overhead, suspend suppression, double-Resume + 25x WM_DEVICECHANGE coalescing, and clean hook teardown
        var dev = new DeviceInfo
        {
            Id = "wake:dav4",
            Name = "Razer DeathAdder V4 Pro",
            Brand = "Razer",
            Category = DeviceCategory.Mouse,
            State = DeviceConnectionState.Connected,
            BatteryPercent = 82,
            IsCharging = false,
            ConnectionType = ConnectionType.RazerHyperPolling,
            ConnectionLabel = "Razer HyperPolling Dongle",
            IconKey = "deathadder_v4_pro"
        };
        var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { dev } };
        using var monitor = new DeviceMonitorService(
            new[] { provider },
            hideInactiveDevices: true,
            hardwareChangeDebounce: TimeSpan.FromMilliseconds(70),
            wakeRefreshDelay: TimeSpan.FromMilliseconds(350));

        var win = CreateOffscreenWindow(monitor);
        try
        {
            Assert(win.IsPowerModeHooked, "MainWindow should hook SystemEvents.PowerModeChanged on construction");
            win.Show();
            var tBase = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
            monitor.RefreshNowAsync(tBase).GetAwaiter().GetResult();
            PumpWpfLayout(win);
            Assert(provider.PollCount == 1, $"Expected 1 initial poll, got {provider.PollCount}");

            // Steady-state check: dormant debounced timer must fire 0 polls
            WaitWithDispatcherPump(() => provider.PollCount > 1, 140);
            Assert(provider.PollCount == 1, $"Expected 0 steady-state debounced polls, got {provider.PollCount - 1}");

            // Suspend: hardware-change chatter while suspended must trigger 0 polls
            monitor.NotifySystemSuspend(tBase.AddMinutes(5));
            Assert(monitor.IsSystemSuspended, "Monitor should enter suspended state");
            for (int i = 0; i < 10; i++)
            {
                monitor.NotifyHardwareChanged();
            }
            WaitWithDispatcherPump(() => provider.PollCount > 1, 150);
            Assert(provider.PollCount == 1, $"Expected 0 polls while system is suspended, got {provider.PollCount - 1}");

            // Wake burst: duplicate Resume (PBT_APMRESUMEAUTOMATIC + PBT_APMRESUMESUSPEND) + 25 WM_DEVICECHANGE events
            dev.BatteryPercent = 79;
            DateTime tResume = tBase.AddHours(8);
            monitor.NotifySystemResume(tResume);
            Assert(!monitor.IsSystemSuspended && monitor.IsWakeRefreshPending, "Monitor should schedule a pending wake refresh");
            monitor.NotifySystemResume(tResume.AddMilliseconds(25));

            for (int i = 0; i < 25; i++)
            {
                monitor.NotifyHardwareChanged();
                if (i % 5 == 4)
                {
                    WaitWithDispatcherPump(() => false, 15);
                }
            }

            bool wakePolled = WaitWithDispatcherPump(() => provider.PollCount >= 2, 1500);
            Assert(wakePolled, "Coalesced wake refresh did not fire within timeout");
            // Confirm no second trailing poll fires from the 25x WM_DEVICECHANGE burst
            WaitWithDispatcherPump(() => provider.PollCount > 2, 180);
            Assert(provider.PollCount == 2,
                $"Expected exactly 1 coalesced scan for double-Resume + 25x WM_DEVICECHANGE, got {provider.PollCount - 1}");
            Assert(!monitor.IsWakeRefreshPending, "Wake refresh pending flag should clear after coalesced scan");
            Assert(monitor.Devices.Count == 1 && monitor.Devices[0].BatteryPercent == 79,
                $"Expected updated post-wake battery 79%, got {monitor.Devices.FirstOrDefault()?.BatteryPercent}");

            // Post-wake normal hot-plug burst (10x WM_DEVICECHANGE) should also coalesce into strictly 1 scan
            dev.BatteryPercent = 78;
            for (int i = 0; i < 10; i++)
            {
                monitor.NotifyHardwareChanged();
            }
            bool hotPlugPolled = WaitWithDispatcherPump(() => provider.PollCount >= 3, 1000);
            Assert(hotPlugPolled, "Debounced hot-plug refresh did not fire");
            WaitWithDispatcherPump(() => provider.PollCount > 3, 150);
            Assert(provider.PollCount == 3,
                $"Expected 10x normal WM_DEVICECHANGE events to coalesce into 1 poll, got {provider.PollCount - 2}");
        }
        finally
        {
            win.CloseForTest();
        }
        Assert(!win.IsPowerModeHooked, "MainWindow must unsubscribe SystemEvents.PowerModeChanged on teardown");

        // 3. Sleep-gap continuity & disk round-trip persistence in BatteryHistoryService
        string tempHistoryPath = Path.Combine(Path.GetTempPath(), $"sab_sleepgap_test_{Guid.NewGuid():N}.json");
        try
        {
            var t0 = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
            var mouse = new DeviceInfo
            {
                Id = "sleep:dav4",
                Name = "Razer DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 100,
                IsCharging = false
            };

            using (var writer = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath))
            {
                // Active session 1 (2h @ 4.0%/hr): 100% -> 96% -> 92%
                writer.RecordReading(mouse, t0);
                mouse.BatteryPercent = 96;
                writer.RecordReading(mouse, t0.AddHours(1));
                mouse.BatteryPercent = 92;
                writer.RecordReading(mouse, t0.AddHours(2));

                // 12-hour overnight PC sleep (plus duplicate Resume event)
                writer.RecordSystemSuspend(t0.AddHours(2));
                writer.RecordSystemResume(t0.AddHours(14));
                writer.RecordSystemResume(t0.AddHours(14).AddMilliseconds(25));

                // Active session 2 (2h @ 4.0%/hr): mouse only lost 1% overnight -> 91% -> 87% -> 83%
                mouse.BatteryPercent = 91;
                writer.RecordReading(mouse, t0.AddHours(14));
                mouse.BatteryPercent = 87;
                writer.RecordReading(mouse, t0.AddHours(15));
                mouse.BatteryPercent = 83;
                writer.RecordReading(mouse, t0.AddHours(16));

                // Short 10-min sleep with unchanged % should still anchor a fresh post-wake sample
                writer.RecordSystemSuspend(t0.AddHours(16).AddMinutes(1));
                writer.RecordSystemResume(t0.AddHours(16).AddMinutes(11));
                writer.RecordReading(mouse, t0.AddHours(16).AddMinutes(11));

                writer.Flush();
            }

            using var reader = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath);
            DateTime nowUtc = t0.AddHours(16).AddMinutes(11);
            var gaps = reader.GetSleepGaps(nowUtc);
            Assert(gaps.Count == 2, $"Expected 2 persisted sleep gaps (12h + 10m; duplicate Resume ignored), got {gaps.Count}");
            Assert(gaps[0].SuspendUtc == t0.AddHours(2) && gaps[0].ResumeUtc == t0.AddHours(14),
                $"First sleep gap mismatch: {gaps[0]}");

            var samples = reader.GetSamples(mouse, BatteryHistoryRange.Hours24, nowUtc);
            Assert(samples.Count == 7, $"Expected 7 samples (incl. post-wake anchor after 10m sleep), got {samples.Count}");

            var insightsWithGaps = reader.GetInsights(mouse, nowUtc);
            var insightsWithoutGaps = BatteryHistoryService.ComputeInsights(samples, 83, isCurrentlyCharging: false, nowUtc, sleepGaps: null);

            Assert(insightsWithGaps.DrainPercentPerHour is > 3.7 and < 4.3,
                $"Expected sleep-gap-aware drain ~4.0%/hr, got {insightsWithGaps.DrainPercentPerHour:F3}%/hr");
            Assert(insightsWithoutGaps.DrainPercentPerHour is < 1.5,
                $"Control check expected distorted <1.5%/hr without sleep gaps, got {insightsWithoutGaps.DrainPercentPerHour:F3}%/hr");
            Assert(!string.IsNullOrWhiteSpace(insightsWithGaps.DischargeEtaText) && insightsWithGaps.DischargeEtaText.Contains("hrs left"),
                $"Expected ~21 hrs left ETA with sleep gaps, got '{insightsWithGaps.DischargeEtaText}'");

            return $"2xResume+25xWM_DEVICECHANGE->1 scan, 0 steady/suspend polls, unhooked OK, drain={insightsWithGaps.DrainPercentPerHour:F2}%/hr (vs {insightsWithoutGaps.DrainPercentPerHour:F2}%/hr raw), ETA='{insightsWithGaps.DischargeEtaText}'";
        }
        finally
        {
            try { if (File.Exists(tempHistoryPath)) File.Delete(tempHistoryPath); } catch { }
        }
    }

    private static string TestCustomDeviceAliases()
    {
        // 1. Verify alias normalization (trimming, whitespace collapse, blank clearing, max-length clamping, case-insensitive keys)
        Assert(AppSettings.NormalizeAlias(null) == null, "Null alias should normalize to null");
        Assert(AppSettings.NormalizeAlias("   \t\r\n  ") == null, "Whitespace-only alias should normalize to null");
        Assert(AppSettings.NormalizeAlias("  Desk\t\r\n  MX   Master  ") == "Desk MX Master",
            $"Unexpected whitespace normalization: '{AppSettings.NormalizeAlias("  Desk\t\r\n  MX   Master  ")}'");
        string overlyLong = new string('A', AppSettings.MaxDeviceAliasLength + 25);
        string? clamped = AppSettings.NormalizeAlias(overlyLong);
        Assert(clamped != null && clamped.Length == AppSettings.MaxDeviceAliasLength,
            $"Expected alias clamped to {AppSettings.MaxDeviceAliasLength} chars, got {clamped?.Length ?? 0}");

        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sab_aliases_settings_{Guid.NewGuid():N}.json");
        string tempHistoryPath = Path.Combine(Path.GetTempPath(), $"sab_aliases_history_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new SettingsService(tempSettingsPath);
            var companionBackend = new SimulatedCompanionBackend("Logi Options+");
            var companionSvc = new CompanionAlertService(companionBackend);

            // Round-trip case-insensitive key normalization check
            var seedSettings = AppSettings.CreateDefaults();
            seedSettings.CustomDeviceAliases["  LOGI_MX_MASTER_4  "] = "  Initial   Alias ";
            seedSettings.CustomDeviceAliases["empty_key"] = "   ";
            Assert(settingsSvc.Save(seedSettings), "Failed to save initial alias settings");
            var loadedSeed = settingsSvc.Load();
            Assert(loadedSeed.CustomDeviceAliases.Count == 1
                   && loadedSeed.GetDeviceAlias("logi_mx_master_4") == "Initial Alias",
                "Expected case-insensitive normalized alias round-trip with blank entry stripped");

            // Reset to clean settings before live UI workflow
            var cleanSettings = AppSettings.CreateDefaults();
            Assert(settingsSvc.Save(cleanSettings), "Failed to reset temp settings");

            var mx4 = new DeviceInfo
            {
                Id = "logi:bolt:mx4_alias_test",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 75,
                IsCharging = false,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4"
            };
            var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { mx4 } };
            var t0 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

            using (var historySvc = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath))
            using (var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true, historyService: historySvc))
            {
                var win = new MainWindow(
                    monitor,
                    autoStartMonitor: false,
                    createTrayIcon: false,
                    settingsService: settingsSvc,
                    companionAlertService: companionSvc)
                {
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };

                try
                {
                    win.Show();
                    monitor.RefreshNowAsync(t0).GetAwaiter().GetResult();
                    mx4.BatteryPercent = 70;
                    monitor.RefreshNowAsync(t0.AddHours(1)).GetAwaiter().GetResult();
                    PumpWpfLayout(win);

                    var liveDev = monitor.Devices[0];
                    string canonicalKeyBefore = DeviceMonitorService.CanonicalDeviceKey(liveDev);
                    Assert(canonicalKeyBefore == "logi_mx_master_4", $"Expected canonical key 'logi_mx_master_4', got '{canonicalKeyBefore}'");
                    Assert(!liveDev.HasCustomAlias && liveDev.DisplayName == "MX Master 4", "Device should start without custom alias");

                    // 2. Rename inline via DeviceDetailView (Dark + Light theme exercise while editing)
                    win.OpenDeviceDetail(liveDev);
                    PumpWpfLayout(win);
                    Assert(win.DetailView != null, "DetailView should be created");

                    win.DetailView!.BeginAliasEdit();
                    PumpWpfLayout(win);
                    Assert(win.DetailView.IsEditingAlias, "DetailView should enter inline edit mode");

                    // Verify switching Fluent Light & Dark while inline editor is open works cleanly
                    ThemeManager.SetPreference(AppThemePreference.Light);
                    PumpWpfLayout(win);
                    ThemeManager.SetPreference(AppThemePreference.Dark);
                    PumpWpfLayout(win);

                    win.DetailView.SaveAliasEdit("  Desk   MX Master \r\n");
                    PumpWpfLayout(win);

                    Assert(!win.DetailView.IsEditingAlias, "DetailView should exit inline edit mode after Save");
                    Assert(liveDev.HasCustomAlias
                           && liveDev.CustomAlias == "Desk MX Master"
                           && liveDev.DisplayName == "Desk MX Master"
                           && liveDev.Name == "MX Master 4"
                           && liveDev.HardwareName == "MX Master 4",
                        $"Unexpected alias/hardware state: Display='{liveDev.DisplayName}', Hardware='{liveDev.HardwareName}'");

                    // 3. Verify propagation across ALL UI surfaces:
                    // (a) DeviceDetailView title, breadcrumb, and subtle default-hardware subtitle
                    Assert(win.DetailView.DisplayedTitleText == "Desk MX Master"
                           && win.DetailView.BreadcrumbTitleText == "Desk MX Master"
                           && win.DetailView.IsAliasSubtitleVisible,
                        $"DetailView mismatch: title='{win.DetailView.DisplayedTitleText}', crumb='{win.DetailView.BreadcrumbTitleText}', subtitleVis={win.DetailView.IsAliasSubtitleVisible}");

                    // (b) Sidebar NavDeviceItemControl
                    var navItems = FindVisualChildren<NavDeviceItemControl>(win.NavDevicesListControl);
                    Assert(navItems.Count == 1 && navItems[0].DisplayedNameText == "Desk MX Master",
                        $"Sidebar nav item did not propagate alias: '{navItems.FirstOrDefault()?.DisplayedNameText}'");

                    // (c) Dashboard DeviceCardControl
                    win.NavigateBackToAllDevices();
                    PumpWpfLayout(win);
                    var cards = FindVisualChildren<DeviceCardControl>(win.DevicesListControl);
                    Assert(cards.Count == 1 && cards[0].DisplayedNameText == "Desk MX Master",
                        $"Dashboard card did not propagate alias: '{cards.FirstOrDefault()?.DisplayedNameText}'");

                    // (d) Quick-Glance TrayFlyoutWindow
                    var flyout = new TrayFlyoutWindow(
                        monitor.Devices,
                        onSelectDevice: _ => { },
                        onOpenDashboard: () => { },
                        onOpenSettings: () => { },
                        onRefresh: () => Task.CompletedTask)
                    {
                        Left = -20000,
                        Top = -20000
                    };
                    try
                    {
                        flyout.Show();
                        PumpWpfLayout(flyout);
                        var flyoutTexts = FindVisualChildren<System.Windows.Controls.TextBlock>(flyout).Select(t => t.Text).ToList();
                        Assert(flyoutTexts.Contains("Desk MX Master"),
                            $"TrayFlyoutWindow did not display custom alias; found texts: {string.Join(", ", flyoutTexts)}");
                    }
                    finally
                    {
                        flyout.Detach();
                        flyout.Close();
                    }

                    // (e) System Tray Tooltip
                    string trayTip = win.CurrentTrayTooltip;
                    Assert(trayTip.Contains("Desk MX Master: 70%", StringComparison.Ordinal),
                        $"Tray tooltip did not surface custom alias: '{trayTip}'");

                    // (f) Low-Battery & Full-Charge Notices
                    var gentleNotice = win.ShowSampleNotice(
                        new LowBatteryAlert(liveDev, 18, LowBatteryAlertSeverity.Gentle, t0.AddHours(1)),
                        playSound: false);
                    var fullNotice = win.ShowSampleNotice(
                        new LowBatteryAlert(liveDev, 100, LowBatteryAlertSeverity.FullCharge, t0.AddHours(1), ThresholdPercent: 100),
                        playSound: false);
                    try
                    {
                        Assert(gentleNotice != null && gentleNotice.DisplayedDeviceName == "Desk MX Master"
                               && gentleNotice.DeviceCanonicalKey == "logi_mx_master_4",
                            $"Gentle notice did not surface alias or preserve canonical key: '{gentleNotice?.DisplayedDeviceName}' / '{gentleNotice?.DeviceCanonicalKey}'");
                        Assert(fullNotice != null && fullNotice.DisplayedDeviceName == "Desk MX Master"
                               && fullNotice.DeviceCanonicalKey == "logi_mx_master_4",
                            $"Full-charge notice did not surface alias or preserve canonical key: '{fullNotice?.DisplayedDeviceName}' / '{fullNotice?.DeviceCanonicalKey}'");
                    }
                    finally
                    {
                        win.CloseAllNotices();
                    }

                    // 4. Verify alias survives subsequent hardware polls & underlying identity services NEVER break
                    mx4.BatteryPercent = 65;
                    monitor.RefreshNowAsync(t0.AddHours(2)).GetAwaiter().GetResult();
                    PumpWpfLayout(win);

                    Assert(liveDev.DisplayName == "Desk MX Master" && liveDev.HardwareName == "MX Master 4",
                        "Custom alias must persist across subsequent hardware polls");
                    Assert(DeviceMonitorService.CanonicalDeviceKey(liveDev) == "logi_mx_master_4",
                        "Canonical device key must remain anchored to hardware identity after rename");

                    string resolvedIcon = DeviceIconResolver.ResolveIconKey(liveDev.HardwareName, liveDev.Brand, liveDev.Category);
                    Assert(!resolvedIcon.StartsWith("generic", StringComparison.OrdinalIgnoreCase),
                        $"Icon resolution degraded after alias: '{resolvedIcon}'");

                    // Even if brand were empty, CompanionAlertService still detects Logi Options+ from HardwareName ("MX Master 4")
                    var brandlessAliasedProbe = new DeviceInfo
                    {
                        Id = liveDev.Id,
                        Name = liveDev.HardwareName,
                        CustomAlias = "Travel Pointer",
                        Brand = string.Empty,
                        Category = DeviceCategory.Mouse,
                        ConnectionType = ConnectionType.Bluetooth
                    };
                    var companionDetected = companionSvc.DetectForDevice(brandlessAliasedProbe);
                    Assert(companionDetected.Any(s => s.DisplayName == "Logi Options+"),
                        "CompanionAlertService failed to detect Logi Options+ on renamed device");

                    // BatteryHistoryService must keep recording into the exact same canonical history key (3 continuous samples)
                    var samples = historySvc.GetSamples(liveDev, BatteryHistoryRange.Hours24, t0.AddHours(2));
                    Assert(samples.Count == 3 && samples[0].Percent == 75 && samples[1].Percent == 70 && samples[2].Percent == 65,
                        $"Expected 3 continuous history samples across rename (75->70->65), got {samples.Count}");

                    // Confirm persisted in settings.json under canonical hardware key
                    var persisted = settingsSvc.Load();
                    Assert(persisted.GetDeviceAlias("logi_mx_master_4") == "Desk MX Master",
                        $"Expected persisted alias 'Desk MX Master' in settings.json, got '{persisted.GetDeviceAlias("logi_mx_master_4")}'");
                }
                finally
                {
                    win.CloseForTest();
                }
            }

            // 5. Fresh startup reload from settings.json + One-Click Reset + Preview Mode isolation
            using (var monitorReloaded = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true))
            {
                var winReloaded = new MainWindow(
                    monitorReloaded,
                    autoStartMonitor: false,
                    createTrayIcon: false,
                    settingsService: settingsSvc)
                {
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };

                try
                {
                    winReloaded.Show();
                    monitorReloaded.RefreshNowAsync(t0.AddHours(3)).GetAwaiter().GetResult();
                    PumpWpfLayout(winReloaded);

                    var reloadedDev = monitorReloaded.Devices[0];
                    Assert(reloadedDev.DisplayName == "Desk MX Master" && reloadedDev.HasCustomAlias,
                        $"Expected reloaded window to restore alias 'Desk MX Master', got '{reloadedDev.DisplayName}'");

                    // One-click Reset to default via DeviceDetailView
                    winReloaded.OpenDeviceDetail(reloadedDev);
                    PumpWpfLayout(winReloaded);
                    winReloaded.DetailView!.ResetAliasToDefault();
                    PumpWpfLayout(winReloaded);

                    Assert(!reloadedDev.HasCustomAlias
                           && reloadedDev.DisplayName == "MX Master 4"
                           && !winReloaded.DetailView.IsAliasSubtitleVisible
                           && winReloaded.DetailView.DisplayedTitleText == "MX Master 4",
                        $"One-click reset failed: Display='{reloadedDev.DisplayName}', HasAlias={reloadedDev.HasCustomAlias}");

                    Assert(winReloaded.CurrentTrayTooltip.Contains("MX4: 65%", StringComparison.Ordinal),
                        $"Tray tooltip did not revert to hardware short name after reset: '{winReloaded.CurrentTrayTooltip}'");

                    var afterReset = settingsSvc.Load();
                    Assert(afterReset.CustomDeviceAliases.Count == 0,
                        $"Expected empty CustomDeviceAliases after reset, found {afterReset.CustomDeviceAliases.Count}");

                    // Preview Mode rename must work live in-memory without writing preview keys to settings.json
                    winReloaded.SetPreviewMode(true);
                    PumpWpfLayout(winReloaded);
                    Assert(winReloaded.OpenDeviceDetailByIndex(0), "Failed to open Preview Mode device 0");
                    PumpWpfLayout(winReloaded);

                    winReloaded.DetailView!.BeginAliasEdit();
                    winReloaded.DetailView.SaveAliasEdit("Preview Desk Mouse");
                    PumpWpfLayout(winReloaded);

                    Assert(winReloaded.SelectedDevice != null
                           && winReloaded.SelectedDevice.DisplayName == "Preview Desk Mouse"
                           && winReloaded.SelectedDevice.HardwareName == "MX Master 4"
                           && winReloaded.DetailView.DisplayedTitleText == "Preview Desk Mouse",
                        "Preview Mode inline rename did not update in-memory preview device");

                    var afterPreview = settingsSvc.Load();
                    Assert(afterPreview.CustomDeviceAliases.Count == 0,
                        "Preview Mode rename must NOT persist preview keys into settings.json");
                }
                finally
                {
                    winReloaded.CloseForTest();
                }
            }

            return "Alias normalization/persistence OK, 6 UI surfaces propagated (Detail/Card/Nav/Flyout/Tooltip/Notices), icon/companion/history hardware keys preserved, reset & Preview isolation OK";
        }
        finally
        {
            ThemeManager.SetPreference(AppThemePreference.System);
            try { if (File.Exists(tempSettingsPath)) File.Delete(tempSettingsPath); } catch { }
            try { if (File.Exists(tempHistoryPath)) File.Delete(tempHistoryPath); } catch { }
        }
    }

    private static string TestRecentlyInactiveDevicesAndGuardrails()
    {
        var tNow = new DateTime(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);

        // 1. Verify human-readable "Last seen ..." formatting
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddSeconds(-20), tNow) == "Last seen just now",
            $"Unexpected just-now text: {BatteryHistoryService.FormatLastSeen(tNow.AddSeconds(-20), tNow)}");
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddMinutes(-12), tNow) == "Last seen 12 min ago",
            $"Unexpected minutes text: {BatteryHistoryService.FormatLastSeen(tNow.AddMinutes(-12), tNow)}");
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddHours(-1), tNow) == "Last seen 1 hr ago",
            $"Unexpected singular hr text: {BatteryHistoryService.FormatLastSeen(tNow.AddHours(-1), tNow)}");
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddHours(-3), tNow) == "Last seen 3 hrs ago",
            $"Unexpected plural hrs text: {BatteryHistoryService.FormatLastSeen(tNow.AddHours(-3), tNow)}");
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddDays(-1), tNow) == "Last seen 1 day ago",
            $"Unexpected singular day text: {BatteryHistoryService.FormatLastSeen(tNow.AddDays(-1), tNow)}");
        Assert(BatteryHistoryService.FormatLastSeen(tNow.AddDays(-2), tNow) == "Last seen 2 days ago",
            $"Unexpected plural days text: {BatteryHistoryService.FormatLastSeen(tNow.AddDays(-2), tNow)}");

        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sab_inactive_settings_{Guid.NewGuid():N}.json");
        string tempHistoryPath = Path.Combine(Path.GetTempPath(), $"sab_inactive_history_{Guid.NewGuid():N}.json");
        string tempIdentityPath = Path.Combine(Path.GetTempPath(), $"sab_inactive_ident_{Guid.NewGuid():N}.json");
        try
        {
            // 2. Verify AppSettings default (false) & JSON persistence round-trip
            var defaultSettings = AppSettings.CreateDefaults();
            Assert(!defaultSettings.ShowRecentlyInactiveDevices, "ShowRecentlyInactiveDevices must default to false");
            var settingsSvc = new SettingsService(tempSettingsPath);
            defaultSettings.DynamicTrayIconEnabled = true;
            defaultSettings.LowBatteryNoticesEnabled = true;
            defaultSettings.FullChargeNoticesEnabled = true;
            defaultSettings.GentleThresholdPercent = 20;
            defaultSettings.CriticalThresholdPercent = 10;
            defaultSettings.FullChargeTargetPercent = 100;

            // 3. Seed persisted BatteryHistoryService snapshots:
            //    - Recent multi-component AirPods Pro 3 (3 hrs ago, L 65% / R 70% / Case 40%, was charging -> must become IsCharging=false)
            //    - Recent 100% full keyboard (2 days ago, tests zero FullCharge alert trigger)
            //    - Ancient mouse (9 days ago -> outside 7-day window, must be excluded)
            var histAirPods = new DeviceInfo
            {
                Id = "bt:app3-hist",
                Name = "AirPods Pro 3",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Charging,
                BatteryPercent = 65,
                IsCharging = true,
                LeftBatteryPercent = 65,
                IsLeftCharging = true,
                RightBatteryPercent = 70,
                IsRightCharging = false,
                CaseBatteryPercent = 40,
                IsCaseCharging = true,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_pro_3",
                SortPriority = 20
            };
            // Cross-feature integration: attach a custom alias to the persisted inactive AirPods Pro 3
            defaultSettings.SetDeviceAlias(DeviceMonitorService.CanonicalDeviceKey(histAirPods), "Travel Pods");
            Assert(settingsSvc.Save(defaultSettings), "Failed to save initial settings");
            var loadedDefault = settingsSvc.Load();
            Assert(!loadedDefault.ShowRecentlyInactiveDevices, "Loaded default ShowRecentlyInactiveDevices should remain false");

            var histFullKb = new DeviceInfo
            {
                Id = "bt:kb-full-hist",
                Name = "Keychron Q11 Ultra",
                Brand = "Keychron",
                Category = DeviceCategory.Keyboard,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 100,
                IsCharging = false,
                ConnectionType = ConnectionType.KeychronUltraLink,
                ConnectionLabel = "Keychron Ultra-Link 8K",
                IconKey = "keychron_q11_ultra",
                SortPriority = 15
            };
            var histAncientMouse = new DeviceInfo
            {
                Id = "bt:ancient-mouse",
                Name = "Ancient Travel Mouse",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 15,
                IsCharging = false,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "mx_master_3",
                SortPriority = 30
            };

            using (var seedHistory = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath))
            {
                seedHistory.RecordReading(histAirPods, tNow.AddHours(-3));
                seedHistory.RecordReading(histFullKb, tNow.AddDays(-2));
                seedHistory.RecordReading(histAncientMouse, tNow.AddDays(-9));
                seedHistory.Flush();
            }

            // Reload history from disk to verify persisted snapshot round-trip
            using var historySvc = new BatteryHistoryService(persistToDisk: true, customFilePath: tempHistoryPath);
            var identityStore = new DeviceIdentityStore(tempIdentityPath);

            // 4. Live provider: 1 active device (75%) + 1 device that disconnects at 4% critical battery 12 min before tNow
            var activeMouse = new DeviceInfo
            {
                Id = "live:mx4",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 75,
                IsCharging = false,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4",
                SortPriority = 10
            };
            var sleepingCriticalMouse = new DeviceInfo
            {
                Id = "live:crit-sleep",
                Name = "DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 4,
                IsCharging = false,
                ConnectionType = ConnectionType.RazerHyperPolling,
                ConnectionLabel = "Razer HyperPolling Dongle",
                IconKey = "deathadder_v4_pro",
                SortPriority = 12
            };

            var provider = new SimulatedDeviceProvider
            {
                NextDevices = new List<DeviceInfo> { activeMouse, sleepingCriticalMouse }
            };

            using var monitor = new DeviceMonitorService(
                new[] { provider },
                activeToInactiveGracePeriod: TimeSpan.FromMinutes(2),
                hideInactiveDevices: true,
                historyService: historySvc,
                recentlyInactiveWindow: DeviceMonitorService.DefaultRecentlyInactiveWindow,
                identityStore: identityStore);

            var win = new MainWindow(
                monitor,
                autoStartMonitor: false,
                createTrayIcon: false,
                initialSettings: loadedDefault,
                settingsService: settingsSvc)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                // Poll 1 at tNow - 12 min: both activeMouse and sleepingCriticalMouse are connected
                monitor.RefreshNowAsync(tNow.AddMinutes(-12)).GetAwaiter().GetResult();
                // Poll 2 at tNow: sleepingCriticalMouse is now Inactive (past 2-min disconnect grace period)
                sleepingCriticalMouse.State = DeviceConnectionState.Inactive;
                sleepingCriticalMouse.BatteryPercent = null;
                monitor.RefreshNowAsync(tNow).GetAwaiter().GetResult();
                PumpWpfLayout(win);

                // Gate check A: Default OFF hides all inactive devices cleanly
                Assert(!win.IsShowInactiveToggleChecked, "Header Show Inactive toggle must be OFF by default");
                Assert(!win.IsRecentlyInactiveSectionVisible, "Recently Inactive section must be hidden when toggle is OFF");
                Assert(monitor.Devices.Count == 1 && monitor.Devices[0].Id == "live:mx4",
                    $"Expected only 1 active device when ShowRecentlyInactiveDevices=false, got {monitor.Devices.Count}");

                // Gate check B: Toggle ON via Dashboard header and verify render latency < 50ms + hydration
                var swToggle = Stopwatch.StartNew();
                win.SetShowRecentlyInactiveDevices(true);
                PumpWpfLayout(win);
                swToggle.Stop();
                double toggleLatencyMs = swToggle.Elapsed.TotalMilliseconds;

                Assert(toggleLatencyMs < MaxOpenAndScanBudgetMs,
                    $"Toggle Show Inactive latency {toggleLatencyMs:F2} ms exceeded budget {MaxOpenAndScanBudgetMs} ms");
                Assert(win.IsShowInactiveToggleChecked, "Header toggle should now be checked");
                Assert(win.IsRecentlyInactiveSectionVisible, "Recently Inactive section must be visible when toggle is ON");

                // Expected: 1 active + 3 recent inactive (DeathAdder 12m ago @ 4%, AirPods Pro 3 3h ago @ L65/R70/Case40, Keychron 2d ago @ 100%)
                // Ancient 9-day mouse must be excluded!
                Assert(monitor.Devices.Count == 4,
                    $"Expected 4 devices (1 active + 3 recent inactive; 9-day device excluded), got {monitor.Devices.Count}: " +
                    string.Join(", ", monitor.Devices.Select(d => $"{d.Name}({d.State},{d.LastSeenText})")));
                Assert(monitor.Devices[0].IsConnectedOrCharging && monitor.Devices[0].Id == "live:mx4",
                    "Active connected device must remain sorted first before inactive devices");

                var inactiveDevices = monitor.Devices.Skip(1).ToList();
                Assert(inactiveDevices.All(d => d.IsInactive && !d.IsCharging && !d.IsChargingState && !d.IsLowBattery && !d.IsCriticalBattery),
                    "Every hydrated inactive device must have State=Inactive, IsCharging=false, and suppressed low/critical flags");
                Assert(!monitor.Devices.Any(d => d.Name == "Ancient Travel Mouse"),
                    "Device last seen 9 days ago (> 7 day window) must not appear");

                var hydratedCritical = inactiveDevices[0];
                Assert(hydratedCritical.Name == "DeathAdder V4 Pro"
                       && hydratedCritical.BatteryPercent == 4
                       && hydratedCritical.LastSeenText == "Last seen 12 min ago"
                       && hydratedCritical.StateDisplayText == "Last seen 12 min ago",
                    $"Unexpected live-inactive hydration: {hydratedCritical.Name}, {hydratedCritical.BatteryPercent}%, '{hydratedCritical.LastSeenText}'");

                var hydratedAirPods = inactiveDevices[1];
                Assert(hydratedAirPods.Name == "AirPods Pro 3"
                       && hydratedAirPods.DisplayName == "Travel Pods"
                       && hydratedAirPods.BatteryPercent == 65
                       && hydratedAirPods.LeftBatteryPercent == 65
                       && hydratedAirPods.RightBatteryPercent == 70
                       && hydratedAirPods.CaseBatteryPercent == 40
                       && !hydratedAirPods.IsLeftCharging && !hydratedAirPods.IsRightCharging && !hydratedAirPods.IsCaseCharging
                       && hydratedAirPods.LastSeenText == "Last seen 3 hrs ago"
                       && hydratedAirPods.SubBatteryCompactSummary == "L 65% · R 70% · Case 40%",
                    $"Unexpected history multi-component hydration: {hydratedAirPods.Name} (display='{hydratedAirPods.DisplayName}'), pct={hydratedAirPods.BatteryPercent}, sub='{hydratedAirPods.SubBatteryCompactSummary}', seen='{hydratedAirPods.LastSeenText}'");

                var hydratedFullKb = inactiveDevices[2];
                Assert(hydratedFullKb.Name == "Keychron Q11 Ultra"
                       && hydratedFullKb.BatteryPercent == 100
                       && hydratedFullKb.LastSeenText == "Last seen 2 days ago",
                    $"Unexpected history 2-day hydration: {hydratedFullKb.Name}, {hydratedFullKb.BatteryPercent}%, '{hydratedFullKb.LastSeenText}'");

                // Gate check C: Strict Guardrails (Zero alerts, zero tray icon/tooltip impact, zero charging animations)
                var currentSettings = settingsSvc.Load();
                Assert(currentSettings.ShowRecentlyInactiveDevices, "Toggle ON must persist ShowRecentlyInactiveDevices=true to settings.json");

                var alertSvc = new LowBatteryAlertService();
                alertSvc.ApplySettings(currentSettings);
                var alerts = alertSvc.Evaluate(monitor.Devices, utcNow: tNow, suppressDueToFullscreenOrDnd: false);
                Assert(alerts.Count == 0,
                    $"Inactive devices (4% critical & 100% full) must NEVER trigger alerts, but emitted {alerts.Count}: " +
                    string.Join(", ", alerts.Select(a => $"{a.Device.Name}:{a.Severity}")));

                var trayState = TrayIconRenderer.ComputeState(monitor.Devices, currentSettings);
                Assert(trayState.DynamicEnabled
                       && trayState.Tier == TrayIconAlertTier.Normal
                       && trayState.FillBucket == 75
                       && !trayState.AnyCharging,
                    $"Dynamic tray icon must ignore 4% inactive device and reflect only 75% active device, got {trayState}");

                // Also verify 0 active + 3 inactive yields default tray state (never warning/critical)
                var inactiveOnlyTrayState = TrayIconRenderer.ComputeState(inactiveDevices, currentSettings);
                Assert(!inactiveOnlyTrayState.DynamicEnabled && inactiveOnlyTrayState.Tier == TrayIconAlertTier.Default,
                    $"Tray icon with only inactive devices must fall back to Default, got {inactiveOnlyTrayState}");

                string tooltip = win.BuildTrayTooltipText();
                Assert(tooltip == "MX4: 75%",
                    $"Tray tooltip must include only the active device and exclude inactive devices, got: '{tooltip}'");

                string inactiveOnlyTooltip = MainWindow.BuildTrayTooltipText(inactiveDevices);
                Assert(inactiveOnlyTooltip == "Show All Batteries",
                    $"Tray tooltip with only inactive devices must fall back to app title, got: '{inactiveOnlyTooltip}'");

                var inactiveCards = FindVisualChildren<DeviceCardControl>(win.InactiveDevicesListControl);
                Assert(inactiveCards.Count == 3, $"Expected 3 rendered inactive DeviceCardControls, got {inactiveCards.Count}");
                Assert(inactiveCards.All(c => !c.IsChargingAnimationActive && !c.CardSurfaceHasEffect),
                    "Inactive cards must never run charging pulse animations or GPU DropShadowEffects");

                // Gate check D: Bidirectional sync with SettingsView
                win.OpenSettings();
                PumpWpfLayout(win);
                Assert(win.SettingsPanelView != null && win.SettingsPanelView.IsShowRecentlyInactiveChecked,
                    "SettingsView toggle must mirror Dashboard toggle ON state");

                win.SettingsPanelView!.SetShowRecentlyInactiveToggle(false);
                PumpWpfLayout(win);
                win.NavigateBackToAllDevices();
                PumpWpfLayout(win);

                Assert(!win.IsShowInactiveToggleChecked, "Dashboard toggle must sync back to OFF when toggled in SettingsView");
                Assert(!win.IsRecentlyInactiveSectionVisible, "Recently Inactive section must hide immediately when toggled OFF");
                Assert(monitor.Devices.Count == 1, $"Expected 1 active device after toggling OFF, got {monitor.Devices.Count}");
                Assert(!settingsSvc.Load().ShowRecentlyInactiveDevices, "Toggle OFF from SettingsView must persist false to settings.json");

                // Gate check E: Preview Mode respects toggle ON/OFF cleanly
                win.SetPreviewMode(true);
                PumpWpfLayout(win);
                Assert(!win.IsRecentlyInactiveSectionVisible, "Preview Mode with Show Inactive OFF should hide inactive section");
                int previewActiveCards = FindVisualChildren<DeviceCardControl>(win.DevicesListControl).Count;
                Assert(previewActiveCards == 6, $"Expected 6 active preview cards, got {previewActiveCards}");

                win.SetShowRecentlyInactiveDevices(true);
                PumpWpfLayout(win);
                Assert(win.IsRecentlyInactiveSectionVisible, "Preview Mode with Show Inactive ON should show inactive section");
                int previewInactiveCards = FindVisualChildren<DeviceCardControl>(win.InactiveDevicesListControl).Count;
                Assert(previewInactiveCards == 2, $"Expected 2 muted inactive preview cards, got {previewInactiveCards}");

                return $"toggle-on={toggleLatencyMs:F1}ms (<50ms), hydrated=3/4 (9d excluded, L/R/Case + alias OK), alerts=0, tray=Normal/75% (0 inactive impact), settings-sync & preview OK";
            }
            finally
            {
                win.CloseForTest();
                DeviceInfo.ConfigureThresholds(AppSettings.DefaultGentleThresholdPercent, AppSettings.DefaultCriticalThresholdPercent);
            }
        }
        finally
        {
            try { if (File.Exists(tempSettingsPath)) File.Delete(tempSettingsPath); } catch { }
            try { if (File.Exists(tempHistoryPath)) File.Delete(tempHistoryPath); } catch { }
            try { if (File.Exists(tempIdentityPath)) File.Delete(tempIdentityPath); } catch { }
        }
    }

    private static string TestAdaptiveTaskbarAndFlyoutPositioning()
    {
        const double flyoutW = 360;
        const double flyoutH = 260;

        // 1. Muelle Top Bar (Shell_TrayWnd hidden, 32 DIP top WorkArea inset)
        var muelleScreen = new ScreenGeometry(
            MonitorBoundsDip: new Rect(0, 0, 3008, 1692),
            WorkAreaDip: new Rect(0, 32, 3008, 1660),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0,
            IsPrimary: true);

        var muelleEdgeClick = TaskbarEnvironmentService.ResolveEdge(
            muelleScreen,
            clickPointDip: new System.Windows.Point(2810, 16),
            isNativeTaskbarVisible: false,
            nativeTaskbarEdge: TaskbarEdge.Bottom,
            nativeTaskbarRectDip: new Rect(0, 1644, 3008, 48));
        Assert(muelleEdgeClick == TaskbarEdge.Top, $"Expected Top edge for Muelle click, got {muelleEdgeClick}");

        var muelleEdgeNoClick = TaskbarEnvironmentService.ResolveEdge(
            muelleScreen,
            clickPointDip: null,
            isNativeTaskbarVisible: false,
            nativeTaskbarEdge: TaskbarEdge.Bottom,
            nativeTaskbarRectDip: new Rect(0, 1644, 3008, 48));
        Assert(muelleEdgeNoClick == TaskbarEdge.Top, $"Expected Top edge for Muelle work-area inset, got {muelleEdgeNoClick}");

        var muelleEnv = new TaskbarEnvironmentSnapshot(TaskbarEdge.Top, muelleScreen, true, "Muelle", false, 32, null);
        var topPlacement = TaskbarEnvironmentService.ComputeFlyoutPlacement(muelleEnv, flyoutW, flyoutH, new System.Windows.Point(2810, 16));
        Assert(topPlacement.AnchorEdge == TaskbarEdge.Top
               && Math.Abs(topPlacement.Top - 32) < 0.5
               && topPlacement.Left >= 0 && topPlacement.Left + flyoutW <= 3008
               && topPlacement.SlideStartY < 0 && topPlacement.SlideStartX == 0,
            $"Unexpected Muelle Top flyout placement: {topPlacement}");

        // 1b. Regression: Muelle running with Shell_TrayWnd still reporting visible/Bottom (e.g., auto-hide or cloaked)
        // AND clicking the Below-Menu-Bar strip at Y=60 (outside topBand=44) must still resolve to TaskbarEdge.Top!
        var muelleCloakedEdge = TaskbarEnvironmentService.ResolveEdge(
            new ScreenGeometry(new Rect(0, 0, 3008, 1692), new Rect(0, 28, 3008, 1664), 2.0, 2.0, true),
            clickPointDip: new System.Windows.Point(2638, 60),
            isNativeTaskbarVisible: true,
            nativeTaskbarEdge: TaskbarEdge.Bottom,
            nativeTaskbarRectDip: new Rect(0, 1690, 3008, 2),
            isRestrictedTrayHost: true);
        Assert(muelleCloakedEdge == TaskbarEdge.Top,
            $"Expected Muelle below-bar strip click with auto-hidden bottom taskbar to resolve Top, got {muelleCloakedEdge}");

        // 2. Native Windows 11 Top Taskbar on secondary multi-monitor offset
        var secTopScreen = new ScreenGeometry(
            MonitorBoundsDip: new Rect(1920, 0, 1920, 1080),
            WorkAreaDip: new Rect(1920, 40, 1920, 1040),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25,
            IsPrimary: false);
        var secTopEdge = TaskbarEnvironmentService.ResolveEdge(
            secTopScreen,
            clickPointDip: new System.Windows.Point(3780, 18),
            isNativeTaskbarVisible: true,
            nativeTaskbarEdge: TaskbarEdge.Top,
            nativeTaskbarRectDip: new Rect(1920, 0, 1920, 40));
        Assert(secTopEdge == TaskbarEdge.Top, $"Expected secondary Top edge, got {secTopEdge}");
        var secTopPlace = TaskbarEnvironmentService.ComputeFlyoutPlacement(
            new TaskbarEnvironmentSnapshot(secTopEdge, secTopScreen, false, null, true, 40, null),
            flyoutW, flyoutH, new System.Windows.Point(3780, 18));
        Assert(secTopPlace.Left >= 1920 && secTopPlace.Left + flyoutW <= 3840 && Math.Abs(secTopPlace.Top - 40) < 0.5,
            $"Secondary Top flyout not clamped inside monitor bounds: {secTopPlace}");

        // 3. Left Taskbar
        var leftScreen = new ScreenGeometry(new Rect(0, 0, 1920, 1080), new Rect(64, 0, 1856, 1080), 1, 1, true);
        var leftEdge = TaskbarEnvironmentService.ResolveEdge(leftScreen, new System.Windows.Point(32, 980), true, TaskbarEdge.Left, new Rect(0, 0, 64, 1080));
        Assert(leftEdge == TaskbarEdge.Left, $"Expected Left edge, got {leftEdge}");
        var leftPlace = TaskbarEnvironmentService.ComputeFlyoutPlacement(
            new TaskbarEnvironmentSnapshot(leftEdge, leftScreen, false, null, true, 0, null),
            flyoutW, flyoutH, new System.Windows.Point(32, 980));
        Assert(leftPlace.AnchorEdge == TaskbarEdge.Left && Math.Abs(leftPlace.Left - 64) < 0.5 && leftPlace.SlideStartX < 0 && leftPlace.SlideStartY == 0,
            $"Unexpected Left flyout placement: {leftPlace}");

        // 4. Right Taskbar
        var rightScreen = new ScreenGeometry(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1856, 1080), 1, 1, true);
        var rightEdge = TaskbarEnvironmentService.ResolveEdge(rightScreen, new System.Windows.Point(1888, 960), true, TaskbarEdge.Right, new Rect(1856, 0, 64, 1080));
        Assert(rightEdge == TaskbarEdge.Right, $"Expected Right edge, got {rightEdge}");
        var rightPlace = TaskbarEnvironmentService.ComputeFlyoutPlacement(
            new TaskbarEnvironmentSnapshot(rightEdge, rightScreen, false, null, true, 0, null),
            flyoutW, flyoutH, new System.Windows.Point(1888, 960));
        Assert(rightPlace.AnchorEdge == TaskbarEdge.Right && Math.Abs(rightPlace.Left - (1856 - flyoutW)) < 0.5 && rightPlace.SlideStartX > 0 && rightPlace.SlideStartY == 0,
            $"Unexpected Right flyout placement: {rightPlace}");

        // 5. Bottom Taskbar (default)
        var bottomScreen = new ScreenGeometry(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1032), 1, 1, true);
        var bottomEdge = TaskbarEnvironmentService.ResolveEdge(bottomScreen, new System.Windows.Point(1840, 1056), true, TaskbarEdge.Bottom, new Rect(0, 1032, 1920, 48));
        Assert(bottomEdge == TaskbarEdge.Bottom, $"Expected Bottom edge, got {bottomEdge}");
        var bottomPlace = TaskbarEnvironmentService.ComputeFlyoutPlacement(
            new TaskbarEnvironmentSnapshot(bottomEdge, bottomScreen, false, null, true, 0, null),
            flyoutW, flyoutH, new System.Windows.Point(1840, 1056));
        Assert(bottomPlace.AnchorEdge == TaskbarEdge.Bottom && Math.Abs(bottomPlace.Top - (1032 - flyoutH)) < 0.5 && bottomPlace.SlideStartX > 0 && bottomPlace.SlideStartY == 0,
            $"Unexpected Bottom flyout placement: {bottomPlace}");

        // 6. Real TrayFlyoutWindow live positioning check on offscreen Muelle monitor + preferredEdge strip drop-down
        var offscreenTopScreen = new ScreenGeometry(new Rect(-20000, 0, 1920, 1080), new Rect(-20000, 32, 1920, 1048), 1, 1, true);
        TaskbarEdge simulatedEdge = TaskbarEdge.Top;
        var envSvc = new TaskbarEnvironmentService(_ => new TaskbarEnvironmentSnapshot(
            simulatedEdge, offscreenTopScreen, simulatedEdge == TaskbarEdge.Top, simulatedEdge == TaskbarEdge.Top ? "Muelle" : null, simulatedEdge != TaskbarEdge.Top, 32, null));
        var devices = new System.Collections.ObjectModel.ObservableCollection<DeviceInfo>(BuildSimulatedDevices(3, 1, 0));
        var flyout = new TrayFlyoutWindow(
            devices,
            onSelectDevice: _ => { },
            onOpenDashboard: () => { },
            onOpenSettings: () => { },
            onRefresh: () => Task.CompletedTask,
            taskbarEnvironment: envSvc)
        {
            ShowActivated = false
        };
        try
        {
            flyout.ShowNearTray(new System.Windows.Point(-18300, 16));
            PumpWpfLayout(flyout);
            Assert(flyout.ActiveAnchorEdge == TaskbarEdge.Top, $"Expected live flyout edge Top, got {flyout.ActiveAnchorEdge}");
            Assert(Math.Abs(flyout.Top - 32.0) < 0.5, $"Expected live flyout Top=32 below top bar, got {flyout.Top}");
            Assert(flyout.LastPlacement.SlideStartY < 0 && flyout.LastPlacement.SlideStartX == 0,
                $"Expected live flyout downward slide motion, got ({flyout.LastPlacement.SlideStartX}, {flyout.LastPlacement.SlideStartY})");
            flyout.HideFlyout(animate: false);

            // Clicking the Below-Menu-Bar strip (anchor Y=64) must drop the flyout neatly beneath it (Top=68)
            // with downward slide motion EVEN when the underlying OS taskbar edge is Bottom.
            simulatedEdge = TaskbarEdge.Bottom;
            flyout.ShowNearTray(new System.Windows.Point(-18500, 64), preferredEdge: TaskbarEdge.Top);
            PumpWpfLayout(flyout);
            Assert(flyout.ActiveAnchorEdge == TaskbarEdge.Top,
                $"Expected Below-Menu-Bar strip click to anchor Top even on Bottom taskbar, got {flyout.ActiveAnchorEdge}");
            Assert(Math.Abs(flyout.Top - 68.0) < 0.5,
                $"Expected flyout directly below strip at Top=68, got {flyout.Top}");
            Assert(flyout.LastPlacement.SlideStartY < 0 && flyout.LastPlacement.SlideStartX == 0,
                $"Expected downward slide from below-bar strip, got ({flyout.LastPlacement.SlideStartX}, {flyout.LastPlacement.SlideStartY})");
            flyout.HideFlyout(animate: false);

            // Subsequent tray click with preferredEdge=null restores normal Bottom taskbar anchoring
            flyout.ShowNearTray(new System.Windows.Point(-18140, 1060));
            PumpWpfLayout(flyout);
            Assert(flyout.ActiveAnchorEdge == TaskbarEdge.Bottom && flyout.LastPlacement.SlideStartX > 0,
                $"Expected tray click after strip click to restore Bottom edge, got {flyout.LastPlacement}");
            flyout.HideFlyout(animate: false);
        }
        finally
        {
            flyout.Detach();
            flyout.Close();
        }

        return "Top (Muelle + Win11 multi-mon), Left (-X), Right (+X), Bottom (+X) & live TrayFlyoutWindow drop-down verified";
    }

    private static string TestMonochromeIconAndRestrictedTrayGating()
    {
        // 1. Verify MonochromeCells pixel rendering is strictly monochromatic & adapts Light vs Dark
        static (int opaquePixels, double avgLuma, int maxChroma) InspectMonochromeBitmap(bool isLightBar)
        {
            using var bmp = TrayIconRenderer.RenderPreviewBitmap(
                TrayIconStyleKind.MonochromeCells, 100, TrayIconAlertTier.Default, anyCharging: false, isLightTaskbar: isLightBar);
            Assert(bmp.Width == 32 && bmp.Height == 32, "Expected 32x32 MonochromeCells bitmap");
            int count = 0;
            double lumaSum = 0;
            int maxChroma = 0;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.A < 180) continue;
                    count++;
                    int cMax = Math.Max(px.R, Math.Max(px.G, px.B));
                    int cMin = Math.Min(px.R, Math.Min(px.G, px.B));
                    maxChroma = Math.Max(maxChroma, cMax - cMin);
                    lumaSum += 0.2126 * px.R + 0.7152 * px.G + 0.0722 * px.B;
                }
            }
            return (count, count > 0 ? lumaSum / count : 0, maxChroma);
        }

        var darkStats = InspectMonochromeBitmap(isLightBar: false);
        var lightStats = InspectMonochromeBitmap(isLightBar: true);
        Assert(darkStats.opaquePixels >= 120 && darkStats.avgLuma > 235 && darkStats.maxChroma <= 12,
            $"Dark MonochromeCells icon failed contrast/monochrome check: px={darkStats.opaquePixels}, luma={darkStats.avgLuma:F1}, chroma={darkStats.maxChroma}");
        Assert(lightStats.opaquePixels >= 120 && lightStats.avgLuma < 45 && lightStats.maxChroma <= 12,
            $"Light MonochromeCells icon failed contrast/monochrome check: px={lightStats.opaquePixels}, luma={lightStats.avgLuma:F1}, chroma={lightStats.maxChroma}");

        // 2. Verify restricted-tray host detection rules
        var muelleScreen = new ScreenGeometry(new Rect(0, 0, 3008, 1692), new Rect(0, 32, 3008, 1660), 1, 1, true);
        var win11Screen = new ScreenGeometry(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1032), 1, 1, true);

        var (muelleRestricted, muelleName) = TaskbarEnvironmentService.DetectRestrictedTrayHost(
            new[] { "explorer", "muelle" }, isNativeTaskbarVisible: false, muelleScreen);
        Assert(muelleRestricted && muelleName == "Muelle", $"Expected Muelle detection, got ({muelleRestricted}, '{muelleName}')");

        var (fallbackRestricted, fallbackName) = TaskbarEnvironmentService.DetectRestrictedTrayHost(
            new[] { "explorer" }, isNativeTaskbarVisible: false, muelleScreen);
        Assert(fallbackRestricted && !string.IsNullOrWhiteSpace(fallbackName), "Expected structural top-bar restricted fallback");

        var (nativeRestricted, _) = TaskbarEnvironmentService.DetectRestrictedTrayHost(
            new[] { "explorer" }, isNativeTaskbarVisible: true, win11Screen);
        Assert(!nativeRestricted, "Native visible Windows taskbar must not be flagged as restricted");

        // 3. Verify ComputeState live dynamic support across all 4 styles on both Muelle and native Windows 11
        var devices = BuildSimulatedDevices(connectedCount: 3, chargingCount: 1, inactiveCount: 0);
        var monoSettings = new AppSettings { DynamicTrayIconEnabled = true, TrayIconStyle = AppSettings.TrayStyleMonochromeCells }.Normalize();
        var restrictedMonoDark = TrayIconRenderer.ComputeState(devices, monoSettings, isLightTaskbarOverride: false, isRestrictedTrayHost: true);
        var restrictedMonoLight = TrayIconRenderer.ComputeState(devices, monoSettings, isLightTaskbarOverride: true, isRestrictedTrayHost: true);
        Assert(restrictedMonoDark.Style == TrayIconStyleKind.MonochromeCells && restrictedMonoDark.DynamicEnabled && restrictedMonoDark.FillBucket.HasValue,
            $"Expected live dynamic MonochromeCells state in Muelle, got {restrictedMonoDark}");
        Assert(restrictedMonoLight.Style == TrayIconStyleKind.MonochromeCells && restrictedMonoLight.IsLightTaskbar && restrictedMonoLight != restrictedMonoDark,
            "MonochromeCells state must flip cleanly between Light and Dark taskbar modes");

        var retroSettings = new AppSettings { DynamicTrayIconEnabled = true, TrayIconStyle = AppSettings.TrayStyleRetroCells }.Normalize();
        var restrictedRetro = TrayIconRenderer.ComputeState(devices, retroSettings, isLightTaskbarOverride: false, isRestrictedTrayHost: true);
        Assert(restrictedRetro.Style == TrayIconStyleKind.RetroCells && restrictedRetro.DynamicEnabled,
            $"RetroCells must remain live in Muelle via IconSnapshot sync, got {restrictedRetro}");

        var classicSettings = new AppSettings { DynamicTrayIconEnabled = false, TrayIconStyle = AppSettings.TrayStyleClassicRainbow }.Normalize();
        var restrictedClassic = TrayIconRenderer.ComputeState(devices, classicSettings, isLightTaskbarOverride: false, isRestrictedTrayHost: true);
        Assert(restrictedClassic.Style == TrayIconStyleKind.ClassicRainbow && !restrictedClassic.DynamicEnabled,
            $"Static ClassicRainbow preference should remain honored in restricted mode, got {restrictedClassic}");

        // 3b. Verify PNG snapshot encoding (for Muelle NotifyIconSettings IconSnapshot sync) & executable path normalization
        byte[] darkMonoPng = TrayIconRenderer.RenderPngBytes(restrictedMonoDark);
        byte[] lightMonoPng = TrayIconRenderer.RenderPngBytes(restrictedMonoLight);
        byte[] retroPng = TrayIconRenderer.RenderPngBytes(restrictedRetro);
        byte[] classicPng = TrayIconRenderer.RenderPngBytes(restrictedClassic);
        static bool HasPngHeader(byte[] b) => b.Length > 32 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
        Assert(HasPngHeader(darkMonoPng) && HasPngHeader(lightMonoPng) && HasPngHeader(retroPng) && HasPngHeader(classicPng),
            "TrayIconRenderer.RenderPngBytes must emit valid PNG bytes for all styles");
        Assert(!darkMonoPng.AsSpan().SequenceEqual(lightMonoPng),
            "Dark and Light MonochromeCells PNG snapshots must differ");
        Assert(!darkMonoPng.AsSpan().SequenceEqual(classicPng) && !darkMonoPng.AsSpan().SequenceEqual(retroPng),
            "Distinct styles must emit distinct PNG snapshots");
        Assert(NotifyIconSnapshotSync.NormalizeExecutablePath(@"\\?\UNC\server\share\App\ShowAllBatteries.exe")
               == @"\\server\share\app\showallbatteries.exe",
            "NotifyIconSnapshotSync must normalize extended UNC paths");
        Assert(NotifyIconSnapshotSync.NormalizeExecutablePath(@"\\?\C:\Apps/ShowAllBatteries.exe")
               == @"c:\apps\showallbatteries.exe",
            "NotifyIconSnapshotSync must normalize extended local paths");

        // 4. Verify SettingsView shows all 4 styles enabled + Muelle live-sync info banner (hidden on Win11)
        var provider = new SimulatedDeviceProvider { NextDevices = devices };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);

        bool simulateRestricted = true;
        var envSvc = new TaskbarEnvironmentService(_ => simulateRestricted
            ? new TaskbarEnvironmentSnapshot(TaskbarEdge.Top, muelleScreen, true, "Muelle", false, 32, null)
            : new TaskbarEnvironmentSnapshot(TaskbarEdge.Bottom, win11Screen, false, null, true, 0, null));

        var win = new MainWindow(
            monitor,
            autoStartMonitor: false,
            createTrayIcon: false,
            initialSettings: monoSettings,
            taskbarEnvironment: envSvc)
        {
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        try
        {
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            win.OpenSettings();
            PumpWpfLayout(win);

            var sv = win.SettingsPanelView!;
            Assert(sv.IsRetroCellsEnabled && sv.IsFluentSpectrumEnabled && sv.IsMonochromeCellsEnabled && sv.IsClassicRainbowEnabled,
                "All 4 tray icon styles must be selectable in Muelle with live IconSnapshot sync");
            Assert(sv.IsMonochromeCellsSelected, "MonochromeCells should remain selected when configured");
            Assert(sv.IsRestrictedTrayNoticeVisible && sv.RestrictedTrayNoticeMessage.Contains("Muelle", StringComparison.OrdinalIgnoreCase),
                $"Expected Muelle live-sync info banner, got vis={sv.IsRestrictedTrayNoticeVisible}, msg='{sv.RestrictedTrayNoticeMessage}'");

            // Switch to standard Windows 11 taskbar -> all 4 styles enabled and Muelle info banner hidden
            simulateRestricted = false;
            win.NavigateBackToAllDevices();
            win.OpenSettings();
            PumpWpfLayout(win);
            Assert(sv.IsRetroCellsEnabled && sv.IsFluentSpectrumEnabled && sv.IsMonochromeCellsEnabled && sv.IsClassicRainbowEnabled,
                "All 4 tray icon styles must be enabled on standard Windows 11 taskbar");
            Assert(!sv.IsRestrictedTrayNoticeVisible, "Muelle info banner must hide on standard Windows 11 taskbar");

            return $"MonochromeCells dark(luma={darkStats.avgLuma:F0})/light(luma={lightStats.avgLuma:F0}, chroma<={Math.Max(darkStats.maxChroma, lightStats.maxChroma)}), live 4-style Muelle PNG sync & Settings info banner OK";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private static string TestInlineBatteryStripLatencyAndGpuHygiene()
    {
        var offscreenMuelleScreen = new ScreenGeometry(
            MonitorBoundsDip: new Rect(-20000, 0, 1920, 1080),
            WorkAreaDip: new Rect(-20000, 32, 1920, 1048),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0,
            IsPrimary: true);

        bool simFullscreen = false;
        var envSvc = new TaskbarEnvironmentService(_ => new TaskbarEnvironmentSnapshot(
            TaskbarEdge.Top, offscreenMuelleScreen, true, "Muelle", false, 32, null, PromotedTrayIconCount: 3));
        var notifSvc = new UserNotificationStateService(
            suppressOverride: () => false,
            fullscreenOverride: () => simFullscreen);

        var devices = BuildSimulatedDevices(connectedCount: 6, chargingCount: 2, inactiveCount: 2);
        devices[2].BatteryPercent = 18; // Low
        devices[3].BatteryPercent = 7;  // Critical
        devices[4].LeftBatteryPercent = 90;
        devices[4].RightBatteryPercent = 85;
        devices[4].CaseBatteryPercent = 70;

        var provider = new SimulatedDeviceProvider { NextDevices = devices };
        using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: false);

        var settings = AppSettings.CreateDefaults();
        settings.InlineBatteryStripEnabled = true;
        settings.InlineStripPlacement = AppSettings.StripPlacementInsideMenuBar;
        settings.InlineStripAutoHideInFullscreen = true;

        var win = new MainWindow(
            monitor,
            autoStartMonitor: false,
            createTrayIcon: false,
            initialSettings: settings,
            notificationStateService: notifSvc,
            taskbarEnvironment: envSvc)
        {
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false
        };

        try
        {
            var swRender = Stopwatch.StartNew();
            win.Show();
            monitor.RefreshNowAsync().GetAwaiter().GetResult();
            PumpWpfLayout(win);
            Assert(win.InlineStrip != null, "InlineBatteryStripWindow should be instantiated when enabled");
            PumpWpfLayout(win.InlineStrip!);
            swRender.Stop();

            var strip = win.InlineStrip!;
            Assert(strip.RenderedDeviceCount == 6, $"Expected 6 active devices in strip (2 inactive excluded), got {strip.RenderedDeviceCount}");
            Assert(!strip.IsInsideMenuBar, "Expected strip docked cleanly below the 32 DIP top menu bar (zero Muelle overlap)");
            Assert(Math.Abs(strip.Top - 38.0) < 0.5, $"Expected strip docked cleanly below 32px bar at Top=38, got Top={strip.Top}");
            Assert(strip.Left >= offscreenMuelleScreen.WorkAreaDip.Left + 8
                   && strip.Left + strip.ActualWidth <= offscreenMuelleScreen.WorkAreaDip.Right - 8,
                $"Strip Left={strip.Left}, Width={strip.ActualWidth} out of work-area bounds");

            // Measure 5 consecutive live battery-tick strip updates (< 50 ms average)
            double totalTickMs = 0;
            double totalPollMs = 0;
            double totalPumpMs = 0;
            for (int iter = 0; iter < 5; iter++)
            {
                devices[0].BatteryPercent = Math.Max(15, (devices[0].BatteryPercent ?? 80) - 1);
                var swTick = Stopwatch.StartNew();
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                double pollEnd = swTick.Elapsed.TotalMilliseconds;
                PumpWpfLayout(strip);
                swTick.Stop();
                totalPollMs += pollEnd;
                totalPumpMs += swTick.Elapsed.TotalMilliseconds - pollEnd;
                totalTickMs += swTick.Elapsed.TotalMilliseconds;
            }
            double avgTickMs = totalTickMs / 5.0;
            Assert(avgTickMs < MaxOpenAndScanBudgetMs,
                $"Inline strip average update latency was {avgTickMs:F2} ms (poll={totalPollMs / 5.0:F2}ms, pump={totalPumpMs / 5.0:F2}ms, budget < {MaxOpenAndScanBudgetMs} ms)");

            // Gate 5 GPU hygiene: zero DropShadowEffects or perpetual animations inside the strip
            var borders = FindVisualChildren<System.Windows.Controls.Border>(strip);
            Assert(borders.All(b => b.Effect == null), "Inline strip must use zero GPU DropShadowEffects");

            // Placement clamping check (BelowMenuBar + extreme persisted offset)
            var belowPlacement = TaskbarEnvironmentService.ComputeInlineStripPlacement(
                envSvc.GetCurrentEnvironment(),
                AppSettings.StripPlacementBelowMenuBar,
                stripWidth: 220,
                stripHeight: 24,
                persistedRightOffsetDip: 99999);
            Assert(!belowPlacement.IsInsideMenuBar && Math.Abs(belowPlacement.Top - 38.0) < 0.5
                   && Math.Abs(belowPlacement.Left - (offscreenMuelleScreen.WorkAreaDip.Left + 8.0)) < 0.5,
                $"BelowMenuBar placement/clamping mismatch: {belowPlacement}");

            // Fullscreen auto-hide & clean restore
            simFullscreen = true;
            strip.EvaluateFullscreenVisibility();
            Assert(strip.IsHiddenByFullscreen && !strip.IsVisible, "Inline strip must auto-hide when fullscreen is active");

            simFullscreen = false;
            strip.EvaluateFullscreenVisibility();
            Assert(!strip.IsHiddenByFullscreen && strip.IsVisible, "Inline strip must restore once fullscreen ends");

            // Disabling setting disposes/clears strip lazily
            var disabled = win.CurrentSettings.Clone();
            disabled.InlineBatteryStripEnabled = false;
            win.ApplySettings(disabled, persist: false);
            Assert(win.InlineStrip == null, "Inline strip should close and release resources when toggled off");

            return $"initial={swRender.Elapsed.TotalMilliseconds:F1}ms, tick-avg={avgTickMs:F2}ms (<50ms), 6/8 active shown, Top=38px below bar (0 overlap), 0 effects, fullscreen auto-hide OK";
        }
        finally
        {
            win.CloseForTest();
        }
    }

    private sealed class FakeKeychronTransport : KeychronHidProvider.IKeychronHidTransport
    {
        public List<HidDeviceDescriptor> Devices { get; set; } = new();
        public List<KeychronHidProvider.PairedSlotInfo> PairedSlots { get; set; } = new();
        public Dictionary<ushort, (bool supported, int? pct, bool charging)> RawHid0xA4ByPid { get; } = new();
        public (int? pct, bool charging) MouseBatteryResponse { get; set; } = (82, false);

        public int Ffc1SlotQueries { get; private set; }
        public int Ffc1MouseQueries { get; private set; }
        public int RawHid0xA4Queries { get; private set; }
        public int RawHidFallbackQueries { get; private set; }
        public int RawHidFallbackWith0xA4 { get; private set; }

        public void ResetCounts()
        {
            Ffc1SlotQueries = 0;
            Ffc1MouseQueries = 0;
            RawHid0xA4Queries = 0;
            RawHidFallbackQueries = 0;
            RawHidFallbackWith0xA4 = 0;
        }

        public List<HidDeviceDescriptor> EnumerateKeychronDevices() => Devices;

        public List<KeychronHidProvider.PairedSlotInfo> QueryUltraLinkPairedSlots(HidDeviceDescriptor ffc1)
        {
            Ffc1SlotQueries++;
            return PairedSlots;
        }

        public (int? percent, bool isCharging) QueryMouseBatteryOverFfc1(HidDeviceDescriptor ffc1)
        {
            Ffc1MouseQueries++;
            return MouseBatteryResponse;
        }

        public (bool supported, int? percent, bool isCharging) TryQueryRawHidBattery0xA4(HidDeviceDescriptor rawHid)
        {
            RawHid0xA4Queries++;
            if (RawHid0xA4ByPid.TryGetValue(rawHid.ProductId, out var cfg))
                return cfg;
            return (false, null, false);
        }

        public (bool online, bool batterySupported, int? percent, bool isCharging) QueryRawHidLinkFallback(HidDeviceDescriptor rawHid, bool queryBattery0xA4)
        {
            RawHidFallbackQueries++;
            if (queryBattery0xA4) RawHidFallbackWith0xA4++;
            if (queryBattery0xA4 && RawHid0xA4ByPid.TryGetValue(rawHid.ProductId, out var cfg) && cfg.supported)
                return (true, true, cfg.pct, cfg.charging);
            return (true, false, null, false);
        }
    }

    private static string TestKeychronHidGuardrails()
    {
        DateTime simNow = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);
        var transport = new FakeKeychronTransport();
        using var provider = new KeychronHidProvider(transport, () => simNow);

        // 1. Ultra-Link 8K (0xD028) + paired Q11 Ultra 8K (0x12B0): 20 consecutive 5s polls (100s)
        //    Must NEVER touch 0xFF60 (0 writes) and must rate-limit 0xFFC1 slot polling to >= 15s intervals.
        transport.Devices = new List<HidDeviceDescriptor>
        {
            new(@"\\?\hid#vid_3434&pid_d028&mi_04", 0x3434, 0xD028, 0x0016, 0xFFC1, 0x0001, 64, 64, 0, "Keychron", "Keychron Ultra-Link 8K"),
            new(@"\\?\hid#vid_3434&pid_d028&mi_02", 0x3434, 0xD028, 0x0016, 0xFF60, 0x0061, 33, 33, 0, "Keychron", "Keychron Ultra-Link 8K"),
        };
        transport.PairedSlots = new List<KeychronHidProvider.PairedSlotInfo>
        {
            new(0x3434, 0x12B0, true)
        };

        for (int i = 0; i < 20; i++)
        {
            var devs = provider.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].Name == "Keychron Q11 Ultra 8K" && devs[0].State == DeviceConnectionState.Connected,
                $"Ultra-Link poll {i} returned unexpected Q11 state");
            simNow = simNow.AddSeconds(5);
        }
        int q11DongleFfc1 = transport.Ffc1SlotQueries;
        Assert(transport.RawHid0xA4Queries == 0, $"Q11 Ultra 8K (0x12B0) must make 0 Raw HID 0xFF60 writes, made {transport.RawHid0xA4Queries}");
        Assert(q11DongleFfc1 <= 7, $"0xFFC1 slot queries must be rate-limited (<=7 over 100s), got {q11DongleFfc1}");

        // 2. Regression check for the paired-slot cache-eviction bug:
        //    Unknown keyboard PID (0x12FF) paired behind 0xD028 where 0xA4 is unsupported.
        //    Over 20 polls, 0xFF60 (0xA4) must be probed AT MOST ONCE (not re-probed after activeUsbPids eviction!).
        transport.ResetCounts();
        transport.PairedSlots = new List<KeychronHidProvider.PairedSlotInfo>
        {
            new(0x3434, 0x12FF, true)
        };
        simNow = simNow.AddSeconds(20);
        for (int i = 0; i < 20; i++)
        {
            var devs = provider.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].State == DeviceConnectionState.Connected,
                $"Unknown paired slot poll {i} failed");
            simNow = simNow.AddSeconds(5);
        }
        Assert(transport.RawHid0xA4Queries == 1,
            $"Unsupported paired-slot 0xA4 cache was evicted! Expected 1 probe over 20 polls, got {transport.RawHid0xA4Queries}");

        // 3. Wired Q11 Ultra 8K L (0x12B0) + Wired Knob R (0x12B1): 20 polls
        //    Must make ZERO 0xFF60 writes on both halves, report 0x12B0 as Connected USB-C Wired, and ignore 0x12B1.
        transport.ResetCounts();
        transport.Devices = new List<HidDeviceDescriptor>
        {
            new(@"\\?\hid#vid_3434&pid_12b0&mi_01", 0x3434, 0x12B0, 0x0100, 0xFF60, 0x0061, 33, 33, 0, "Keychron", "Keychron Q11 Ultra 8K L"),
            new(@"\\?\hid#vid_3434&pid_12b1&mi_01", 0x3434, 0x12B1, 0x0100, 0xFF60, 0x0061, 33, 33, 0, "Keychron", "Keychron Q11 Ultra 8K R"),
        };
        transport.PairedSlots = new();
        for (int i = 0; i < 20; i++)
        {
            var devs = provider.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].Name == "Keychron Q11 Ultra 8K"
                   && devs[0].ConnectionType == ConnectionType.UsbWired
                   && devs[0].State == DeviceConnectionState.Connected,
                $"Wired Q11 poll {i} returned unexpected devices ({devs.Count})");
            simNow = simNow.AddSeconds(5);
        }
        Assert(transport.RawHid0xA4Queries == 0 && transport.RawHidFallbackQueries == 0,
            $"Wired Q11 Ultra must make 0 Raw HID 0xFF60 writes, made 0xA4={transport.RawHid0xA4Queries}, fallback={transport.RawHidFallbackQueries}");

        // 4. Wired unknown Keychron board (0x12FE) that DOES support 0xA4: 20 x 5s polls (100s)
        //    Must throttle discharging 0xA4 battery queries to 1 over 100s (3 min cooldown) while reporting 77% on all 20 polls.
        transport.ResetCounts();
        transport.RawHid0xA4ByPid[0x12FE] = (true, 77, false);
        transport.Devices = new List<HidDeviceDescriptor>
        {
            new(@"\\?\hid#vid_3434&pid_12fe&mi_01", 0x3434, 0x12FE, 0x0100, 0xFF60, 0x0061, 33, 33, 0, "Keychron", "Keychron Q6 Max"),
        };
        for (int i = 0; i < 20; i++)
        {
            var devs = provider.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].BatteryPercent == 77, $"Supported wired 0xA4 poll {i} lost cached battery %");
            simNow = simNow.AddSeconds(5);
        }
        int supportedWiredQueries = transport.RawHid0xA4Queries;
        Assert(supportedWiredQueries == 1, $"Supported wired discharging 0xA4 must be throttled to 1 in 100s (3m cooldown), got {supportedWiredQueries}");

        // 5. Wired unknown Keychron board (0x12FD) where 0xA4 is unsupported: 20 polls -> at most 1 probe total.
        transport.ResetCounts();
        transport.Devices = new List<HidDeviceDescriptor>
        {
            new(@"\\?\hid#vid_3434&pid_12fd&mi_01", 0x3434, 0x12FD, 0x0100, 0xFF60, 0x0061, 33, 33, 0, "Keychron", "Keychron Q99 Ultra"),
        };
        for (int i = 0; i < 20; i++)
        {
            var devs = provider.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].State == DeviceConnectionState.Connected, $"Unsupported wired poll {i} failed");
            simNow = simNow.AddSeconds(5);
        }
        Assert(transport.RawHid0xA4Queries == 1, $"Unsupported wired 0xA4 must probe once over 20 polls, got {transport.RawHid0xA4Queries}");

        var kcSnap = provider.GetIoTelemetrySnapshot();
        Assert(kcSnap.CooldownSkips > 0 && kcSnap.NegativeCacheSkips > 0,
            $"Expected non-zero Keychron telemetry skips, got {kcSnap.FormatDiagnosticLine()}");

        return $"Q11 dongle: 0xFF60=0 & 0xFFC1={q11DongleFfc1}/20 polls; paired unsupported=1/20; wired Q11 L+R: 0xFF60=0; wired supported 0xA4={supportedWiredQueries}/20";
    }

    private sealed class FakeRazerTransport : RazerHidProvider.IRazerHidTransport
    {
        public List<HidDeviceDescriptor> Devices { get; set; } = new();
        public RazerHidProvider.RazerPowerProbeResult NextResult { get; set; } =
            new(TelemetryProbeOutcome.Success, true, 82, false, 0x1F, 2);
        public int QueryCalls { get; private set; }
        public void Reset() => QueryCalls = 0;

        public List<HidDeviceDescriptor> EnumerateRazerDevices() => Devices;

        public RazerHidProvider.RazerPowerProbeResult QueryPower(
            string devicePath, ushort pid, byte preferredTx, byte? cachedTx, bool isWired, int? lastKnownBatteryPercent)
        {
            QueryCalls++;
            return NextResult;
        }
    }

    private sealed class FakeLogitechTransport : LogitechHidppProvider.ILogitechTestTransport
    {
        public List<HidDeviceDescriptor> Devices { get; set; } = new();
        public Dictionary<byte, LogitechHidppProvider.ReceiverPairingInfo> PairingsBySlot { get; } = new();
        public Dictionary<byte, LogitechHidppProvider.SlotRfProbeResult> SlotProbeBySlot { get; } = new();
        public int PairingReads { get; private set; }
        public int SlotRfProbes { get; private set; }
        public int EmptySlotRfProbes { get; private set; }
        public void Reset() { PairingReads = 0; SlotRfProbes = 0; EmptySlotRfProbes = 0; }

        public List<HidDeviceDescriptor> EnumerateLogitechDevices() => Devices;

        public LogitechHidppProvider.ReceiverPairingInfo? ReadReceiverPairing(HidDeviceDescriptor iface, byte slot, ConnectionType connType)
        {
            PairingReads++;
            return PairingsBySlot.TryGetValue(slot, out var info)
                ? info
                : new LogitechHidppProvider.ReceiverPairingInfo(null, null, null, null, IsSlotOccupied: false);
        }

        public LogitechHidppProvider.SlotRfProbeResult ProbeSlotRf(HidDeviceDescriptor iface, byte slot, LogitechHidppProvider.CachedSlotDevice? cached)
        {
            SlotRfProbes++;
            if (!PairingsBySlot.TryGetValue(slot, out var info) || !info.IsSlotOccupied)
                EmptySlotRfProbes++;
            return SlotProbeBySlot.TryGetValue(slot, out var res)
                ? res
                : new LogitechHidppProvider.SlotRfProbeResult(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, false, false, 1);
        }

        public LogitechHidppProvider.SlotRfProbeResult ProbeDirectRf(HidDeviceDescriptor iface, LogitechHidppProvider.CachedDirectDevice? cached) =>
            new(TelemetryProbeOutcome.Success, true, 90, true, false, 1);
    }

    private sealed class FakeBleGattTransport : BluetoothBatteryProvider.IBluetoothGattTransport
    {
        public Dictionary<string, BluetoothBatteryProvider.GattBatteryTelemetry> ResponsesById { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ReadCalls { get; private set; }
        public void Reset() => ReadCalls = 0;

        public Task<BluetoothBatteryProvider.GattBatteryTelemetry> ReadGattBatteryTelemetryAsync(string deviceId, bool readBatteryLevel, bool readHealth)
        {
            ReadCalls++;
            return Task.FromResult(ResponsesById.TryGetValue(deviceId, out var resp)
                ? resp
                : new BluetoothBatteryProvider.GattBatteryTelemetry(TelemetryProbeOutcome.CapabilityUnsupported, null, null, null, null));
        }
    }

    private static string TestAllProviderPrinciple0IoBudgets()
    {
        DateTime simNow = new(2026, 12, 13, 22, 0, 0, DateTimeKind.Utc);

        // --- 1. RazerHidProvider: discharging 3m cadence, charging 60s cadence, bounded contention & sleep recovery ---
        var razerTransport = new FakeRazerTransport
        {
            Devices = new List<HidDeviceDescriptor>
            {
                new(@"\\?\hid#vid_1532&pid_00bf", 0x1532, 0x00BF, 0x0100, 0xFF00, 0x0001, 0, 0, 91, "Razer", "Razer DeathAdder V4 Pro")
            }
        };
        using var razer = new RazerHidProvider(razerTransport, () => simNow);

        // Discharging over 20 x 5s polls (100s) -> exactly 1 active query, 82% served across all 20 polls
        for (int i = 0; i < 20; i++)
        {
            var devs = razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].BatteryPercent == 82 && devs[0].State == DeviceConnectionState.Connected,
                $"Razer discharging poll {i} lost cached state");
            simNow = simNow.AddSeconds(5);
        }
        Assert(razerTransport.QueryCalls == 1, $"Razer discharging must query 1x in 100s (3m cooldown), got {razerTransport.QueryCalls}");

        // Charging over 20 x 5s polls (100s) after cooldown expires -> 2 active queries (t=0s and t=60s)
        simNow = simNow.AddSeconds(100);
        razerTransport.Reset();
        razerTransport.NextResult = new(TelemetryProbeOutcome.Success, true, 64, true, 0x1F, 2);
        for (int i = 0; i < 20; i++)
        {
            var devs = razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].State == DeviceConnectionState.Charging && devs[0].BatteryPercent == 64,
                $"Razer charging poll {i} failed");
            simNow = simNow.AddSeconds(5);
        }
        int razerChargingQueries = razerTransport.QueryCalls;
        Assert(razerChargingQueries == 2, $"Razer charging must query 2x in 100s (60s cadence), got {razerChargingQueries}");

        // Contention yield & bounded recovery (15s -> 30s -> recovers cleanly!)
        simNow = simNow.AddSeconds(65);
        razerTransport.Reset();
        razerTransport.NextResult = new(TelemetryProbeOutcome.BusyContention, false, null, null, 0x1F, 1);
        var contDev = razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert(contDev.Count == 1 && contDev[0].BatteryPercent == 64, "Razer contention must preserve prior cached reading");
        simNow = simNow.AddSeconds(10); // < 15s contention backoff -> skipped!
        razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert(razerTransport.QueryCalls == 1, $"Razer contention must yield for 15s, got {razerTransport.QueryCalls} calls");
        simNow = simNow.AddSeconds(6); // >= 15s -> retries and recovers!
        razerTransport.NextResult = new(TelemetryProbeOutcome.Success, true, 68, false, 0x1F, 2);
        var recovered = razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert(razerTransport.QueryCalls == 2 && recovered[0].BatteryPercent == 68, "Razer did not recover after bounded 15s contention backoff");

        // Asleep mouse bounded backoff (60s -> 120s -> 240s -> 300s cap) over 10 minutes + wake reset!
        simNow = simNow.AddSeconds(190);
        razerTransport.Reset();
        razerTransport.NextResult = new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, null, 0x1F, 1);
        for (int i = 0; i < 120; i++) // 10 minutes at 5s intervals
        {
            razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            simNow = simNow.AddSeconds(5);
        }
        int razerSleepProbes10m = razerTransport.QueryCalls;
        Assert(razerSleepProbes10m is >= 3 and <= 5,
            $"Razer asleep mouse over 10m should back off to 3-5 probes (60->120->240->300s cap, never stuck), got {razerSleepProbes10m}");

        // Instant recovery on OS wake / hot-plug (honoring 10s anti-spam floor)
        simNow = simNow.AddSeconds(15);
        razer.NotifyWakeOrHotPlug(simNow);
        razerTransport.NextResult = new(TelemetryProbeOutcome.Success, true, 67, false, 0x1F, 2);
        var wakeDevs = razer.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert(wakeDevs[0].State == DeviceConnectionState.Connected && wakeDevs[0].BatteryPercent == 67,
            "Razer failed to recover immediately after NotifyWakeOrHotPlug");

        // --- 2. LogitechHidppProvider: zero empty-slot RF pings, 3m discharging cooldown, bounded sleep backoff ---
        var logiTransport = new FakeLogitechTransport
        {
            Devices = new List<HidDeviceDescriptor>
            {
                new(@"\\?\hid#vid_046d&pid_c548&mi_02", 0x046D, 0xC548, 0x0100, 0xFF00, 0x0002, 20, 20, 0, "Logitech", "USB Receiver")
            }
        };
        logiTransport.PairingsBySlot[1] = new("MX Master 4", DeviceCategory.Mouse, "SIG001", 0xB034, IsSlotOccupied: true);
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.Success, true, 86, false, false, 1);

        using var logi = new LogitechHidppProvider(logiTransport, () => simNow);
        for (int i = 0; i < 20; i++)
        {
            var devs = logi.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert(devs.Count == 1 && devs[0].Name == "MX Master 4" && devs[0].BatteryPercent == 86,
                $"Logitech poll {i} lost cached state");
            simNow = simNow.AddSeconds(5);
        }
        Assert(logiTransport.EmptySlotRfProbes == 0, $"Logitech must make 0 RF probes on empty slots, made {logiTransport.EmptySlotRfProbes}");
        Assert(logiTransport.SlotRfProbes == 1, $"Logitech discharging mouse must make 1 RF probe in 100s, made {logiTransport.SlotRfProbes}");

        // Asleep Logitech mouse over 10 minutes -> bounded backoff (3-5 probes, not 240 double-pings)
        simNow = simNow.AddSeconds(190);
        logiTransport.Reset();
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, false, false, 1);
        for (int i = 0; i < 120; i++)
        {
            logi.PollDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            simNow = simNow.AddSeconds(5);
        }
        int logiSleepProbes10m = logiTransport.SlotRfProbes;
        Assert(logiSleepProbes10m is >= 3 and <= 5,
            $"Logitech asleep mouse over 10m should back off to 3-5 probes, got {logiSleepProbes10m}");

        // --- 3. BluetoothBatteryProvider: GATT 0x180F negative cache & 3m cooldown ---
        var bleTransport = new FakeBleGattTransport();
        bleTransport.ResponsesById["ble_no_bas"] = new(TelemetryProbeOutcome.CapabilityUnsupported, null, null, null, null);
        bleTransport.ResponsesById["ble_with_bas"] = new(TelemetryProbeOutcome.Success, 73, null, null, null);
        using var ble = new BluetoothBatteryProvider(bleTransport, () => simNow);

        for (int i = 0; i < 20; i++)
        {
            var pct = ble.ResolveBleGattBatteryAsync("ble_no_bas", null, false, null, simNow).GetAwaiter().GetResult();
            Assert(pct == null, "Unsupported BLE BAS should return null");
            simNow = simNow.AddSeconds(5);
        }
        Assert(bleTransport.ReadCalls == 1, $"Unsupported BLE GATT 0x180F must probe 1x over 20 polls, got {bleTransport.ReadCalls}");

        bleTransport.Reset();
        for (int i = 0; i < 20; i++)
        {
            var pct = ble.ResolveBleGattBatteryAsync("ble_with_bas", null, false, null, simNow).GetAwaiter().GetResult();
            Assert(pct == 73, $"Supported BLE GATT poll {i} lost cached 73%");
            simNow = simNow.AddSeconds(5);
        }
        Assert(bleTransport.ReadCalls == 1, $"Supported BLE GATT 0x180F must throttle to 1x in 100s, got {bleTransport.ReadCalls}");

        // Verify --diag telemetry snapshots format cleanly
        string rzLine = razer.GetIoTelemetrySnapshot().FormatDiagnosticLine();
        string lgLine = logi.GetIoTelemetrySnapshot().FormatDiagnosticLine();
        string btLine = ble.GetIoTelemetrySnapshot().FormatDiagnosticLine();
        Assert(rzLine.Contains("RazerHidProvider") && lgLine.Contains("LogitechHidppProvider") && btLine.Contains("BluetoothBatteryProvider"),
            "Diagnostic telemetry lines malformed");

        return $"Razer: 1/20 disch, {razerChargingQueries}/20 chg, {razerSleepProbes10m} sleep/10m + wake OK; Logi: 0 empty-slot RF, 1/20 disch, {logiSleepProbes10m} sleep/10m; BLE GATT: 1/20 unsupp & 1/20 supp";
    }

    private static string TestLogitechBoltWakeAndContentionRecovery()
    {
        DateTime simNow = new(2026, 12, 16, 13, 0, 0, DateTimeKind.Utc);

        var logiTransport = new FakeLogitechTransport
        {
            Devices = new List<HidDeviceDescriptor>
            {
                new(@"\\?\hid#vid_046d&pid_c548&mi_02", 0x046D, 0xC548, 0x0100, 0xFF00, 0x0002, 20, 20, 0, "Logitech", "USB Receiver")
            }
        };

        // Reproduce dual-slot Bolt receiver layout:
        //  - Slot 1: MX Master 4 (WPID 0xB042, serial B042:11223344), encrypted link ACTIVE (0x02 -> IsLinkOnline: true), Name transiently null to test PID catalog fallback
        //  - Slot 2: Stale secondary pairing of the exact same MX Master 4 (B042:11223344), link DOWN (0x42 -> IsLinkOnline: false)
        //  - Slots 3..6: Empty (IsSlotOccupied: false)
        logiTransport.PairingsBySlot[1] = new(Name: null, DeviceCategory.Mouse, "B042:11223344", 0xB042, IsSlotOccupied: true, IsLinkOnline: true);
        logiTransport.PairingsBySlot[2] = new("MX Master 4", DeviceCategory.Mouse, "B042:11223344", 0xB042, IsSlotOccupied: true, IsLinkOnline: false);
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.Success, true, 65, false, false, 1);

        // Also include an inactive Bluetooth LE pairing for the same MX Master 4 to verify Bolt vs. BT dual-transport deduplication
        var btFallback = new SimulatedDeviceProvider
        {
            NextDevices = new List<DeviceInfo>
            {
                new()
                {
                    Id = "ble:mx_master_4_bt",
                    Name = "MX Master 4",
                    Brand = "Logitech",
                    Category = DeviceCategory.Mouse,
                    State = DeviceConnectionState.Inactive,
                    BatteryPercent = null,
                    ConnectionType = ConnectionType.Bluetooth,
                    ConnectionLabel = "Bluetooth",
                    IconKey = "mx_master_4",
                    SortPriority = 55
                }
            }
        };

        using var logi = new LogitechHidppProvider(logiTransport, () => simNow);
        using var monitor = new DeviceMonitorService(
            new IDeviceProvider[] { logi, btFallback },
            activeToInactiveGracePeriod: TimeSpan.FromMinutes(3),
            hideInactiveDevices: true);

        // Phase 1: Active desk use (6 x 5s foreground polls = 30s)
        //  - Slot 1 resolves "MX Master 4" via PID 0xB042 catalog fallback, deduplicates Slot 2 + BT inactive pairing,
        //    makes 1 RF probe on Slot 1, and makes ZERO RF probes on offline Slot 2 or empty Slots 3..6.
        for (int i = 0; i < 6; i++)
        {
            AwaitWithDispatcherPump(monitor.RefreshNowAsync(simNow));
            Assert(monitor.Devices.Count == 1
                   && monitor.Devices[0].Name == "MX Master 4"
                   && monitor.Devices[0].State == DeviceConnectionState.Connected
                   && monitor.Devices[0].ConnectionType == ConnectionType.LogiBolt
                   && monitor.Devices[0].BatteryPercent == 65,
                $"Phase 1 poll {i} unexpected state: count={monitor.Devices.Count}");
            simNow = simNow.AddSeconds(5);
        }
        Assert(logiTransport.EmptySlotRfProbes == 0, $"Expected 0 empty-slot RF probes, got {logiTransport.EmptySlotRfProbes}");
        Assert(logiTransport.SlotRfProbes == 1, $"Expected 1 RF probe in 30s (0 on offline Slot 2), got {logiTransport.SlotRfProbes}");

        // Phase 2: Mouse enters wireless sleep for 12 minutes (Slot 1 flips 0xB5 link bit to IsLinkOnline: false)
        //  - Zero RF pings while receiver reports link down; settles cleanly to Inactive after 3-minute grace period.
        logiTransport.Reset();
        logiTransport.PairingsBySlot[1] = new("MX Master 4", DeviceCategory.Mouse, "B042:11223344", 0xB042, IsSlotOccupied: true, IsLinkOnline: false);
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, false, false, 1);

        for (int i = 0; i < 24; i++) // 24 x 30s background polls = 12 minutes
        {
            simNow = simNow.AddSeconds(30);
            AwaitWithDispatcherPump(monitor.RefreshNowAsync(simNow));
        }
        int sleepRfProbes = logiTransport.SlotRfProbes;
        Assert(sleepRfProbes == 0, $"Bolt mouse with receiver IsLinkOnline=false must emit 0 RF pings while asleep, emitted {sleepRfProbes}");
        Assert(monitor.Devices.Count == 0, $"Expected sleeping mouse hidden after 12m (>3m grace), got {monitor.Devices.Count} visible");

        // Phase 3: User moves mouse at desk -> Bolt receiver flips Slot 1 IsLinkOnline=true (NO WM_DEVICECHANGE fired!)
        //  - Must recover on the VERY NEXT poll without waiting out a 5-minute sleep backoff!
        logiTransport.Reset();
        logiTransport.PairingsBySlot[1] = new("MX Master 4", DeviceCategory.Mouse, "B042:11223344", 0xB042, IsSlotOccupied: true, IsLinkOnline: true);
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.Success, true, 64, false, false, 1);

        simNow = simNow.AddSeconds(30);
        AwaitWithDispatcherPump(monitor.RefreshNowAsync(simNow));
        Assert(monitor.Devices.Count == 1
               && monitor.Devices[0].State == DeviceConnectionState.Connected
               && monitor.Devices[0].BatteryPercent == 64,
            $"Bolt mouse failed instant post-sleep recovery without WM_DEVICECHANGE: count={monitor.Devices.Count}, pct={monitor.Devices.FirstOrDefault()?.BatteryPercent}");

        // Phase 4: Sustained 10-minute Logi Options+ / openlogi-agent RF contention while mouse is actively used (IsLinkOnline=true)
        //  - Advance past 3-minute battery cooldown, then fail every RF probe with timeout/unreachable for 10 full minutes.
        //  - Mouse must NEVER lose visibility (stays Connected @ 64%) and RF retries stay bounded by BusyContention backoff!
        simNow = simNow.AddMinutes(3).AddSeconds(5);
        logiTransport.Reset();
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.AsleepOrUnreachable, false, null, false, false, 1);

        for (int i = 0; i < 20; i++) // 20 x 30s = 10 minutes (> 3m grace period and > 5m sleep cap)
        {
            AwaitWithDispatcherPump(monitor.RefreshNowAsync(simNow));
            Assert(monitor.Devices.Count == 1
                   && monitor.Devices[0].State == DeviceConnectionState.Connected
                   && monitor.Devices[0].BatteryPercent == 64,
                $"Active Bolt mouse lost visibility during RF contention at poll {i} ({simNow:HH:mm:ss})!");
            simNow = simNow.AddSeconds(30);
        }

        int contentionProbes10m = logiTransport.SlotRfProbes;
        var snap = logi.GetIoTelemetrySnapshot();
        Assert(contentionProbes10m is >= 5 and <= 13,
            $"Expected bounded 15->30->60s contention retries (5..13 probes in 10m), got {contentionProbes10m}");
        Assert(snap.ContentionYields > 0 && snap.SleepBackoffs == 0,
            $"Expected RF misses while IsLinkOnline=true to record ContentionYields (0 SleepBackoffs), got {snap.FormatDiagnosticLine()}");

        // Contention clears -> next poll refreshes battery to 63%
        simNow = simNow.AddSeconds(65);
        logiTransport.SlotProbeBySlot[1] = new(TelemetryProbeOutcome.Success, true, 63, false, false, 1);
        AwaitWithDispatcherPump(monitor.RefreshNowAsync(simNow));
        Assert(monitor.Devices.Count == 1 && monitor.Devices[0].BatteryPercent == 63,
            $"Expected fresh 63% battery once contention cleared, got {monitor.Devices.FirstOrDefault()?.BatteryPercent}");

        return $"dual-slot+BT dedup OK, 0 RF while asleep (12m), 1-poll wake recovery (no WM_DEVICECHANGE), 0 dropouts over 10m contention ({contentionProbes10m} bounded retries)";
    }

    private static string TestSteadyStateSoakCpuMemoryAndPulseHygiene(string appExePath)
    {
        // 1. Verify ChargingPulseController stops 24 FPS animation automatically at 100% ("Fully Charged")
        var devices = BuildSimulatedDevices(connectedCount: 4, chargingCount: 2, inactiveCount: 0);
        devices[0].BatteryPercent = 72; // Charging < 100% -> animates
        devices[1].BatteryPercent = 99; // Charging < 100% -> animates, then hits 100% -> stops!

        var simProvider = new SimulatedDeviceProvider { NextDevices = devices };
        using (var monitor = new DeviceMonitorService(new[] { simProvider }, hideInactiveDevices: true))
        {
            var win = CreateOffscreenWindow(monitor);
            try
            {
                win.Show();
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);

                var cards = FindVisualChildren<DeviceCardControl>(win.DevicesListControl);
                Assert(cards.Count == 4 && cards.Count(c => c.IsChargingAnimationActive) == 2,
                    $"Expected 2 charging cards <100% animating initially, got {cards.Count(c => c.IsChargingAnimationActive)}");

                // Device 1 reaches 100% while remaining plugged in -> pulse must stop automatically!
                devices[1].BatteryPercent = 100;
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);

                Assert(cards.Count(c => c.IsChargingAnimationActive) == 1,
                    $"Charging card at 100% must automatically stop pulsing (expected 1 remaining active pulse, got {cards.Count(c => c.IsChargingAnimationActive)})");
                var fullDev = monitor.Devices.First(d => d.Id == devices[1].Id);
                Assert(fullDev.StateDisplayText == "Fully Charged", $"Expected 'Fully Charged' display state, got '{fullDev.StateDisplayText}'");

                // Detail view for 100% plugged-in device must also keep halo calm (0 FPS)
                win.OpenDeviceDetail(fullDev);
                PumpWpfLayout(win);
                Assert(win.DetailView != null && !win.DetailView.IsChargingAnimationActive,
                    "DeviceDetailView must not run 24 FPS halo animation when charging device is at 100%");

                // Dropping back below 100% while plugged in resumes pulse cleanly
                devices[1].BatteryPercent = 97;
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);
                Assert(win.DetailView != null && win.DetailView.IsChargingAnimationActive, "DeviceDetailView pulse should resume when charging below 100%");
            }
            finally
            {
                win.CloseForTest();
            }
        }

        // 2. Verify high-rate Apple Continuity BLE steady-state burst handling (1,000 frames -> 0 redundant events, minimal heap)
        int passiveTriggerCount = 0;
        byte[] steadyFrame =
        {
            0x07, 0x19, 0x01, 0x0A, 0x20, 0x00, 0x0A, 0x80, 0x00, 0x10,
            0x04, 0x43, 0x25, 0x10, 0x7C, 0x0C, 0x58, 0xBC, 0x2D, 0x21,
            0xF0, 0xDA, 0xDE, 0x68, 0xB3, 0x19, 0x98
        };
        DateTime tBle = new(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);
        using (var btProv = new BluetoothBatteryProvider(new FakeBleGattTransport(), () => tBle))
        {
            btProv.PassiveBeaconStateChanged += () => Interlocked.Increment(ref passiveTriggerCount);

            ForceGc();
            long heapBefore = GC.GetTotalMemory(true);

            for (int i = 0; i < 1000; i++)
            {
                byte[]? extracted = BluetoothBatteryProvider.ExtractContinuityProximityPairingFrame(steadyFrame);
                var parsed = BluetoothBatteryProvider.ParseAppleAudioPayloadFull(extracted!, 0x0A20);
                if (btProv.RecordAppleBeaconFrame(0x0A20, parsed, -48, rawHex: null, tBle.AddMilliseconds(i * 100), rawFrame: extracted))
                {
                    passiveTriggerCount++;
                }
            }

            ForceGc();
            long heapAfter = GC.GetTotalMemory(true);
            double bleHeapDeltaMb = (heapAfter - heapBefore) / (1024.0 * 1024.0);

            var diagLines = btProv.GetObservedAppleBeacons();
            Assert(passiveTriggerCount == 1, $"Expected strictly 1 first-seen notification across 1,000 steady BLE frames, got {passiveTriggerCount}");
            Assert(diagLines.Count == 1 && diagLines[0].Contains("Raw=07-19-01-0A-20", StringComparison.Ordinal),
                $"Lazy hex diagnostic formatting failed: '{diagLines.FirstOrDefault()}'");
            Assert(bleHeapDeltaMb < 0.5, $"BLE 1,000-frame burst retained {bleHeapDeltaMb:F2} MB (budget < 0.5 MB)");
        }

        // 3. Real-process steady-state tray/strip soak gate:
        //    Launch ShowAllBatteries.exe --startup (live tray icon + inline strip + OS-filtered BLE watcher + 30s background cadence),
        //    wait 9.0s for initial 3s delayed hardware scan + 2.5s working-set settle, then sample two consecutive 5.5s steady-state
        //    windows (taking the settled minimum so a one-time ambient room BLE first-seen discovery cannot cause a false spike while
        //    any continuous CPU regression fails deterministically).
        string instanceKey = $"perf_soak_{Guid.NewGuid():N}";
        var psi = new ProcessStartInfo
        {
            FileName = appExePath,
            Arguments = $"--startup --instance-key {instanceKey} --exit-after-ms 22000",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        EnsureDotNetRoot(psi);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch ShowAllBatteries.exe for soak gate");
        try
        {
            Thread.Sleep(9000);
            Assert(!proc.HasExited, "Soak instance exited prematurely before steady-state measurement window");

            static (double cpuPct, double cpuMs, double wallMs) SampleSoakWindow(Process p, int durationMs)
            {
                p.Refresh();
                double startCpu = p.TotalProcessorTime.TotalMilliseconds;
                var sw = Stopwatch.StartNew();
                Thread.Sleep(durationMs);
                Assert(!p.HasExited, "Soak instance exited prematurely during steady-state measurement window");
                p.Refresh();
                sw.Stop();
                double deltaCpu = Math.Max(0, p.TotalProcessorTime.TotalMilliseconds - startCpu);
                double wall = sw.Elapsed.TotalMilliseconds;
                return ((deltaCpu / wall) * 100.0, deltaCpu, wall);
            }

            proc.Refresh();
            int handlesStart = proc.HandleCount;
            uint gdiStart = GetGuiResources(proc.Handle, 0);
            uint userStart = GetGuiResources(proc.Handle, 1);

            var w1 = SampleSoakWindow(proc, 5500);
            var w2 = SampleSoakWindow(proc, 5500);
            var settled = w1.cpuPct <= w2.cpuPct ? w1 : w2;
            double steadyCpuPercentOfOneCore = settled.cpuPct;
            double cpuDeltaMs = settled.cpuMs;
            double wallMs = settled.wallMs;
            double wsEndMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            int handleDelta = proc.HandleCount - handlesStart;
            uint gdiEnd = GetGuiResources(proc.Handle, 0);
            uint userEnd = GetGuiResources(proc.Handle, 1);

            proc.WaitForExit(4000);

            const double MaxSteadySoakCpuPct = 1.0; // Target < 0.5% (down from ~5.0%!)
            const double MaxSettledWorkingSetMb = 140.0; // Down from ~316 MB!
            Assert(steadyCpuPercentOfOneCore < MaxSteadySoakCpuPct,
                $"Steady-state tray/strip CPU was {steadyCpuPercentOfOneCore:F2}% ({cpuDeltaMs:F1} ms / {wallMs:F0} ms; budget < {MaxSteadySoakCpuPct:F1}%)");
            Assert(wsEndMb < MaxSettledWorkingSetMb,
                $"Settled steady-state Working Set was {wsEndMb:F1} MB (budget < {MaxSettledWorkingSetMb:F0} MB)");
            Assert(gdiEnd < 150 && userEnd < 150 && Math.Abs(handleDelta) <= 20,
                $"Unexpected handle/GUI growth during soak: handles={handlesStart}->{proc.HandleCount}, GDI={gdiStart}->{gdiEnd}, USER={userStart}->{userEnd}");

            return $"100%-pulse-stop=OK, 1000xBLE-burst=1 evt, real-soak CPU={steadyCpuPercentOfOneCore:F2}% (<1.0%), WS={wsEndMb:F1} MB (<140 MB), GDI={gdiEnd}, USER={userEnd}";
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
    }

    private static string TestProlongedFullChargeLongevityNudge()
    {
        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sab_prolonged_nudge_{Guid.NewGuid():N}.json");
        try
        {
            // 1. Settings normalization, clamping (30-480 min), exclusion dedup & JSON disk round-trip
            var lowClamp = new AppSettings
            {
                ProlongedChargeNudgeEnabled = true,
                ProlongedChargeDwellMinutes = 10,
                ProlongedChargeExcludedDeviceKeys = new List<string> { "  LOGI_MX_MASTER_4 ", "logi_mx_master_4", "   ", "razer_dav4" }
            }.Normalize();
            Assert(lowClamp.ProlongedChargeDwellMinutes == AppSettings.MinProlongedChargeDwellMinutes,
                $"Expected low dwell clamp to {AppSettings.MinProlongedChargeDwellMinutes}, got {lowClamp.ProlongedChargeDwellMinutes}");
            Assert(lowClamp.ProlongedChargeExcludedDeviceKeys.Count == 2
                   && lowClamp.IsProlongedChargeNudgeExcluded("logi_mx_master_4")
                   && lowClamp.IsProlongedChargeNudgeExcluded("RAZER_DAV4"),
                $"Unexpected normalized exclusion keys: [{string.Join(", ", lowClamp.ProlongedChargeExcludedDeviceKeys)}]");

            var highClamp = new AppSettings { ProlongedChargeDwellMinutes = 999 }.Normalize();
            Assert(highClamp.ProlongedChargeDwellMinutes == AppSettings.MaxProlongedChargeDwellMinutes,
                $"Expected high dwell clamp to {AppSettings.MaxProlongedChargeDwellMinutes}, got {highClamp.ProlongedChargeDwellMinutes}");

            var settingsSvc = new SettingsService(tempSettingsPath);
            var seedSettings = AppSettings.CreateDefaults();
            Assert(seedSettings.ProlongedChargeNudgeEnabled
                   && seedSettings.ProlongedChargeDwellMinutes == AppSettings.DefaultProlongedChargeDwellMinutes
                   && seedSettings.ProlongedChargeExcludedDeviceKeys.Count == 0,
                "Unexpected default prolonged charge nudge settings");
            Assert(settingsSvc.Save(lowClamp), "Failed to save prolonged nudge settings");
            var loadedClamp = settingsSvc.Load();
            Assert(loadedClamp.ProlongedChargeDwellMinutes == 30
                   && loadedClamp.ProlongedChargeExcludedDeviceKeys.Count == 2
                   && loadedClamp.IsProlongedChargeNudgeExcluded("logi_mx_master_4"),
                "Prolonged charge settings JSON round-trip mismatch");

            // 2. LowBatteryAlertService dwell tracking, unplug/drop/disconnect resets, custom 80% target, DND & inactive guardrails
            var t0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            var alertSvc = new LowBatteryAlertService();
            var evalSettings = AppSettings.CreateDefaults();
            evalSettings.FullChargeNoticesEnabled = true;
            evalSettings.FullChargeTargetPercent = 100;
            evalSettings.ProlongedChargeNudgeEnabled = true;
            evalSettings.ProlongedChargeDwellMinutes = 90;
            alertSvc.ApplySettings(evalSettings);

            var mouse = new DeviceInfo
            {
                Id = "lon:mx4",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Charging,
                IsCharging = true,
                BatteryPercent = 95,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4"
            };
            var inactiveDev = new DeviceInfo
            {
                Id = "lon:inactive_apm",
                Name = "AirPods Max",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Inactive,
                IsCharging = true, // stale charging flag must NEVER fire when State == Inactive
                BatteryPercent = 100,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_max"
            };
            var secondMouse = new DeviceInfo
            {
                Id = "lon:dav4",
                Name = "Razer DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Charging,
                IsCharging = true,
                BatteryPercent = 100,
                ConnectionType = ConnectionType.RazerHyperPolling,
                ConnectionLabel = "Razer HyperPolling Dongle",
                IconKey = "deathadder_v4_pro"
            };

            // Below target -> 0 alerts
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0).Count == 0,
                "Expected 0 alerts while charging below target (95%) and inactive device at 100%");

            // Reaches 100% -> FullCharge fires immediately, ProlongedFullCharge does NOT
            mouse.BatteryPercent = 100;
            var hit100 = alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(5));
            Assert(hit100.Count == 1 && hit100[0].Severity == LowBatteryAlertSeverity.FullCharge,
                "Expected FullCharge alert on reaching 100% (no premature prolonged nudge)");

            // At 89 min dwell -> still 0 alerts
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(94)).Count == 0,
                "Prolonged nudge must NOT fire before full dwell (89 min < 90 min)");

            // At 90 min dwell under Focus Assist / Fullscreen suppression -> deferred, not lost
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(95), suppressDueToFullscreenOrDnd: true).Count == 0,
                "Prolonged nudge must be suppressed during Focus Assist / fullscreen");

            // Focus Assist / Fullscreen ends at 97 min dwell -> fires immediately
            var prolonged1 = alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(102), suppressDueToFullscreenOrDnd: false);
            Assert(prolonged1.Count == 1
                   && prolonged1[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge
                   && prolonged1[0].Device == mouse
                   && prolonged1[0].BatteryPercent == 100
                   && prolonged1[0].ThresholdPercent == 100
                   && prolonged1[0].DwellMinutes >= 90,
                "Expected ProlongedFullCharge nudge immediately after Focus Assist / fullscreen ended");

            // No repeat spam later in the same charge session
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(160)).Count == 0,
                "Prolonged nudge must not repeat within the same charge session unless snoozed");

            // Unplug resets dwell immediately; re-plug requires a fresh 90-min window
            mouse.State = DeviceConnectionState.Connected;
            mouse.IsCharging = false;
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(165)).Count == 0,
                "Unplugging must reset dwell cleanly without alerts");

            mouse.State = DeviceConnectionState.Charging;
            mouse.IsCharging = true;
            mouse.BatteryPercent = 100;
            var replugFull = alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(170));
            Assert(replugFull.Count == 1 && replugFull[0].Severity == LowBatteryAlertSeverity.FullCharge,
                "Re-plugging at 100% should emit FullCharge only");
            Assert(alertSvc.Evaluate(new[] { mouse, inactiveDev }, t0.AddMinutes(230)).Count == 0,
                "60 min after re-plug (< 90 min) must not fire prolonged nudge");

            // Disappearing from active list (disconnected & hidden) resets dwell immediately
            Assert(alertSvc.Evaluate(Array.Empty<DeviceInfo>(), t0.AddMinutes(235)).Count == 0,
                "Empty poll should reset absent device dwell");
            alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(240));
            Assert(alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(290)).Count == 0,
                "Device returning after disconnect must start a fresh dwell window (50 min < 90 min)");

            // Custom 80% longevity target + 60 min dwell + drop-below-target reset
            evalSettings.FullChargeTargetPercent = 80;
            evalSettings.ProlongedChargeDwellMinutes = 60;
            alertSvc.ApplySettings(evalSettings);

            mouse.BatteryPercent = 75; // cleanly below 80% - RecoveryResetMarginPercent (3%)
            Assert(alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(300)).Count == 0,
                "Dropping below 80% target must reset dwell and re-arm FullCharge");
            mouse.BatteryPercent = 82;
            var hit80 = alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(305));
            Assert(hit80.Count == 1 && hit80[0].Severity == LowBatteryAlertSeverity.FullCharge && hit80[0].ThresholdPercent == 80,
                "Expected FullCharge at custom 80% target");
            // Brief dip to 79% resets prolonged dwell immediately even within FullCharge hysteresis
            mouse.BatteryPercent = 79;
            Assert(alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(340)).Count == 0,
                "Dipping below 80% target must reset prolonged dwell immediately");
            mouse.BatteryPercent = 94; // back >= 80% continuously starting at t0+345
            Assert(alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(345)).Count == 0,
                "Returning to >= 80% starts a fresh prolonged dwell window");
            Assert(alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(404)).Count == 0,
                "59 min at >= 80% must not fire 60 min dwell nudge");
            var hit80Prolonged = alertSvc.Evaluate(new[] { mouse }, t0.AddMinutes(405));
            Assert(hit80Prolonged.Count == 1
                   && hit80Prolonged[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge
                   && hit80Prolonged[0].ThresholdPercent == 80
                   && hit80Prolonged[0].BatteryPercent == 94,
                "Expected ProlongedFullCharge after 60 min continuously at >= 80% target");

            // 3. End-to-end UI + MainWindow + Notice Snooze/Mute + Custom Alias + DetailView + SettingsView + Zero Extra I/O
            Assert(settingsSvc.Save(AppSettings.CreateDefaults()), "Failed to reset temp settings");
            var liveMouse = new DeviceInfo
            {
                Id = "logi:bolt:mx4_longevity_ui",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Charging,
                IsCharging = true,
                BatteryPercent = 100,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4"
            };
            var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { liveMouse, secondMouse } };
            bool simulatedDnd = false;
            var notifState = new UserNotificationStateService(suppressOverride: () => simulatedDnd);

            using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);
            var win = new MainWindow(
                monitor,
                autoStartMonitor: false,
                createTrayIcon: false,
                enableLowBatteryNotices: true,
                settingsService: settingsSvc,
                notificationStateService: notifState)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                monitor.RefreshNowAsync(t0).GetAwaiter().GetResult();
                PumpWpfLayout(win);
                int pollsBeforeUi = provider.PollCount;

                var trackedMouse = monitor.Devices.First(d => d.Id == liveMouse.Id);
                var trackedSecond = monitor.Devices.First(d => d.Id == secondMouse.Id);
                string mouseKey = DeviceMonitorService.CanonicalDeviceKey(trackedMouse);

                // Apply custom alias and verify notice window displays alias + action row + non-focus-stealing message
                win.SetDeviceAlias(trackedMouse, "Desk MX Master");
                PumpWpfLayout(win);

                var sampleAlert = new LowBatteryAlert(
                    trackedMouse,
                    100,
                    LowBatteryAlertSeverity.ProlongedFullCharge,
                    t0.AddHours(2),
                    ThresholdPercent: 100,
                    DwellMinutes: 90);
                var noticeWin = win.ShowSampleNotice(sampleAlert, playSound: false);
                Assert(noticeWin != null, "Expected ProlongedFullCharge notice window to open");
                PumpWpfLayout(noticeWin!);

                Assert(noticeWin!.DisplayedDeviceName == "Desk MX Master",
                    $"Expected custom alias 'Desk MX Master' on notice, got '{noticeWin.DisplayedDeviceName}'");
                Assert(noticeWin.IsProlongedActionRowVisible,
                    "Expected Snooze / Mute action row visible on ProlongedFullCharge notice");
                Assert(noticeWin.DisplayedMessageText.Contains("100%") && noticeWin.DisplayedMessageText.Contains("Li-ion"),
                    $"Unexpected longevity message text: '{noticeWin.DisplayedMessageText}'");

                // Exercise one-click Snooze 2 hr directly on the notice window
                DateTime snoozeBase = DateTime.UtcNow;
                noticeWin.TriggerSnoozeAction();
                PumpWpfLayout(win);

                Assert(win.AlertService.Evaluate(new[] { trackedMouse }, snoozeBase.AddMinutes(119)).Count == 0,
                    "One-click Snooze 2 hr must suppress prolonged nudge at 119 min");
                var afterSnooze = win.AlertService.Evaluate(new[] { trackedMouse }, snoozeBase.AddMinutes(121));
                Assert(afterSnooze.Count == 1 && afterSnooze[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge,
                    "One-click Snooze 2 hr must re-emit prolonged nudge once 2 hours elapse");

                // Exercise one-click Mute for this device directly on a fresh notice window
                var muteNotice = win.ShowSampleNotice(sampleAlert, playSound: false);
                Assert(muteNotice != null, "Expected second ProlongedFullCharge notice window to open");
                PumpWpfLayout(muteNotice!);
                muteNotice!.TriggerMuteDeviceAction();
                PumpWpfLayout(win);

                Assert(win.CurrentSettings.IsProlongedChargeNudgeExcluded(mouseKey),
                    "One-click Mute must add canonical device key to ProlongedChargeExcludedDeviceKeys");
                settingsSvc.Flush();
                var persistedAfterMute = settingsSvc.Load();
                Assert(persistedAfterMute.IsProlongedChargeNudgeExcluded(mouseKey),
                    "Per-device opt-out must persist to settings.json");

                // Verify muted device never fires prolonged nudge while non-excluded second device still fires!
                win.AlertService.Reset();
                win.AlertService.ApplySettings(win.CurrentSettings);
                win.AlertService.Evaluate(new[] { trackedMouse, trackedSecond }, t0);
                var afterMuteEval = win.AlertService.Evaluate(new[] { trackedMouse, trackedSecond }, t0.AddMinutes(95));
                Assert(afterMuteEval.Count == 1
                       && afterMuteEval[0].Severity == LowBatteryAlertSeverity.ProlongedFullCharge
                       && afterMuteEval[0].Device == trackedSecond,
                    $"Expected only non-excluded device to fire prolonged nudge, got {afterMuteEval.Count} alerts");

                // Verify DeviceDetailView per-device opt-out toggle reflects muted state & unmutes cleanly
                win.OpenDeviceDetail(trackedMouse);
                PumpWpfLayout(win);
                Assert(win.DetailView != null && win.DetailView.IsProlongedNudgeMutedChecked,
                    "DeviceDetailView must reflect muted prolonged-nudge toggle for opted-out device");

                win.DetailView!.SetProlongedNudgeMuted(false);
                PumpWpfLayout(win);
                Assert(!win.CurrentSettings.IsProlongedChargeNudgeExcluded(mouseKey),
                    "Unchecking DeviceDetailView opt-out toggle must remove device from exclusion list");
                settingsSvc.Flush();
                Assert(!settingsSvc.Load().IsProlongedChargeNudgeExcluded(mouseKey),
                    "Unmuting in DeviceDetailView must persist to settings.json");

                // Verify SettingsView prolonged-charge toggle & dwell selection + Light/Dark theme safety
                win.OpenSettings();
                PumpWpfLayout(win);
                Assert(win.SettingsPanelView != null
                       && win.SettingsPanelView.IsProlongedChargeNudgeChecked
                       && win.SettingsPanelView.SelectedProlongedChargeDwellMinutes == 90,
                    "SettingsView did not load default prolonged nudge state");

                win.SettingsPanelView!.SelectProlongedChargeDwellMinutes(120);
                PumpWpfLayout(win);
                Assert(win.CurrentSettings.ProlongedChargeDwellMinutes == 120
                       && win.AlertService.ActiveProlongedChargeDwell == TimeSpan.FromMinutes(120),
                    "Selecting 2 hours dwell in SettingsView did not propagate to AppSettings / AlertService");

                win.SettingsPanelView.SetProlongedChargeNudgeToggle(false);
                PumpWpfLayout(win);
                Assert(!win.CurrentSettings.ProlongedChargeNudgeEnabled && !win.AlertService.ProlongedChargeNudgeEnabled,
                    "Disabling ProlongedChargeNudgeToggle in SettingsView did not propagate");

                ThemeManager.SetPreference(AppThemePreference.Light);
                PumpWpfLayout(win);
                ThemeManager.SetPreference(AppThemePreference.Dark);
                PumpWpfLayout(win);

                settingsSvc.Flush();
                var persistedFinal = settingsSvc.Load();
                Assert(!persistedFinal.ProlongedChargeNudgeEnabled && persistedFinal.ProlongedChargeDwellMinutes == 120,
                    "SettingsView prolonged nudge changes did not persist to disk");

                // Zero extra hardware provider polls throughout the entire longevity UI workflow
                Assert(provider.PollCount == pollsBeforeUi,
                    $"Expected 0 extra hardware polls during longevity UI/notice flow, got {provider.PollCount - pollsBeforeUi}");

                return "dwell=90m/60m@80% OK, unplug/drop/disconnect reset OK, DND defer OK, 1-click Snooze+Mute+Alias OK, DetailView+SettingsView persist OK, 0 extra I/O";
            }
            finally
            {
                win.CloseAllNotices();
                win.CloseForTest();
            }
        }
        finally
        {
            try { if (File.Exists(tempSettingsPath)) File.Delete(tempSettingsPath); } catch { }
        }
    }

    private static string TestMiniHudMultiMonitorClampingAndDeviceClicks()
    {
        // 1. Verify mixed-DPI multi-monitor geometry builder & physical<->DIP bijection (200% Primary + 150% Right + 100% Left)
        var geoPrimary200 = TaskbarEnvironmentService.BuildMonitorScreenGeometry(
            monLeftPx: 0, monTopPx: 0, monRightPx: 3840, monBottomPx: 2160,
            workLeftPx: 0, workTopPx: 64, workRightPx: 3840, workBottomPx: 2160,
            scaleX: 2.0, scaleY: 2.0, isPrimary: true, deviceId: @"\\.\DISPLAY1",
            primaryScaleX: 2.0, primaryScaleY: 2.0);
        var geoRight150 = TaskbarEnvironmentService.BuildMonitorScreenGeometry(
            monLeftPx: 3840, monTopPx: 0, monRightPx: 7680, monBottomPx: 2160,
            workLeftPx: 3840, workTopPx: 0, workRightPx: 7680, workBottomPx: 2088,
            scaleX: 1.5, scaleY: 1.5, isPrimary: false, deviceId: @"\\.\DISPLAY2",
            primaryScaleX: 2.0, primaryScaleY: 2.0);
        var geoLeft100 = TaskbarEnvironmentService.BuildMonitorScreenGeometry(
            monLeftPx: -1920, monTopPx: 0, monRightPx: 0, monBottomPx: 1080,
            workLeftPx: -1856, workTopPx: 0, workRightPx: 0, workBottomPx: 1080,
            scaleX: 1.0, scaleY: 1.0, isPrimary: false, deviceId: @"\\.\DISPLAY3",
            primaryScaleX: 2.0, primaryScaleY: 2.0);

        Assert(geoPrimary200.NormalizedDeviceId == "DISPLAY1"
               && geoRight150.NormalizedDeviceId == "DISPLAY2"
               && geoLeft100.NormalizedDeviceId == "DISPLAY3",
            "Monitor IDs must strip Win32 '\\\\.\\' device prefixes cleanly");
        Assert(Math.Abs(geoPrimary200.MonitorBoundsDip.Width - 1920.0) < 0.01
               && Math.Abs(geoRight150.MonitorBoundsDip.Left - 1920.0) < 0.01
               && Math.Abs(geoRight150.MonitorBoundsDip.Width - 2560.0) < 0.01
               && Math.Abs(geoLeft100.MonitorBoundsDip.Left - (-1920.0)) < 0.01
               && Math.Abs(geoLeft100.MonitorBoundsDip.Right - 0.0) < 0.01,
            $"Mixed-DPI monitors must tile without DIP overlap: L={geoLeft100.MonitorBoundsDip}, P={geoPrimary200.MonitorBoundsDip}, R={geoRight150.MonitorBoundsDip}");

        foreach (var screen in new[] { geoPrimary200, geoRight150, geoLeft100 })
        {
            var sampleDip = new System.Windows.Point(
                screen.WorkAreaDip.Left + (screen.WorkAreaDip.Width * 0.65),
                screen.WorkAreaDip.Top + (screen.WorkAreaDip.Height * 0.4));
            var px = screen.DipToPhysicalPx(sampleDip);
            var roundTripDip = screen.PhysicalPxToDip(px);
            Assert(Math.Abs(roundTripDip.X - sampleDip.X) <= 1.0 && Math.Abs(roundTripDip.Y - sampleDip.Y) <= 1.0,
                $"Physical<->DIP bijection drifted on {screen.NormalizedDeviceId}: {sampleDip} -> {px} -> {roundTripDip}");
        }

        // 2. Live E2E Mini-HUD window across offscreen simulated 3-monitor topology (Muelle + Native Win11 4-edge shells)
        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sab_minihud_settings_{Guid.NewGuid():N}.json");
        try
        {
            var settingsSvc = new SettingsService(tempSettingsPath);

            // Keep offscreen test topology inside [-11000..-4500] DIPs so physical pixels stay well inside
            // Win32's signed 16-bit WM_MOVE coordinate range [-32768..+32767] even on 200%/250%-DPI hosts.
            ScreenGeometry screen1 = new(
                MonitorBoundsDip: new Rect(-9000, 0, 1920, 1080),
                WorkAreaDip: new Rect(-9000, 32, 1920, 1048),
                DpiScaleX: 2.0,
                DpiScaleY: 2.0,
                IsPrimary: true,
                DeviceId: "DISPLAY1");
            ScreenGeometry screen2 = new(
                MonitorBoundsDip: new Rect(-7080, 0, 2560, 1440),
                WorkAreaDip: new Rect(-7080, 0, 2560, 1392),
                DpiScaleX: 1.5,
                DpiScaleY: 1.5,
                IsPrimary: false,
                DeviceId: "DISPLAY2");
            ScreenGeometry screen3 = new(
                MonitorBoundsDip: new Rect(-10920, 0, 1920, 1080),
                WorkAreaDip: new Rect(-10856, 0, 1856, 1080),
                DpiScaleX: 1.0,
                DpiScaleY: 1.0,
                IsPrimary: false,
                DeviceId: "DISPLAY3");

            TaskbarEdge activeShellEdge = TaskbarEdge.Top;
            bool isMuelleHost = true;
            var activeScreens = new List<ScreenGeometry> { screen1, screen2, screen3 };

            var envSvc = new TaskbarEnvironmentService(
                snapshotOverride: _ => new TaskbarEnvironmentSnapshot(
                    Edge: activeShellEdge,
                    Screen: screen1,
                    IsRestrictedTrayHost: isMuelleHost,
                    DetectedHostName: isMuelleHost ? "Muelle" : null,
                    IsNativeTaskbarVisible: !isMuelleHost,
                    TopBarHeightDip: activeShellEdge == TaskbarEdge.Top ? 32 : 0,
                    NativeTaskbarRectDip: null),
                screensOverride: () => activeScreens);

            var notifSvc = new UserNotificationStateService(suppressOverride: () => false, fullscreenOverride: () => false);

            // Deliberately interleave categories & SortPriorities to verify deterministic category grouping
            // (Mouse -> Keyboard -> Headphones -> Gamepad -> Generic) in both the 26px Mini Pill and Activity-Ring Island!
            var airpods = new DeviceInfo
            {
                Id = "hud:app3",
                Name = "AirPods Pro 3",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 85,
                LeftBatteryPercent = 90,
                RightBatteryPercent = 85,
                CaseBatteryPercent = 70,
                IsCaseCharging = true,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_pro_3",
                SortPriority = 5
            };
            var q11 = new DeviceInfo
            {
                Id = "hud:q11",
                Name = "Keychron Q11 Ultra 8K",
                Brand = "Keychron",
                Category = DeviceCategory.Keyboard,
                State = DeviceConnectionState.Charging,
                BatteryPercent = 54,
                IsCharging = true,
                ConnectionType = ConnectionType.KeychronUltraLink,
                ConnectionLabel = "Keychron Ultra-Link 8K",
                IconKey = "keychron_q11_ultra",
                SortPriority = 8
            };
            var airpodsMaxFull = new DeviceInfo
            {
                Id = "hud:apmax",
                Name = "AirPods Max",
                Brand = "Apple",
                Category = DeviceCategory.Headphones,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 100,
                RelativeMaxCapacityPercent = 98,
                ConnectionType = ConnectionType.Bluetooth,
                ConnectionLabel = "Bluetooth",
                IconKey = "airpods_max",
                SortPriority = 12
            };
            var mx4 = new DeviceInfo
            {
                Id = "hud:mx4",
                Name = "MX Master 4",
                Brand = "Logitech",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 76,
                ConnectionType = ConnectionType.LogiBolt,
                ConnectionLabel = "Logi Bolt Receiver",
                IconKey = "mx_master_4",
                SortPriority = 25
            };
            var dav4 = new DeviceInfo
            {
                Id = "hud:dav4",
                Name = "DeathAdder V4 Pro",
                Brand = "Razer",
                Category = DeviceCategory.Mouse,
                State = DeviceConnectionState.Connected,
                BatteryPercent = 18,
                ConnectionType = ConnectionType.RazerHyperPolling,
                ConnectionLabel = "Razer HyperPolling Dongle",
                IconKey = "deathadder_v4_pro",
                SortPriority = 30
            };

            var provider = new SimulatedDeviceProvider { NextDevices = new List<DeviceInfo> { airpods, q11, airpodsMaxFull, mx4, dav4 } };
            using var monitor = new DeviceMonitorService(new[] { provider }, hideInactiveDevices: true);

            var initSettings = AppSettings.CreateDefaults();
            initSettings.InlineBatteryStripEnabled = true;
            initSettings.SetDeviceAlias(DeviceMonitorService.CanonicalDeviceKey(mx4), "Desk MX Master");
            Assert(settingsSvc.Save(initSettings), "Failed to save initial Mini-HUD settings");

            var win = new MainWindow(
                monitor,
                autoStartMonitor: false,
                createTrayIcon: false,
                initialSettings: initSettings,
                settingsService: settingsSvc,
                notificationStateService: notifSvc,
                taskbarEnvironment: envSvc)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                PumpWpfLayout(win);
                Assert(win.InlineStrip != null, "Mini-HUD strip must be instantiated when enabled");
                var strip = win.InlineStrip!;
                PumpWpfLayout(strip);

                // 2a. Dual-Shell Validation in Docked ("BelowMenuBar") mode:
                //     Muelle Top Menu Bar (Top=38, zero menu-bar overlap) -> Native Win11 Bottom, Left, Right, Top taskbars
                Assert(!strip.IsFloatingMode && !strip.IsPositionLocked && strip.IsExpandOnHoverEnabled,
                    "Mini-HUD must start in unlocked Docked mode with Expand on Hover enabled");
                Assert(strip.RadialIsland == null, "Concentric Activity-Ring Island must be strictly lazy until first hover/expand");
                Assert(Math.Abs(strip.Top - 38.0) < 0.5, $"Muelle BelowMenuBar expected Top=38, got {strip.Top}");

                var shellConfigs = new (TaskbarEdge Edge, Rect WorkArea)[]
                {
                    (TaskbarEdge.Bottom, new Rect(-9000, 0, 1920, 1032)),
                    (TaskbarEdge.Left,   new Rect(-8936, 0, 1856, 1080)),
                    (TaskbarEdge.Right,  new Rect(-9000, 0, 1856, 1080)),
                    (TaskbarEdge.Top,    new Rect(-9000, 40, 1920, 1040))
                };
                isMuelleHost = false;
                foreach (var cfg in shellConfigs)
                {
                    activeShellEdge = cfg.Edge;
                    screen1 = screen1 with { WorkAreaDip = cfg.WorkArea };
                    activeScreens[0] = screen1;
                    win.HandleShellGeometryChanged();
                    PumpWpfLayout(strip);
                    Assert(strip.Left >= cfg.WorkArea.Left + 7.5
                           && strip.Left + strip.ActualWidth <= cfg.WorkArea.Right - 7.5
                           && strip.Top >= cfg.WorkArea.Top
                           && strip.Top + strip.ActualHeight <= cfg.WorkArea.Bottom,
                        $"Native Win11 {cfg.Edge} taskbar docked strip out of WorkArea: ({strip.Left}, {strip.Top}, {strip.ActualWidth}x{strip.ActualHeight}) vs {cfg.WorkArea}");
                }

                // Restore Muelle Top Bar geometry on DISPLAY1
                isMuelleHost = true;
                activeShellEdge = TaskbarEdge.Top;
                screen1 = screen1 with { WorkAreaDip = new Rect(-9000, 32, 1920, 1048) };
                activeScreens[0] = screen1;
                win.HandleShellGeometryChanged();
                PumpWpfLayout(strip);

                // 2b. Verify Deterministic Category Grouping (Mice -> Keyboards -> Headphones) & Self-Contained 26px Resting Pill
                Assert(strip.RenderedDeviceCount == 5, $"Expected 5 rendered chips, got {strip.RenderedDeviceCount}");
                Assert(strip.GetRenderedChipDevice(0)?.Category == DeviceCategory.Mouse
                       && strip.GetRenderedChipDevice(1)?.Category == DeviceCategory.Mouse
                       && strip.GetRenderedChipDevice(2)?.Category == DeviceCategory.Keyboard
                       && strip.GetRenderedChipDevice(3)?.Category == DeviceCategory.Headphones
                       && strip.GetRenderedChipDevice(4)?.Category == DeviceCategory.Headphones,
                    $"Resting Mini Pill must group common categories together (Mouse,Mouse,Keyboard,Headphones,Headphones), got: " +
                    $"{strip.GetRenderedChipDevice(0)?.Category},{strip.GetRenderedChipDevice(1)?.Category},{strip.GetRenderedChipDevice(2)?.Category}," +
                    $"{strip.GetRenderedChipDevice(3)?.Category},{strip.GetRenderedChipDevice(4)?.Category}");

                string? mxTip = strip.GetRenderedChipTooltip(0);
                Assert(mxTip != null && mxTip.Contains("Desk MX Master", StringComparison.Ordinal),
                    $"Mini-HUD chip tooltip must reflect custom alias 'Desk MX Master', got '{mxTip}'");
                string? airpodsChipText = strip.GetRenderedChipText(3);
                string? airpodsTip = strip.GetRenderedChipTooltip(3);
                Assert(airpodsChipText == "85%" && strip.ActualHeight <= 27.5,
                    $"Resting 26px Mini Pill must keep AirPods Pro chip strictly compact ('85%', height<=27.5) with zero overflow, got '{airpodsChipText}' (H={strip.ActualHeight})");
                Assert(airpodsTip != null && airpodsTip.Contains("Case 70%", StringComparison.Ordinal),
                    $"AirPods Pro resting chip tooltip must still expose L/R/Case breakdown, got '{airpodsTip}'");

                // 2c. Flow 1 Concentric Activity-Ring Island: Clean Unbroken Canvas, Hover-Only Pill, Closed 100% AirPods Max Rings
                var swIslandOpen = Stopwatch.StartNew();
                var island = strip.ShowRadialIsland();
                PumpWpfLayout(island);
                swIslandOpen.Stop();
                Assert(island.IsVisible && island.RenderedTileCount == 5,
                    $"Activity-Ring Island must display all 5 active devices, got vis={island.IsVisible}, count={island.RenderedTileCount}");
                Assert(swIslandOpen.Elapsed.TotalMilliseconds < 120.0,
                    $"Initial Activity-Ring Island creation + render took {swIslandOpen.Elapsed.TotalMilliseconds:F1} ms (budget < 120 ms)");

                // Verify 100% healthy AirPods Max closes BOTH Inner (Charge %) and Outer (Projected Days Left) concentric rings!
                int apMaxIdx = -1;
                for (int i = 0; i < island.RenderedTileCount; i++)
                {
                    var surf = island.GetTileSurface(i);
                    Assert(ReferenceEquals(surf.Background, System.Windows.Media.Brushes.Transparent)
                           && ReferenceEquals(surf.BorderBrush, System.Windows.Media.Brushes.Transparent),
                        $"Resting Island tile {i} must sit on a clean unbroken transparent canvas (no inner card border/fill)");
                    if (island.GetTileDevice(i)?.Id == "hud:apmax")
                    {
                        apMaxIdx = i;
                    }
                }
                Assert(apMaxIdx >= 0, "AirPods Max tile not found in Activity-Ring Island");
                var apMaxRings = island.GetTileRingRatios(apMaxIdx);
                Assert(apMaxRings.Count == 2 && apMaxRings[0] >= 0.999 && apMaxRings[1] >= 0.999,
                    $"100% AirPods Max must have both Inner Charge and Outer Days-Left rings closed (1.0, 1.0), got ({string.Join(", ", apMaxRings)})");

                // Hovering tile 0 illuminates ONLY tile 0's subtle selection pill; unhovering restores clean transparent canvas
                island.SetTileHoverForTest(0, true);
                Assert(!ReferenceEquals(island.GetTileSurface(0).Background, System.Windows.Media.Brushes.Transparent)
                       && ReferenceEquals(island.GetTileSurface(1).Background, System.Windows.Media.Brushes.Transparent),
                    "Hovering an Island device tile must illuminate strictly that tile's selection pill");
                island.SetTileHoverForTest(0, false);
                Assert(ReferenceEquals(island.GetTileSurface(0).Background, System.Windows.Media.Brushes.Transparent),
                    "Unhovering an Island device tile must return it to clean transparent canvas");
                strip.HideRadialIsland();

                // 3. Switch Docked -> Free-Floating Mini-HUD & Expand-on-Hover -> Click-to-Expand via Right-Click Menu & SettingsView
                win.OpenSettings();
                PumpWpfLayout(win);
                Assert(win.SettingsPanelView != null
                       && !win.SettingsPanelView.IsStripFloatingModeSelected
                       && win.SettingsPanelView.IsStripExpandOnHoverChecked,
                    "SettingsView must initially reflect Docked mode + Expand on Hover = true");

                static System.Windows.Controls.MenuItem FindMenuItem(System.Windows.Controls.ContextMenu cm, string tag) =>
                    cm.Items.OfType<System.Windows.Controls.MenuItem>().First(m => string.Equals(m.Tag as string, tag, StringComparison.Ordinal));

                var menu1 = strip.BuildQuickContextMenu(strip.GetRenderedChipDevice(0));
                Assert(menu1.Items.OfType<System.Windows.Controls.MenuItem>().Any(m => (m.Header as string)?.Contains("Desk MX Master") == true),
                    "Right-clicking a device chip should surface 'Inspect <Alias>' action");

                // Toggle Expand on Hover OFF -> verify click-to-expand toggles Activity-Ring Island open/closed!
                FindMenuItem(menu1, "ExpandOnHover").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                PumpWpfLayout(win);
                Assert(!strip.IsExpandOnHoverEnabled && !win.SettingsPanelView!.IsStripExpandOnHoverChecked,
                    "Disabling Expand on Hover from context menu must sync to SettingsView");
                strip.ClickStripBackground();
                PumpWpfLayout(island);
                Assert(strip.IsRadialIslandVisible, "When Expand on Hover is OFF, clicking the Mini Pill must open the Activity-Ring Island");
                strip.ClickDeviceChip(0);
                Assert(!strip.IsRadialIslandVisible, "When Expand on Hover is OFF, clicking the Mini Pill again must collapse the Activity-Ring Island");

                // Re-enable Expand on Hover from SettingsView
                win.SettingsPanelView!.SetInlineStripExpandOnHover(true);
                PumpWpfLayout(win);
                Assert(strip.IsExpandOnHoverEnabled, "Re-enabling Expand on Hover from SettingsView must live-sync to strip");

                var menuFloat = strip.BuildQuickContextMenu();
                FindMenuItem(menuFloat, "ModeFloating").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                PumpWpfLayout(win);
                PumpWpfLayout(strip);

                Assert(strip.IsFloatingMode, "Mini-HUD should enter Free-Floating mode after clicking 'Mode: Free-Floating Mini-HUD'");
                Assert(win.SettingsPanelView.IsStripFloatingModeSelected, "SettingsView should live-sync Free-Floating radio selection");

                // 4. 2D Cross-Monitor Drag onto 150%-DPI Secondary Monitor (DISPLAY2) + Magnetic Corner Snapping
                double deltaToDisplay2X = (-6200.0) - strip.Left;
                double deltaToDisplay2Y = 420.0 - strip.Top;
                Assert(strip.TryDragByDip(deltaToDisplay2X, deltaToDisplay2Y), "2D drag onto DISPLAY2 should succeed when unlocked");
                PumpWpfLayout(strip);
                Assert(strip.ActiveMonitorId == "DISPLAY2"
                       && Math.Abs(strip.Left - (-6200.0)) < 1.0
                       && Math.Abs(strip.Top - 420.0) < 1.0,
                    $"Expected Mini-HUD at (-6200, 420) on DISPLAY2, got ({strip.Left}, {strip.Top}) on {strip.ActiveMonitorId}");

                // Drag within 8 DIP of DISPLAY2's bottom-right WorkArea corner -> must magnetically snap to exact edge margin!
                double nearRightEdge = (screen2.WorkAreaDip.Right - strip.ActualWidth - TaskbarEnvironmentService.MiniHudEdgeMarginDip) - 7.0;
                double nearBottomEdge = (screen2.WorkAreaDip.Bottom - strip.ActualHeight - TaskbarEnvironmentService.MiniHudEdgeMarginDip) - 8.0;
                Assert(strip.TryDragByDip(nearRightEdge - strip.Left, nearBottomEdge - strip.Top), "Corner snap drag should succeed");
                PumpWpfLayout(strip);
                Assert(strip.LastPlacement.SnappedToEdge
                       && Math.Abs(strip.Left - (screen2.WorkAreaDip.Right - strip.ActualWidth - TaskbarEnvironmentService.MiniHudEdgeMarginDip)) < 0.6
                       && Math.Abs(strip.Top - (screen2.WorkAreaDip.Bottom - strip.ActualHeight - TaskbarEnvironmentService.MiniHudEdgeMarginDip)) < 0.6,
                    $"Magnetic corner snap failed on DISPLAY2: placement={strip.LastPlacement}");

                // Mixed-DPI & Light/Dark layout synchronization check (zero 1px clipping or collapse)
                strip.SynchronizeDpiLayout();
                ThemeManager.SetPreference(AppThemePreference.Light);
                strip.ShowRadialIsland();
                PumpWpfLayout(strip);
                PumpWpfLayout(island);
                Assert(strip.ActualHeight is >= 25.5 and <= 27.5 && strip.ActualWidth >= 120.0,
                    $"Mixed-DPI / Light-theme strip layout clipped: {strip.ActualWidth}x{strip.ActualHeight}");
                strip.HideRadialIsland();
                ThemeManager.SetPreference(AppThemePreference.Dark);
                PumpWpfLayout(strip);

                // 5. Lock Position toggle & persistence verification
                double lockedLeft = strip.Left;
                double lockedTop = strip.Top;
                var menuLock = strip.BuildQuickContextMenu();
                FindMenuItem(menuLock, "LockPosition").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                PumpWpfLayout(win);

                Assert(strip.IsPositionLocked && win.SettingsPanelView.IsStripPositionLockedChecked,
                    "Lock Position should activate on strip and sync to SettingsView");
                Assert(!strip.TryDragByDip(-500.0, -300.0), "Dragging MUST be blocked while Lock Position is enabled");
                Assert(Math.Abs(strip.Left - lockedLeft) < 0.05 && Math.Abs(strip.Top - lockedTop) < 0.05,
                    "Locked Mini-HUD coordinates must not move on attempted drag");

                settingsSvc.Flush();
                var persistedFloating = settingsSvc.Load();
                Assert(persistedFloating.IsMiniHudFloating
                       && persistedFloating.InlineStripLockPosition
                       && persistedFloating.InlineStripExpandOnHover
                       && persistedFloating.MiniHudMonitorId == "DISPLAY2"
                       && persistedFloating.MiniHudFloatingLeftDip.HasValue
                       && persistedFloating.MiniHudFloatingTopDip.HasValue,
                    "settings.json must persist Floating mode, LockPosition, ExpandOnHover, MonitorId=DISPLAY2, and logical X/Y");

                // 6. Disconnected-Monitor & Shrunk-Resolution Bounds Clamping (zero off-screen stranding!)
                // 6a. Unplug DISPLAY2 -> must recover inside DISPLAY1 WorkArea!
                activeScreens = new List<ScreenGeometry> { screen1, screen3 };
                win.HandleShellGeometryChanged();
                PumpWpfLayout(strip);
                Assert(strip.ActiveMonitorId == "DISPLAY1"
                       && strip.LastPlacement.WasClampedOrRecovered
                       && strip.Left >= screen1.WorkAreaDip.Left
                       && strip.Left + strip.ActualWidth <= screen1.WorkAreaDip.Right
                       && strip.Top >= screen1.WorkAreaDip.Top
                       && strip.Top + strip.ActualHeight <= screen1.WorkAreaDip.Bottom,
                    $"Disconnected DISPLAY2 failed to clamp inside DISPLAY1 WorkArea: ({strip.Left}, {strip.Top}) on {strip.ActiveMonitorId}");

                // 6b. Reconnect DISPLAY2 -> automatically restores back to saved desk spot on DISPLAY2!
                activeScreens = new List<ScreenGeometry> { screen1, screen2, screen3 };
                win.HandleShellGeometryChanged();
                PumpWpfLayout(strip);
                Assert(strip.ActiveMonitorId == "DISPLAY2" && Math.Abs(strip.Left - lockedLeft) < 1.0,
                    $"Reconnected DISPLAY2 should restore saved monitor placement, got ({strip.Left}, {strip.Top}) on {strip.ActiveMonitorId}");

                // 6c. Unlock, drag onto negative-coordinate Left Monitor (DISPLAY3), then unplug DISPLAY3 -> clamps onto left edge of DISPLAY1
                win.SettingsPanelView.SetInlineStripLockPosition(false);
                PumpWpfLayout(win);
                Assert(!strip.IsPositionLocked, "Unlocking from SettingsView must unlock strip");
                Assert(strip.TryDragByDip((-10400.0) - strip.Left, 240.0 - strip.Top), "Drag onto left monitor DISPLAY3 failed");
                Assert(strip.ActiveMonitorId == "DISPLAY3", $"Expected DISPLAY3, got {strip.ActiveMonitorId}");

                activeScreens = new List<ScreenGeometry> { screen1 };
                win.HandleShellGeometryChanged();
                PumpWpfLayout(strip);
                Assert(strip.ActiveMonitorId == "DISPLAY1"
                       && strip.LastPlacement.WasClampedOrRecovered
                       && Math.Abs(strip.Left - (screen1.WorkAreaDip.Left + TaskbarEnvironmentService.MiniHudEdgeMarginDip)) < 1.0,
                    $"Disconnected left monitor DISPLAY3 failed to clamp onto left edge of DISPLAY1: Left={strip.Left}");

                // 7. 10-Device + 3 AirPods Pro Production-Scale Bento Stress Test & Extensible 3rd Ring Plug-In
                //    (5 charging / 5 discharging across interleaved categories on 1920px wide DISPLAY1, then shrunk to 1024x600!)
                var scaleFleet = new List<DeviceInfo>
                {
                    airpods, // Headphones #1 (AirPods Pro 3 - L/R/Case)
                    q11,     // Keyboard #1 (Charging)
                    mx4,     // Mouse #1 (Aliased "Desk MX Master")
                    new DeviceInfo
                    {
                        Id = "hud:app_travel", Name = "Travel AirPods Pro", Brand = "Apple", Category = DeviceCategory.Headphones,
                        State = DeviceConnectionState.Charging, BatteryPercent = 42, IsCharging = true,
                        LeftBatteryPercent = 42, IsLeftCharging = true, RightBatteryPercent = 45, IsRightCharging = true, CaseBatteryPercent = 88,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "airpods_pro_3", SortPriority = 14
                    },
                    new DeviceInfo
                    {
                        Id = "hud:xbox", Name = "Xbox Elite Series 2", Brand = "Microsoft", Category = DeviceCategory.Gamepad,
                        State = DeviceConnectionState.Charging, BatteryPercent = 64, IsCharging = true,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "gamepad_generic", SortPriority = 9
                    },
                    dav4,    // Mouse #2 (18% Low)
                    new DeviceInfo
                    {
                        Id = "hud:app_gym", Name = "Gym AirPods Pro", Brand = "Apple", Category = DeviceCategory.Headphones,
                        State = DeviceConnectionState.Connected, BatteryPercent = 9,
                        LeftBatteryPercent = 9, RightBatteryPercent = 12, CaseBatteryPercent = 5,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "airpods_pro_3", SortPriority = 40
                    },
                    new DeviceInfo
                    {
                        Id = "hud:k2", Name = "Keychron K2 HE", Brand = "Keychron", Category = DeviceCategory.Keyboard,
                        State = DeviceConnectionState.Connected, BatteryPercent = 91,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "keychron_q11_ultra", SortPriority = 22
                    },
                    new DeviceInfo
                    {
                        Id = "hud:mx3s", Name = "MX Master 3S", Brand = "Logitech", Category = DeviceCategory.Mouse,
                        State = DeviceConnectionState.Charging, BatteryPercent = 100, IsCharging = true,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "mx_master_3", SortPriority = 35
                    },
                    new DeviceInfo
                    {
                        Id = "hud:apmax_chg", Name = "AirPods Max Studio", Brand = "Apple", Category = DeviceCategory.Headphones,
                        State = DeviceConnectionState.Charging, BatteryPercent = 80, IsCharging = true,
                        ConnectionType = ConnectionType.Bluetooth, ConnectionLabel = "Bluetooth", IconKey = "airpods_max", SortPriority = 18
                    }
                };
                provider.NextDevices = scaleFleet;
                monitor.RefreshNowAsync().GetAwaiter().GetResult();
                strip.ShowRadialIsland();
                PumpWpfLayout(strip);
                PumpWpfLayout(island);

                // Resting pill stays razor-thin (6 grouped chips + "+4" overflow, <= 27.5 DIP high) while Island shows all 10 in 5x2 grid!
                Assert(strip.RenderedDeviceCount == 10
                       && strip.GetRenderedChipDevice(5) != null
                       && strip.GetRenderedChipDevice(6) == null
                       && strip.ActualHeight <= 27.5,
                    $"10-device resting Mini Pill must cap at 6 visible chips and stay <=27.5px tall, got count={strip.RenderedDeviceCount}, H={strip.ActualHeight}");
                Assert(island.RenderedTileCount == 10 && island.ActiveGridColumns == 5,
                    $"10-device Island on 1920px monitor must arrange into 5x2 Bento Grid, got count={island.RenderedTileCount}, cols={island.ActiveGridColumns}");

                // Every single tile (single-battery Mice AND 3 multi-component L/R/C AirPods Pros) must have identical rendered width!
                double minTileW = double.MaxValue;
                double maxTileW = double.MinValue;
                DeviceCategory prevCat = DeviceCategory.Mouse;
                int prevRank = 0;
                for (int i = 0; i < island.RenderedTileCount; i++)
                {
                    double tw = island.GetTileRenderedWidth(i);
                    minTileW = Math.Min(minTileW, tw);
                    maxTileW = Math.Max(maxTileW, tw);
                    var td = island.GetTileDevice(i)!;
                    int rank = MiniHudRingTelemetryEngine.GetCategoryGroupRank(td.Category);
                    Assert(rank >= prevRank, $"Island category grouping out of order at index {i}: {prevCat} -> {td.Category}");
                    prevCat = td.Category;
                    prevRank = rank;
                }
                Assert(minTileW >= 180.0 && (maxTileW - minTileW) < 0.5,
                    $"All 10 Bento tiles (including 3 AirPods Pros) must share equal width (~182 DIP), got min={minTileW:F1}, max={maxTileW:F1}");

                // Extensible 3rd Concentric Ring Plug-In Verification (BatteryHealthRingProvider)
                try
                {
                    MiniHudRingTelemetryEngine.Shared.RegisterProvider(new BatteryHealthRingProvider());
                    PumpWpfLayout(island);
                    Assert(island.ActiveRingsPerDevice == 3 && island.GetTileRingRatios(0).Count == 3,
                        $"Registering 3rd ring provider must render 3 concentric rings per device, got ActiveRings={island.ActiveRingsPerDevice}");
                }
                finally
                {
                    MiniHudRingTelemetryEngine.Shared.UnregisterProvider("battery_health");
                    PumpWpfLayout(island);
                }
                Assert(island.ActiveRingsPerDevice == 2, "Unregistering 3rd ring provider must restore 2-ring baseline");

                // 7b. Park near bottom-right of DISPLAY1, shrink resolution from 1920x1080 to 1024x600 -> both Pill AND 10-device Island clamp inside WorkArea & Island opens ABOVE pill!
                Assert(strip.TryDragByDip((-7350.0) - strip.Left, 960.0 - strip.Top), "Drag to bottom-right of DISPLAY1 failed");
                screen1 = screen1 with
                {
                    MonitorBoundsDip = new Rect(-9000, 0, 1024, 600),
                    WorkAreaDip = new Rect(-9000, 32, 1024, 568)
                };
                activeScreens = new List<ScreenGeometry> { screen1 };
                win.HandleShellGeometryChanged();
                strip.ShowRadialIsland();
                PumpWpfLayout(strip);
                PumpWpfLayout(island);

                Assert(strip.Left >= screen1.WorkAreaDip.Left
                       && strip.Left + strip.ActualWidth <= screen1.WorkAreaDip.Right
                       && strip.Top >= screen1.WorkAreaDip.Top
                       && strip.Top + strip.ActualHeight <= screen1.WorkAreaDip.Bottom,
                    $"Shrunk 1024x600 resolution failed to clamp Mini-HUD inside WorkArea: ({strip.Left}, {strip.Top}, {strip.ActualWidth}x{strip.ActualHeight})");
                Assert(island.LastPlacement.OpensUpward && island.Top + island.ActualHeight <= strip.Top + 0.5
                       && island.Left >= screen1.WorkAreaDip.Left
                       && island.Left + island.ActualWidth <= screen1.WorkAreaDip.Right,
                    $"10-device Island on shrunk 1024x600 lower-half pill must open upward & stay strictly inside WorkArea: island=({island.Left},{island.Top},{island.ActualWidth}x{island.ActualHeight}), strip.Top={strip.Top}, work={screen1.WorkAreaDip}");

                // 8. Interactive Island Tile & Resting Chip Click -> DeviceDetailView
                Assert(island.ClickDeviceTile(0), "ClickDeviceTile(0) failed");
                PumpWpfLayout(win);
                Assert(!strip.IsRadialIslandVisible
                       && win.SelectedDevice != null && win.SelectedDevice.Id == "hud:mx4"
                       && win.DetailView != null && win.DetailView.IsVisible
                       && win.DetailView.DisplayedTitleText == "Desk MX Master",
                    $"Clicking Island tile 0 must close Island and open Desk MX Master in DeviceDetailView, got '{win.SelectedDevice?.DisplayName}'");

                // Direct chip click on resting pill (while Expand on Hover is ON) also inspects device —
                // even when upgraded settings.json still holds legacy v2.0.x InlineStripClickAction="ToggleFlyout"
                var legacyClickSettings = win.CurrentSettings.Clone();
                legacyClickSettings.InlineStripClickAction = AppSettings.StripClickToggleFlyout;
                win.ApplySettings(legacyClickSettings, persist: false);
                PumpWpfLayout(strip);
                Assert(strip.ClickDeviceChip(3), "ClickDeviceChip(3) failed");
                PumpWpfLayout(win);
                Assert(win.SelectedDevice != null && win.SelectedDevice.Id == "hud:q11",
                    $"Clicking resting chip 3 (even with legacy ToggleFlyout setting) must switch DeviceDetailView to Keychron Q11, got '{win.SelectedDevice?.Id}'");

                // Reset Position via right-click menu
                var menuReset = strip.BuildQuickContextMenu();
                var resetItem = FindMenuItem(menuReset, "ResetPosition");
                Assert(resetItem.IsEnabled, "Reset Position menu item should be enabled after custom drag");
                resetItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                PumpWpfLayout(strip);
                settingsSvc.Flush();
                Assert(!settingsSvc.Load().HasCustomStripPosition, "Reset Position must clear persisted floating coordinates");

                // 9. < 50 ms update latency (with 10-device Pill + Island BOTH live!) & Gate 5 GPU Hygiene (0 DropShadowEffects on Pill + Island)
                strip.ShowRadialIsland();
                PumpWpfLayout(island);
                double totalTickMs = 0;
                for (int iter = 0; iter < 5; iter++)
                {
                    q11.BatteryPercent = 55 + iter;
                    airpods.CaseBatteryPercent = 71 + iter;
                    var sw = Stopwatch.StartNew();
                    monitor.RefreshNowAsync().GetAwaiter().GetResult();
                    PumpWpfLayout(strip);
                    PumpWpfLayout(island);
                    sw.Stop();
                    totalTickMs += sw.Elapsed.TotalMilliseconds;
                }
                double avgFloatingTickMs = totalTickMs / 5.0;
                Assert(avgFloatingTickMs < MaxOpenAndScanBudgetMs,
                    $"10-device Mini-HUD + Activity-Ring Island update avg {avgFloatingTickMs:F2} ms exceeded < {MaxOpenAndScanBudgetMs} ms budget");

                var stripBorders = FindVisualChildren<System.Windows.Controls.Border>(strip);
                var islandBorders = FindVisualChildren<System.Windows.Controls.Border>(island);
                Assert(stripBorders.All(b => b.Effect == null) && islandBorders.All(b => b.Effect == null),
                    "Both Mini-HUD pill and Activity-Ring Island must maintain 0 GPU DropShadowEffects (Gate 5)");

                // Hide Mini-HUD via right-click menu -> closes both Pill and Island cleanly
                var menuHide = strip.BuildQuickContextMenu();
                FindMenuItem(menuHide, "HideStrip").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Assert(win.InlineStrip == null && !win.CurrentSettings.InlineBatteryStripEnabled && !island.IsVisible,
                    "Hide Mini-HUD Strip must close both Pill and Island and persist disabled state");

                return $"3-mon mixed-DPI OK, category-grouped 26px pill + 10-dev (3xAirPods) clean-canvas 2/3-ring Island OK, 100%-Max dual-closed OK, tick={avgFloatingTickMs:F2}ms (<50ms), 0 effects";
            }
            finally
            {
                win.CloseForTest();
            }
        }
        finally
        {
            ThemeManager.SetPreference(AppThemePreference.System);
            try { if (File.Exists(tempSettingsPath)) File.Delete(tempSettingsPath); } catch { }
        }
    }

    private static void AwaitWithDispatcherPump(Task task)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static bool WaitWithDispatcherPump(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(15),
                DispatcherPriority.Background,
                (_, _) => frame.Continue = false,
                Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        return condition();
    }

    private static MainWindow CreateOffscreenWindow(DeviceMonitorService monitor)
    {
        return new MainWindow(monitor, autoStartMonitor: false, createTrayIcon: false)
        {
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
    }

    private static List<DeviceInfo> BuildSimulatedDevices(int connectedCount, int chargingCount, int inactiveCount)
    {
        var list = new List<DeviceInfo>(connectedCount + inactiveCount);
        string[] iconKeys = { "mx_master_4", "mx_master_3", "deathadder_v4_pro", "keychron_q11_ultra", "airpods_max", "mx_master_3_mac" };
        string[] brands = { "Logitech", "Logitech", "Razer", "Keychron", "Apple", "Logitech" };
        DeviceCategory[] cats = { DeviceCategory.Mouse, DeviceCategory.Mouse, DeviceCategory.Mouse, DeviceCategory.Keyboard, DeviceCategory.Headphones, DeviceCategory.Mouse };
        ConnectionType[] conns = { ConnectionType.LogiBolt, ConnectionType.Bluetooth, ConnectionType.RazerHyperPolling, ConnectionType.KeychronUltraLink, ConnectionType.Bluetooth, ConnectionType.Bluetooth };
        string[] connLabels = { "Logi Bolt Receiver", "Bluetooth", "Razer HyperPolling Dongle", "Keychron Ultra-Link 8K", "Bluetooth", "Bluetooth" };

        for (int i = 0; i < connectedCount; i++)
        {
            int template = i % iconKeys.Length;
            bool isChg = i < chargingCount;
            list.Add(new DeviceInfo
            {
                Id = $"sim:active:{i:D2}",
                Name = $"Wireless Device {i + 1:D2}",
                Brand = brands[template],
                Category = cats[template],
                State = isChg ? DeviceConnectionState.Charging : DeviceConnectionState.Connected,
                BatteryPercent = 30 + ((i * 11) % 65),
                IsCharging = isChg,
                ConnectionType = conns[template],
                ConnectionLabel = connLabels[template],
                IconKey = iconKeys[template],
                RelativeMaxCapacityPercent = i % 3 == 0 ? 92 : (i % 3 == 1 ? 74 : null),
                ChargeCycleCount = i % 3 == 0 ? 45 + i * 10 : (i % 3 == 1 ? 310 + i : null),
                DesignedCycleCount = i % 3 == 0 ? 500 : null,
                SortPriority = 10 + i
            });
        }

        for (int i = 0; i < inactiveCount; i++)
        {
            int template = i % iconKeys.Length;
            list.Add(new DeviceInfo
            {
                Id = $"sim:inactive:{i:D2}",
                Name = $"Inactive Device {i + 1:D2}",
                Brand = brands[template],
                Category = cats[template],
                State = DeviceConnectionState.Inactive,
                BatteryPercent = null,
                IsCharging = false,
                ConnectionType = conns[template],
                ConnectionLabel = connLabels[template],
                IconKey = iconKeys[template],
                SortPriority = 100 + i
            });
        }

        return list;
    }

    private static void PumpWpfLayout(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        if (root == null) return found;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is T match) found.Add(match);
                queue.Enqueue(child);
            }
        }
        return found;
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        int idx = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }

    private static void EnsureDotNetRoot(ProcessStartInfo psi)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_ROOT")))
            return;

        string localDotnet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "dotnet");
        if (Directory.Exists(localDotnet))
        {
            psi.Environment["DOTNET_ROOT"] = localDotnet;
        }
    }

    private static void PrintReport(List<TestResult> results)
    {
        Console.WriteLine();
        Console.WriteLine("====================================================================================");
        Console.WriteLine(" Show All Batteries — End-to-End Performance & Resource Verification Report");
        Console.WriteLine("====================================================================================");
        foreach (var r in results)
        {
            string status = r.Passed ? "[PASS]" : "[FAIL]";
            Console.WriteLine($"{status} {r.Name}");
            Console.WriteLine($"       {r.MetricSummary}");
            if (!r.Passed && !string.IsNullOrWhiteSpace(r.Error))
            {
                Console.WriteLine($"       ERROR: {r.Error}");
            }
        }
        int passed = results.Count(r => r.Passed);
        Console.WriteLine("------------------------------------------------------------------------------------");
        Console.WriteLine($" Summary: {passed}/{results.Count} E2E performance gates passed.");
        Console.WriteLine("====================================================================================");
        Console.WriteLine();
    }
}
