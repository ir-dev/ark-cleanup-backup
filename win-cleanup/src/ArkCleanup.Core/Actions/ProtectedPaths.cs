using ArkCleanup.Platform;

namespace ArkCleanup.Actions;

/// <summary>
/// Places ARK Cleanup never removes, whatever a rule, a scan result or a caller says. Checked again at the
/// moment of removal. The Windows-level clean-ups in the elevated helper have their own allow-list.
/// </summary>
public sealed class ProtectedPaths
{
    private readonly string[] _exactRoots;
    private readonly string[] _subtrees;
    private readonly string[] _allowedInsideProtected;

    public ProtectedPaths(KnownFolders f, IEnumerable<string>? alsoProtect = null)
    {
        _exactRoots = new[]
        {
            f.SystemDrive, f.UserProfile, f.LocalAppData, f.RoamingAppData, f.LocalLow, f.Temp, f.ProgramData,
            f.Windows, f.ProgramFiles, f.ProgramFilesX86, f.Downloads, f.Documents, f.Desktop, f.Pictures, f.Videos, f.Music,
            Path.GetDirectoryName(f.UserProfile) ?? f.UserProfile,                              // C:\Users
            Path.Combine(f.LocalAppData, "Packages"), Path.Combine(f.LocalAppData, "Programs"), Path.Combine(f.LocalAppData, "Microsoft"),
            Path.Combine(f.RoamingAppData, "Microsoft"),
        }.Concat(f.CloudRoots).Where(p => !string.IsNullOrEmpty(p)).Select(PathUtil.Normalize).Distinct(PathUtil.Comparer).ToArray();

        _subtrees = new[]
        {
            f.Windows,
            Path.Combine(f.UserProfile, ".ssh"), Path.Combine(f.UserProfile, ".gnupg"), Path.Combine(f.UserProfile, ".aws"),
            Path.Combine(f.UserProfile, ".azure"), Path.Combine(f.UserProfile, ".kube"), Path.Combine(f.UserProfile, ".docker"),
            Path.Combine(f.UserProfile, ".claude"), Path.Combine(f.UserProfile, ".git-credentials"), Path.Combine(f.UserProfile, ".config", "gh"),
            KnownFolders.Join(f.RoamingAppData, @"Microsoft\Credentials"), KnownFolders.Join(f.RoamingAppData, @"Microsoft\Protect"),
            KnownFolders.Join(f.RoamingAppData, @"Microsoft\Crypto"), KnownFolders.Join(f.RoamingAppData, @"Microsoft\SystemCertificates"),
            KnownFolders.Join(f.RoamingAppData, @"Microsoft\Vault"), KnownFolders.Join(f.LocalAppData, @"Microsoft\Credentials"),
            KnownFolders.Join(f.LocalAppData, @"Microsoft\Vault"), KnownFolders.Join(f.LocalAppData, @"Microsoft\Outlook"),
            KnownFolders.Join(f.LocalAppData, @"Microsoft\Office\16.0\OfficeFileCache"), KnownFolders.Join(f.LocalAppData, "Package Cache"),
            KnownFolders.Join(f.ProgramData, "Package Cache"), Path.Combine(f.LocalAppData, "ARK Cleanup"),
            Path.Combine(f.SystemDrive, "System Volume Information"), Path.Combine(f.SystemDrive, "Recovery"), Path.Combine(f.SystemDrive, "Boot"),
            AppContext.BaseDirectory,
        }.Concat(alsoProtect ?? []).Where(p => !string.IsNullOrEmpty(p)).Select(PathUtil.Normalize).Distinct(PathUtil.Comparer).ToArray();

        // Program Files is protected except for app folders a rule knows (e.g. Steam's caches).
        _allowedInsideProtected = f.AppRoots.Values.Select(PathUtil.Normalize).ToArray();
        _programFiles = new[] { f.ProgramFiles, f.ProgramFilesX86 }.Where(p => !string.IsNullOrEmpty(p)).Select(PathUtil.Normalize).ToArray();
    }

    private readonly string[] _programFiles;

    /// <summary>A reason when <paramref name="path"/> must not be removed, otherwise null.</summary>
    public string? Why(string path)
    {
        string p;
        try { p = PathUtil.Normalize(path); }
        catch (Exception) { return "Not a valid path"; }
        if (Path.GetPathRoot(p) is string root && PathUtil.Same(root, p)) return "A whole drive";
        foreach (var r in _exactRoots)
            if (string.Equals(p, r, PathUtil.Comparison)) return "A Windows or user folder that must stay";
        foreach (var s in _subtrees)
            if (PathUtil.IsUnder(p, s)) return "Inside a protected folder (system, keys, credentials or ARK Cleanup itself)";
        foreach (var pf in _programFiles)
            if (PathUtil.IsUnder(p, pf) && !_allowedInsideProtected.Any(a => PathUtil.IsUnder(p, a, allowSame: false)))
                return "Inside Program Files: apps are removed with their uninstaller";
        return null;
    }
}
