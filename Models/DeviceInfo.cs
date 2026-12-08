using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShowAllBatteries.Models;

public class DeviceInfo : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string? _customAlias;
    private string _brand = string.Empty;
    private DeviceCategory _category = DeviceCategory.Generic;
    private DeviceConnectionState _state = DeviceConnectionState.Inactive;
    private int? _batteryPercent;
    private bool _isCharging;
    private int? _leftBatteryPercent;
    private bool _isLeftCharging;
    private int? _rightBatteryPercent;
    private bool _isRightCharging;
    private int? _caseBatteryPercent;
    private bool _isCaseCharging;
    private ConnectionType _connectionType = ConnectionType.WirelessReceiver;
    private string _connectionLabel = string.Empty;
    private string _iconKey = "generic";
    private string? _colorName;
    private string? _hardwareModelCode;
    private string? _chargingEtaTooltip;
    private string? _dischargeEtaText;
    private string? _statusDetail;
    private DateTime? _lastSeenUtc;
    private string? _lastSeenText;
    private DateTime _lastUpdated = DateTime.UtcNow;
    private int? _relativeMaxCapacityPercent;
    private int? _chargeCycleCount;
    private int? _designedCycleCount;
    private BatteryHealthLevel? _reportedBatteryHealth;

    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// Underlying hardware / provider device name (e.g. "MX Master 4").
    /// Preserved intact even when a user sets <see cref="CustomAlias"/> so icon resolution,
    /// hardware catalogs, companion app detection, deduplication, and battery history keys never break.
    /// </summary>
    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                if (_customAlias != null && string.Equals(_customAlias, _name.Trim(), StringComparison.Ordinal))
                {
                    _customAlias = null;
                    OnPropertyChanged(nameof(CustomAlias));
                    OnPropertyChanged(nameof(HasCustomAlias));
                }
                OnPropertyChanged(nameof(HardwareName));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    /// <summary>
    /// Explicit read-only alias for the underlying hardware name (<see cref="Name"/>).
    /// </summary>
    public string HardwareName => _name;

    /// <summary>
    /// Optional user-defined display alias. Normalized/trimmed; null when using the default hardware name.
    /// </summary>
    public string? CustomAlias
    {
        get => _customAlias;
        set
        {
            string? normalized = AppSettings.NormalizeAlias(value);
            if (normalized != null && !string.IsNullOrEmpty(_name)
                && string.Equals(normalized, _name.Trim(), StringComparison.Ordinal))
            {
                normalized = null;
            }

            if (SetField(ref _customAlias, normalized))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(HasCustomAlias));
            }
        }
    }

    /// <summary>
    /// User-facing device name: returns <see cref="CustomAlias"/> when set, otherwise <see cref="Name"/>.
    /// </summary>
    public string DisplayName => _customAlias ?? _name;

    /// <summary>
    /// True when a custom user alias is active and differs from the underlying hardware name.
    /// </summary>
    public bool HasCustomAlias => _customAlias != null;

    public string Brand
    {
        get => _brand;
        set => SetField(ref _brand, value);
    }

    public DeviceCategory Category
    {
        get => _category;
        set => SetField(ref _category, value);
    }

    public DeviceConnectionState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(StateDisplayText));
                OnPropertyChanged(nameof(IsInactive));
                OnPropertyChanged(nameof(IsChargingState));
                OnPropertyChanged(nameof(IsConnectedOrCharging));
                OnPropertyChanged(nameof(IsLowBattery));
                OnPropertyChanged(nameof(IsCriticalBattery));
                OnPropertyChanged(nameof(EffectiveEtaText));
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
                OnPropertyChanged(nameof(FlyoutSubtitleText));
                OnPropertyChanged(nameof(ChargeLevelCaptionText));
            }
        }
    }

    public int? BatteryPercent
    {
        get => _batteryPercent;
        set
        {
            if (SetField(ref _batteryPercent, value))
            {
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(HasBatteryReading));
                OnPropertyChanged(nameof(IsLowBattery));
                OnPropertyChanged(nameof(IsCriticalBattery));
            }
        }
    }

    public bool IsCharging
    {
        get => _isCharging;
        set
        {
            if (SetField(ref _isCharging, value))
            {
                OnPropertyChanged(nameof(StateDisplayText));
                OnPropertyChanged(nameof(IsChargingState));
                OnPropertyChanged(nameof(EffectiveEtaText));
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
                OnPropertyChanged(nameof(FlyoutSubtitleText));
            }
        }
    }

    public ConnectionType ConnectionType
    {
        get => _connectionType;
        set => SetField(ref _connectionType, value);
    }

    public string ConnectionLabel
    {
        get => _connectionLabel;
        set
        {
            if (SetField(ref _connectionLabel, value))
            {
                OnPropertyChanged(nameof(FlyoutSubtitleText));
            }
        }
    }

    public string IconKey
    {
        get => _iconKey;
        set => SetField(ref _iconKey, value);
    }

    /// <summary>
    /// Official manufacturer colorway name when resolved from hardware IDs (e.g. "Space Gray", "Silver", "Black", "Creator Edition").
    /// </summary>
    public string? ColorName
    {
        get => _colorName;
        set
        {
            if (SetField(ref _colorName, value))
            {
                OnPropertyChanged(nameof(VariantSummaryText));
            }
        }
    }

    /// <summary>
    /// Manufacturer model / SKU / hardware identifier (e.g. "MGYH3AM", "910-007560", "MX2400SER", "PID 00BF").
    /// </summary>
    public string? HardwareModelCode
    {
        get => _hardwareModelCode;
        set
        {
            if (SetField(ref _hardwareModelCode, value))
            {
                OnPropertyChanged(nameof(VariantSummaryText));
            }
        }
    }

    public string? VariantSummaryText =>
        !string.IsNullOrWhiteSpace(ColorName) && !string.IsNullOrWhiteSpace(HardwareModelCode)
            ? $"{ColorName} • {HardwareModelCode}"
            : !string.IsNullOrWhiteSpace(ColorName)
                ? ColorName
                : !string.IsNullOrWhiteSpace(HardwareModelCode)
                    ? HardwareModelCode
                    : null;

    public string? ChargingEtaTooltip
    {
        get => _chargingEtaTooltip;
        set
        {
            if (SetField(ref _chargingEtaTooltip, value))
            {
                OnPropertyChanged(nameof(EffectiveEtaText));
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
                OnPropertyChanged(nameof(FlyoutSubtitleText));
            }
        }
    }

    public string? DischargeEtaText
    {
        get => _dischargeEtaText;
        set
        {
            if (SetField(ref _dischargeEtaText, value))
            {
                OnPropertyChanged(nameof(EffectiveEtaText));
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
                OnPropertyChanged(nameof(FlyoutSubtitleText));
            }
        }
    }

    public string? StatusDetail
    {
        get => _statusDetail;
        set
        {
            if (SetField(ref _statusDetail, value))
            {
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
            }
        }
    }

    /// <summary>
    /// UTC timestamp when an inactive device was last observed connected/active.
    /// </summary>
    public DateTime? LastSeenUtc
    {
        get => _lastSeenUtc;
        set => SetField(ref _lastSeenUtc, value);
    }

    /// <summary>
    /// Human-readable relative last-seen text for recently inactive devices (e.g. "Last seen 12 min ago").
    /// </summary>
    public string? LastSeenText
    {
        get => _lastSeenText;
        set
        {
            if (SetField(ref _lastSeenText, value))
            {
                OnPropertyChanged(nameof(StateDisplayText));
                OnPropertyChanged(nameof(EffectiveBatteryTooltip));
                OnPropertyChanged(nameof(FlyoutSubtitleText));
            }
        }
    }

    public int? LeftBatteryPercent
    {
        get => _leftBatteryPercent;
        set
        {
            if (SetField(ref _leftBatteryPercent, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public bool IsLeftCharging
    {
        get => _isLeftCharging;
        set
        {
            if (SetField(ref _isLeftCharging, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public int? RightBatteryPercent
    {
        get => _rightBatteryPercent;
        set
        {
            if (SetField(ref _rightBatteryPercent, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public bool IsRightCharging
    {
        get => _isRightCharging;
        set
        {
            if (SetField(ref _isRightCharging, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public int? CaseBatteryPercent
    {
        get => _caseBatteryPercent;
        set
        {
            if (SetField(ref _caseBatteryPercent, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public bool IsCaseCharging
    {
        get => _isCaseCharging;
        set
        {
            if (SetField(ref _isCaseCharging, value))
            {
                NotifySubBatteryPropertiesChanged();
            }
        }
    }

    public bool HasSubBatteries =>
        LeftBatteryPercent.HasValue || RightBatteryPercent.HasValue || CaseBatteryPercent.HasValue;

    public bool HasCaseBattery => CaseBatteryPercent.HasValue;

    public string LeftBatteryDisplayText => LeftBatteryPercent.HasValue ? $"{LeftBatteryPercent.Value}%" : "--";
    public string RightBatteryDisplayText => RightBatteryPercent.HasValue ? $"{RightBatteryPercent.Value}%" : "--";
    public string CaseBatteryDisplayText => CaseBatteryPercent.HasValue ? $"{CaseBatteryPercent.Value}%" : "--";

    public string? SubBatteryCompactSummary
    {
        get
        {
            if (!HasSubBatteries) return null;
            var parts = new List<string>(3);
            if (LeftBatteryPercent.HasValue)
                parts.Add($"L {LeftBatteryPercent.Value}%{(IsLeftCharging ? "⚡" : "")}");
            if (RightBatteryPercent.HasValue)
                parts.Add($"R {RightBatteryPercent.Value}%{(IsRightCharging ? "⚡" : "")}");
            if (CaseBatteryPercent.HasValue)
                parts.Add($"Case {CaseBatteryPercent.Value}%{(IsCaseCharging ? "⚡" : "")}");
            return parts.Count > 0 ? string.Join(" · ", parts) : null;
        }
    }

    private void NotifySubBatteryPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasSubBatteries));
        OnPropertyChanged(nameof(HasCaseBattery));
        OnPropertyChanged(nameof(LeftBatteryDisplayText));
        OnPropertyChanged(nameof(RightBatteryDisplayText));
        OnPropertyChanged(nameof(CaseBatteryDisplayText));
        OnPropertyChanged(nameof(SubBatteryCompactSummary));
        OnPropertyChanged(nameof(EffectiveBatteryTooltip));
        OnPropertyChanged(nameof(FlyoutSubtitleText));
    }

    public string? EffectiveEtaText => IsInactive ? null : (IsChargingState ? ChargingEtaTooltip : DischargeEtaText);
    public string? EffectiveBatteryTooltip
    {
        get
        {
            if (IsInactive)
            {
                string? lastKnown = !string.IsNullOrWhiteSpace(LastSeenText)
                    ? (HasBatteryReading ? $"Last known battery ({LastSeenText})" : LastSeenText)
                    : StatusDetail;
                string? inactiveSub = SubBatteryCompactSummary;
                if (!string.IsNullOrWhiteSpace(inactiveSub) && !string.IsNullOrWhiteSpace(lastKnown))
                    return $"{inactiveSub}\n{lastKnown}";
                return !string.IsNullOrWhiteSpace(inactiveSub) ? inactiveSub : lastKnown;
            }

            string? primary = IsChargingState ? ChargingEtaTooltip : (DischargeEtaText ?? StatusDetail);
            string? sub = SubBatteryCompactSummary;
            if (!string.IsNullOrWhiteSpace(sub) && !string.IsNullOrWhiteSpace(primary))
                return $"{sub}\n{primary}";
            return !string.IsNullOrWhiteSpace(sub) ? sub : primary;
        }
    }

    public string FlyoutSubtitleText
    {
        get
        {
            if (IsInactive)
            {
                if (HasSubBatteries && !string.IsNullOrWhiteSpace(SubBatteryCompactSummary))
                {
                    return !string.IsNullOrWhiteSpace(LastSeenText)
                        ? $"{LastSeenText} • {SubBatteryCompactSummary}"
                        : SubBatteryCompactSummary!;
                }
                return !string.IsNullOrWhiteSpace(LastSeenText)
                    ? LastSeenText!
                    : $"Inactive • {ConnectionLabel}";
            }

            if (HasSubBatteries && !string.IsNullOrWhiteSpace(SubBatteryCompactSummary))
            {
                return SubBatteryCompactSummary!;
            }
            return IsChargingState
                ? (ChargingEtaTooltip ?? "Charging")
                : (!string.IsNullOrWhiteSpace(DischargeEtaText) ? $"{ConnectionLabel} • {DischargeEtaText}" : ConnectionLabel);
        }
    }

    public DateTime LastUpdated
    {
        get => _lastUpdated;
        set
        {
            if (SetField(ref _lastUpdated, value))
            {
                OnPropertyChanged(nameof(LastUpdatedDisplayText));
            }
        }
    }

    /// <summary>
    /// Remaining maximum battery capacity relative to factory-new (0–100%), when reported by hardware.
    /// </summary>
    public int? RelativeMaxCapacityPercent
    {
        get => _relativeMaxCapacityPercent;
        set
        {
            int? clamped = value.HasValue ? Math.Clamp(value.Value, 0, 100) : null;
            if (SetField(ref _relativeMaxCapacityPercent, clamped))
            {
                NotifyBatteryHealthPropertiesChanged();
            }
        }
    }

    /// <summary>
    /// Cumulative number of full charge cycles completed, when reported by hardware.
    /// </summary>
    public int? ChargeCycleCount
    {
        get => _chargeCycleCount;
        set
        {
            int? sanitized = value.HasValue && value.Value >= 0 ? value.Value : null;
            if (SetField(ref _chargeCycleCount, sanitized))
            {
                OnPropertyChanged(nameof(HasChargeCycleCount));
                OnPropertyChanged(nameof(HasBatteryHealthData));
                OnPropertyChanged(nameof(ChargeCycleCountDisplayText));
                OnPropertyChanged(nameof(ChargeCycleSubtitle));
            }
        }
    }

    /// <summary>
    /// Optional manufacturer-rated cycle lifetime (e.g. from BLE GATT 0x2BEB), when reported by hardware.
    /// </summary>
    public int? DesignedCycleCount
    {
        get => _designedCycleCount;
        set
        {
            int? sanitized = value.HasValue && value.Value > 0 ? value.Value : null;
            if (SetField(ref _designedCycleCount, sanitized))
            {
                OnPropertyChanged(nameof(ChargeCycleSubtitle));
            }
        }
    }

    /// <summary>
    /// Optional explicit health tier if a device reports a categorical health status without a percentage.
    /// </summary>
    public BatteryHealthLevel? ReportedBatteryHealth
    {
        get => _reportedBatteryHealth;
        set
        {
            if (SetField(ref _reportedBatteryHealth, value))
            {
                NotifyBatteryHealthPropertiesChanged();
            }
        }
    }

    public static int LowBatteryThresholdPercent { get; private set; } = AppSettings.DefaultGentleThresholdPercent;
    public static int CriticalBatteryThresholdPercent { get; private set; } = AppSettings.DefaultCriticalThresholdPercent;

    public static void ConfigureThresholds(int lowThresholdPercent, int criticalThresholdPercent)
    {
        LowBatteryThresholdPercent = Math.Clamp(lowThresholdPercent, 10, 50);
        CriticalBatteryThresholdPercent = Math.Clamp(criticalThresholdPercent, 5, LowBatteryThresholdPercent - 1);
    }

    public void NotifyThresholdStateChanged()
    {
        OnPropertyChanged(nameof(IsLowBattery));
        OnPropertyChanged(nameof(IsCriticalBattery));
    }

    public int SortPriority { get; set; } = 100;

    public bool IsInactive => State == DeviceConnectionState.Inactive;
    public bool IsChargingState => !IsInactive && (State == DeviceConnectionState.Charging || IsCharging);
    public bool IsConnectedOrCharging => State != DeviceConnectionState.Inactive;
    public bool HasBatteryReading => BatteryPercent.HasValue && BatteryPercent.Value >= 0;
    public bool IsLowBattery => !IsInactive && BatteryPercent.HasValue && BatteryPercent.Value < LowBatteryThresholdPercent && !IsChargingState;
    public bool IsCriticalBattery => !IsInactive && BatteryPercent.HasValue && BatteryPercent.Value < CriticalBatteryThresholdPercent && !IsChargingState;
    public string ChargeLevelCaptionText => IsInactive ? "Last Known Charge" : "Current Charge";

    public bool HasRelativeMaxCapacity => RelativeMaxCapacityPercent.HasValue;
    public bool HasChargeCycleCount => ChargeCycleCount.HasValue;

    /// <summary>
    /// Overall battery health derived from RelativeMaxCapacityPercent:
    /// Good (≥ 80%), Fair (60–79%), Poor (&lt; 60%), or Unavailable when not reported.
    /// </summary>
    public BatteryHealthLevel BatteryHealth
    {
        get
        {
            if (RelativeMaxCapacityPercent.HasValue)
            {
                return RelativeMaxCapacityPercent.Value switch
                {
                    >= 80 => BatteryHealthLevel.Good,
                    >= 60 => BatteryHealthLevel.Fair,
                    _ => BatteryHealthLevel.Poor
                };
            }

            if (ReportedBatteryHealth.HasValue && ReportedBatteryHealth.Value != BatteryHealthLevel.Unavailable)
                return ReportedBatteryHealth.Value;

            return BatteryHealthLevel.Unavailable;
        }
    }

    public bool HasBatteryHealthData =>
        HasRelativeMaxCapacity || HasChargeCycleCount || BatteryHealth != BatteryHealthLevel.Unavailable;

    public string BatteryHealthSummaryTitle => BatteryHealth switch
    {
        BatteryHealthLevel.Good => "Good",
        BatteryHealthLevel.Fair => "Fair",
        BatteryHealthLevel.Poor => "Poor",
        _ => "Not available"
    };

    public string BatteryHealthSummaryDescription => BatteryHealth switch
    {
        BatteryHealthLevel.Good => "Battery is healthy and operating near full capacity (≥\u00A080%).",
        BatteryHealthLevel.Fair => "Battery shows moderate wear with reduced maximum capacity (60–79%).",
        BatteryHealthLevel.Poor => "Battery capacity is significantly degraded (<\u00A060%).",
        _ => "Overall battery health is not reported by this device."
    };

    public string RelativeMaxCapacityDisplayText =>
        RelativeMaxCapacityPercent.HasValue ? $"{RelativeMaxCapacityPercent.Value}%" : "Not available";

    public string RelativeMaxCapacitySubtitle =>
        RelativeMaxCapacityPercent.HasValue
            ? "Remaining maximum capacity compared to new"
            : "Capacity telemetry not exposed by device firmware";

    public string ChargeCycleCountDisplayText =>
        ChargeCycleCount.HasValue ? $"{ChargeCycleCount.Value:N0}" : "Not available";

    public string ChargeCycleSubtitle =>
        ChargeCycleCount.HasValue
            ? DesignedCycleCount.HasValue
                ? $"Full charge cycles completed (rated for {DesignedCycleCount.Value:N0})"
                : "Total full charge cycles completed"
            : "Cycle counter not exposed by device firmware";

    public string CategoryDisplayText => Category switch
    {
        DeviceCategory.Mouse => "Mouse",
        DeviceCategory.Keyboard => "Keyboard",
        DeviceCategory.Headphones => "Headphones",
        DeviceCategory.Gamepad => "Gamepad",
        _ => "Wireless Device"
    };

    public string LastUpdatedDisplayText => LastUpdated.ToLocalTime().ToString("h:mm:ss tt");

    public string BatteryDisplayText => BatteryPercent.HasValue ? $"{BatteryPercent.Value}%" : "--";

    public string StateDisplayText => State switch
    {
        DeviceConnectionState.Charging => BatteryPercent == 100 ? "Fully Charged" : "Charging",
        DeviceConnectionState.Inactive => !string.IsNullOrWhiteSpace(LastSeenText) ? LastSeenText! : "Inactive",
        _ => "Connected"
    };

    private void NotifyBatteryHealthPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasRelativeMaxCapacity));
        OnPropertyChanged(nameof(BatteryHealth));
        OnPropertyChanged(nameof(HasBatteryHealthData));
        OnPropertyChanged(nameof(BatteryHealthSummaryTitle));
        OnPropertyChanged(nameof(BatteryHealthSummaryDescription));
        OnPropertyChanged(nameof(RelativeMaxCapacityDisplayText));
        OnPropertyChanged(nameof(RelativeMaxCapacitySubtitle));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(prop);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
