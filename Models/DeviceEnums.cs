namespace ShowAllBatteries.Models;

public enum DeviceConnectionState
{
    Connected,
    Charging,
    Inactive
}

public enum ConnectionType
{
    LogiBolt,
    LogiUnifying,
    RazerHyperPolling,
    KeychronUltraLink,
    Bluetooth,
    UsbWired,
    WirelessReceiver
}

public enum DeviceCategory
{
    Mouse,
    Keyboard,
    Headphones,
    Gamepad,
    Generic
}

public enum BatteryHealthLevel
{
    Unavailable,
    Good,
    Fair,
    Poor
}
