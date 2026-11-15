using Xunit;

/// <summary>
/// Locates test tapes. Tapes are the user's own recordings and are not committed; copy them into
/// <c>tapes/</c> at the repository root (never use the originals in Spirebird's outbox).
/// </summary>
internal static class TestTapes
{
    public static readonly string Directory = FindDirectory();

    private static string FindDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "tapes")))
            dir = dir.Parent;
        return dir == null ? "" : System.IO.Path.Combine(dir.FullName, "tapes");
    }

    public static string? Find(string seedPrefix) =>
        Directory.Length == 0 ? null : System.IO.Directory.GetFiles(Directory, seedPrefix + "_*.spgn").FirstOrDefault();

    public static string Path(string seedPrefix) =>
        Find(seedPrefix) ?? throw new FileNotFoundException($"Test tape {seedPrefix}_*.spgn not found in tapes/.");
}

/// <summary>A fact that is skipped when its tape is not present in <c>tapes/</c>.</summary>
public sealed class TapeFactAttribute : FactAttribute
{
    public TapeFactAttribute(params string[] seeds)
    {
        var missing = seeds.Where(s => TestTapes.Find(s) == null).ToList();
        if (missing.Count > 0) Skip = $"Copy tape(s) {string.Join(", ", missing)} into tapes/ to run this test.";
    }
}
