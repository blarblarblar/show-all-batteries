using System.Collections.Concurrent;
using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

/// <summary>
/// Estimates remaining time until 100% charge using a realistic Li-ion CC/CV
/// charge curve baseline per device, dynamically refined by observed live charge rate.
/// </summary>
public class ChargingEtaEstimator
{
    private sealed class ChargeTracker
    {
        public int StartPercent;
        public DateTime StartTimeUtc;
        public int LastPercent;
        public DateTime LastChangeTimeUtc;
        public double? ObservedPercentPerMinute;
    }

    private readonly ConcurrentDictionary<string, ChargeTracker> _trackers = new();

    public string? GetChargingTooltip(DeviceInfo device)
    {
        if (!device.IsChargingState)
        {
            _trackers.TryRemove(device.Id, out _);
            return null;
        }

        if (!device.BatteryPercent.HasValue)
            return "Charging — estimating time remaining...";

        int pct = Math.Clamp(device.BatteryPercent.Value, 0, 100);
        if (pct >= 100)
            return "Fully charged (100%)";

        var now = DateTime.UtcNow;
        var tracker = _trackers.AddOrUpdate(
            device.Id,
            _ => new ChargeTracker
            {
                StartPercent = pct,
                StartTimeUtc = now,
                LastPercent = pct,
                LastChangeTimeUtc = now
            },
            (_, existing) =>
            {
                if (pct > existing.LastPercent)
                {
                    double elapsedMin = (now - existing.StartTimeUtc).TotalMinutes;
                    int gained = pct - existing.StartPercent;
                    if (elapsedMin >= 0.5 && gained >= 1)
                    {
                        existing.ObservedPercentPerMinute = gained / elapsedMin;
                    }
                    existing.LastPercent = pct;
                    existing.LastChangeTimeUtc = now;
                }
                else if (pct < existing.LastPercent - 2)
                {
                    existing.StartPercent = pct;
                    existing.StartTimeUtc = now;
                    existing.LastPercent = pct;
                    existing.LastChangeTimeUtc = now;
                    existing.ObservedPercentPerMinute = null;
                }
                return existing;
            });

        double estimatedMinutes = EstimateMinutesRemaining(device, pct, tracker.ObservedPercentPerMinute);
        int rounded = Math.Max(1, (int)Math.Round(estimatedMinutes));

        if (rounded >= 60)
        {
            int hours = rounded / 60;
            int mins = rounded % 60;
            return mins > 0
                ? $"~{hours} hr {mins} min until fully charged"
                : $"~{hours} hr until fully charged";
        }

        return $"~{rounded} min until fully charged";
    }

    private static double EstimateMinutesRemaining(DeviceInfo device, int currentPct, double? observedRate)
    {
        int remainingPct = 100 - currentPct;

        // Realistic full-charge (0 -> 100%) baselines in minutes for each device class
        double baselineFullChargeMinutes = GetBaselineFullChargeMinutes(device);

        // Li-ion CC/CV taper: 0-80% takes ~60% of total time; 80-100% trickle takes ~40% of total time.
        double baselineMinutes;
        if (currentPct < 80)
        {
            double ccPortion = (80 - currentPct) / 80.0 * (baselineFullChargeMinutes * 0.60);
            double cvPortion = baselineFullChargeMinutes * 0.40;
            baselineMinutes = ccPortion + cvPortion;
        }
        else
        {
            baselineMinutes = (100 - currentPct) / 20.0 * (baselineFullChargeMinutes * 0.40);
        }

        if (observedRate.HasValue && observedRate.Value > 0.05 && observedRate.Value < 10.0)
        {
            // Apply mild CV slowdown factor if we haven't entered trickle phase yet
            double cvFactor = currentPct < 80 ? 1.15 : 1.0;
            double liveEstimate = (remainingPct / observedRate.Value) * cvFactor;
            // Blend 65% live observation + 35% baseline for smooth stability
            return (liveEstimate * 0.65) + (baselineMinutes * 0.35);
        }

        return baselineMinutes;
    }

    private static double GetBaselineFullChargeMinutes(DeviceInfo device)
    {
        string name = device.Name.ToLowerInvariant();
        if (name.Contains("mx master")) return 120;      // ~2 hrs USB-C fast charge
        if (name.Contains("deathadder")) return 90;      // ~1.5 hrs lightweight esports mouse
        if (name.Contains("keychron") || name.Contains("q11")) return 180; // ~3 hrs dual-half / large keyboard battery
        if (name.Contains("airpods pro")) return 60;     // ~1 hr fast charge in MagSafe case / USB-C
        if (name.Contains("airpods max")) return 120;    // ~2 hrs Apple AirPods Max
        return device.Category switch
        {
            DeviceCategory.Mouse => 105,
            DeviceCategory.Keyboard => 180,
            DeviceCategory.Headphones => 120,
            _ => 120
        };
    }
}
