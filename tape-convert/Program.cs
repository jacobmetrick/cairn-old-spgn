// tape-convert: SPGN tapes to JSONL for mentor-accuracy's replay driver.
//   tape-convert inventory <dir>...        one JSON line per tape: seed, build, character, mode, modifiers
//   tape-convert convert <tape> <out.jsonl> header line, then one line per record with payloads decoded
//   tape-convert convert-many <list|->      many conversions in one process (the game's DLL loads once): each list
//                                           line is "<tape>\t<out.jsonl>"; one JSON status line per tape on stdout
// inventory also takes single .spgn files.
// A combat state read with another build's layout can ask for gigabytes (a list length read from the wrong bits), so the
// heap is capped (runtimeconfig.template.json) and a tape's conversion ends at its first failed allocation.
// Player net IDs are never written: in co-op they can be Steam IDs. Owners become player indexes.
using System.Collections;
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

    public static Dictionary<string, object?> HeaderOf(SpgnTape t, string file)
    {
        var h = t.Header;
        var rp = h.RunParams;
        return new()
        {
            ["t"] = "tape_header",
            ["file"] = Path.GetFileName(file),
            ["seed"] = h.Seed,
            ["build"] = h.GameVersion,
            ["characters"] = rp.Characters,
            ["ascension"] = rp.Ascension,
            ["game_mode"] = rp.GameMode,
            ["modifiers"] = rp.Modifiers,
            ["daily"] = rp.Daily,
            ["player_count"] = rp.PlayerCount,
            ["multiplayer"] = h.Multiplayer,
            ["result"] = h.Result?.ToString(),
            ["claimed_floor"] = h.ClaimedFloor,
            ["sessions"] = h.Sessions,
            ["rollbacks"] = h.Rollbacks,
            ["incomplete"] = h.Incomplete,
            ["crc_valid"] = t.CrcValid,
            ["records"] = t.Records.Count,
            ["has_net_ids"] = t.NetIds != null,
            ["recorder"] = h.Raw.Has(2) ? h.Raw.String(2) : null,
        };
    }

    public static int Inventory(IEnumerable<string> dirs)
    {
        foreach (var dir in dirs)
            foreach (var f in File.Exists(dir) ? new[] { dir } : Directory.GetFiles(dir, "*.spgn").OrderBy(x => x).ToArray())
            {
                try { Console.WriteLine(JsonSerializer.Serialize(HeaderOf(SpgnTape.Load(f), f), Json)); }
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

    static void Write(SpgnTape tape, string path, string outPath)
    {
        var owners = new Dictionary<ulong, int>();
        int Owner(ulong id) => owners.TryGetValue(id, out var i) ? i : owners[id] = owners.Count;
        using var w = new StreamWriter(outPath);
        w.WriteLine(JsonSerializer.Serialize(HeaderOf(tape, path), Json));
        if (tape.NetIds == null) { Console.Error.WriteLine("no net-ID table: payloads not decoded"); }
        using var scope = tape.NetIds != null ? new TapeIdScope(tape.NetIds) : null;
        foreach (var r in tape.Records)
        {
            var row = new Dictionary<string, object?> { ["i"] = r.Index, ["kind"] = r.Kind?.ToString() ?? r.KindValue.ToString(), ["anchor"] = r.Anchor };
            switch (r)
            {
                case ActionRecord a:
                    row["type"] = a.TypeName;
                    if (a.GameActionId is { } gid) row["game_action_id"] = gid;
                    row["owner"] = Owner(a.Owner);
                    if (scope != null)
                    {
                        var d = TapeDecoder.DecodeAction(a);
                        if (d.Ok) row["action"] = Plain(d.Action, 0); else row["error"] = d.Error;
                    }
                    break;
                case ChoiceRecord c:
                    row["choice_id"] = c.ChoiceId;
                    row["owner"] = Owner(c.Owner);
                    row["choice_type"] = EnumName("PlayerChoiceType", c.ChoiceType);
                    row["event_page"] = c.EventPage;
                    if (scope != null)
                    {
                        var d = TapeDecoder.DecodeChoice(c);
                        if (d.Ok) row["result"] = Plain(d.Result!.Value, 0); else row["error"] = d.Error;
                    }
                    break;
                case BoundaryRecord b:
                    row["type"] = b.Type?.ToString() ?? b.TypeValue.ToString();
                    row["floor"] = b.TotalFloor; row["act"] = b.ActIndex; row["room"] = b.Room; row["data"] = b.Data; row["event"] = b.Event;
                    row["run_rng"] = b.RunRng?.ToDictionary(kv => EnumName("RunRngType", kv.Key), kv => kv.Value);
                    row["player_rng"] = b.PlayerRng?.ToDictionary(kv => Owner(kv.Key).ToString(),
                        kv => kv.Value.ToDictionary(x => EnumName("PlayerRngType", x.Key), x => x.Value));
                    row["state"] = Plain(b.State, 0);
                    row["rest_options"] = b.RestOptions;
                    break;
                case ChecksumRecord k:
                    row["context"] = k.Context;
                    row["checksum"] = k.Value;
                    // TAPE_CONVERT_RAW=1: the recorded state's bytes too, for diffs the decoded view hides.
                    if (Environment.GetEnvironmentVariable("TAPE_CONVERT_RAW") == "1") { row["state_b64"] = k.StateBase64; row["state_text"] = k.StateText; }
                    if (scope != null && k.StateBase64 is { Length: > 0 } b64)
                        row["combat"] = DecodeCombatState(b64, out var err) ?? (object?)new { error = err };
                    break;
                case NetIdTableRecord:
                    break; // the vocabulary itself; payloads above are already resolved through it
                case NetMessageRecord m:
                    row["type"] = m.TypeName; row["sender"] = Owner(m.Sender);
                    break;
                default:
                    row["fields"] = Plain(r, 0, skip: new() { "Raw", "Index", "Offset", "KindValue", "Kind", "Anchor", "Owner", "Sender", "PlayerUnlocks", "Table", "Text" });
                    if (r.GetType().GetProperty("Owner")?.GetValue(r) is ulong o) row["owner"] = Owner(o);
                    break;
            }
            if (row.GetValueOrDefault("error") is string e && e.Contains(nameof(OutOfMemoryException))) throw new OutOfMemoryException();
            w.WriteLine(JsonSerializer.Serialize(row, Json));
        }
    }

    /// <summary>A JSON-friendly copy of an object: primitives, strings, lists and public fields/properties.</summary>
    static object? Plain(object? v, int depth, HashSet<string>? skip = null)
    {
        if (v == null) return null;
        var t = v.GetType();
        if (v is string || t.IsPrimitive || v is decimal) return v;
        if (t.IsEnum) return v.ToString();
        if (depth > 5) return v.ToString();
        if (t.Name == "ModelId" || t.FullName?.EndsWith(".ModelId") == true) return v.ToString();
        if (v is byte[] bytes) return System.Convert.ToHexString(bytes);
        if (v is IDictionary dict)
        {
            var o = new Dictionary<string, object?>();
            foreach (DictionaryEntry e in dict) o[e.Key.ToString()!] = Plain(e.Value, depth + 1);
            return o;
        }
        if (v is IEnumerable seq) return seq.Cast<object?>().Select(x => Plain(x, depth + 1)).ToList();
        var res = new Dictionary<string, object?>();
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (skip == null || !skip.Contains(f.Name)) res[f.Name] = Plain(Safe(() => f.GetValue(v)), depth + 1);
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.GetIndexParameters().Length == 0 && (skip == null || !skip.Contains(p.Name)))
                res[p.Name] = Plain(Safe(() => p.GetValue(v)), depth + 1);
        return res.Count == 0 ? v.ToString() : res;
    }

    static Type? _fullState;

    /// <summary>The game's NetFullCombatState after an action, decoded with the game's own reader.</summary>
    static object? DecodeCombatState(string b64, out string? error)
    {
        error = null;
        try
        {
            _fullState ??= typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.INetAction).Assembly.GetTypes()
                .First(x => x.Name == "NetFullCombatState");
            var state = Activator.CreateInstance(_fullState)!;
            var reader = new MegaCrit.Sts2.Core.Multiplayer.Serialization.PacketReader();
            reader.Reset(System.Convert.FromBase64String(b64));
            _fullState.GetMethod("Deserialize", new[] { reader.GetType() })!.Invoke(state, new object[] { reader });
            return Plain(state, 0);
        }
        catch (Exception ex)
        {
            if ((ex.InnerException ?? ex) is OutOfMemoryException oom) throw oom; // ends this tape: see Convert
            error = (ex.InnerException ?? ex).Message;
            return null;
        }
    }

    static readonly Dictionary<string, Type?> EnumTypes = new();

    /// <summary>The installed game's name for an enum value, e.g. RunRngType 3 -> "Shuffle"; the number if unknown.</summary>
    static string EnumName(string typeName, int value)
    {
        if (!EnumTypes.TryGetValue(typeName, out var t))
            EnumTypes[typeName] = t = typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.INetAction).Assembly.GetTypes()
                .FirstOrDefault(x => x.IsEnum && x.Name == typeName);
        return t != null && Enum.IsDefined(t, value) ? Enum.GetName(t, value)! : value.ToString();
    }

    static object? Safe(Func<object?> f) { try { return f(); } catch { return null; } }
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
