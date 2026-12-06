using ArkCleanup.Model;

namespace ArkCleanup.Policy;

/// <summary>Where policy values come from: on Windows the registry (HKLM, then HKCU) under Software\Policies\Ark\Cleanup.</summary>
public interface IPolicySource
{
    /// <summary>A DWORD as int, a string as string, a multi-string as string[]; null when not set.</summary>
    object? Get(string name);
    /// <summary>Values of a list policy: either a REG_MULTI_SZ value or a subkey of numbered values (how ADMX &lt;list&gt; writes them).</summary>
    IReadOnlyList<string> GetList(string name);
}

/// <summary>No policy at all (unmanaged PC, or not Windows).</summary>
public sealed class EmptyPolicySource : IPolicySource
{
    public static readonly EmptyPolicySource Instance = new();
    public object? Get(string name) => null;
    public IReadOnlyList<string> GetList(string name) => [];
}

/// <summary>A policy source from a dictionary: tests, and the CLI's --policy-file for trying a policy out.</summary>
public sealed class DictionaryPolicySource(IReadOnlyDictionary<string, object> values) : IPolicySource
{
    public object? Get(string name) => values.TryGetValue(name, out var v) ? v : null;

    public IReadOnlyList<string> GetList(string name) => values.TryGetValue(name, out var v) switch
    {
        true when v is string[] arr => arr,
        true when v is string s => s.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        _ => [],
    };
}

/// <summary>
/// What an administrator decided, through Group Policy or Intune (ADMX in packaging/policy). Machine policy
/// wins over user policy, value by value. Policy always wins over the person's own settings.
/// </summary>
public sealed record ArkCleanupPolicy
{
    public const string RegistryKey = @"Software\Policies\Ark\Cleanup";

    /// <summary>Find and report, never remove anything (audits, pilots, kiosk PCs).</summary>
    public bool ReportOnly { get; init; }
    /// <summary>Cards above this are not shown at all.</summary>
    public Tier MaxTier { get; init; } = Tier.Review;
    /// <summary>Windows-level clean-ups (the System tab) may run elevated.</summary>
    public bool AllowSystemCleanup { get; init; } = true;
    /// <summary>When false, everything outside "Safe to clean" goes to the Recycle Bin, never straight to deletion.</summary>
    public bool AllowPermanentDelete { get; init; } = true;
    /// <summary>Removing unused user profiles is offered (off unless an administrator turns it on).</summary>
    public bool AllowProfileCleanup { get; init; }
    public int ProfileMaxAgeDays { get; init; } = 180;
    /// <summary>Uninstalling apps from the Apps tab is offered.</summary>
    public bool AllowUninstall { get; init; } = true;
    public int? TempMinAgeDays { get; init; }
    public int? LargeFileMB { get; init; }
    public int? StaleDays { get; init; }
    /// <summary>Rule ids ("dev.nuget.packages"), rule prefixes ("dev.*") or category ids ("duplicate") never to suggest.</summary>
    public IReadOnlyList<string> DisabledRules { get; init; } = [];
    /// <summary>Folders never looked in (environment variables allowed, e.g. %USERPROFILE%\Projects).</summary>
    public IReadOnlyList<string> ExcludedPaths { get; init; } = [];
    /// <summary>A folder (usually a share) where every removal is also logged, one file per computer.</summary>
    public string? AuditLogPath { get; init; }
    /// <summary>"Move to a drive" is offered: files are copied to a drive plugged into the PC or on the home network, checked, then removed here.</summary>
    public bool AllowMoveToDrive { get; init; } = true;
    /// <summary>A router's drive may be reached over FTP (always passive, encrypted whenever the server offers it).</summary>
    public bool AllowFtp { get; init; } = true;
    /// <summary>FTP only when the server accepts TLS (FTPS); plain FTP is refused.</summary>
    public bool RequireFtps { get; init; }
    /// <summary>
    /// The only drives files may be moved to: host patterns with * and ? (192.168.1.*, nas.local, *.home.arpa), and "usb"
    /// for drives plugged into the PC. Empty: any drive plugged in or on the home network.
    /// </summary>
    public IReadOnlyList<string> AllowedDestinations { get; init; } = [];
    /// <summary>A cloud folder on this PC (OneDrive, Dropbox, Google Drive) may be a destination. The sync app uploads; ARK Cleanup never signs in.</summary>
    public bool AllowCloudFolders { get; init; } = true;
    /// <summary>An FTP server the person types that is not on the home network may be a destination (certificate checked or pinned).</summary>
    public bool AllowServersBeyondHome { get; init; } = true;
    /// <summary>"Back up by itself" is offered: chosen folders are copied to one drive in the background, and nothing is removed.</summary>
    public bool AllowBackup { get; init; } = true;
    /// <summary>"Make room by itself" is offered: backed-up originals are removed after their copy is checked again.</summary>
    public bool AllowMakeRoom { get; init; } = true;
    /// <summary>True when at least one policy value is set: the screen then says the PC is managed.</summary>
    public bool Managed { get; init; }

    public static readonly ArkCleanupPolicy None = new();

    public bool IsDisabled(string ruleId, string category)
    {
        foreach (var d in DisabledRules)
        {
            if (d.Equals(ruleId, StringComparison.OrdinalIgnoreCase) || d.Equals(category, StringComparison.OrdinalIgnoreCase)) return true;
            if (d.EndsWith('*') && ruleId.StartsWith(d[..^1], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>May files be moved to this drive? <paramref name="host"/> is the network drive's host (null for a drive plugged into the PC).</summary>
    public bool AllowsDestination(string? host, bool pluggedIn)
    {
        if (!AllowMoveToDrive) return false;
        if (AllowedDestinations.Count == 0) return true;
        foreach (var raw in AllowedDestinations)
        {
            string p = raw.Trim();
            if (p.Length == 0) continue;
            if (pluggedIn) { if (p.Equals("usb", StringComparison.OrdinalIgnoreCase)) return true; continue; }
            if (host is not null && System.Text.RegularExpressions.Regex.IsMatch(host.Trim('[', ']'),
                    "^" + System.Text.RegularExpressions.Regex.Escape(p).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                return true;
        }
        return false;
    }

    /// <summary>May a cloud folder on this PC be a destination? With a list of allowed drives, the word "cloud" in it allows them.</summary>
    public bool AllowsCloud()
    {
        if (!AllowMoveToDrive || !AllowCloudFolders) return false;
        return AllowedDestinations.Count == 0 || AllowedDestinations.Any(d => d.Trim().Equals("cloud", StringComparison.OrdinalIgnoreCase));
    }

    public static ArkCleanupPolicy Load(IPolicySource machine, IPolicySource user)
    {
        bool any = false;
        object? Pick(string name)
        {
            var v = machine.Get(name) ?? user.Get(name);
            if (v is not null) any = true;
            return v;
        }
        IReadOnlyList<string> PickList(string name)
        {
            var m = machine.GetList(name);
            var list = m.Count > 0 ? m : user.GetList(name);
            if (list.Count > 0) any = true;
            return list;
        }
        static int? AsInt(object? v) => v switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, out var p) => p,
            _ => null,
        };
        static bool? AsBool(object? v) => AsInt(v) is int i ? i != 0 : null;

        var p = new ArkCleanupPolicy
        {
            ReportOnly = AsBool(Pick("ReportOnly")) ?? false,
            MaxTier = AsInt(Pick("MaxTier")) is int t && t is >= 1 and <= 3 ? (Tier)t : Tier.Review,
            AllowSystemCleanup = AsBool(Pick("AllowSystemCleanup")) ?? true,
            AllowPermanentDelete = AsBool(Pick("AllowPermanentDelete")) ?? true,
            AllowProfileCleanup = AsBool(Pick("AllowProfileCleanup")) ?? false,
            ProfileMaxAgeDays = Math.Clamp(AsInt(Pick("ProfileMaxAgeDays")) ?? 180, 30, 3650),
            AllowUninstall = AsBool(Pick("AllowUninstall")) ?? true,
            TempMinAgeDays = AsInt(Pick("TempMinAgeDays")) is int td ? Math.Clamp(td, 0, 365) : null,
            LargeFileMB = AsInt(Pick("LargeFileMB")) is int lf ? Math.Clamp(lf, 50, 1_000_000) : null,
            StaleDays = AsInt(Pick("StaleDays")) is int sd ? Math.Clamp(sd, 7, 3650) : null,
            DisabledRules = PickList("DisabledRules"),
            ExcludedPaths = PickList("ExcludedPaths").Select(Environment.ExpandEnvironmentVariables).ToArray(),
            AuditLogPath = Pick("AuditLogPath") is string a && a.Length > 0 ? Environment.ExpandEnvironmentVariables(a) : null,
            AllowMoveToDrive = AsBool(Pick("AllowMoveToDrive")) ?? true,
            AllowFtp = AsBool(Pick("AllowFtp")) ?? true,
            RequireFtps = AsBool(Pick("RequireFtps")) ?? false,
            AllowedDestinations = PickList("AllowedDestinations"),
            AllowCloudFolders = AsBool(Pick("AllowCloudFolders")) ?? true,
            AllowServersBeyondHome = AsBool(Pick("AllowServersBeyondHome")) ?? true,
            AllowBackup = AsBool(Pick("AllowBackup")) ?? true,
            AllowMakeRoom = AsBool(Pick("AllowMakeRoom")) ?? true,
        };
        return p with { Managed = any };
    }
}
