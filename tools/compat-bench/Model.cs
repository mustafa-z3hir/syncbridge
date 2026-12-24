using System.Text.Json.Serialization;

namespace SyncBridge.CompatBench;

[JsonConverter(typeof(JsonStringEnumConverter<Verdict>))]
public enum Verdict
{
    Pass,
    Fail,
    /// <summary>Automatic signal is ambiguous — a human must look at the recording / screen.</summary>
    NeedsReview,
    Skipped,
    Info,
}

public sealed record CheckResult(string Id, string Title, Verdict Verdict, string Detail, string? Evidence = null);

public sealed record AppResult(
    string Package,
    string Label,
    bool Installed,
    int? VirtualDisplayId,
    bool? AppOnVirtualDisplay,
    bool? BusyAppStayedOnMain,
    double? DarkPixelRatio,
    string? Recording,
    Verdict Verdict,
    string Notes,
    Dictionary<string, string>? HumanAnswers = null);

public sealed record BenchReport
{
    public required DateTimeOffset StartedAt { get; init; }
    public required string ToolVersion { get; init; }
    public string? AdbVersion { get; init; }
    public string? ScrcpyVersion { get; init; }
    public object? Device { get; set; }
    public List<CheckResult> Checks { get; } = [];
    public List<AppResult> Apps { get; } = [];
    public List<string> OemChecklist { get; set; } = [];
}
