using System.Text.Json.Serialization;
using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Moving;
using ArkCleanup.Reporting;
using ArkCleanup.Settings;

namespace ArkCleanup.Json;

/// <summary>
/// Source-generated JSON (no reflection: trimming-safe, fast start). A value of a key the app does not know is written
/// back exactly as it was read (<see cref="RawJsonElementConverter"/>), so one odd value never stops a file from being saved.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true, Converters = new[] { typeof(RawJsonElementConverter) })]
[JsonSerializable(typeof(AuditRecord))]
[JsonSerializable(typeof(UserSettings))]
[JsonSerializable(typeof(ReportDocument))]
[JsonSerializable(typeof(ElevatedRequest))]
[JsonSerializable(typeof(ElevatedMessage))]
[JsonSerializable(typeof(TaskResult))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(DriveMarker))]
[JsonSerializable(typeof(DriveIndex))]
[JsonSerializable(typeof(DriveList))]
[JsonSerializable(typeof(MoveJob))]
[JsonSerializable(typeof(MovedList))]
[JsonSerializable(typeof(BackupSettings))]
[JsonSerializable(typeof(ReleaseList))]
public partial class ArkCleanupJson : JsonSerializerContext
{
    private static ArkCleanupJson? _indented;

    /// <summary>The same contract, pretty-printed (reports).</summary>
    public static ArkCleanupJson Indented => _indented ??= new ArkCleanupJson(new System.Text.Json.JsonSerializerOptions(Default.Options!) { WriteIndented = true });
}
