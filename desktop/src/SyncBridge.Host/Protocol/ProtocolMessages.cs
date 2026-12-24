using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncBridge.Host.Protocol;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

public static class ProtocolCloseCodes
{
    public const int MissingAuth = 4401;
    public const int AuthFailedOrRevoked = 4403;
    public const int DuplicateConnection = 4409;
}

public sealed record DeviceInfoDto
{
    public string Name { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string Model { get; init; } = "";
    public string Android { get; init; } = "";
    public int Sdk { get; init; }
    public string AppVersion { get; init; } = "";
}

public sealed record DeviceStatusDto
{
    public int Battery { get; init; }
    public bool Charging { get; init; }
    public string Network { get; init; } = "none";
    public PermissionsDto Permissions { get; init; } = new();
    public ScreenStatusDto Screen { get; init; } = new();
    public AdbStatusDto Adb { get; init; } = new();
}

public sealed record PermissionsDto
{
    public bool Notifications { get; init; }
    public bool Accessibility { get; init; }
    public bool BatteryUnrestricted { get; init; }
    public bool Media { get; init; }
    public bool PostNotifications { get; init; }
    public bool Overlay { get; init; }
    public bool WriteSecureSettings { get; init; }
}

public sealed record ScreenStatusDto
{
    public string State { get; init; } = "idle";
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed record AdbStatusDto
{
    public bool WifiEnabled { get; init; }
    public string Ip { get; init; } = "";
    public int Port { get; init; }
}

public sealed record NotificationActionDto
{
    public int I { get; init; }
    public string Title { get; init; } = "";
    public bool Reply { get; init; }
}

public sealed record NotificationDto
{
    public string Key { get; init; } = "";
    public string Pkg { get; init; } = "";
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public long Time { get; init; }
    public IReadOnlyList<NotificationActionDto> Actions { get; init; } = [];
    public string? Icon { get; init; }
}

public sealed record NotificationActionResultDto
{
    public string Key { get; init; } = "";
    public bool Ok { get; init; }
    public string? Error { get; init; }
}

public sealed record FileItemDto
{
    public long ItemId { get; init; }
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public long Modified { get; init; }
    public string Mime { get; init; } = "";
}

public sealed record FilesResultDto
{
    public string Id { get; init; } = "";
    public string Root { get; init; } = "";
    public int Total { get; init; }
    public IReadOnlyList<FileItemDto> Items { get; init; } = [];
}

public sealed record AppItemDto
{
    public string Pkg { get; init; } = "";
    public string Label { get; init; } = "";
}

public sealed record AppsResultDto
{
    public string Id { get; init; } = "";
    public IReadOnlyList<AppItemDto> Items { get; init; } = [];
}
