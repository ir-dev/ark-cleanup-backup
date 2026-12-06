namespace ArkCleanup.Platform;

/// <summary>How this copy of ARK Cleanup was installed, and therefore what it may do.</summary>
public enum EditionKind
{
    /// <summary>Microsoft Store (MSIX, no elevation: Windows-level clean-ups go through Windows Settings).</summary>
    Store,
    /// <summary>Sideloaded MSIX for organisations (Intune / App Installer), may elevate.</summary>
    EnterpriseMsix,
    /// <summary>The MSI installer (per-machine), may elevate.</summary>
    Installer,
    /// <summary>The zip: unzip and run, may elevate.</summary>
    Portable,
    /// <summary>The built-in pretend PC.</summary>
    Sample,
    /// <summary>Running from source on a non-Windows machine (development).</summary>
    Developer,
}

public sealed record EditionInfo(EditionKind Kind, bool CanElevate, bool IsAdmin, string? PackageFamilyName = null)
{
    public string Label => Kind switch
    {
        EditionKind.Store => "Microsoft Store edition",
        EditionKind.EnterpriseMsix => "Organisation edition (MSIX)",
        EditionKind.Installer => "Installed edition",
        EditionKind.Portable => "Portable edition",
        EditionKind.Sample => "Sample PC",
        _ => "Developer build",
    };
}
