using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ArkCleanup.App.ViewModels;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Sample;

namespace ArkCleanup.App.Tests;

/// <summary>A pretend Task Scheduler: it only writes down what the backup asked of it. Tests never touch the real one.</summary>
internal sealed class RecordingSchedule : IBackupSchedule
{
    private readonly List<(bool On, bool OnBattery, bool NeedsNetwork)> _calls = [];

    /// <summary>Windows says no to every change (the task cannot be registered on this PC).</summary>
    public bool Refuse { get; set; }
    public bool Supported => true;

    public IReadOnlyList<(bool On, bool OnBattery, bool NeedsNetwork)> Calls
    {
        get { lock (_calls) return [.. _calls]; }
    }

    public bool Apply(bool on, bool onBattery, bool needsNetwork)
    {
        lock (_calls) _calls.Add((on, onBattery, needsNetwork));
        return !Refuse;
    }
}

/// <summary>Back up by itself on the sample PC: its screen, the card on the first screen and the background run.</summary>
public class BackupScreenTests
{
    private const string Usb = "SAMPLE USB (E:)";

    /// <summary>The answer's Set up backup, then the plugged-in drive (the one choice that sets it up), then the first run.</summary>
    private static async Task<BackupViewModel> SetUpAsync(Screen s)
    {
        var b = s.Vm.Backup;
        b.AnswerCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);
        await b.SettleAsync();
        Screen.Pump();
        return b;
    }

    /// <summary>The words of every text showing in the window, a button's included.</summary>
    private static List<string> Texts(Screen s)
    {
        Screen.Pump();
        return s.Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!).ToList();
    }

    private static string DeviceFolder(Screen s) =>
        Path.Combine(Assert.IsType<SampleDriveService>(s.Vm.Services.Drives).UsbFolder, "ARK Cleanup", "SAMPLE-PC");

    [AvaloniaFact]
    public async Task Not_backed_up_yet_then_one_choice_of_drive_sets_it_up()
    {
        using var s = new Screen();
        var b = s.Vm.Backup;
        Assert.Equal("off", b.Health);
        Assert.Equal("Not backed up yet", b.Headline);
        Assert.Equal(MoveWords.SetUpBackup, b.Button);
        Assert.True(b.HasButton);
        Assert.False(b.IsOn);
        Assert.Equal(new[] { "Pictures", "Videos" }, b.Folders.Where(f => f.IsOn).Select(f => f.Name));
        s.Vm.ShowBackupCommand.Execute(null);
        Assert.Contains("Not backed up yet", Texts(s));
        s.Shot("01-off", "backup");

        b.AnswerCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.Equal(MovePurpose.Backup, mv.Purpose);
        Assert.Equal(MoveWords.BackupChoosingText, mv.PickText);
        var usb = Assert.Single(mv.PluggedIn);
        Assert.Equal(Usb, usb.Label);
        s.Shot("02-choose-drive", "backup");
        await mv.PickCommand.ExecuteAsync(usb);
        Assert.Null(s.Vm.Move);                                       // the drive passed its check: the sheet is gone
        Assert.DoesNotContain(mv.CheckLines, l => l.StartsWith("Writes about ", StringComparison.Ordinal));   // no speed test
        Assert.True(b.IsOn);
        await b.SettleAsync();
        Screen.Pump();

        Assert.Equal("safe", b.Health);
        Assert.True(b.IsSafe);
        Assert.Equal("Everything is safe", b.Headline);
        Assert.Contains(" files are on SAMPLE USB (E:). Last backed up today at ", b.Sentence, StringComparison.Ordinal);
        Assert.False(b.HasButton);
        Assert.Equal(Usb, b.DriveText);
        Assert.Equal(MoveWords.BackupNow, b.NowText);
        string holiday = Path.Combine(s.Vm.Services.Folders.Videos, "holiday.mp4");
        Assert.Equal(File.ReadAllBytes(holiday), File.ReadAllBytes(Path.Combine(DeviceFolder(s), "Videos", "holiday.mp4")));
        Assert.True(File.Exists(holiday));                            // nothing is removed from this PC

        var row = Assert.Single(b.FamilyRows);
        Assert.True(row.Own);
        Assert.StartsWith("SAMPLE-PC (this PC) · ", row.Text, StringComparison.Ordinal);
        Assert.Equal(MoveWords.EveryoneTitle(Usb), b.FamilyTitle);
        Assert.Contains(MoveWords.EveryoneAlone(Usb), b.FamilyNote, StringComparison.Ordinal);
        var texts = Texts(s);
        Assert.Contains("Everything is safe", texts);
        Assert.Contains(row.Text, texts);
        s.Shot("03-safe", "backup");
    }

    [AvaloniaFact]
    public async Task Backup_screen_in_dark()
    {
        using var s = new Screen(dark: true);
        var b = await SetUpAsync(s);
        s.Vm.ShowBackupCommand.Execute(null);
        await b.SettleAsync();
        s.Shot("03-safe-dark", "backup");
        s.Vm.Services.Moves.UpdateBackup(x => x with { Damaged = 1 });
        b.Refresh();
        s.Shot("04-damaged-dark", "backup");
        s.Vm.ShowCleanCommand.Execute(null);
        s.Shot("05-card-damaged-dark", "backup");
    }

    [AvaloniaFact]
    public async Task Damaged_copies_are_said_until_OK()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        s.Vm.Services.Moves.UpdateBackup(x => x with { Damaged = 2 });
        b.Refresh();
        Assert.Equal("damaged", b.Health);
        Assert.True(b.IsDamaged);
        Assert.Equal("Some copies on SAMPLE USB (E:) are damaged", b.Headline);
        Assert.StartsWith("2 copies could not be read back correctly.", b.Sentence, StringComparison.Ordinal);
        Assert.Equal(MoveWords.Ok, b.Button);
        Assert.True(b.HasButton);
        s.Vm.ShowBackupCommand.Execute(null);
        Assert.Contains(MoveWords.Ok, Texts(s));
        s.Shot("04-damaged", "backup");

        b.AnswerCommand.Execute(null);
        Assert.Equal("safe", b.Health);
        Assert.Equal(0L, s.Vm.Services.Moves.Backup().Damaged);
        Assert.Equal(0L, s.Vm.Services.Moves.Backup().Lost);
        await b.SettleAsync();
    }

    [AvaloniaFact]
    public async Task Files_that_cannot_be_backed_up_are_named_with_no_button()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        s.Vm.Services.Moves.UpdateBackup(x => x with { Cannot = 2, CannotWhy = "fat32", CannotNames = ["film.mkv", "game.iso"] });
        b.Refresh();
        Assert.Equal("cannot", b.Health);
        Assert.True(b.IsCaution);
        Assert.Equal("2 files cannot be backed up", b.Headline);
        Assert.StartsWith("film.mkv and game.iso are over 4 GB. The format of SAMPLE USB (E:) (FAT32) cannot hold files that big.", b.Sentence, StringComparison.Ordinal);
        Assert.False(b.HasButton);
    }

    [AvaloniaFact]
    public async Task The_card_on_the_first_screen_shows_the_screens_answer()
    {
        using var s = new Screen();
        var b = s.Vm.Backup;
        var texts = Texts(s);
        Assert.Contains(MoveWords.BackupTitle, texts);
        Assert.Contains("Not backed up yet", texts);
        Assert.Contains(MoveWords.SetUpBackup, texts);
        Assert.Equal(b.Headline, b.CardHeadline);
        s.Shot("05-card-off", "backup");

        // The card's button is the answer's: Set up backup opens the drive picker.
        var setUp = s.Window.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Content is string c && c == MoveWords.SetUpBackup);
        setUp.Command!.Execute(setUp.CommandParameter);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.Equal(MovePurpose.Backup, mv.Purpose);
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);
        await b.SettleAsync();
        texts = Texts(s);
        Assert.Contains("Everything is safe", texts);
        Assert.Contains(b.Sentence, texts);
        Assert.DoesNotContain(MoveWords.SetUpBackup, texts);
        s.Shot("05-card-safe", "backup");

        // Anywhere else on the card opens the screen.
        var card = s.Window.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("cardlink"));
        card.Command!.Execute(card.CommandParameter);
        Assert.True(s.Vm.IsBackup);
        await b.SettleAsync();
    }

    [AvaloniaFact]
    public void The_organisations_policy_off_shows_its_words_and_no_switch()
    {
        using var s = new Screen(policy: new ArkCleanupPolicy { AllowBackup = false, Managed = true });
        var b = s.Vm.Backup;
        Assert.False(b.Allowed);
        Assert.False(b.HasButton);
        Assert.Equal("", b.CardHeadline);
        Assert.Equal(MoveWords.PolicyNoBackup, b.CardSentence);
        Assert.Contains(MoveWords.PolicyNoBackup, Texts(s));                              // the card
        Assert.DoesNotContain(MoveWords.SetUpBackup, Texts(s));
        s.Vm.ShowBackupCommand.Execute(null);
        Assert.Contains(MoveWords.PolicyNoBackup, Texts(s));
        Assert.DoesNotContain(s.Window.GetVisualDescendants().OfType<ToggleSwitch>(), t => t.IsEffectivelyVisible);
        s.Shot("06-policy-off", "backup");
    }

    [AvaloniaFact]
    public void Make_room_off_by_policy_shows_its_words_in_its_place()
    {
        using var s = new Screen(policy: new ArkCleanupPolicy { AllowMakeRoom = false, Managed = true });
        var b = s.Vm.Backup;
        Assert.True(b.Allowed);
        Assert.False(b.RoomAllowed);
        Assert.True(b.ShowRoomPolicy);
        s.Vm.ShowBackupCommand.Execute(null);
        var texts = Texts(s);
        Assert.Contains(MoveWords.PolicyNoRoom, texts);
        Assert.DoesNotContain(MoveWords.RoomMoved, texts);
        Assert.Contains(s.Window.GetVisualDescendants().OfType<ToggleSwitch>(), t => t.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void A_folder_not_for_photos_brings_the_kinds_hint_and_one_folder_stays_ticked()
    {
        using var s = new Screen();
        var b = s.Vm.Backup;
        Assert.True(b.IsMemories);
        Assert.False(b.KindsHint);
        b.Folders.Single(f => f.Name == "Documents").IsOn = true;
        Assert.True(b.KindsHint);
        Assert.Equal(3, s.Vm.Services.Moves.Backup().Folders.Count);
        s.Vm.ShowBackupCommand.Execute(null);
        Assert.Contains(MoveWords.BackupKindsHint, Texts(s));
        s.Shot("07-kinds-hint", "backup");

        b.IsAll = true;
        Assert.Equal("all", s.Vm.Services.Moves.Backup().Kinds);
        Assert.False(b.KindsHint);
        Assert.False(b.IsMemories);
        Assert.DoesNotContain(MoveWords.BackupKindsHint, Texts(s));

        foreach (var f in b.Folders.Where(f => f.IsOn).ToList()) f.IsOn = false;
        Screen.Pump();
        Assert.Equal(MoveWords.BackupKeepOne, s.Vm.Toast);
        Assert.Single(b.Folders, f => f.IsOn);                                             // the last one stays ticked
        Assert.Single(s.Vm.Services.Moves.Backup().Folders);
    }

    [AvaloniaFact]
    public async Task Make_room_now_asks_once_then_removes_what_is_safe_and_says_so()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        string holiday = Path.Combine(s.Vm.Services.Folders.Videos, "holiday.mp4");
        s.Vm.ShowBackupCommand.Execute(null);                                               // Shown(): what Make room now would free
        await b.SettleAsync();
        Screen.Pump();
        Assert.True(b.HasRoomNow);
        Assert.StartsWith("Make room now (", b.RoomNowText, StringComparison.Ordinal);
        Assert.Contains(b.RoomNowText, Texts(s));
        s.Shot("08-make-room", "backup");

        b.RoomNowCommand.Execute(null);
        Assert.True(b.IsAsking);
        Assert.StartsWith("Remove ", b.AskText, StringComparison.Ordinal);
        Assert.EndsWith("You can bring any of them back.", b.AskText, StringComparison.Ordinal);
        Assert.Equal(MoveWords.RoomNow, b.AskYesText);
        Assert.True(File.Exists(holiday));                                                  // nothing goes before the answer
        s.Shot("09-make-room-ask", "backup");

        b.AskYesCommand.Execute(null);
        Assert.False(b.IsAsking);
        await b.SettleAsync();
        Screen.Pump();
        Assert.False(b.IsAsking);                                                           // asked once, never again
        Assert.False(File.Exists(holiday));
        Assert.True(File.Exists(Path.Combine(DeviceFolder(s), "Videos", "holiday.mp4")));
        Assert.StartsWith("Made ", s.Vm.Toast, StringComparison.Ordinal);
        Assert.Contains("Those files are safe on SAMPLE USB (E:).", s.Vm.Toast, StringComparison.Ordinal);
        Assert.False(b.HasRoomNow);                                                         // nothing is left to free
    }

    [AvaloniaFact]
    public async Task Sign_in_must_find_the_backups_own_drive_at_its_address()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        var moves = s.Vm.Services.Moves;
        string driveId = moves.Backup().DriveId;
        string marker = Path.Combine(Assert.IsType<SampleDriveService>(s.Vm.Services.Drives).UsbFolder, "ARK Cleanup", ".ark-destination");
        string own = File.ReadAllText(marker);
        const string other = """{"app":"ARK Cleanup","v":1,"id":"someone-elses-drive","created":"2026-01-01T00:00:00Z"}""";

        // Something else answers at the drive's place and asks for a password: Sign in finds it is not the drive.
        File.WriteAllText(marker, other);
        moves.UpdateBackup(x => x with { Wait = "sign_in" });
        b.Refresh();
        Assert.Equal(MoveWords.SignIn, b.Button);
        b.AnswerCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.True(mv.IsSignIn);
        await mv.SignInCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.Same(mv, s.Vm.Move);                                                         // still open, on the picker, saying why
        Assert.True(mv.IsPick);
        Assert.Equal(("This is not " + Usb, MoveWords.NotTheDriveText(Usb)), (mv.ProblemTitle, mv.ProblemText));
        Assert.Equal(other, File.ReadAllText(marker));                                      // nothing written there
        Assert.Equal(driveId, moves.Backup().DriveId);                                      // the backup keeps its drive
        Assert.DoesNotContain(moves.Drives(), d => d.Id == "someone-elses-drive");          // and that drive is not remembered
        s.Shot("12-sign-in-not-the-drive", "backup");
        await mv.CloseCommand.ExecuteAsync(null);

        // No marker at all (a new disk in its place): the same, and none is made.
        File.Delete(marker);
        b.AnswerCommand.Execute(null);
        mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        await mv.SignInCommand.ExecuteAsync(null);
        Assert.Equal("This is not " + Usb, mv.ProblemTitle);
        Assert.False(File.Exists(marker));
        Assert.Equal(driveId, moves.Backup().DriveId);
        await mv.CloseCommand.ExecuteAsync(null);

        // Its own drive again: signed in, the sheet closes and a run follows.
        File.WriteAllText(marker, own);
        b.AnswerCommand.Execute(null);
        mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        await mv.SignInCommand.ExecuteAsync(null);
        Assert.Null(s.Vm.Move);
        await b.SettleAsync();
        Assert.Equal(driveId, moves.Backup().DriveId);
        Assert.Equal(own, File.ReadAllText(marker));
    }

    /// <summary>
    /// SPEC.md "The backup's id at another place": a copy of the drive's ARK Cleanup folder carries its id. Chosen for
    /// Bring everything back (or a move), it is refused before anything is written, and the backup keeps its drive;
    /// chosen for the backup (Change), it takes the drive's place.
    /// </summary>
    [AvaloniaFact]
    public async Task A_drive_that_holds_the_backup_at_another_place_is_taken_only_for_the_backup()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        var moves = s.Vm.Services.Moves;
        var sample = Assert.IsType<SampleDriveService>(s.Vm.Services.Drives);
        string driveId = moves.Backup().DriveId;
        Copy(Path.Combine(sample.UsbFolder, "ARK Cleanup"), Path.Combine(sample.RouterFolder, "ARK Cleanup"));
        const string router = "USB_Storage on 192.168.1.1";
        var before = FilesIn(sample.RouterFolder);

        b.BringBackCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        await mv.FindCommand.ExecuteAsync(null);
        await mv.PickCommand.ExecuteAsync(mv.Network.Single(n => n.Label == router));
        Screen.Pump();
        Assert.True(mv.IsPick, mv.ProblemText);
        Assert.Equal((router + " holds your backup", MoveWords.HoldsBackupText(Usb)), (mv.ProblemTitle, mv.ProblemText));
        Assert.Equal("It has the same ARK Cleanup folder as SAMPLE USB (E:), the drive your backup uses. To use it here, choose it for the backup with Change first.",
            mv.ProblemText);
        Assert.Equal(before, FilesIn(sample.RouterFolder));                                // nothing is written on it
        Assert.Equal([(driveId, sample.UsbFolder)], moves.Drives().Select(d => (d.Id, d.Path)));   // the backup keeps its drive
        Assert.Equal(driveId, moves.Backup().DriveId);
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);                                 // its own drive, at its own place: as before
        Screen.Pump();
        Assert.True(mv.IsRestore, mv.ProblemText);
        await mv.CloseCommand.ExecuteAsync(null);

        // Change: the copy takes the drive's place.
        b.ChooseDriveCommand.Execute(null);
        mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.Equal(MovePurpose.Backup, mv.Purpose);
        await mv.FindCommand.ExecuteAsync(null);
        await mv.PickCommand.ExecuteAsync(mv.Network.Single(n => n.Label == router));
        Screen.Pump();
        Assert.Null(s.Vm.Move);
        await b.SettleAsync();
        Assert.Equal(driveId, moves.Backup().DriveId);
        Assert.Equal([(driveId, sample.RouterFolder)], moves.Drives().Select(d => (d.Id, d.Path)));

        // Now the drive plugged in is the one elsewhere.
        b.BringBackCommand.Execute(null);
        mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);
        Screen.Pump();
        Assert.True(mv.IsPick, mv.ProblemText);
        Assert.Equal((Usb + " holds your backup", MoveWords.HoldsBackupText(router)), (mv.ProblemTitle, mv.ProblemText));
        Assert.Equal(driveId, moves.Backup().DriveId);
        await mv.CloseCommand.ExecuteAsync(null);

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.EnumerateDirectories(from)) Copy(d, Path.Combine(to, Path.GetFileName(d)));
        }

        static List<(string, long, long)> FilesIn(string dir) =>
            Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(f => (f, File.GetLastWriteTimeUtc(f).Ticks, File.Exists(f) ? new FileInfo(f).Length : -1L)).ToList();
    }

    [AvaloniaFact]
    public async Task Bring_everything_back_lists_the_drive_and_puts_back_what_is_missing()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        string holiday = Path.Combine(s.Vm.Services.Folders.Videos, "holiday.mp4");
        byte[] bytes = File.ReadAllBytes(holiday);
        File.Delete(holiday);

        s.Vm.ShowBackupCommand.Execute(null);
        await b.SettleAsync();
        b.BringBackCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.Equal(MovePurpose.Restore, mv.Purpose);
        Assert.Equal(MoveWords.RestoreChoose, mv.PickText);
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);
        Screen.Pump();
        Assert.True(mv.IsRestore, mv.ProblemText);
        Assert.Equal(MoveWords.RestoreTitle(Usb), mv.RestoreTitle);
        var row = Assert.Single(mv.RestoreRows);
        Assert.StartsWith("SAMPLE-PC · ", row.Text, StringComparison.Ordinal);
        Assert.EndsWith(" · " + MoveWords.RestoreOwn, row.Text, StringComparison.Ordinal);
        s.Shot("10-bring-back", "backup");

        await mv.BringBackCommand.ExecuteAsync(row);
        Screen.Pump();
        Assert.True(mv.RestoreEnded);
        Assert.Equal(MoveWords.RestoreDone(1), mv.RestoreTitle);
        Assert.EndsWith(" were already here.", mv.RestoreText, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(holiday));
        Assert.False(s.Vm.Services.Moves.IsLocked(MoveStore.BackupLock));                 // the drive is free again
        Assert.False(s.Vm.Services.Moves.IsLocked(MoveStore.MoveLock));
        s.Shot("11-brought-back", "backup");
        await mv.CloseCommand.ExecuteAsync(null);
        Assert.Null(s.Vm.Move);
    }

    [AvaloniaFact]
    public async Task A_folder_of_your_own_gets_its_folder_on_the_drive_and_is_backed_up()
    {
        using var s = new Screen();
        var b = await SetUpAsync(s);
        string mine = Path.Combine(s.Vm.Services.Folders.UserProfile, "Family recipes");
        string cake = Path.Combine(mine, "cake.jpg");
        Directory.CreateDirectory(mine);
        File.WriteAllText(cake, "a photo of a cake");
        File.SetLastWriteTimeUtc(cake, DateTime.UtcNow.AddDays(-3));                       // not changed in the last 2 minutes
        s.Vm.PickFolder = _ => Task.FromResult<string?>(mine);
        s.Vm.ShowBackupCommand.Execute(null);
        await b.SettleAsync();

        await b.AddFolderCommand.ExecuteAsync(null);
        Assert.True(b.IsMapOpen);
        Assert.Equal(MoveWords.BackupMapTitle, b.MapTitle);
        Assert.Equal(MoveWords.BackupMapGo, b.MapGoText);
        Assert.Equal("Family recipes", b.MapTarget);
        Assert.False(b.HasMapNote);
        s.Shot("12-folder-of-your-own", "backup");

        b.MapGoCommand.Execute(null);                                                       // Add and back up now
        Assert.False(b.IsMapOpen);
        await b.SettleAsync();
        Screen.Pump();
        var added = Assert.Single(b.Added);
        Assert.True(added.IsOn);
        Assert.Single(s.Vm.Services.Moves.Backup().Added);
        Assert.Single(Directory.EnumerateFiles(DeviceFolder(s), "cake.jpg", SearchOption.AllDirectories));
        Assert.Contains(added.Text, Texts(s));
    }

    [AvaloniaFact]
    public async Task The_Store_edition_backs_up_while_the_app_is_open_and_keeps_no_task()
    {
        var schedule = new RecordingSchedule();
        using var s = new Screen(edition: EditionKind.Store, schedule: schedule);
        var b = s.Vm.Backup;
        Assert.False(b.UsesTask);
        Assert.True(b.WhileOpen);
        Assert.Equal(MoveWords.BackupWhileOpen, b.WhileOpenText);
        await SetUpAsync(s);
        Assert.Equal("safe", b.Health);
        s.Vm.ShowBackupCommand.Execute(null);
        await b.SettleAsync();
        Assert.Contains(MoveWords.BackupWhileOpen, Texts(s));
        s.Shot("13-store-edition", "backup");

        Assert.False(b.Turn());                                                              // just backed up: not due
        s.Vm.Services.Moves.UpdateBackup(x => x with { LastTry = 1 });
        Assert.True(b.Turn());                                                               // due: a turn runs
        await b.SettleAsync();
        Assert.NotEqual(1L, s.Vm.Services.Moves.Backup().LastTry);
        Assert.Empty(schedule.Calls);
    }

    [AvaloniaFact]
    public async Task The_installed_edition_keeps_its_task_in_step_with_the_switch_and_the_battery()
    {
        var schedule = new RecordingSchedule();
        using var s = new Screen(edition: EditionKind.Installer, schedule: schedule);
        var b = s.Vm.Backup;
        Assert.True(b.UsesTask);
        Assert.False(b.WhileOpen);
        Assert.False(b.HasWhileOpen);
        await SetUpAsync(s);
        Assert.Equal((true, false, false), Assert.Single(schedule.Calls));
        Assert.False(b.Turn());                                                              // the task's to do, not the window's

        b.OnBattery = true;
        await b.SettleAsync();
        Assert.Equal((true, true, false), schedule.Calls[^1]);
        b.IsOn = false;
        await b.SettleAsync();
        Assert.Equal((false, false, false), schedule.Calls[^1]);
        Assert.Equal(3, schedule.Calls.Count);
        Assert.Null(s.Vm.Services.Moves.TaskNote());

        // Windows refuses the task: the app backs up while it is open instead, and says so.
        schedule.Refuse = true;
        b.IsOn = true;
        await b.SettleAsync();
        Screen.Pump();
        Assert.True(b.TaskRefused);
        Assert.True(b.WhileOpen);
        Assert.Equal(MoveWords.BackupNoTask, b.WhileOpenText);
    }

    [Fact]
    public void The_scheduled_tasks_start_never_opens_a_window()
    {
        Assert.Equal(StartMode.Backup, Program.Decide([BackupTask.Switch], windows: true));
        Assert.Equal(StartMode.Nothing, Program.Decide([BackupTask.Switch], windows: false));
        Assert.Equal(StartMode.Nothing, Program.Decide([BackupTask.Switch, "--sample"], windows: true));
        Assert.Equal(StartMode.Window, Program.Decide([], windows: true));
        Assert.Equal(StartMode.Window, Program.Decide(["--sample"], windows: true));
        Assert.Equal(StartMode.Elevated, Program.Decide(["--elevated", "pipe"], windows: true));
    }
}
