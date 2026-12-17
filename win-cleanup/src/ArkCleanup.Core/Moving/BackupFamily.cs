using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArkCleanup.Platform;
using ArkCleanup.Reporting;

namespace ArkCleanup.Moving;

// The third round of move-spec/SPEC.md, "A backup a family can live with" (2026-12-15): how the screen says when,
// Check my backup, this PC's status file and everyone else's, and the one status object the screen binds to. The Mac's
// backup.py is the reference; the rules and the words are in MoveCore.

/// <summary>
/// {when} in the wording (SPEC.md): "today at 7:42", "yesterday at 21:10", "on 12 December" (with the year when it is
/// not this one). The time is hours and minutes as the Mac's said_when writes them, on the clock the PC uses: "19:42",
/// or, where the culture's short time is a 12-hour one ("h"), "7:42 PM" ("12:05 AM" just after midnight). The month
/// is the English name.
/// </summary>
public static class BackupWhen
{
    private const long LastSecond = 253_402_300_799;        // 9999-12-31T23:59:59Z: the last time a date can hold

    /// <summary>"" for never (0). <paramref name="culture"/> and <paramref name="zone"/> are the PC's own when left out; tests fix them.</summary>
    public static string Said(long thenS, long nowS, CultureInfo? culture = null, TimeZoneInfo? zone = null)
    {
        if (thenS <= 0 || thenS > LastSecond || nowS < MoveCore.DayS || nowS > LastSecond) return "";
        culture ??= CultureInfo.CurrentCulture;
        zone ??= TimeZoneInfo.Local;
        DateTime then = Local(thenS, zone), now = Local(nowS, zone), yesterday = Local(nowS - MoveCore.DayS, zone);
        string minutes = then.Minute.ToString("D2", CultureInfo.InvariantCulture);
        string clock = Hour12(culture.DateTimeFormat.ShortTimePattern)
            ? (then.Hour % 12 == 0 ? 12 : then.Hour % 12).ToString(CultureInfo.InvariantCulture) + ":" + minutes + (then.Hour < 12 ? " AM" : " PM")
            : then.Hour.ToString(CultureInfo.InvariantCulture) + ":" + minutes;
        if (then.Date == now.Date) return "today at " + clock;
        if (then.Date == yesterday.Date) return "yesterday at " + clock;
        string day = "on " + then.Day.ToString(CultureInfo.InvariantCulture) + " " + CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(then.Month);
        return then.Year == now.Year ? day : day + " " + then.Year.ToString(CultureInfo.InvariantCulture);
    }

    private static DateTime Local(long seconds, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(seconds), zone).DateTime;

    /// <summary>Does a .NET time pattern write a 12-hour clock: an "h" before any "H"? Quoted text and escaped characters are not part of the pattern ("HH 'h' mm" is 24-hour).</summary>
    internal static bool Hour12(string? pattern)
    {
        if (pattern is null) return false;
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\') i++;
            else if (c is '\'' or '"')
            {
                int end = pattern.IndexOf(c, i + 1);
                if (end < 0) return false;
                i = end;
            }
            else if (c == 'h') return true;
            else if (c == 'H') return false;
        }
        return false;
    }
}

/// <summary>"Checking: {done} of {n}".</summary>
public sealed record CheckProgress(int Done, int Total);

/// <summary>
/// What Check my backup found. <see cref="Damaged"/>: copies that read wrong whose originals are still on this PC
/// (put aside and copied again by the next run, or, for a file the backup no longer copies, marked): nothing is lost.
/// <see cref="Lost"/>: copies that read wrong whose originals are gone; they stay where they are, marked.
/// <see cref="Names"/>: the file names of the lost ones (from a file on a drive: text, never markup).
/// </summary>
public sealed record CheckResult
{
    /// <summary>Copies read back and judged (those that could not be looked at are not counted).</summary>
    public int Checked { get; init; }
    public int Damaged { get; init; }
    public int Lost { get; init; }
    /// <summary>Copies it picked but could not look at just now (a read the drive refused, an original that cannot be told): they come first again next time.</summary>
    public int Skipped { get; init; }
    public IReadOnlyList<string> Names { get; init; } = [];
    /// <summary>It went through everything it picked. One cut short (a move asked for the drive, the conditions, the app closing) is not dated.</summary>
    public bool Complete { get; init; }
    /// <summary>The drive went away while it was read (unplugged, or another drive answered in its place): nothing more was judged.</summary>
    public bool Gone { get; init; }
    /// <summary>How many copies the index holds (<see cref="MoveCore.CheckCandidates"/>), or -1 when it could not be read. A check with none is not dated.</summary>
    public int Copies { get; init; }
    /// <summary><see cref="MoveCore.CheckText"/>; "" when the check could not run.</summary>
    public string Text { get; init; } = "";
    /// <summary>"" or why the check could not run, in the words that follow "Could not check your backup: ".</summary>
    public string Error { get; init; } = "";
    /// <summary>The organisation's policy has the backup turned off: say <see cref="MoveWords.PolicyNoBackup"/> instead.</summary>
    public bool ByPolicy { get; init; }
}

/// <summary>What a check needs.</summary>
internal sealed class CheckOptions
{
    public required IMoveTarget Target { get; init; }
    /// <summary>This device's index on the drive; changed here and written back.</summary>
    public required DriveIndex Index { get; init; }
    public required string Device { get; init; }
    public required MoveStore Store { get; init; }
    /// <summary>
    /// The backup's drive: a copy is called damaged only while the drive still holds this marker, and what the check
    /// found is kept only while backup.json still names this drive.
    /// </summary>
    public required string DriveId { get; init; }
    public required long NowS { get; init; }
    public int MaxFiles { get; init; } = MoveCore.CheckFiles;
    public long MaxBytes { get; init; } = MoveCore.CheckBytes;
    /// <summary>Asked between files: a move asks for the drive, or (an automatic run) auto_may_run no longer answers "".</summary>
    public Func<bool>? Yield { get; init; }
    /// <summary>Asked within a file, at every block read: a move asks for the drive.</summary>
    public Func<bool>? Asked { get; init; }
    public IProgress<CheckProgress>? Progress { get; init; }
    public IFileFacts Facts { get; init; } = new PortableFileFacts();
    /// <summary>The folders chosen for the backup, the places it never copies from, and the kinds it copies (<see cref="BackupRunner.WouldBackUp"/>).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
    public IReadOnlyList<string> Skip { get; init; } = [];
    /// <summary>backup.json's kinds: with "memories", a file that is not a photo or video is not one the backup copies today.</summary>
    public required string Kinds { get; init; }
    /// <summary>Folders of your own: an original inside one that is not here was on a disk that is not connected.</summary>
    public IReadOnlyList<AddedFolder> Added { get; init; } = [];
    /// <summary>Windows' path rules for an original's place (<see cref="BackupCheck.MayLookAt"/>): on Windows always; a test on another system can ask for them.</summary>
    public bool WindowsPaths { get; init; } = OperatingSystem.IsWindows();
    /// <summary>False when the index on the drive was there but could not be read (<see cref="DriveFiles.LoadIndexAsync"/>): the check says so and is not dated.</summary>
    public bool Readable { get; init; } = true;
}

/// <summary>
/// Check my backup (move-spec/SPEC.md): copies are read back from the drive, those left alone longest first
/// (<see cref="MoveCore.CheckCandidates"/>, <see cref="MoveCore.CheckPick"/>), and compared with what the index
/// recorded when they were made (length and SHA-256). An intact copy gets "checked" in its index entry. A damaged one
/// is dealt with by where its original stands: here, and a file the backup copies today (its folders and its kinds): the copy is put aside under
/// <see cref="MoveCore.DamagedName"/> and leaves the index, so the next backup copies the file again; here, but no
/// longer backed up: the entry is marked "damaged" and stays; gone: the entry is marked "damaged" and the file is
/// counted lost. When the original cannot be told just now, the copy is skipped and comes first again next time.
/// Nothing here removes an original or deletes anything on the drive, and the index does not decide a path: an entry
/// is looked at only when its "remote" names a file inside this device's folder (<see cref="MoveCore.SoundRemote"/>),
/// and no link below the drive's top folder is ever followed (the target refuses, and such a copy is skipped).
/// </summary>
public static class BackupCheck
{
    internal const string CheckedKey = "checked";
    internal const string DamagedKey = "damaged";

    private enum CopyState { Intact, Damaged, Skip, Stopped }

    private enum Where { Here, Gone, Unknown }

    /// <summary>
    /// The unknown keys of an index entry that a new entry for the same place takes over, without what a check noted
    /// about the old copy: a file that is copied again gets a new entry without "checked" or "damaged" (SPEC.md).
    /// </summary>
    internal static Dictionary<string, JsonElement>? FreshExtra(Dictionary<string, JsonElement>? old)
    {
        if (old is null || (!old.ContainsKey(CheckedKey) && !old.ContainsKey(DamagedKey))) return old;
        var fresh = new Dictionary<string, JsonElement>(old);
        fresh.Remove(CheckedKey);
        fresh.Remove(DamagedKey);
        return fresh.Count > 0 ? fresh : null;
    }

    /// <summary>
    /// May a check look at <paramref name="source"/>, the place of an original as the index on the drive names it
    /// (SPEC.md "Check my backup" › Not known)? The index is a file on the drive, so with Windows' rules
    /// (<paramref name="windows"/>) a network or device path ("\\server\share\…", "//server/…", "\\?\…", "\\.\…",
    /// "\??\…") is looked at only inside a folder the backup copies or a folder of your own
    /// (<paramref name="folders"/>), never by way of a name of dots and spaces alone ("..", and what Windows makes of
    /// one): anywhere else, looking would make Windows sign in to that server as the person. A path on a drive letter
    /// ("C:\…") may be looked at, and so may one that names no full place (it is never looked up: it is Gone). It is
    /// decided on the text alone. Without Windows' rules every path may be looked at.
    /// </summary>
    internal static bool MayLookAt(string? source, IEnumerable<string> folders, bool windows)
    {
        if (!windows || string.IsNullOrEmpty(source)) return true;
        string s = source.Replace('/', '\\');
        if (!s.StartsWith(@"\\", StringComparison.Ordinal) && !s.StartsWith(@"\??\", StringComparison.Ordinal)) return true;
        if (s.Split('\\').Skip(2).Any(p => p.TrimEnd('.', ' ').Length == 0)) return false;
        foreach (string folder in folders)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            string top = folder.Replace('/', '\\').TrimEnd('\\');
            if (top.Length > 0 && s.StartsWith(top + @"\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Is the entry marked damaged (<see cref="MoveCore.IsDamaged"/>: its "damaged" is text that is not empty)? Such an entry is no copy anywhere.</summary>
    internal static bool IsDamaged(DriveIndexEntry? e) =>
        e?.Extra is { } extra && extra.TryGetValue(DamagedKey, out var v) && MoveCore.IsDamagedMark(v);

    /// <summary>
    /// Does this error mean the drive asks to be signed in again: a password it now refuses
    /// (<see cref="DriveSignInException"/>, <see cref="MoveNeedsSignInException"/>) or a certificate question
    /// (<see cref="ServerTrustException"/>; or, met when the FTP client connects again by itself after a lost
    /// connection, a certificate refused or encryption that could not be agreed, which reaches here wrapped)? A check
    /// takes that for a drive that went away.
    /// </summary>
    internal static bool AsksSignIn(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is DriveSignInException or MoveNeedsSignInException or ServerTrustException or System.Security.Authentication.AuthenticationException
                or FluentFTP.Exceptions.FtpInvalidCertificateException) return true;
        return false;
    }

    /// <summary>An entry as <see cref="MoveCore.CheckCandidates"/> takes it (null for no entry at all).</summary>
    internal static CheckIndexEntry? Candidate(DriveIndexEntry? e)
    {
        if (e is null) return null;
        string? noted = null;
        if (e.Extra is not null && e.Extra.TryGetValue(CheckedKey, out var v) && v.ValueKind == JsonValueKind.String)
        {
            try { noted = v.GetString(); }
            catch (InvalidOperationException) { }
        }
        return new CheckIndexEntry(e.Remote, e.Size, e.Sha256, noted, e.Moved, IsDamaged(e));
    }

    /// <summary>Writes "checked" or "damaged" (a time on the drive) into the entry.</summary>
    private static void Note(DriveIndexEntry e, string key, string stamp)
    {
        using var doc = JsonDocument.Parse("\"" + stamp + "\"");      // the stamp is digits, "-", ":", "T" and "Z"
        e.Extra ??= [];
        e.Extra[key] = doc.RootElement.Clone();
    }

    /// <summary>
    /// One helping. Stops between files when <see cref="CheckOptions.Yield"/> says so, within a file when
    /// <see cref="CheckOptions.Asked"/> does, and when <paramref name="ct"/> is cancelled; then it ends as usual (it
    /// does not throw for that), and is not <see cref="CheckResult.Complete"/>. A drive that goes away (or another drive
    /// in its place, or one that asks to be signed in again: <see cref="AsksSignIn"/>) ends it at once, judging nothing
    /// more, the copy it was reading counted as skipped (<see cref="CheckResult.Gone"/>). One entry that cannot be
    /// looked at (a name no path can hold, or half of a UTF-16 pair) is skipped and stops nothing. The index is rewritten every 20 judged copies
    /// (a failing write throws) and at the end (a failing write is swallowed). What was found is added to backup.json as
    /// soon as the index that says so is on the drive, and at the end; only while backup.json still names this drive,
    /// and checkedAt moves on only when the check went through everything it picked and the index held copies to check
    /// (<see cref="CheckResult.Copies"/>: a check of nothing is no check).
    /// </summary>
    internal static async Task<CheckResult> RunAsync(CheckOptions c, CancellationToken ct)
    {
        string devdir = MoveCore.Root + "/" + MoveCore.DeviceFolder(c.Device);
        // The entry a remote means is the first one naming it (check_candidates leaves every later one out).
        var first = new Dictionary<string, DriveIndexEntry>(StringComparer.Ordinal);
        foreach (var e in c.Index.Files)
            if (e is not null) first.TryAdd(e.Remote, e);
        var candidates = MoveCore.CheckCandidates(c.Index.Files.Select(Candidate));
        int copies = c.Readable ? candidates.Count : -1;
        var pick = MoveCore.CheckPick(candidates, c.NowS * 1000, c.MaxFiles, c.MaxBytes);
        c.Progress?.Report(new CheckProgress(0, pick.Count));

        string stamp = DriveFiles.IsoOf(c.NowS);
        int judged = 0, damaged = 0, lost = 0, skipped = 0, done = 0, dirty = 0;
        int savedDamaged = 0, savedLost = 0;
        bool stopped = false, gone = false;
        var names = new List<string>();
        var buffer = new byte[1 << 20];
        foreach (string remote in pick)
        {
            if (ct.IsCancellationRequested || c.Yield?.Invoke() == true) { stopped = true; break; }
            var e = first[remote];
            string full = devdir + "/" + remote;
            try
            {
                if (DriveTextConverter.HasHalfPair(remote))
                {
                    skipped++;          // a name no drive's path can hold (half of a UTF-16 pair): left alone, as the Mac does
                    continue;
                }
                var state = await CopyStateAsync(c, full, e, buffer, ct).ConfigureAwait(false);
                if (state == CopyState.Stopped) { stopped = true; break; }
                var where = state == CopyState.Damaged ? Original(c, full, e) : Where.Here;
                if (state == CopyState.Skip || where == Where.Unknown) skipped++;
                else if (state == CopyState.Intact)
                {
                    Note(e, CheckedKey, stamp);
                    judged++;
                    dirty++;
                }
                else if (where == Where.Here && BackupRunner.WouldBackUp(e.Source, c.Folders, c.Skip, c.Facts, c.Kinds))
                {
                    // The original is here and backed up: the next run makes the copy again, under its own name.
                    await PutAsideAsync(c.Target, full).ConfigureAwait(false);
                    c.Index.Files.RemoveAll(x => ReferenceEquals(x, e));
                    judged++;
                    damaged++;
                    dirty++;
                }
                else
                {
                    Note(e, DamagedKey, stamp);
                    judged++;
                    dirty++;
                    if (where == Where.Here) damaged++;
                    else
                    {
                        lost++;
                        names.Add(remote[(remote.LastIndexOf('/') + 1)..]);
                    }
                }
            }
            catch (Exception ex) when (ex is DriveGoneException || AsksSignIn(ex))
            {
                skipped++;              // a drive that asks to be signed in again is one that went away
                stopped = gone = true;
                break;
            }
            catch (OperationCanceledException)
            {
                stopped = true;
                break;
            }
            catch (Exception)
            {
                skipped++;              // one entry the index got wrong never stops the check
            }
            finally
            {
                done++;
                c.Progress?.Report(new CheckProgress(done, pick.Count));
            }
            if (dirty >= 20)
            {
                await DriveFiles.WriteIndexAsync(c.Target, c.Index with { Device = c.Device }, CancellationToken.None).ConfigureAwait(false);
                dirty = 0;
                Save(ended: false);
            }
        }
        if (dirty > 0)
        {
            try { await DriveFiles.WriteIndexAsync(c.Target, c.Index with { Device = c.Device }, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or NotSupportedException
                                           or ArgumentException or JsonException)
            {
                // What was found is still said; the copies are simply read again next time.
            }
        }
        Save(ended: true);
        return new CheckResult { Checked = judged, Damaged = damaged, Lost = lost, Skipped = skipped, Names = names, Complete = !stopped, Gone = gone, Copies = copies };

        // Counted once: what the index on the drive now says is added to backup.json, the newest three names kept. Only
        // while the backup still has this drive (another drive chosen during a check keeps none of it), and only when
        // something was found or, at the end, the check went through everything it picked (then checkedAt is now).
        void Save(bool ended)
        {
            int moreDamaged = damaged - savedDamaged, moreLost = lost - savedLost;
            var newNames = names.Skip(savedLost).ToList();
            (savedDamaged, savedLost) = (damaged, lost);
            bool complete = ended && !stopped && copies > 0;
            if (moreDamaged == 0 && moreLost == 0 && !complete) return;
            c.Store.UpdateBackup(b => !string.Equals(b.DriveId, c.DriveId, StringComparison.Ordinal) ? b : b with
            {
                CheckedAt = complete ? c.NowS : b.CheckedAt, Damaged = b.Damaged + moreDamaged, Lost = b.Lost + moreLost,
                LostNames = newNames.Concat(b.LostNames).Take(3).ToList(),
            });
        }
    }

    /// <summary>
    /// Intact, damaged or skip for one copy, against its length and SHA-256 as recorded. Only a file counts as a copy:
    /// a folder (or anything else) in its place has no size here, so it is no copy. A link there is the exception
    /// (SPEC.md "Check my backup", One copy): it is never looked through, so the target refuses it and the copy is
    /// skipped, never damaged and never put aside. A copy counts as damaged only when
    /// two looks in a row disagree with the record, and then only while the drive still holds the marker of the
    /// backup's drive: else the drive went away (<see cref="DriveGoneException"/>), and nothing is called damaged; a
    /// drive that asks to be signed in again (<see cref="AsksSignIn"/>) is passed on in the same way. Skip:
    /// a read the drive refused (a link at the copy's place or on the way among them), or a cloud folder's copy that its sync app has made
    /// online-only without saying it is in the cloud; one it says is there is taken on its word, as Make room takes it
    /// (reading it would download it again). Stopped: a move asked for the drive, or the app is closing.
    /// </summary>
    private static async Task<CopyState> CopyStateAsync(CheckOptions c, string full, DriveIndexEntry e, byte[] buffer, CancellationToken ct)
    {
        for (int look = 1; look <= 2; look++)
        {
            try
            {
                long size = await c.Target.SizeAsync(full, ct).ConfigureAwait(false);
                if (size != e.Size) continue;
                if (c.Target is ILinkTarget cloud)
                {
                    bool? onlineOnly = cloud.Cloud.IsOnlineOnly(cloud.LocalPath(full));
                    if (onlineOnly == true) return CopyState.Intact;
                    if (onlineOnly is null) return CopyState.Skip;
                }
                using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long got = 0;
                var copy = await c.Target.OpenReadAsync(full, 0, ct).ConfigureAwait(false);
                await using (copy.ConfigureAwait(false))
                {
                    int n;
                    while ((n = await copy.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        if (ct.IsCancellationRequested || c.Asked?.Invoke() == true) return CopyState.Stopped;
                        h.AppendData(buffer, 0, n);
                        got += n;
                        if (got > e.Size) break;
                    }
                }
                if (got == e.Size && string.Equals(Convert.ToHexStringLower(h.GetHashAndReset()), e.Sha256.ToLowerInvariant(), StringComparison.Ordinal)) return CopyState.Intact;
            }
            catch (Exception ex) when (ex is DriveGoneException || AsksSignIn(ex)) { throw; }
            catch (OperationCanceledException) { return CopyState.Stopped; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or NotSupportedException
                                           or ArgumentException or SecurityException)
            {
                return CopyState.Skip;
            }
        }
        DriveMarker? marker;
        try { marker = await DriveFiles.ReadMarkerAsync(c.Target, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return CopyState.Stopped; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or NotSupportedException
                                       or ArgumentException or SecurityException)
        {
            throw new DriveGoneException();
        }
        if (!string.Equals(marker?.Id, c.DriveId, StringComparison.Ordinal)) throw new DriveGoneException();
        return CopyState.Damaged;
    }

    /// <summary>
    /// Where the original of a damaged copy stands. Here: an ordinary file is at its place (not a folder, not a link),
    /// whatever its date or content, so nothing is lost while the drive's copy is made again. Gone: nothing is there, in
    /// a place that is; the index names no full path; or the "copy" is the original itself (SPEC.md "Links"). Unknown:
    /// it cannot be told just now (any other error, or a name with half of a UTF-16 pair), or it was on a disk that is
    /// not connected: inside a folder of your own that is not here, or on a drive letter, volume or share that is not
    /// there; or it is a network or device path this PC may not look at (<see cref="MayLookAt"/>), which is decided
    /// before anything is looked up. The index only names the file: it is looked at, never read or changed.
    /// </summary>
    private static Where Original(CheckOptions c, string full, DriveIndexEntry e)
    {
        string src = e.Source;
        if (string.IsNullOrEmpty(src)) return Where.Gone;
        if (!MayLookAt(src, c.Folders.Concat(c.Added.Select(a => a.Path)), c.WindowsPaths)) return Where.Unknown;
        if (!Path.IsPathFullyQualified(src)) return Where.Gone;
        if (DriveTextConverter.HasHalfPair(src)) return Where.Unknown;     // a name only Windows could hold: not judged
        FileAttributes a;
        try { a = File.GetAttributes(src); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Unplugged(c, src) ? Where.Unknown : Where.Gone; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException) { return Where.Unknown; }
        try
        {
            if (FolderTarget.IsOriginal(c.Target, full, src)) return Where.Gone;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException) { return Where.Unknown; }
        if ((a & FileAttributes.Directory) != 0) return Where.Gone;
        if ((a & FileAttributes.ReparsePoint) != 0 && c.Facts.GetLinkKind(src, a) is LinkKind.Link or LinkKind.Unknown) return Where.Gone;
        return Where.Here;
    }

    /// <summary>Was this file on a disk that is not connected now: inside a folder of your own that is not here, or on a drive letter, volume or share that is not there?</summary>
    private static bool Unplugged(CheckOptions c, string src)
    {
        try
        {
            if (c.Added.Any(a => !string.IsNullOrEmpty(a.Path) && CloudTarget.IsInside(src, a.Path) && !Directory.Exists(a.Path))) return true;
            string? root = Path.GetPathRoot(src);
            return !string.IsNullOrEmpty(root) && !Directory.Exists(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException) { return true; }
    }

    /// <summary>
    /// Moves a copy that reads wrong out of the way, under <see cref="MoveCore.DamagedName"/> (1 to 9, the first that is
    /// free), so the good copy the next backup makes can have its name. Only a file is ever moved (a rename, never a
    /// delete). A copy that is gone, a folder in its place, or a drive that refuses leaves things as they are (the new
    /// copy then becomes "name (2)").
    /// </summary>
    private static async Task PutAsideAsync(IMoveTarget target, string full)
    {
        int cut = full.LastIndexOf('/');
        string folder = full[..cut], name = full[(cut + 1)..];
        try
        {
            if (await target.SizeAsync(full, CancellationToken.None).ConfigureAwait(false) < 0) return;     // no file of that name (a folder has no size here)
            for (int n = 1; n <= 9; n++)
            {
                string aside = folder + "/" + MoveCore.DamagedName(name, n);
                if (await target.SizeAsync(aside, CancellationToken.None).ConfigureAwait(false) >= 0) continue;
                await target.RenameAsync(full, aside, CancellationToken.None).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
        }
    }
}

/// <summary>Everyone on the drive, as the last run that reached it found them, and how long its room will last.</summary>
public sealed record BackupFamilyView(IReadOnlyList<FamilyRow> Rows, long At, RunwayResult Runway);

/// <summary>
/// Everyone on the drive (move-spec/SPEC.md "After the copying", steps 2 to 4, and "Everyone on the drive"): this PC
/// leaves a small status file in its own folder, reads the others', and keeps what it saw in the local family.json
/// with the drive's free bytes. A status file is a file on a drive: only what is sound in it is kept
/// (<see cref="MoveCore.StatusOf"/>), it is only ever shown, and it never decides what is copied, removed or brought back.
/// </summary>
public static class BackupFamily
{
    /// <summary>
    /// Steps 2 to 4 of "After the copying" (SPEC.md), each on its own: an error in one never stops the next, and none
    /// can fail the run. 2: this PC's status file, from the index as the check left it (written only when the drive has
    /// none that can be read, when device, system, files or bytes differ from the one there, or when the new lastOk is
    /// a day or more after the one there: an idle run leaves the drive untouched). 3: who is on the drive, only while
    /// the drive still holds the backup's marker: this PC's folder first, then at most <see cref="MoveCore.FamilyMax"/>
    /// - 1 others in the order the screen lists them, noted in family.json with the drive's free bytes. 4: the Read me
    /// (<see cref="DriveFiles.EnsureReadmeAsync"/>). Cancelling throws.
    /// </summary>
    internal static async Task LeaveAsync(IMoveTarget target, MoveStore store, DriveRecord drive, string device, DriveIndex index, long nowS, long lastOkS,
        TimeProvider time, CancellationToken ct)
    {
        string own = MoveCore.DeviceFolder(device);
        var totals = MoveCore.IndexTotals(index.Files.Where(e => e is not null).Select(e => ((long?)e.Size, (long?)e.Mtime, BackupCheck.IsDamaged(e))), nowS * 1000);
        string lastOk = DriveFiles.IsoOf(lastOkS);
        var mine = new StatusFacts(device, MoveWords.SystemName, totals.Files, totals.Bytes, totals.Recent, lastOk);
        try
        {
            var old = MoveCore.StatusOf(await DriveFiles.ReadStatusAsync(target, own, ct).ConfigureAwait(false));
            if (old is null || !string.Equals(old.Device, mine.Device, StringComparison.Ordinal) || !string.Equals(old.SystemName, mine.SystemName, StringComparison.Ordinal)
                || old.Files != mine.Files || old.Bytes != mine.Bytes || MoveCore.IsoSeconds(lastOk) - MoveCore.IsoSeconds(old.LastOk) >= MoveCore.DayS)
                await DriveFiles.WriteStatusAsync(target, device, MoveWords.SystemName, totals, lastOk, DriveFiles.Iso(time.GetUtcNow()), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }

        try
        {
            // Everyone on the drive, as this run finds them. A name comes from the drive's own list and is only used
            // to read that folder's status file. Only from the drive this backup was set up with, while it answers.
            if (string.Equals((await DriveFiles.ReadMarkerAsync(target, ct).ConfigureAwait(false))?.Id, drive.Id, StringComparison.Ordinal))
            {
                var others = (await target.ListFoldersAsync(MoveCore.Root, ct).ConfigureAwait(false))
                    .Where(n => n.Length > 0 && n[0] != '.' && n != own && !n.Contains('/') && !n.Contains('\\') && !n.Contains('\0'))
                    .Order(Comparer<string>.Create(MoveCore.CompareFolders)).Take(MoveCore.FamilyMax - 1).ToList();
                var folders = new List<(string Folder, StatusFacts? Status)> { (own, mine) };
                foreach (string name in others)
                    folders.Add((name, MoveCore.StatusOf(await DriveFiles.ReadStatusAsync(target, name, ct).ConfigureAwait(false))));
                long free = await target.FreeBytesAsync(ct).ConfigureAwait(false);
                store.SaveFamilyNote(Note(drive.Id, nowS, free, folders));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }

        await DriveFiles.EnsureReadmeAsync(target, ct).ConfigureAwait(false);      // never throws for what the drive does
    }

    /// <summary>family.json: {"v":1,"driveId","at","free","folders":[{"folder","status":{…}|null}]}, with only the sound part of each status.</summary>
    private static string Note(string driveId, long at, long free, List<(string Folder, StatusFacts? Status)> folders)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("driveId", driveId);
            w.WriteNumber("at", at);
            w.WriteNumber("free", free < 0 ? -1 : free);
            w.WriteStartArray("folders");
            foreach (var (folder, st) in folders)
            {
                w.WriteStartObject();
                w.WriteString("folder", folder);
                if (st is null) w.WriteNull("status");
                else
                {
                    w.WriteStartObject("status");
                    if (st.Device is not null) w.WriteString("device", st.Device);
                    if (st.SystemName is not null) w.WriteString("system", st.SystemName);
                    if (st.Files is long files) w.WriteNumber("files", files);
                    if (st.Bytes is long bytes) w.WriteNumber("bytes", bytes);
                    if (st.Recent is long recent) w.WriteNumber("recent", recent);
                    if (st.LastOk is not null) w.WriteString("lastOk", st.LastOk);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// The rows for the screen, each with its <see cref="FamilyRow.Line"/>, when the last run saw them, and the room
    /// line. Empty (and no room line) until a run has reached the drive, and after another drive is chosen: the list
    /// belongs to the drive it was made for.
    /// </summary>
    public static BackupFamilyView Read(MoveStore store, DriveRecord? drive, string device, long nowS, CultureInfo? culture = null, TimeZoneInfo? zone = null)
    {
        var none = new BackupFamilyView([], 0, MoveCore.Runway(-1, 0));
        string? text = drive is null ? null : store.FamilyNote();
        if (drive is null || string.IsNullOrEmpty(text)) return none;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("driveId", out var id) || id.ValueKind != JsonValueKind.String
                || !string.Equals(id.GetString(), drive.Id, StringComparison.Ordinal)
                || !root.TryGetProperty("folders", out var list) || list.ValueKind != JsonValueKind.Array) return none;
            var folders = new List<FamilyFolder>();
            foreach (var f in list.EnumerateArray())
            {
                if (folders.Count >= MoveCore.FamilyMax) break;      // at most FamilyMax, as the last run noted them
                if (f.ValueKind != JsonValueKind.Object || !f.TryGetProperty("folder", out var name) || name.ValueKind != JsonValueKind.String) continue;
                folders.Add(new FamilyFolder(name.GetString(), f.TryGetProperty("status", out var st) ? st : null));
            }
            var rows = MoveCore.FamilyRows(folders, MoveCore.DeviceFolder(device), nowS)
                .Select(r => r with { Line = MoveCore.FamilyLine(r, MoveWords.Device, r.Bytes >= 0 ? Format.Bytes(r.Bytes) : "", BackupWhen.Said(r.LastOk, nowS, culture, zone)) })
                .ToList();
            long free = root.TryGetProperty("free", out var fr) ? MoveCore.WholeNumber(fr) ?? -1 : -1;
            long at = root.TryGetProperty("at", out var a) ? MoveCore.WholeNumber(a) ?? 0 : 0;
            long recent = rows.Where(r => r.Recent > 0).Sum(r => r.Recent);
            return new BackupFamilyView(rows, Math.Max(0, at), MoveCore.Runway(free, recent, drive.Label));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or OverflowException) { return none; }
    }
}

/// <summary>What configure() is on the Mac: the rules that go with turning the backup on, another drive, and OK.</summary>
public static class BackupRules
{
    /// <summary>
    /// The settings as every reader takes them: unsound added folders dropped, kinds and room one of their values,
    /// cannotWhy "fat32", "denied" or "", and at most three names in lostNames and cannotNames.
    /// </summary>
    public static BackupSettings Sound(BackupSettings s)
    {
        // The generated reader hands an init-only property null when backup.json says null or leaves it out.
        if (s.DriveId is null || s.Wait is null || s.Folders is null) s = s with { DriveId = s.DriveId ?? "", Wait = s.Wait ?? "", Folders = s.Folders ?? [] };
        s = OwnFolders.Clean(s);
        if (s.Kinds is not ("memories" or "all")) s = s with { Kinds = "memories" };
        if (s.Room is not ("never" or "age" or "tight" or "moved")) s = s with { Room = "never" };
        if (s.CannotWhy is not ("" or "fat32" or "denied")) s = s with { CannotWhy = "" };
        if (s.LostNames.Count > 3) s = s with { LostNames = s.LostNames.Take(3).ToList() };
        if (s.CannotNames.Count > 3) s = s with { CannotNames = s.CannotNames.Take(3).ToList() };
        return s;
    }

    /// <summary>
    /// <paramref name="old"/> with what the person can change taken from <paramref name="asked"/>: the switch, the drive,
    /// the folders, kinds, the battery and metered switches and the room rule. The last result and what a check found
    /// are the engine's and are not changed from the screen.
    /// </summary>
    public static BackupSettings Choices(BackupSettings old, BackupSettings asked) => old with
    {
        On = asked.On, DriveId = asked.DriveId, Folders = asked.Folders, Added = asked.Added, Kinds = asked.Kinds, OnBattery = asked.OnBattery,
        OnMetered = asked.OnMetered, Room = asked.Room,
    };

    /// <summary>
    /// <paramref name="wanted"/> as it is saved, or null when it is refused (turned on with no drive, or a drive ARK
    /// Cleanup has not checked). Another drive: the last result, everything a check found and the files that could not
    /// be backed up belonged to the old one, and "not backed up for N days" counts from now. Turned on: the first run is
    /// due now, and the days count from now.
    /// </summary>
    public static BackupSettings? Apply(BackupSettings old, BackupSettings wanted, long nowS, Func<string, bool> driveKnown)
    {
        var next = wanted;
        if (!string.Equals(next.DriveId, old.DriveId, StringComparison.Ordinal))
        {
            if (next.DriveId.Length > 0 && !driveKnown(next.DriveId)) return null;
            next = next with
            {
                LastTry = 0, LastOk = 0, Failures = 0, Wait = "", Safe = 0, Waiting = 0, Since = nowS, CheckedAt = 0, Damaged = 0, Lost = 0, LostNames = [],
                Cannot = 0, CannotWhy = "", CannotNames = [],
            };
        }
        if (next.On && !old.On) next = next with { LastTry = 0, Failures = 0, Wait = "", Since = nowS };
        if (next.On && next.DriveId.Length == 0) return null;
        return next;
    }

    /// <summary>The person pressed OK on the damaged notice.</summary>
    public static BackupSettings Acknowledged(BackupSettings s) => s with { Damaged = 0, Lost = 0, LostNames = [] };
}

/// <summary>
/// Everything the Back up by itself screen shows, in one object (SPEC.md "The screen in every app"). The words that
/// are rules come ready-made: the answer (<see cref="Headline"/>, <see cref="Sentence"/>, <see cref="Button"/>), each
/// row's <see cref="FamilyRow.Line"/>, the room line and what a check found. <see cref="FamilyRow.Device"/>,
/// <see cref="FamilyRow.Line"/>, <see cref="Sentence"/> (it may name lost files) and <see cref="CheckResult.Names"/>
/// can hold text from a file on a drive: show them as text, never as markup.
/// </summary>
public sealed record BackupStatus
{
    /// <summary>backup.json as every reader takes it; <see cref="BackupSettings.Folders"/> is the default folders when none were chosen yet.</summary>
    public required BackupSettings Settings { get; init; }
    /// <summary>The chosen drive, when it is one the app still knows.</summary>
    public DriveRecord? Drive { get; init; }
    public string DriveLabel => Drive?.Label ?? "";
    /// <summary>This PC's folder on the drive.</summary>
    public string DeviceFolder { get; init; } = "";
    /// <summary>False when the organisation's policy has the backup (or moving to a drive) turned off: show <see cref="MoveWords.PolicyNoBackup"/> and no answer.</summary>
    public bool Allowed { get; init; } = true;
    /// <summary>False when policy has Make room turned off (<see cref="MoveWords.PolicyNoRoom"/>).</summary>
    public bool RoomAllowed { get; init; } = true;

    /// <summary>A backup, Make room or a check is working in this app now.</summary>
    public bool Running { get; init; }
    /// <summary>"" or what is working: "backup", "room" or "check".</summary>
    public string Job { get; init; } = "";
    /// <summary>"Backing up: {done} of {n}", "Making room: {done} of {n}", "Checking: {done} of {n}"; "" when nothing is counted yet.</summary>
    public string Progress { get; init; } = "";
    /// <summary>Why the backup waits (auto_text), "" when it does not.</summary>
    public string Auto { get; init; } = "";

    /// <summary>The answer's code: off, damaged, act, working, late, first, cannot, waiting or safe.</summary>
    public string Health { get; init; } = "off";
    public string Headline { get; init; } = "";
    public string Sentence { get; init; } = "";
    /// <summary>"" or "Set up backup", "Back up now", "Sign in", "OK".</summary>
    public string Button { get; init; } = "";
    /// <summary>Whole days since a backup last finished (<see cref="MoveCore.HealthDays"/>).</summary>
    public long Days { get; init; }
    /// <summary>{when} of the last finished backup; "" when none has.</summary>
    public string LastOkWhen { get; init; } = "";
    /// <summary>Files the last full run could not copy for a reason of their own (<see cref="BackupSettings.Cannot"/>).</summary>
    public long Cannot { get; init; }

    /// <summary>Everyone on {drive}: this PC's row first. Empty until a run has reached the drive.</summary>
    public IReadOnlyList<FamilyRow> Family { get; init; } = [];
    /// <summary>"Everyone on {drive}".</summary>
    public string FamilyTitle { get; init; } = "";
    /// <summary>When the list was made (seconds since 1970); 0 when there is none.</summary>
    public long FamilyAt { get; init; }
    /// <summary>"As of {when}." and, with no other device there, the note that others can back up to the drive too; "" when there is no list.</summary>
    public string FamilyNote { get; init; } = "";

    /// <summary>The room line under Where (<see cref="RunwayResult.Text"/>, "" for none); a caution when <see cref="RunwayResult.Tight"/>.</summary>
    public RunwayResult Runway { get; init; } = new(-1, false, "");
    /// <summary>Show <see cref="MoveWords.BackupKindsHint"/>: photos and videos only, with a ticked folder that is not one for photos.</summary>
    public bool KindsHint { get; init; }

    /// <summary>The check that is working now; null when none is.</summary>
    public CheckProgress? Checking { get; init; }
    /// <summary>What the last Check my backup from the screen found; null before one has finished.</summary>
    public CheckResult? Checked { get; init; }
    public long CheckedAt { get; init; }
    /// <summary>{when} of the last check; "" for never.</summary>
    public string CheckedWhen { get; init; } = "";
    /// <summary>
    /// The line under the buttons: "" while a check runs, then what it found (<see cref="MoveCore.CheckText"/>) or why
    /// it could not run, otherwise "Last checked {when}." ("" for never).
    /// </summary>
    public string CheckLine { get; init; } = "";
    /// <summary><see cref="CheckLine"/> reports damage or a failure: show it as a caution.</summary>
    public bool CheckBad { get; init; }

    /// <summary>What the last Make room now did; null before one has finished.</summary>
    public RoomResult? Made { get; init; }
    /// <summary>
    /// "" or what the last Make room now did, in words: how much room it made, that nothing could be removed just now, or
    /// why it could not run. With <see cref="RoomResult.Recycled"/> the screen adds <see cref="MoveWords.RecycledNote"/>.
    /// </summary>
    public string MadeLine { get; init; } = "";
}

/// <summary>
/// The backup as the screen holds it, for as long as the app is open: what the Mac's Backup object is. It reads the
/// one <see cref="BackupStatus"/>, changes the settings under configure()'s rules, and does the three jobs in the
/// background, one at a time: a backup run, Check my backup and Make room now. <see cref="Changed"/> is raised (on a
/// worker thread) whenever <see cref="Status"/> would answer differently because of a job.
/// </summary>
public sealed class BackupKeeper(BackupOptions options, KnownFolders known)
{
    private readonly object _gate = new();
    private Task _work = Task.CompletedTask;
    private CancellationTokenSource? _stop;
    private string _job = "";
    private int _done, _total;
    private CheckResult? _checked;
    private RoomResult? _made;
    private string _madeError = "";

    /// <summary>The PC's own way of writing a time; tests fix it.</summary>
    public CultureInfo? Culture { get; init; }
    public TimeZoneInfo? Zone { get; init; }

    public event Action? Changed;

    private long Now => options.Time.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>backup.json as every reader takes it, with the default folders (Pictures, Videos) while none were chosen.</summary>
    public BackupSettings Settings() => WithDefaults(options.Store.Backup());

    private BackupSettings WithDefaults(BackupSettings s)
    {
        s = BackupRules.Sound(s);
        return s.Folders.Count > 0 ? s : s with { Folders = BackupRunner.DefaultFolders(known).Where(SafeIsFolder).ToList() };
    }

    private static bool SafeIsFolder(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Changes what the person can change (the switch, the drive, the folders, kinds, on battery, the room rule) and
    /// saves it under <see cref="BackupRules.Apply"/>. Null, with nothing changed, when it is refused: turned on with
    /// no drive, a drive that is not remembered, or turned on where policy has the backup off. After turning it on or
    /// choosing another drive while it is on, call <see cref="StartBackup"/> with byHand false (SPEC.md "Turning it
    /// on"), and keep the background task in step (<see cref="BackupScheduler.Sync"/>).
    /// </summary>
    public BackupSettings? Configure(Func<BackupSettings, BackupSettings> change)
    {
        long now = Now;
        var policy = options.Drives.Policy;
        BackupSettings? saved = null;
        options.Store.UpdateBackup(b =>
        {
            var old = WithDefaults(b);
            var wanted = BackupRules.Choices(old, BackupRules.Sound(change(old)));
            if (wanted.On && !old.On && !(policy.AllowBackup && policy.AllowMoveToDrive)) return b;
            saved = BackupRules.Apply(old, wanted, now, id => options.Store.Drive(id) is not null);
            return saved ?? b;
        });
        if (saved is not null) Changed?.Invoke();
        return saved;
    }

    /// <summary>OK on the damaged notice: clears damaged, lost and lostNames.</summary>
    public BackupSettings Acknowledge()
    {
        var saved = options.Store.UpdateBackup(BackupRules.Acknowledged);
        Changed?.Invoke();
        return saved;
    }

    /// <summary>A job is working in this app now.</summary>
    public bool Running
    {
        get { lock (_gate) return _job.Length > 0; }
    }

    /// <summary>Ends when the job that is working now has ended (at once when none is).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return _work;
    }

    /// <summary>The app is closing: the job stops where it is. A backup's journal stays, and the next run carries on.</summary>
    public async Task ShutdownAsync()
    {
        Task work;
        lock (_gate)
        {
            _stop?.Cancel();
            work = _work;
        }
        await work.ConfigureAwait(false);
    }

    /// <summary>
    /// A backup run in the background. byHand: Back up now (the timing and charger rules are skipped; no copies are
    /// read back). Not by hand: the run that follows turning it on, under the same conditions as any automatic run.
    /// False when a job is already working.
    /// </summary>
    public bool StartBackup(bool byHand = true) => Start("backup", null, (runner, ct) => RunAsync(runner, byHand, ct));

    /// <summary>
    /// Check my backup, from the screen: up to <see cref="MoveCore.CheckNowFiles"/> copies or
    /// <see cref="MoveCore.CheckNowBytes"/>, in the background. When it found damaged copies, a backup run follows at
    /// once, as Back up now does, so those put aside are made again. <see cref="BackupStatus.Checked"/> has the result
    /// when it has ended (when a move or the background task's backup has the drive: SPEC.md's busy words). False when
    /// a job is already working in this app.
    /// </summary>
    public bool StartCheck() => Start("check", () => _checked = null, async (runner, ct) =>
    {
        var found = await runner.CheckNowAsync(new Relay<CheckProgress>(p => Tell("check", p.Done, p.Total)), ct).ConfigureAwait(false);
        if (found.Error.Length == 0 && found.Damaged > 0 && !ct.IsCancellationRequested)
        {
            Tell("backup", 0, 0);
            await RunAsync(runner, byHand: true, ct).ConfigureAwait(false);
        }
        lock (_gate) _checked = found;
    });

    /// <summary>
    /// Make room now, in the background. <see cref="BackupStatus.Made"/> has the result when it has ended; when a move or
    /// the backup (the background task's) has the drive, <see cref="BackupStatus.MadeLine"/> says so in SPEC.md's busy
    /// words. False when a job is already working in this app.
    /// </summary>
    public bool StartRoom() => Start("room", () => (_made, _madeError) = (null, ""), async (runner, ct) =>
    {
        string why = "";
        var made = await runner.MakeRoomNowAsync(new Relay<RoomProgress>(p => Tell("room", p.Done, p.Total)), ct, w => why = w).ConfigureAwait(false);
        // No result: a move or a backup has the drive, or the drive could not be opened.
        string error = made is not null ? "" : why.Length > 0 ? why : MoveWords.ReasonGone;
        lock (_gate) (_made, _madeError) = (made ?? new RoomResult(0, 0, 0, 0, false), error);
    });

    /// <summary>What Make room now would free, and how many files; null when the drive is not there. Opens the drive.</summary>
    public Task<(int Files, long Bytes)?> RoomSizeAsync(CancellationToken ct) => new BackupRunner(options).RoomSizeAsync(ct);

    // An automatic check at the end of a run shows as "check" while it reads copies (its progress), then as the run again.
    private Task RunAsync(BackupRunner runner, bool byHand, CancellationToken ct) => runner.RunAsync(byHand,
        new Relay<BackupProgress>(p => Tell("backup", p.Done, p.Total)), ct,
        new Relay<RoomProgress>(p => Tell("room", p.Done, p.Total)),
        new Relay<CheckProgress>(p => Tell("check", p.Done, p.Total)));

    private bool Start(string job, Action? reset, Func<BackupRunner, CancellationToken, Task> work)
    {
        lock (_gate)
        {
            if (_job.Length > 0) return false;
            reset?.Invoke();
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            var ct = _stop.Token;
            (_job, _done, _total) = (job, 0, 0);
            _work = Task.Run(async () =>
            {
                try { await work(new BackupRunner(options), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or SecurityException
                                               or NotSupportedException or ArgumentException or JsonException)
                {
                    // The screen must never wait on a job that died: it ends, and a check says why it could not run.
                    if (job == "check") lock (_gate) _checked = new CheckResult { Error = MoveWords.ReasonGone };
                }
                finally
                {
                    lock (_gate) (_job, _done, _total) = ("", 0, 0);
                    Changed?.Invoke();
                }
            }, CancellationToken.None);
        }
        Changed?.Invoke();
        return true;
    }

    private void Tell(string job, int done, int total)
    {
        lock (_gate)
        {
            if (_job.Length == 0) return;
            (_job, _done, _total) = (job, done, total);
        }
        Changed?.Invoke();
    }

    /// <summary>The one status object (see <see cref="BackupStatus"/>). Reads backup.json, drives.json and family.json; never the drive.</summary>
    public BackupStatus Status()
    {
        var s = Settings();
        var drive = s.DriveId.Length > 0 ? options.Store.Drive(s.DriveId) : null;
        string label = drive?.Label ?? "";
        string device = options.Drives.DeviceName;
        long now = Now;
        string job;
        int done, total;
        CheckResult? found;
        RoomResult? made;
        string madeError;
        lock (_gate) (job, done, total, found, made, madeError) = (_job, _done, _total, _checked, _made, _madeError);
        bool running = job.Length > 0;
        string progress = !running || total <= 0 ? "" : job switch
        {
            "check" => MoveWords.CheckRunning(done, total),
            "room" => MoveWords.RoomRunning(done, total),
            _ => MoveWords.BackupRunning(done, total),
        };
        string named = label.Length > 0 ? label : "the drive";
        string auto = MoveWords.AutoText(s.Wait, named);
        string lastOkWhen = BackupWhen.Said(s.LastOk, now, Culture, Zone);

        // The one plain answer the screen opens with (SPEC.md "Is everything safe?"), in MoveCore's words.
        string code = MoveCore.BackupHealth(new HealthInput
        {
            On = s.On, Drive = drive is not null, Running = running, Now = now, LastOk = s.LastOk, Since = s.Since, Waiting = s.Waiting, Wait = s.Wait,
            Damaged = s.Damaged, Lost = s.Lost, Cannot = s.Cannot,
        });
        long days = MoveCore.HealthDays(now, s.LastOk, s.Since);
        var words = MoveCore.HealthWords(code, new HealthFacts
        {
            Device = MoveWords.Device, Drive = label, Days = days, Waiting = s.Waiting, Safe = s.Safe, When = lastOkWhen, Auto = auto, Wait = s.Wait,
            Job = running ? job : "backup", Progress = progress, Damaged = s.Damaged, Lost = s.Lost, Names = s.LostNames,
            Cannot = s.Cannot, Why = s.CannotWhy, CannotNames = s.CannotNames,
        });

        var family = BackupFamily.Read(options.Store, drive, device, now, Culture, Zone);
        var notes = new List<string>();
        string familyWhen = MoveCore.AsOf(BackupWhen.Said(family.At, now, Culture, Zone));
        if (family.Rows.Count > 0 && familyWhen.Length > 0) notes.Add(MoveWords.EveryoneAsOf(familyWhen));
        if (family.Rows.Count == 1 && family.Rows[0].Own) notes.Add(MoveWords.EveryoneAlone(label));

        string checkedWhen = BackupWhen.Said(s.CheckedAt, now, Culture, Zone);
        bool checking = running && job == "check";
        string checkLine = "";
        bool checkBad = false;
        if (checking) { }
        else if (found is { ByPolicy: true }) (checkLine, checkBad) = (MoveWords.PolicyNoBackup, true);
        else if (found is { Error.Length: > 0 }) (checkLine, checkBad) = (MoveWords.CheckFailed(found.Error), true);
        else if (found is { Text.Length: > 0 }) (checkLine, checkBad) = (found.Text, found.Damaged + found.Lost > 0);
        else if (checkedWhen.Length > 0) checkLine = MoveWords.CheckLast(checkedWhen);

        // What Make room now did, in the words every app uses for it.
        string madeLine = made is null || (running && job == "room") ? ""
            : made.Removed > 0 ? drive?.Kind == DriveKind.Cloud ? MoveWords.RoomResultCloud(named) : MoveWords.RoomResult(made.Bytes, named)
            : madeError.Length > 0 ? MoveWords.RoomNowFailed(madeError) : MoveWords.RoomNowNothing;

        var policy = options.Drives.Policy;
        var media = BackupRunner.DefaultFolders(known);
        return new BackupStatus
        {
            Settings = s, Drive = drive, DeviceFolder = MoveCore.DeviceFolder(device),
            Allowed = policy.AllowBackup && policy.AllowMoveToDrive, RoomAllowed = policy.AllowMakeRoom && policy.AllowMoveToDrive && !policy.ReportOnly,
            Running = running, Job = job, Progress = progress, Auto = auto,
            Health = code, Headline = words.Headline, Sentence = words.Sentence, Button = words.Button, Days = days, LastOkWhen = lastOkWhen, Cannot = s.Cannot,
            Family = family.Rows, FamilyTitle = MoveWords.EveryoneTitle(label), FamilyAt = family.At, FamilyNote = string.Join(' ', notes),
            Runway = family.Runway,
            // "Photos and videos" with a folder that is not one for photos: its papers are not being copied.
            KindsHint = s.Kinds == "memories" && s.Folders.Any(f => !media.Any(m => SafeInside(f, m))),
            Checking = checking ? new CheckProgress(done, total) : null, Checked = found, CheckedAt = s.CheckedAt, CheckedWhen = checkedWhen,
            CheckLine = checkLine, CheckBad = checkBad, Made = made, MadeLine = madeLine,
        };
    }

    private static bool SafeInside(string path, string folder)
    {
        try { return CloudTarget.IsInside(path, folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private sealed class Relay<T>(Action<T> on) : IProgress<T>
    {
        public void Report(T value) => on(value);
    }
}
