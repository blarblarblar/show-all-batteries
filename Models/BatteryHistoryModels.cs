using System.Text.Json.Serialization;

namespace ShowAllBatteries.Models;

/// <summary>
/// Compact persisted battery reading point. Short JSON property names keep 30-day logs lightweight.
/// </summary>
public readonly record struct BatterySample(
    [property: JsonPropertyName("t")] DateTime TimestampUtc,
    [property: JsonPropertyName("p")] int Percent,
    [property: JsonPropertyName("c")] bool IsCharging);

/// <summary>
/// Compact persisted PC suspend/resume boundary so multi-hour sleep gaps do not distort
/// observed active discharge rates or discharge ETAs.
/// </summary>
public readonly record struct SystemSleepGap(
    [property: JsonPropertyName("s")] DateTime SuspendUtc,
    [property: JsonPropertyName("r")] DateTime ResumeUtc);

public enum BatteryHistoryRange
{
    Hours24,
    Days7,
    Days30
}

/// <summary>
/// Computed runtime, drain-rate, and charging-cadence insights derived from a device's recorded history.
/// </summary>
public sealed class BatteryInsights
{
    public string? DischargeEtaText { get; init; }
    public double? DrainPercentPerHour { get; init; }
    public string DrainRateDisplayText { get; init; } = "Collecting data";
    public string DrainRateSubtitle { get; init; } = "Needs a few battery drops to estimate";
    public DateTime? LastChargedUtc { get; init; }
    public string LastChargedDisplayText { get; init; } = "Not recorded";
    public string LastChargedSubtitle { get; init; } = "Will update after next charge";
    public double? AverageHoursBetweenCharges { get; init; }
    public string ChargeCadenceDisplayText { get; init; } = "Not enough data";
    public int SampleCount { get; init; }
}
