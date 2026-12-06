namespace ArkCleanup.Platform;

/// <summary>Path comparisons that behave like Windows (case-insensitive, either slash) on every OS.</summary>
public static class PathUtil
{
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    /// <summary>Full path, normalised separators, no trailing separator (except a drive or file-system root).</summary>
    public static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        if (Path.DirectorySeparatorChar == '\\') full = full.Replace('/', '\\');
        string root = Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
        return full;
    }

    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), Comparison);

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it.</summary>
    public static bool IsUnder(string path, string root, bool allowSame = true)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
        string p = Normalize(path), r = Normalize(root);
        if (p.Length == r.Length) return allowSame && string.Equals(p, r, Comparison);
        if (p.Length < r.Length || !p.StartsWith(r, Comparison)) return false;
        char sep = p[r.Length];
        return sep == '\\' || sep == '/' || r.EndsWith('\\') || r.EndsWith('/');
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path);

    public static string[] Segments(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Does a name match a pattern with `*` wildcards (case-insensitive)?</summary>
    public static bool Like(string name, string pattern)
    {
        if (!pattern.Contains('*', StringComparison.Ordinal)) return string.Equals(name, pattern, Comparison);
        var pieces = pattern.Split('*');
        int pos = 0;
        for (int i = 0; i < pieces.Length; i++)
        {
            string piece = pieces[i];
            if (piece.Length == 0) continue;
            if (i == 0)
            {
                if (!name.StartsWith(piece, Comparison)) return false;
                pos = piece.Length;
                continue;
            }
            if (i == pieces.Length - 1)
                return name.Length - pos >= piece.Length && name.EndsWith(piece, Comparison);
            int at = name.IndexOf(piece, pos, Comparison);
            if (at < 0) return false;
            pos = at + piece.Length;
        }
        return pattern.EndsWith('*') || pos == name.Length;
    }
}
