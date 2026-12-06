using ArkCleanup.Model;

namespace ArkCleanup.Catalogue;

/// <summary>A kind of clutter: which card it lands on and the words a non-technical person reads.</summary>
public sealed record CategoryInfo(string Id, Tier Tier, string Label, string What, string After);

/// <summary>
/// The fixed list of categories. Labels and wording follow the macOS and Android ARK Cleanup apps
/// (ark_cleanup/friendly.py, rules.js) so the three apps read the same; Windows-only kinds are added at the end.
/// </summary>
public static class Categories
{
    private static readonly CategoryInfo[] All =
    [
        // ---- Tier 1: rebuilds on its own --------------------------------------------------------------
        new("recycle-bin", Tier.Safe, "Recycle Bin", "Things you already deleted, still taking space.", "Gone for good. The space comes back right away."),
        new("temp", Tier.Safe, "Temporary files", "Scratch files apps and Windows left behind. Only files older than a couple of days are counted.", "Nothing to lose. Files still in use are skipped."),
        new("app-cache", Tier.Safe, "Temporary app files", "Copies an app keeps so it opens faster next time.", "The app makes new ones. The first launch may take a moment longer."),
        new("browser-cache", Tier.Safe, "Saved website files", "Pages, pictures and scripts your browser stored to load sites faster.", "Sites load from the internet again. You stay signed in; passwords, history and bookmarks are not touched."),
        new("pkg-cache", Tier.Safe, "Downloaded tool parts", "Pieces a developer tool downloaded and kept in case they are needed again.", "Downloaded again automatically if a project needs them."),
        new("build-cache", Tier.Safe, "Build scratch files", "Intermediate files a development tool wrote while building.", "Rebuilt the next time you build. Nothing of yours is lost."),
        new("shader-cache", Tier.Safe, "Graphics scratch files", "Compiled graphics effects your graphics card and games keep.", "Rebuilt as you play. A game may stutter for a moment the first time."),
        new("logs", Tier.Safe, "Activity logs & crash reports", "Notes apps write about what they did, and reports about crashes.", "Nothing to lose. Quit the app first if it is running."),
        new("updater-leftover", Tier.Safe, "Old update files", "Downloads kept after an update was already installed.", "Nothing to lose."),
        new("old-ext-version", Tier.Safe, "Old editor extension versions", "A newer version of the same extension is installed.", "The current version keeps working."),
        new("orphaned-data", Tier.Safe, "Leftovers from deleted folders", "Settings for project folders that no longer exist.", "Nothing to lose."),
        new("old-app-version", Tier.Safe, "Leftovers from an older version", "Caches and logs of an app version you no longer use; a newer one is installed.", "The current version keeps working."),

        // ---- Tier 2: easy to get back --------------------------------------------------------------------
        new("dev-artifact", Tier.Restorable, "Developer packages & build output", "Files a coding project downloaded or generated. Your own code is untouched.", "One command recreates them when you next work on that project."),
        new("restorable-pkgs", Tier.Restorable, "Re-downloadable tool data", "Libraries and components a tool keeps on hand.", "Downloaded again the next time a project needs them."),
        new("ml-cache", Tier.Restorable, "Cached AI models & datasets", "Models a framework downloaded while you ran it.", "Downloaded again on the next run. Can be large."),
        new("installer", Tier.Restorable, "Used installers", "Setup files for apps you have most likely already installed.", "Download again from the maker if you ever need it."),
        new("archive", Tier.Restorable, "Old downloaded archives", "Zip and similar files in Downloads, usually already unpacked.", "Download again if needed."),
        new("disk-image", Tier.Restorable, "Downloaded disk images", "ISO and similar images, usually for installing something once.", "Download again from the maker if needed."),
        new("duplicate", Tier.Restorable, "Duplicate copies", "Exactly the same bytes as another file that stays.", "The other copy remains."),
        new("app-leftover", Tier.Restorable, "Leftovers from removed apps", "Data an app left behind after it was removed or replaced.", "Nothing to lose unless you reinstall that exact app."),
        new("online-only", Tier.Restorable, "Files already in OneDrive", "Files OneDrive keeps safely in the cloud that also take space on this PC.", "They stay in OneDrive and in File Explorer, and download again when you open them. Nothing is deleted."),
        new("offline-media", Tier.Restorable, "Downloaded music & video", "Songs or shows an app saved for offline use.", "The app downloads them again when you play them."),
        new("ide-index", Tier.Restorable, "Code editor indexes", "The index an editor builds of your projects so search and code completion are fast.", "The editor indexes your projects again the next time it opens them, which can take a while."),

        // ---- Tier 3: worth a look ------------------------------------------------------------------------
        new("large-file", Tier.Review, "Big files", "Large files only you can judge.", "Up to you."),
        new("large-media", Tier.Review, "Big videos & audio", "Large movies, recordings or music.", "Up to you. Consider moving them to an external drive or OneDrive."),
        new("stale-download", Tier.Review, "Forgotten downloads", "Files in Downloads you have not touched in months.", "Up to you."),
        new("screenshots", Tier.Review, "Old screenshots & recordings", "Screen captures and game clips older than three months.", "Up to you."),
        new("vm-image", Tier.Review, "Virtual machines & containers", "Disk images that hold whole virtual computers or containers.", "Everything inside is lost. Prune from the tool first."),
        new("ml-models", Tier.Review, "Downloaded AI models", "Model files you downloaded on purpose.", "Download again from the model site if needed."),
        new("device-backup", Tier.Review, "Phone backups", "Backups of a phone or tablet made on this PC.", "Make a fresh backup first if you still need one."),
        new("app-data", Tier.Review, "Large app data", "A big folder inside an app's data that has not changed in a long time.", "Check the app before removing."),
        new("unused-app", Tier.Review, "Apps you have not opened in a long time", "Installed apps Windows has no record of you opening for months.", "Uninstall with the app's own uninstaller. You can install it again later."),
        new("game", Tier.Review, "Games you have not played in a long time", "Installed games, with when you last played them.", "Uninstall from the game launcher; your saves usually stay in the cloud."),

        // ---- Windows system (System tab) -------------------------------------------------------------------
        new("system-temp", Tier.Safe, "Windows temporary files", "Scratch files Windows itself and installers left in the Windows folder.", "Nothing to lose. Files still in use are skipped."),
        new("windows-update", Tier.Safe, "Windows Update leftovers", "Update files Windows already installed and keeps around.", "Nothing to lose. Windows downloads what a future update needs."),
        new("delivery-optimization", Tier.Safe, "Update sharing cache", "Update pieces Windows keeps to share with other PCs.", "Nothing to lose. Updates still install normally."),
        new("error-reports", Tier.Safe, "Windows error reports", "Reports Windows collected after apps or Windows crashed.", "Nothing to lose unless someone asked you for a crash report."),
        new("system-logs", Tier.Safe, "Old Windows logs", "Setup and servicing logs older than a month.", "Nothing to lose unless someone is investigating a problem."),
        new("memory-dumps", Tier.Restorable, "System crash dumps", "Snapshots of memory Windows saved after a blue screen.", "Only needed if someone is investigating that crash."),
        new("component-store", Tier.Restorable, "Superseded Windows components", "Older copies of Windows parts that updates replaced.", "Windows keeps working. Some installed updates can no longer be uninstalled."),
        new("previous-windows", Tier.Restorable, "Previous version of Windows", "The copy of your old Windows kept after an upgrade, so you can go back.", "You can no longer go back to the previous version of Windows."),
        new("upgrade-leftovers", Tier.Restorable, "Windows upgrade leftovers", "Setup files and logs from a Windows upgrade that is finished.", "Nothing to lose once the upgrade has worked."),
        new("restore-points", Tier.Review, "Older restore points", "Snapshots Windows keeps to roll your system back.", "The most recent restore point stays; older ones are gone."),
        new("hibernation", Tier.Review, "Hibernation file", "Space Windows reserves to save memory to disk when the PC hibernates.", "Hibernate is no longer available. Reversible at any time."),
        new("driver-packages", Tier.Review, "Older driver copies", "Earlier versions of drivers Windows keeps in case you roll back.", "The drivers in use stay. Rolling back to these versions is no longer possible."),
        new("user-profiles", Tier.Review, "Unused user profiles", "Accounts on this PC nobody has signed in to for months.", "Everything in those profiles is removed. For shared and managed PCs."),
        new("os-compression", Tier.Review, "Compress Windows", "Windows can store its own files compressed (CompactOS).", "Reversible. On slow PCs it can cost a little speed."),

        // ---- Advice (Insights tab) -------------------------------------------------------------------------
        new("insight", Tier.Review, "Worth knowing", "Something about this PC's storage worth knowing.", "Nothing changes unless you act."),
        new("tool-cleanup", Tier.Restorable, "Clean-ups a tool does best", "Tools that know their own data and clean it more precisely than deleting folders.", "Run the tool's own command."),
    ];

    private static readonly Dictionary<string, CategoryInfo> ById = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    public static IReadOnlyList<CategoryInfo> List => All;

    public static CategoryInfo Get(string id) =>
        ById.TryGetValue(id, out var c) ? c : throw new KeyNotFoundException($"Unknown category '{id}'.");

    public static bool Exists(string id) => ById.ContainsKey(id);

    /// <summary>Card titles and taglines, word for word the other ARK Cleanup apps.</summary>
    public static (string Title, string Tagline, string Button) Card(Tier tier) => tier switch
    {
        Tier.Safe => ("Safe to clean", "Temporary files your apps keep to start faster. They come back on their own, so there is nothing to lose.", "Clean all of this"),
        Tier.Restorable => ("Easy to get back", "Installers you already used, developer packages and tool downloads. Anything here can be downloaded or rebuilt again in minutes.", "Choose what to remove"),
        _ => ("Worth a look", "Large files only you can judge: videos, virtual machines, AI models, forgotten downloads. Nothing here goes unless you pick it.", "Have a look"),
    };
}
