// tape-convert: SPGN tapes to JSONL for mentor-accuracy's replay driver.
//   tape-convert inventory <dir>...        one JSON line per tape: seed, build, character, mode, modifiers
//   tape-convert convert <tape> <out.jsonl> header line, then one line per record with payloads decoded
//   tape-convert convert-many <list|->      many conversions in one process (the game's DLL loads once): each list
//                                           line is "<tape>\t<out.jsonl>"; one JSON status line per tape on stdout
// inventory also takes single .spgn files.
// A combat state read with another build's layout can ask for gigabytes (a list length read from the wrong bits), so the
// heap is capped (runtimeconfig.template.json) and a tape's conversion ends at its first failed allocation.
// The rows are written by Cairn Playback's src/CairnPlayback/TapeRows.cs, compiled in (see tape-convert.csproj): the one
// row writer, shared with the mod's seek by simulation. Fix rows there. Player net IDs are never written.
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using CairnPlayback;
using Spgn;

const string DefaultGame = "C:/Program Files (x86)/Steam/steamapps/common/Slay the Spire 2/data_sts2_windows_x86_64";
var gameDir = Environment.GetEnvironmentVariable("STS2_DATA") ?? DefaultGame;
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(gameDir, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};

PropertyNames.Fill();

if (args.Length < 2) { Console.Error.WriteLine("usage: tape-convert inventory <dir|tape>... | convert <tape> <out.jsonl> | convert-many <list|->"); return 2; }
return args[0] switch
{
    "inventory" => Converter.Inventory(args.Skip(1)),
    "convert" => Converter.ConvertOne(args[1], args[2], gameDir),
    "convert-many" => Converter.ConvertMany(args[1] == "-" ? Console.In : new StreamReader(args[1]), gameDir),
    _ => 2,
};

static class Converter
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static int Inventory(IEnumerable<string> dirs)
    {
        foreach (var dir in dirs)
            foreach (var f in File.Exists(dir) ? new[] { dir } : Directory.GetFiles(dir, "*.spgn").OrderBy(x => x).ToArray())
            {
                try { Console.WriteLine(JsonSerializer.Serialize(TapeRows.HeaderOf(SpgnTape.Load(f), f), Json)); }
                catch (Exception ex) { Console.WriteLine(JsonSerializer.Serialize(new { t = "tape_header", file = Path.GetFileName(f), error = ex.Message })); }
            }
        return 0;
    }

    /// <summary>
    /// Convert each "tape\tout" line of the list, one status line per tape: {"in","out","ok":true} or {"in","out","error"}.
    /// A bad tape is reported, its partial output removed, and the rest go on. Exit code 1 if any tape failed.
    /// </summary>
    public static int ConvertMany(TextReader list, string gameDir)
    {
        // Status lines only on stdout: anything else the game's code prints goes to stderr.
        var status = Console.Out;
        Console.SetOut(Console.Error);
        void Report(object o) { status.WriteLine(JsonSerializer.Serialize(o, Json)); status.Flush(); }
        int failed = 0;
        for (string? line; (line = list.ReadLine()) != null;)
        {
            if (line.Trim().Length == 0) continue;
            var parts = line.Split('\t');
            if (parts.Length != 2) { failed++; Report(new { @in = line, error = "expected <tape>\\t<out.jsonl>" }); continue; }
            var (input, output) = (parts[0], parts[1]);
            try
            {
                Convert(input, output, gameDir);
                Report(new { @in = input, @out = output, ok = true });
            }
            catch (Exception ex)
            {
                failed++;
                try { File.Delete(output); } catch { }
                Report(new { @in = input, @out = output, error = ex.Message });
            }
        }
        return failed == 0 ? 0 : 1;
    }

    public static int ConvertOne(string path, string outPath, string gameDir)
    {
        try { Convert(path, outPath, gameDir); return 0; }
        catch (InvalidDataException ex) { Console.Error.WriteLine("tape-convert: " + ex.Message); return 4; }
    }

    /// <summary>The version in the game folder's release_info.json, or null if there is none to read.</summary>
    static string? GameVersionOf(string gameDir)
    {
        try
        {
            var info = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir)))!, "release_info.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(info));
            return doc.RootElement.GetProperty("version").GetString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException) { return null; }
    }

    /// <summary>Writes outPath only when the whole tape converted.</summary>
    static void Convert(string path, string outPath, string gameDir)
    {
        var partial = outPath + ".part";
        string? built = null, loaded = GameVersionOf(gameDir);
        try
        {
            var tape = SpgnTape.Load(path);
            built = tape.Header.GameVersion;
            // Not refused: v0.113.1 tapes decode with the v0.114.0 game. v0.111.0 tapes do not.
            if (loaded != null && built != loaded)
                Console.Error.WriteLine($"tape-convert: warning: the tape was recorded on {built} but the loaded game is {loaded}");
            Write(tape, path, partial);
            File.Move(partial, outPath, overwrite: true);
        }
        catch (OutOfMemoryException)
        {
            GC.Collect(); // convert-many goes on to the next tape
            throw new InvalidDataException($"out of memory decoding a {built} tape with the {loaded ?? "unknown"} game; " +
                $"set STS2_DATA to the {built} data_sts2_windows_x86_64 folder");
        }
        finally { File.Delete(partial); }
    }

    /// <summary>The rows themselves come from Cairn Playback's TapeRows.cs, the one row writer (in-game seek uses it too).</summary>
    static void Write(SpgnTape tape, string path, string outPath)
    {
        using var w = new StreamWriter(outPath);
        if (tape.NetIds == null) Console.Error.WriteLine("no net-ID table: payloads not decoded");
        // TAPE_CONVERT_RAW=1: the recorded state's bytes too, for diffs the decoded view hides.
        TapeRows.Write(tape, path, w, combatStates: true, rawStates: Environment.GetEnvironmentVariable("TAPE_CONVERT_RAW") == "1");
    }
}

/// <summary>
/// SavedProperty names are not on tapes: the game's ModelIdSerializationCache builds them in Init from every model
/// type, sorted as the game sorts content. Offline the cache is never initialized, so a combat state with a saved
/// property (a relic counter such as HappyFlower.TurnsSeen) fails to decode ("SavedProperty net ID 0 is out of range").
/// Fill the property table the same way, from the loaded sts2.dll (point STS2_DATA at the recording build's game).
/// </summary>
static class PropertyNames
{
    public static void Fill()
    {
        // Touching the game's types runs its static set-up, which prints to stdout (Sentry); stdout is the JSONL.
        var stdout = Console.Out;
        Console.SetOut(TextWriter.Null);
        try { FillQuietly(); }
        finally { Console.SetOut(stdout); }
    }

    private static void FillQuietly()
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var cache = typeof(MegaCrit.Sts2.Core.Multiplayer.Serialization.ModelIdSerializationCache);
        var names = (List<string>)cache.GetField("_netIdToPropertyNameMap", any)!.GetValue(null)!;
        if (names.Count > 0) return;
        var types = MegaCrit.Sts2.Core.Models.AbstractModelSubtypes.All;
        // The game's own order (ContentSorter.Sort by ModelId), with every type the base game's (no mods here). The
        // Sort(types, getId) overload needs the mod manager's AssemblyInfo, so the items are built directly.
        var sorted = MegaCrit.Sts2.Core.Multiplayer.Serialization.ContentSorter<MegaCrit.Sts2.Core.Models.ModelId>.Sort(
            types.Select(t => new MegaCrit.Sts2.Core.Multiplayer.Serialization.ContentSorter<MegaCrit.Sts2.Core.Models.ModelId>.Item
                { type = t, id = MegaCrit.Sts2.Core.Models.ModelDb.GetId(t) }).ToList());
        var cacheType = cache.GetMethod("CachePropertiesForType", any)!;
        foreach (var item in sorted) cacheType.Invoke(null, new object?[] { item.type, null, null });
        int bits = (int)Math.Ceiling(Math.Log2(names.Count));
        cache.GetProperty("PropertyIdBitSize", any)!.GetSetMethod(true)!.Invoke(null, new object[] { bits });
    }
}
