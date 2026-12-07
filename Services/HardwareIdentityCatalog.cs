namespace ShowAllBatteries.Services;

/// <summary>
/// Resolved manufacturer hardware variant metadata (model SKU/part number, colorway, and icon variant token).
/// </summary>
public sealed record HardwareVariantInfo(
    string? DisplayModelName,
    string? ColorName,
    string? ModelCode,
    string? IconVariantKey);

/// <summary>
/// Manufacturer hardware-ID &amp; colorway registry for Apple, Logitech, Razer, and Keychron peripherals.
/// Maps exact USB/Bluetooth VID+PID, Apple Continuity BLE model+color bytes, and Logitech HID++ extendedModel IDs
/// to official manufacturer colorways, part numbers / model codes, and color-matched icon keys.
/// </summary>
public static class HardwareIdentityCatalog
{
    public const ushort AppleVid = 0x004C;
    public const ushort LogitechVid = 0x046D;
    public const ushort RazerVid = 0x1532;
    public const ushort KeychronVid = 0x3434;

    // ─────────────────────────────────────────────────────────────────────────────
    // APPLE (https://support.apple.com/en-us/109525)
    // Bluetooth Classic PnP PID (big-endian e.g. 0x200A) vs BLE Continuity Model ID (little-endian 0x0A20)
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Converts a Bluetooth PnP PID (e.g. 0x200A) to Apple Continuity BLE model ID (e.g. 0x0A20), or vice versa.
    /// </summary>
    public static ushort SwapBytes(ushort value) => (ushort)(((value & 0xFF) << 8) | ((value >> 8) & 0xFF));

    public static bool IsAirPodsMaxBleModel(ushort bleModelId) => bleModelId is 0x0A20 or 0x1F20;
    public static bool IsAirPodsMaxPnpPid(ushort pnpPid) => pnpPid is 0x200A or 0x201F;

    /// <summary>
    /// Resolves Apple audio hardware metadata from Bluetooth PnP PID (e.g. 0x200A / 0x201F)
    /// and/or Apple Continuity BLE model ID (0x0A20 / 0x1F20) + Continuity DeviceColor byte (data[9]).
    /// </summary>
    public static HardwareVariantInfo? ResolveAppleAudio(ushort? bleModelId, ushort? pnpPid, byte? colorByte)
    {
        ushort? normalizedBle = bleModelId ?? (pnpPid.HasValue ? SwapBytes(pnpPid.Value) : null);
        if (!normalizedBle.HasValue)
            return null;

        return normalizedBle.Value switch
        {
            // AirPods Max (Lightning, A2096) — PID 0x200A / BLE 0x0A20
            0x0A20 => ResolveAirPodsMaxLightning(colorByte),

            // AirPods Max (USB-C, A3184) — PID 0x201F / BLE 0x1F20
            0x1F20 => ResolveAirPodsMaxUsbC(colorByte),

            // Other AirPods models (official Apple model identifiers from support.apple.com/109525)
            0x0220 => new HardwareVariantInfo("AirPods (1st gen)", "White", "A1523", null),
            0x0F20 => new HardwareVariantInfo("AirPods (2nd gen)", "White", "A2032", null),
            0x1320 => new HardwareVariantInfo("AirPods (3rd gen)", "White", "A2565", null),
            0x1920 => new HardwareVariantInfo("AirPods 4", "White", "A3053", null),
            0x1B20 => new HardwareVariantInfo("AirPods 4 (ANC)", "White", "A3056", null),
            0x0E20 => new HardwareVariantInfo("AirPods Pro", "White", "A2084", "airpods_pro_3"),
            0x1420 => new HardwareVariantInfo("AirPods Pro 2", "White", "A2698", "airpods_pro_3"),
            0x2420 => new HardwareVariantInfo("AirPods Pro 2 (USB-C)", "White", "A3047", "airpods_pro_3"),
            0x2720 => new HardwareVariantInfo("AirPods Pro 3", "White", "PID 2027", "airpods_pro_3"),
            _ => null
        };
    }

    private static HardwareVariantInfo ResolveAirPodsMaxLightning(byte? colorByte)
    {
        // Apple AirPods Max (Lightning, Model A2096):
        //   MGYH3AM = Space Gray (Proximity Pairing 0x07 data[9]: 0x09 / 0x01 / 0x05)
        //   MGYJ3AM = Silver     (Proximity Pairing 0x07 data[9]: 0x06 / 0x00, plus 0x10 confirmed on live MGYJ3AM firmware)
        //   MGYL3AM = Sky Blue   (Proximity Pairing 0x07 data[9]: 0x0B / 0x03 / 0x0A)
        //   MGYM3AM = Pink       (Proximity Pairing 0x07 data[9]: 0x04 / 0x02 / 0x08)
        //   MGYN3AM = Green      (Proximity Pairing 0x07 data[9]: 0x11)
        return colorByte switch
        {
            0x09 or 0x01 or 0x05 => new HardwareVariantInfo("AirPods Max", "Space Gray", "MGYH3AM (A2096)", "airpods_max:space_gray"),
            0x06 or 0x00 or 0x10 => new HardwareVariantInfo("AirPods Max", "Silver", "MGYJ3AM (A2096)", "airpods_max:silver"),
            0x0B or 0x03 or 0x0A => new HardwareVariantInfo("AirPods Max", "Sky Blue", "MGYL3AM (A2096)", "airpods_max:sky_blue"),
            0x04 or 0x02 or 0x08 => new HardwareVariantInfo("AirPods Max", "Pink", "MGYM3AM (A2096)", "airpods_max:pink"),
            0x11 => new HardwareVariantInfo("AirPods Max", "Green", "MGYN3AM (A2096)", "airpods_max:green"),
            _ => new HardwareVariantInfo("AirPods Max", null, "A2096", "airpods_max:silver")
        };
    }

    private static HardwareVariantInfo ResolveAirPodsMaxUsbC(byte? colorByte)
    {
        // Apple AirPods Max (USB-C, Model A3184):
        //   MWW43AM = Midnight  (BLE/AppleDeviceImages color: 18 / 0x12, or 0x01 / 0x09)
        //   MWW53AM = Starlight (19 / 0x13, or 0x00 / 0x06 / 0x07)
        //   MWW63AM = Blue      (20 / 0x14, or 0x03 / 0x0B)
        //   MWW73AM = Orange    (21 / 0x15, or 0x0C)
        //   MWW83AM = Purple    (22 / 0x16)
        return colorByte switch
        {
            0x12 or 0x01 or 0x09 => new HardwareVariantInfo("AirPods Max (USB-C)", "Midnight", "MWW43AM (A3184)", "airpods_max:midnight"),
            0x13 or 0x00 or 0x06 or 0x07 => new HardwareVariantInfo("AirPods Max (USB-C)", "Starlight", "MWW53AM (A3184)", "airpods_max:starlight"),
            0x14 or 0x03 or 0x0B => new HardwareVariantInfo("AirPods Max (USB-C)", "Blue", "MWW63AM (A3184)", "airpods_max:blue"),
            0x15 or 0x0C => new HardwareVariantInfo("AirPods Max (USB-C)", "Orange", "MWW73AM (A3184)", "airpods_max:orange"),
            0x16 => new HardwareVariantInfo("AirPods Max (USB-C)", "Purple", "MWW83AM (A3184)", "airpods_max:purple"),
            _ => new HardwareVariantInfo("AirPods Max (USB-C)", null, "A3184", "airpods_max:midnight")
        };
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // LOGITECH (HID++ 2.0 Feature 0x0003 PID + extendedModelId -> SKU & Colorway)
    // ─────────────────────────────────────────────────────────────────────────────

    public static HardwareVariantInfo? ResolveLogitech(ushort? pid, byte? extModel, string? deviceName = null)
    {
        if (!pid.HasValue)
            return null;

        return pid.Value switch
        {
            // MX Master 4 (PID 0xB042, depot 2334eaeb-eeeb-4249-abfd-67002f421230)
            0xB042 => ResolveMxMaster4(extModel),

            // MX Master 3S (PID 0xB034)
            0xB034 => extModel switch
            {
                0 => new HardwareVariantInfo("MX Master 3S", "Graphite", "910-006556", null),
                1 => new HardwareVariantInfo("MX Master 3S", "Pale Gray", "910-006558", null),
                2 => new HardwareVariantInfo("MX Master 3S", "Black", "910-006557", null),
                3 => new HardwareVariantInfo("MX Master 3S for Mac", "Space Gray", "910-006570", null),
                4 => new HardwareVariantInfo("MX Master 3S for Mac", "Pale Gray", "910-006571", null),
                _ => new HardwareVariantInfo("MX Master 3S", null, "PID B034", null)
            },

            // MX Master 3 (PID 0xB023) & MX Master 3 for Mac (PID 0xB028)
            0xB023 => extModel switch
            {
                0 or 2 => new HardwareVariantInfo("MX Master 3", "Graphite", "910-005620", null),
                1 => new HardwareVariantInfo("MX Master 3", "Mid Gray", "910-005692", null),
                3 => new HardwareVariantInfo("MX Master 3 for Mac", "Space Gray", "910-005693", null),
                _ => new HardwareVariantInfo("MX Master 3", null, "PID B023", null)
            },
            0xB028 => new HardwareVariantInfo("MX Master 3 for Mac", "Space Gray", "910-005693", null),

            // MX Anywhere 3S (0xB037) / MX Anywhere 3 (0xB025)
            0xB037 => extModel switch
            {
                0 => new HardwareVariantInfo("MX Anywhere 3S", "Graphite", "910-006925", null),
                1 => new HardwareVariantInfo("MX Anywhere 3S", "Pale Gray", "910-006926", null),
                2 => new HardwareVariantInfo("MX Anywhere 3S", "Rose", "910-006927", null),
                _ => new HardwareVariantInfo("MX Anywhere 3S", null, "PID B037", null)
            },

            // Generic Logitech HID++ hardware ID fallback so any Logitech device still reports its exact PID/ext
            _ => new HardwareVariantInfo(
                deviceName,
                null,
                extModel.HasValue && extModel.Value > 0 ? $"PID {pid.Value:X4} • Ext {extModel.Value}" : $"PID {pid.Value:X4}",
                null)
        };
    }

    private static HardwareVariantInfo ResolveMxMaster4(byte? extModel)
    {
        // Verified directly against C:\ProgramData\LogiOptionsPlus\depots\888215\2334eaeb-eeeb-4249-abfd-67002f421230\
        // front_core.webp & front_ext_1..5.webp + front_ext_6..7.png:
        //   core (0) = Graphite (910-007558)
        //   ext 1    = Pale Gray (910-007559)
        //   ext 2    = Black (910-007560)
        //   ext 3    = White Silver (for Mac)
        //   ext 4    = Space Black (for Mac)
        //   ext 5    = Graphite (for Business)
        //   ext 6    = Developer Special Edition ("Hello, World!")
        //   ext 7    = Creator Special Edition (MX2400SER)
        return extModel switch
        {
            0 => new HardwareVariantInfo("MX Master 4", "Graphite", "910-007558", null),
            1 => new HardwareVariantInfo("MX Master 4", "Pale Gray", "910-007559", null),
            2 => new HardwareVariantInfo("MX Master 4", "Black", "910-007560", null),
            3 => new HardwareVariantInfo("MX Master 4 for Mac", "White Silver", "PID B042 • Ext 3", null),
            4 => new HardwareVariantInfo("MX Master 4 for Mac", "Space Black", "PID B042 • Ext 4", null),
            5 => new HardwareVariantInfo("MX Master 4 for Business", "Graphite", "PID B042 • Ext 5", null),
            6 => new HardwareVariantInfo("MX Master 4", "Developer Edition", "Special Edition", null),
            7 => new HardwareVariantInfo("MX Master 4", "Creator Edition", "MX2400SER", null),
            _ => new HardwareVariantInfo("MX Master 4", null, "PID B042", null)
        };
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // RAZER (VID 0x1532)
    // ─────────────────────────────────────────────────────────────────────────────

    public static HardwareVariantInfo ResolveRazer(ushort pid, string? fallbackName = null) => pid switch
    {
        0x00BF or 0x00BE => new HardwareVariantInfo("Razer DeathAdder V4 Pro", "Black", $"PID {pid:X4}", "deathadder_v4_pro"),
        0x00B7 or 0x00B6 => new HardwareVariantInfo("Razer DeathAdder V3 Pro", null, $"PID {pid:X4}", "deathadder_v4_pro"),
        0x00C1 or 0x00C0 => new HardwareVariantInfo("Razer Viper V3 Pro", null, $"PID {pid:X4}", null),
        0x00A6 or 0x00A5 => new HardwareVariantInfo("Razer Viper V2 Pro", null, $"PID {pid:X4}", null),
        0x00AB or 0x00AA => new HardwareVariantInfo("Razer Basilisk V3 Pro", null, $"PID {pid:X4}", null),
        _ => new HardwareVariantInfo(fallbackName, null, $"PID {pid:X4}", null)
    };

    // ─────────────────────────────────────────────────────────────────────────────
    // KEYCHRON (VID 0x3434)
    // ─────────────────────────────────────────────────────────────────────────────

    public static HardwareVariantInfo ResolveKeychron(ushort pid, string? fallbackName = null) => pid switch
    {
        0x12B0 => new HardwareVariantInfo("Keychron Q11 Ultra 8K", "Carbon Black", "PID 12B0", "keychron_q11_ultra"),
        0xD048 => new HardwareVariantInfo("Keychron M5", null, "PID D048", null),
        0xD049 => new HardwareVariantInfo("Keychron M6 8K", null, "PID D049", null),
        _ => new HardwareVariantInfo(fallbackName, null, $"PID {pid:X4}", null)
    };
}
