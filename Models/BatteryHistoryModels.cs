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

/// <summary>
/// Lightweight last-known device metadata &amp; battery snapshot persisted alongside battery history
/// so recently disconnected or sleeping devices can be surfaced cleanly (including across app restarts).
/// </summary>
public sealed class RecentDeviceSnapshot
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("brand")]
    public string Brand { get; set; } = string.Empty;

    [JsonPropertyName("cat")]
    public DeviceCategory Category { get; set; } = DeviceCategory.Generic;

    [JsonPropertyName("conn")]
    public ConnectionType ConnectionType { get; set; } = ConnectionType.WirelessReceiver;

    [JsonPropertyName("connLabel")]
    public string ConnectionLabel { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string IconKey { get; set; } = "generic";

    [JsonPropertyName("color")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ColorName { get; set; }

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HardwareModelCode { get; set; }

    [JsonPropertyName("pct")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BatteryPercent { get; set; }

    [JsonPropertyName("l")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LeftBatteryPercent { get; set; }

    [JsonPropertyName("r")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RightBatteryPercent { get; set; }

    [JsonPropertyName("case")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CaseBatteryPercent { get; set; }

    [JsonPropertyName("cap")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RelativeMaxCapacityPercent { get; set; }

    [JsonPropertyName("cyc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ChargeCycleCount { get; set; }

    [JsonPropertyName("dcyc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DesignedCycleCount { get; set; }

    [JsonPropertyName("prio")]
    public int SortPriority { get; set; } = 100;

    [JsonPropertyName("seen")]
    public DateTime LastSeenUtc { get; set; }

    public RecentDeviceSnapshot Clone() => new()
    {
        Id = Id,
        Name = Name,
        Brand = Brand,
        Category = Category,
        ConnectionType = ConnectionType,
        ConnectionLabel = ConnectionLabel,
        IconKey = IconKey,
        ColorName = ColorName,
        HardwareModelCode = HardwareModelCode,
        BatteryPercent = BatteryPercent,
        LeftBatteryPercent = LeftBatteryPercent,
        RightBatteryPercent = RightBatteryPercent,
        CaseBatteryPercent = CaseBatteryPercent,
        RelativeMaxCapacityPercent = RelativeMaxCapacityPercent,
        ChargeCycleCount = ChargeCycleCount,
        DesignedCycleCount = DesignedCycleCount,
        SortPriority = SortPriority,
        LastSeenUtc = LastSeenUtc
    };
}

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
