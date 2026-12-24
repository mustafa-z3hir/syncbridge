namespace SyncBridge.Core.Device;

public enum OemUi
{
    Unknown,
    Aosp,       // Pixel, Motorola, Nothing, most "near stock" ROMs
    OneUi,      // Samsung
    HyperOs,    // Xiaomi / Redmi / POCO (incl. legacy MIUI)
    ColorOs,    // Oppo / OnePlus / Realme
    FuntouchOs, // vivo / iQOO
    MagicOs,    // Honor
    Emui,       // Huawei
}

public sealed record DeviceProfile
{
    public required string Serial { get; init; }
    public required string Manufacturer { get; init; }
    public required string Brand { get; init; }
    public required string Model { get; init; }
    public required string Device { get; init; }
    public required string AndroidRelease { get; init; }
    public required int SdkLevel { get; init; }
    public required OemUi OemUi { get; init; }
    public string? OemUiVersion { get; init; }
    public string? SocPlatform { get; init; }
    public string? SecurityPatch { get; init; }
    public int? RamMb { get; init; }
    public int? ScreenWidth { get; init; }
    public int? ScreenHeight { get; init; }
    public int? DensityDpi { get; init; }
    public bool IsTcpConnection => Serial.Contains(':', StringComparison.Ordinal);

    /// <summary>scrcpy virtual displays need Android 10 (API 29)+ for app launching on secondary displays.</summary>
    public bool VirtualDisplayApiAvailable => SdkLevel >= 29;

    /// <summary>`cmd display power-off` exists since Android 15 (API 35).</summary>
    public bool DisplayPowerCommandAvailable => SdkLevel >= 35;

    /// <summary>Low-RAM heuristic used to pick conservative stream defaults.</summary>
    public bool IsLowRam => RamMb is not null && RamMb < 5000;

    public string DisplayName => $"{Manufacturer} {Model} (Android {AndroidRelease}, API {SdkLevel})";
}
