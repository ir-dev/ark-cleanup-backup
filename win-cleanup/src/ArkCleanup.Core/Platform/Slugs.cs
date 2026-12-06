namespace ArkCleanup.Platform;

public static class Slugs
{
    /// <summary>"Google Chrome" → "google-chrome": stable ids for findings.</summary>
    public static string Of(string s) =>
        new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}
