using System.Security.Cryptography;
using ArkCleanup.Audit;

namespace ArkCleanup.Moving;

/// <summary>
/// Bring back (move-spec/SPEC.md): copy a moved file from the drive to where it was (a free "name (2)" when something is
/// in the way), check its SHA-256 against the Moved record, set its date and mark it brought back. The copy on the
/// drive stays.
/// </summary>
public static class BringBack
{
    /// <summary>Returns the path the file is back at. Throws IOException with a SPEC.md reason when it cannot.</summary>
    public static async Task<string> RunAsync(IMoveTarget target, MovedRecord record, MoveStore store, Action<AuditRecord>? audit, CancellationToken ct)
    {
        string dir = Path.GetDirectoryName(record.Source) ?? throw new IOException(MoveWords.ReasonRejected);
        string name = Path.GetFileName(record.Source);
        Directory.CreateDirectory(dir);
        string dest = record.Source;
        for (int n = 2; File.Exists(dest) || Directory.Exists(dest); n++) dest = Path.Combine(dir, MoveCore.CollisionName(name, n));
        string part = Path.Combine(dir, MoveCore.PartName(Path.GetFileName(dest)));

        if (await target.SizeAsync(record.Remote, ct).ConfigureAwait(false) < 0) throw new IOException(MoveWords.ReasonMissing);
        string hash;
        try
        {
            var src = await target.OpenReadAsync(record.Remote, 0, ct).ConfigureAwait(false);
            await using (src.ConfigureAwait(false))
            {
                var outFile = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
                await using (outFile.ConfigureAwait(false))
                {
                    using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[1 << 20];
                    int n;
                    while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                    {
                        h.AppendData(buf, 0, n);
                        await outFile.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    }
                    outFile.Flush(flushToDisk: true);
                    hash = Convert.ToHexStringLower(h.GetHashAndReset());
                }
            }
            if (!string.Equals(hash, record.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException(MoveWords.ReasonMismatch);
            File.Move(part, dest, overwrite: false);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception) { }
            throw;
        }
        try { File.SetLastWriteTimeUtc(dest, DriveFiles.FromMs(record.Mtime)); } catch (Exception) { }
        store.MarkBroughtBack(record.Id);
        audit?.Invoke(new AuditRecord
        {
            Action = "bring-back", Path = dest, Bytes = record.Size, Outcome = "done", Destination = record.DriveLabel + ": " + record.Remote,
        });
        return dest;
    }
}
