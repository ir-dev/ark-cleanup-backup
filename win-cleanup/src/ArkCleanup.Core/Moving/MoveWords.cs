using ArkCleanup.Reporting;

namespace ArkCleanup.Moving;

/// <summary>
/// Every word "Move to a drive" shows, exactly as move-spec/SPEC.md ("Wording") gives it, with {device} = "PC".
/// The texts marked "Windows only" are not in SPEC.md: they cover what only Windows (or only an organisation) can
/// cause, and are listed as gaps in the report that came with this change.
/// </summary>
public static class MoveWords
{
    public const string Device = "PC";

    public const string Action = "Move to a drive";
    public const string ChoiceTitle = "Move them to a drive instead";
    public const string ChoiceText = "Each file is copied to your drive, checked, and only then removed from this PC. The space comes back as each one is done.";
    public const string PickTitle = "Where should they go?";
    public const string PluggedInTitle = "A drive plugged into this PC";
    public const string PluggedInText = "A USB stick or disk connected to this PC.";
    public const string RouterTitle = "A drive on your router, or a NAS";
    public const string RouterText = "Shared over your Wi-Fi. ARK Cleanup looks only when you click Find my drive.";
    public const string TypeTitle = "Type an address";
    public const string TypeText = "For example 192.168.1.1, or ftp://files.example.com";
    public const string CloudTitle = "A cloud folder";
    public const string CloudText = "OneDrive, Dropbox or another cloud folder. Your files go into an ARK Cleanup folder there.";
    public const string NoCloudTitle = "No cloud folder found on this PC.";
    public const string NoCloudText = "Install OneDrive, Dropbox or Google Drive and sign in there. Its folder then shows up here.";
    public const string HowLink = "How do I set this up?";
    public const string FindButton = "Find my drive";
    public const string Searching = "Looking on your home network…";
    public const string NothingFoundTitle = "No shared drive found on this network.";
    public const string NothingFoundText = "Check that the drive is plugged into the router and sharing is switched on, then try again.";
    public static string SignInTitle(string drive) => $"Sign in to {drive}";
    public const string SignInText = "Use the sharing user name and password from your router. This is not your Wi-Fi password.";
    public const string UserName = "User name";
    public const string Password = "Password";
    public const string Remember = "Remember on this PC";
    public const string SignIn = "Sign in";
    public const string Guest = "Try as guest";

    // FTP: the person chooses the folder (SPEC.md "Reaching the drive" › "The person chooses the folder").
    public static string FolderTitle(string drive) => $"Choose a folder on {drive}";
    public const string FolderText = "Your files go into an ARK Cleanup folder inside the folder you choose.";
    /// <summary>"{drive} › {folder} › {folder}"; at the top of the server, {drive} alone.</summary>
    public static string FolderWhere(string drive, string path) =>
        string.Join(" › ", new[] { drive }.Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries)));
    public const string FolderUp = "Up one folder";
    public const string FolderNone = "No folders here.";
    public const string FolderHere = "ARK Cleanup already has a folder here.";
    public const string FolderUse = "Use this folder";
    public const string FolderNew = "New folder";
    public const string FolderNewName = "Name of the new folder";
    public const string FolderCreate = "Create";
    public const string FolderRefused = "This folder does not take new files. Open a folder inside it, or choose another.";
    public const string FolderBadName = "Use a name without / or \\ that does not start with a dot.";
    public static string FolderGone(string drive) => $"That folder is not on {drive} any more.";

    public const string CheckTitle = "Checking your drive…";
    public static string Found(string drive) => $"Found {drive}";
    public const string SignedIn = "Signed in";
    public static string Free(long bytes) => $"{Format.Bytes(bytes)} free";
    public static string Speeds(double writeBps, double readBps) => $"Writes about {Speed(writeBps)}, reads about {Speed(readBps)}";
    public static string Speed(double bps) => $"{Format.Bytes((long)Math.Max(0, bps))}/s";
    public static string StartButton(int n) => n == 1 ? "Move 1 file" : $"Move {n} files";
    public static string MovingTitle(string drive) => $"Moving to {drive}";

    public const string StateWaiting = "Waiting";
    public static string StateCopying(int pct) => $"Copying {pct}%";
    public const string StateChecking = "Checking";
    public const string StateMoved = "Moved";
    public static string StateFailed(string reason) => $"Couldn't move: {reason}";
    public static string StateSkipped(string reason) => $"Skipped: {reason}";

    public const string Pause = "Pause";
    public const string CarryOn = "Carry on";
    public const string Stop = "Stop";
    public const string DriveGoneTitle = "Waiting for the drive…";
    public const string DriveGoneText = "It carries on by itself when the drive is back.";
    public static string DoneTitle(int n) => n == 1 ? "Moved 1 file" : $"Moved {n} files";
    public static string DoneText(long freed, string folder, string drive) => $"{Format.Bytes(freed)} free again on this PC. They are in ARK Cleanup › {folder} on {drive}.";
    public static string Stayed(int k, string reason) => $"{k} stayed here: {reason}";
    public const string MovedSection = "Moved to a drive";
    public static string MovedRow(string name, long size, string drive, string date) => $"{name} · {Format.Bytes(size)} · {drive} · {date}";
    public const string BringBack = "Bring back";
    public static string BroughtBack(string folder) => $"Back in {folder}. The copy on the drive stays there too.";
    public const string DeviceFullTitle = "Your PC is almost full.";
    public const string DeviceFullText = "Free a little room first, so the move can run safely.";
    public const string CleanScraps = "Clean up scraps first";
    public static string TooSmall(long free, long needed) => $"Your drive has {Format.Bytes(free)} free; you picked {Format.Bytes(needed)}.";
    public const string ChooseBiggest = "Choose the biggest that fit";
    public const string PickAgain = "Pick again";
    public static string TooBigForFat(int n) => n == 1
        ? "1 file is over 4 GB. The drive's format (FAT32) cannot hold files that big, so it stays here."
        : $"{n} files are over 4 GB. The drive's format (FAT32) cannot hold files that big, so they stay here.";
    public const string FreeUnknown = "This drive does not say how much room it has. If it fills up, ARK Cleanup stops cleanly and keeps the rest here.";
    public const string PlainFtp = "This connection is not encrypted. That is usual for a router's drive at home.";
    public const string Smb1Title = "This router only speaks an old, unsafe version of file sharing (SMB1).";
    public static string Smb1Text(string address) => $"ARK Cleanup will not use it. If your router also offers FTP, try ftp://{address}. A firmware update or a NAS fixes it for good.";
    public static string NotHome(string address) => $"ARK Cleanup only looks for drives on your home network. {address} is not on it.";

    // A cloud folder on this PC.
    public static string CloudDoneText(long size, string folder, string drive) => $"{Format.Bytes(size)} is in ARK Cleanup › {folder} on {drive}. The space comes back on this PC as {drive} finishes uploading.";
    public static string CloudCannotFree(string drive) => $"To free the space now, right-click the ARK Cleanup folder in {drive} and choose Free up space (Remove Download on a Mac).";

    // Servers beyond home.
    public const string NoEncryptTitle = "This server does not encrypt.";
    public const string NoEncryptText = "Your sign-in and your files would travel across the internet unprotected. Use it only if it is your own server and you trust the networks in between.";
    public const string CertTitle = "ARK Cleanup cannot confirm this server is who it says.";
    public const string CertText = "Its security certificate could not be checked. If this is your own server, you can carry on. ARK Cleanup remembers this certificate and stops if it ever changes.";
    public const string CertChangedTitle = "This server's certificate has changed.";
    public const string CertChangedText = "ARK Cleanup stopped, in case something is pretending to be your server. If you changed it yourself, forget this drive and add it again.";
    public const string UseAnyway = "Use it anyway";
    public const string Cancel = "Cancel";

    // Back up by itself.
    public const string BackupTitle = "Back up by itself";
    public const string BackupIntro = "ARK Cleanup copies new photos and videos to your drive and checks every copy. Nothing is removed from this PC.";
    public const string BackupWhere = "Where";
    public const string BackupWhat = "What";
    public const string BackupWhen = "When";
    public const string BackupMemories = "Photos and videos";
    public const string BackupAll = "Everything in these folders";
    public const string BackupWhenText = "While charging, on Wi-Fi";
    public const string BackupOnBattery = "Also on battery (above 40%)";
    public const string BackupNow = "Back up now";
    public static string BackupUpToDate(int n, string drive) => $"Up to date. {n} files are safe on {drive}.";
    public static string BackupRunning(int done, int n) => $"Backing up: {done} of {n}";
    public static string BackupLast(string when) => $"Last backed up {when}.";

    // Folders of your own (SPEC.md "Folders of your own").
    public const string BackupAddFolder = "Add a folder…";
    public const string BackupChoosing = "Choose a folder in the window that opened…";
    public const string BackupChoosePrompt = "Choose a folder to back up";
    public static string BackupAddedRow(string folder, string target) => $"{folder} → {target}";
    public const string BackupFolderAway = "Not on this PC just now";
    public const string BackupMapTitle = "Back up this folder";
    public static string BackupMapField(string? drive) => $"Folder on {DriveOrNone(drive)}";
    /// <summary>"{drive} › ARK Cleanup › {device folder} › {target}", the target's names each after a ›; "…" while nothing is typed.</summary>
    public static string BackupMapWhere(string? drive, string deviceFolder, string? target)
    {
        string t = MoveCore.CleanTarget(target);
        return string.Join(" › ", new[] { DriveOrNone(drive), MoveCore.Root, deviceFolder }.Concat(t.Length > 0 ? t.Split('/') : ["…"]));
    }
    public const string BackupMapGo = "Add and back up now";
    /// <summary>The button when no drive is chosen yet: the folder is only saved.</summary>
    public const string BackupMapAdd = "Add";
    public const string BackupRetargetTitle = "Where this folder goes";
    public static string BackupRetargetNote(string? drive) => $"Files already on {DriveOrNone(drive)} stay where they are. New ones go to the new folder.";
    public const string Save = "Save";
    public static string BackupRemoveAsk(string folder, string? drive) => $"Stop backing up {folder}? What is already on {DriveOrNone(drive)} stays there.";

    /// <summary>Why a folder cannot be added, or a name on the drive cannot be used (<see cref="OwnFolders"/>' codes).</summary>
    public static string BackupFolderRefused(string code, string? drive, string folder = "", string target = "") => code switch
    {
        "gone" => "That folder is not on this PC any more.",
        "listed" => "That folder is already in the list.",
        "too_big" => "That folder holds too much to back up as one. Choose a folder inside it.",
        "system" => "ARK Cleanup does not back up the folders of Windows or of your apps.",
        "hidden" => "ARK Cleanup does not back up hidden folders, links or app packages.",
        "on_drive" => $"That folder is on {DriveOrNone(drive)}, where the backup goes.",
        "no_target" => $"Type the name of a folder on {DriveOrNone(drive)}.",
        "bad_target" => "Use names without \\ : * ? \" < > | that do not start or end with a dot.",
        "own_target" => "ARK Cleanup is the name of its own folder there. Choose another name.",
        "taken_target" => $"{folder} already goes to {target}. Choose another name.",
        _ => "That folder is not in the list any more.",
    };

    private static string DriveOrNone(string? drive) => string.IsNullOrEmpty(drive) ? "the drive" : drive;

    /// <summary>Why a backup waits (SPEC.md, auto_text). "" for a code that is not one of them.</summary>
    public static string AutoText(string? code, string drive) => code switch
    {
        "wait_charger" => "Waiting for the charger.",
        "wait_battery" => "Waiting for the battery to reach 40%.",
        "wait_saver" => "Paused while battery saver is on.",
        "wait_cool" => "Waiting for this PC to cool down.",
        "wait_wifi" => "Waiting for Wi-Fi.",
        "wait_drive" => $"Waiting for {drive}.",
        "sign_in" => $"{drive} needs you to sign in again.",
        "full" => $"{drive} is full. The backup starts again when there is room.",
        "busy" => "Waiting for the move to finish.",
        _ => "",
    };

    // The third round (SPEC.md "Wording", from "Restore: choosing the drive" down; "A backup a family can live with").
    // The answer the backup opens with, a row of Everyone on the drive, what a check found and the room line are rules
    // (MoveCore.HealthWords, FamilyLine, CheckText, Runway): BackupStatus carries them ready-made.
    /// <summary>{system}: what this app writes into its status file on the drive.</summary>
    public const string SystemName = "Windows";
    public const string RestoreChoose = "Choose the drive your files are on.";
    public const string BackupChoosingText = "ARK Cleanup copies new photos and videos there and checks every copy. Nothing is removed from this PC.";
    /// <summary>Signing in again found another drive at the backup drive's address (SPEC.md "Signing in again proves the drive").</summary>
    public static string NotTheDriveTitle(string drive) => $"This is not {(drive.Length > 0 ? drive : "your drive")}";
    public static string NotTheDriveText(string drive) =>
        $"Another drive answers at its address. ARK Cleanup backs up only to the drive it was set up with. If you replaced {(drive.Length > 0 ? drive : "the drive")}, choose the new one with Change.";
    /// <summary>
    /// A drive chosen for a move or for Bring everything back carries the backup drive's id at another place (a copy of
    /// its ARK Cleanup folder, or the same drive at another address): SPEC.md "The backup's id at another place".
    /// </summary>
    public static string HoldsBackupTitle(string drive) => $"{(drive.Length > 0 ? drive : "This drive")} holds your backup";
    public static string HoldsBackupText(string backup) =>
        $"It has the same ARK Cleanup folder as {(backup.Length > 0 ? backup : "the drive")}, the drive your backup uses. To use it here, choose it for the backup with Change first.";
    /// <summary>Why Make room removes nothing while copies a check found damaged wait for OK (SPEC.md "Not while copies are damaged"); follows "Could not make room: ".</summary>
    public static string RoomWhileDamaged(string? drive) => $"some copies on {(string.IsNullOrEmpty(drive) ? "the drive" : drive)} are damaged; press OK first";
    public const string BackupKindsHint = "Only photos and videos are copied from these folders. To include documents too, choose Everything in these folders.";
    public const string BackupKeepOne = "Keep at least one folder ticked.";
    /// <summary>The answer's buttons that are not words of their own elsewhere (<see cref="MoveCore.HealthWords"/> writes them; also <see cref="BackupNow"/> and <see cref="SignIn"/>).</summary>
    public const string SetUpBackup = "Set up backup";
    public const string Ok = "OK";
    /// <summary>What the Back up now button says while a backup runs.</summary>
    public const string BackupNowRunning = "Backing up…";
    public const string CheckButton = "Check my backup";
    public static string CheckRunning(int done, int n) => $"Checking: {done} of {n}";
    public static string CheckLast(string when) => $"Last checked {when}.";
    /// <summary>A check that could not run (SPEC.md's wording table, "Check: progress and result").</summary>
    public static string CheckFailed(string reason) => $"Could not check your backup: {reason}.";
    /// <summary>A check or Make room now that could not start because a move or a backup has the drive (BusyWithBackup is SPEC.md's).</summary>
    public const string BusyWithMove = "ARK Cleanup is busy with another move; try again in a moment";
    public const string BusyWithBackup = "ARK Cleanup is busy with the backup; try again in a moment";
    public const string ChooseDriveFirst = "choose a drive first";
    public const string ReasonSignIn = "the user name or password was not accepted";
    public static string EveryoneTitle(string? drive) => $"Everyone on {DriveOrNone(drive)}";
    public static string EveryoneAsOf(string when) => $"As of {when}.";
    public static string EveryoneAlone(string? drive) => $"Other phones and computers at home can back up to {DriveOrNone(drive)} too. Each gets its own folder and shows up here.";
    public static string RoomNowButton(long size) => $"Make room now ({Format.Bytes(size)})";
    public static string RoomNowAsk(int n, long size, string? drive) =>
        $"Remove {n} files ({Format.Bytes(size)}) from this PC? Each one is safe on {DriveOrNone(drive)}, and ARK Cleanup checks its copy again first. You can bring any of them back.";
    public const string RoomNowNothing = "Nothing could be removed just now.";
    public static string RoomNowFailed(string reason) => $"Could not make room: {reason}.";

    // Make room by itself.
    public const string RoomTitle = "Make room by itself";
    public const string RoomNever = "Keep everything on this PC";
    public const string RoomAge = "Remove what has been safe on the drive for 30 days";
    public const string RoomTight = "Only when this PC is almost full";
    public const string RoomMoved = "Remove each file as soon as it is safe on the drive";
    public const string RoomNote = "A file is removed only after ARK Cleanup has read its copy on the drive again and found it the same.";
    public static string RoomRunning(int done, int n) => $"Making room: {done} of {n}";
    public static string RoomResult(long size, string drive) => $"Made {Format.Bytes(size)} of room. Those files are safe on {drive}.";
    /// <summary>A cloud folder on this PC: the files stay inside it until the sync app has uploaded them, so no room is claimed yet.</summary>
    public static string RoomResultCloud(string drive) => $"Those files are safe on {drive}. The space comes back on this PC as {drive} finishes uploading.";
    public const string RoomNow = "Make room now";

    // Bring everything back.
    public const string RestoreButton = "Bring everything back";
    public static string RestoreTitle(string drive) => $"Bring back from {drive}";
    public static string RestoreRow(string deviceFolder, int n, long size) => $"{deviceFolder} · {n} files · {Format.Bytes(size)}";
    public const string RestoreText = "Files go back where they were. Anything already here is left alone.";
    public static string RestoreNoRoom(long free, long needed) => $"This PC has {Format.Bytes(free)} free; bringing these back needs {Format.Bytes(needed)}.";
    public static string RestoreProgress(int done, int n) => $"Bringing back {done} of {n}";
    public static string RestoreDone(int n) => n == 1 ? "Brought back 1 file" : $"Brought back {n} files";
    public static string RestoreAlreadyHere(int k) => $"{k} were already here.";
    // Not in SPEC.md's table (with RestoreNothing, RestoreFailed and RestoreOther below): as the Mac's screen says them.
    public const string RestoreLooking = "Looking…";
    /// <summary>After a row's "{device folder} · {n} files · {size}" when the folder is this PC's own.</summary>
    public const string RestoreOwn = "from this PC";
    /// <summary>The title when nothing could be brought back (no room, the drive went away, or the busy words).</summary>
    public const string RestoreNothingBack = "Nothing was brought back";

    // Reasons, after "Couldn't move: " or "Skipped: ".
    public const string ReasonFull = "the drive is full";
    /// <summary>A file that cannot be backed up (<see cref="MoveCore.CannotWhy"/>: "fat32").</summary>
    public const string ReasonFat = MoveCore.Fat32Reason;
    public const string ReasonChanged = "the file changed while it was being moved";
    public const string ReasonMismatch = "the copy on the drive did not match";
    public const string ReasonGone = "the drive stopped answering";
    public const string ReasonRejected = "the drive would not accept it";
    /// <summary>A file that cannot be backed up (<see cref="MoveCore.CannotWhy"/>: "denied").</summary>
    public const string ReasonUnreadable = MoveCore.DeniedReason;
    public const string ReasonMissing = "it is no longer here";
    /// <summary>Windows only: another app holds the file (the app's existing removal wording).</summary>
    public const string ReasonInUse = "it is in use by an app that is open";
    /// <summary>Windows only: Windows refused to remove the original (the app's existing removal wording).</summary>
    public const string ReasonRefused = "Windows refused access";
    /// <summary>Not in SPEC.md: the files a stopped move never reached.</summary>
    public const string ReasonStopped = "you stopped the move";

    // Advice, from MoveCore.Diagnose.
    public static string Advice(string code) => code switch
    {
        "stalled" => "The drive stopped answering. Is it still plugged in and powered?",
        "weak_wifi" => "The Wi-Fi signal is weak here. Moving closer to the router speeds this up.",
        "slow_band" => "You are on the slower 2.4 GHz Wi-Fi band. Your router's 5 GHz network, if it has one, is faster.",
        "slow_drive" => "Your Wi-Fi is fast; the drive is the slow part. A blue (USB 3) port on the router can help.",
        "low_battery" => "The battery is low. Plug in the charger so the move is not paused.",
        "hot" => "The PC is warm, so the move slows down to let it cool.",
        _ => "",
    };
    public const string PausedForBattery = "Paused to save the battery. Plug in the charger to carry on.";

    // The set-up guide.
    public const string GuideTitle = "Use a drive on your router";
    public const string GuideVideo = "Watch the video";
    public static readonly IReadOnlyList<(string Step, string Text)> GuideSteps =
    [
        ("Find the USB port on your router.", "It is usually on the back. A blue port (USB 3) is faster."),
        ("Plug in your drive.", "A large hard disk may need its own power supply. exFAT or NTFS formats hold files over 4 GB, if your router supports them."),
        ("Turn on sharing for the drive.", "Open your router's app or settings page and switch on USB sharing. It may be called Storage sharing, File sharing or Network drive."),
        ("Come back to ARK Cleanup on the same Wi-Fi.", "Then click Find my drive."),
        ("Sign in if asked.", "Use the sharing user name and password from your router, not the Wi-Fi password. Some routers need none."),
        ("Choose files and click Move to a drive.", "Each file is copied, checked, and only then removed here."),
    ];

    // Windows only: what Windows 11 24H2 refuses, in plain words. ARK Cleanup never changes Windows' security settings.
    public const string SigningTitle = "Windows will not connect to this drive: the router cannot sign its file sharing, which Windows now requires.";
    public static string SigningText(string address) => $"Give the router's shared drive a user name and password in its settings, or try ftp://{address}. ARK Cleanup does not change Windows' security settings.";
    public const string GuestBlockedTitle = "Windows does not allow guest access to shared drives on this PC.";
    public static string GuestBlockedText(string address) => $"Give the router's shared drive a user name and password in its settings and sign in with them, or try ftp://{address}.";
    public const string WrongPassword = "That user name and password did not work.";
    public const string NotFound = "Nothing answered at that address.";

    // Windows only: organisation policy.
    public const string PolicyNoMove = "Your organisation has turned off moving files to a drive on this PC.";
    public const string PolicyNoFtp = "Your organisation does not allow FTP on this PC.";
    public const string PolicyNeedsFtps = "Your organisation allows FTP only when it is encrypted, and this drive does not offer that.";
    public static string PolicyNotListed(string address) => $"Your organisation allows only certain drives, and {address} is not one of them.";
    public const string RecycledNote = "Your organisation keeps removed files in the Recycle Bin, so the space comes back when it is emptied.";

    // Windows only: plain buttons the shared table leaves to each app.
    public const string Open = "Open";
    public const string Back = "Back";
    public const string Close = "Close";
    public const string Done = "Done";
    public const string ForgetDrive = "Forget this drive";
    public const string NoMovedYet = "Nothing moved yet.";
    public static string CouldNotBringBack(string reason) => $"Couldn't bring it back: {reason}.";
    public static string BringBackSignIn(string drive) => $"Sign in to {drive} first: open Move to a drive, choose it, and keep Remember on this PC ticked.";
    public static string BringBackNotHere(string drive) => $"{drive} is not connected. Connect it to this PC or your home network and try again.";

    // Windows only: the second round's organisation policy.
    public const string PolicyNoCloud = "Your organisation has turned off cloud folders as a destination on this PC.";
    public const string PolicyNoBeyond = "Your organisation allows only drives on the home network or plugged into this PC.";
    public const string PolicyNoBackup = "Your organisation has turned off Back up by itself on this PC.";
    public const string PolicyNoRoom = "Your organisation has turned off Make room by itself on this PC.";

    // Windows only: plain words the shared table leaves to each app (second round).
    public const string BackupChooseDrive = "Choose a drive";
    /// <summary>Its place in the navigation rail (the screen itself is titled <see cref="BackupTitle"/>).</summary>
    public const string BackupNav = "Backup";
    public const string BackupChange = "Change";
    public const string BackupNoDrive = "No drive chosen yet";
    public const string BackupRemoveFolder = "Remove";
    public const string BackupOff = "Back up by itself is off.";
    public const string BackupNever = "Nothing backed up yet.";
    /// <summary>The Store and organisation MSIX editions have no background task: they back up while the app is open.</summary>
    public const string BackupWhileOpen = "This edition backs up while ARK Cleanup is open. Keep it open, or click Back up now.";
    /// <summary>The task could not be registered (Task Scheduler refused): the app still backs up while it is open.</summary>
    public const string BackupNoTask = "Windows would not schedule the backup, so it runs while ARK Cleanup is open.";
    public static string BackupInCloud(string folder, string drive) => $"{folder} is already inside {drive}, so {drive} keeps it. ARK Cleanup does not copy it a second time.";
    public static string RoomNowText(long size) => $"Removes backed-up files from this PC now: {Format.Bytes(size)}.";
    public const string RoomNothing = "Nothing to remove: no backed-up file is waiting here.";
    public const string RestoreNothing = "There is nothing from ARK Cleanup on this drive yet.";
    public const string RestoreStart = "Bring these back";
    public static string RestoreFailed(int k) => k == 1 ? "1 could not be brought back. Try again when the drive is steady." : $"{k} could not be brought back. Try again when the drive is steady.";
    public const string RestoreOther = "From another device: its files go into your user folder, in the same folders as there.";
    public const string CloudUploadingHint = "Files that are still uploading keep their room until the upload is finished.";
}
