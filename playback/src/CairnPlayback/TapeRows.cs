using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// A tape as one JSON row per record, payloads decoded with the game's own reader: the rows Spire Mentor's tape
/// driver (cairn-sim) reads. This is the only copy: mentor-accuracy's tape-convert compiles this file, so the mod's
/// seek by simulation and the offline test harness write the same rows. Fix rows here, never in tape-convert.
/// Player net IDs are never written: in co-op they can be Steam IDs. Owners become player indexes, in first-seen
/// order.
/// </summary>
public static class TapeRows
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>The header row (t = "tape_header").</summary>
    /// <param name="modifierProps">The modifiers' settings to write in place of the tape's (E10), such as Character Cards'
    /// character inferred when the tape leaves it out (<c>CharacterCardsInference</c>, in the mod only).</param>
    public static Dictionary<string, object?> HeaderOf(SpgnTape t, string fileName, IReadOnlyList<TapeModifierProps?>? modifierProps = null)
    {
        var h = t.Header;
        var rp = h.RunParams;
        var inv = TapeModInventory.From(t);
        return new()
        {
            ["t"] = "tape_header",
            ["file"] = Path.GetFileName(fileName),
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
            ["modifier_props"] = ModifierModelIds(modifierProps ?? rp.ModifierProps),
            ["producer"] = h.RecorderName,
            ["producer_version"] = h.RecorderVersion,
            ["mods"] = ModsOf(t),
            ["later_mods_affecting_gameplay"] = inv?.SessionChanges
                .Select(s => s.Builds.Count(b => b.AffectsGameplay)).DefaultIfEmpty(0).Max() ?? 0,
            // The total stays for older cairn-sim builds. Split, a simulator can tell a mod's own screen (kind 16,
            // which can move RNG) from mod state (kind 14). With an E13 build inventory (mod_inventory) that has no
            // mod affecting gameplay, mod state never blocks a replay (spgn-spec design/mod-declared-data.md 7.1).
            ["mod_records"] = t.Records.Count(r => r.KindValue is ModStateKind or (int)RecordKind.ModChoice),
            ["mod_state_records"] = t.Records.Count(r => r.KindValue == ModStateKind),
            ["mod_choice_records"] = t.Records.Count(r => r.KindValue == (int)RecordKind.ModChoice),
            ["mod_inventory"] = inv?.HasBuilds == true,
            ["first_run"] = IsFirstRun(h),
            // Header key 104, the run's merged locked epochs (core 4.5): in single player the player's own, so a
            // simulator can take the same epochs' cards, relics and potions out of its pools.
            ["locked_epochs"] = h.LockedEpochs,
            // Run params key 10 (spgn-spec E19): the run's acts as the game drew them at embark, null when the tape
            // does not say. The draw also reads the profile's discovered acts and mods, which no tape records, so a
            // simulator takes the acts from here rather than drawing them again.
            ["acts"] = rp.Acts,
        };
    }

    /// <summary>
    /// The profile's first run (STS2's tutorial run): header key 106, or an E9 entry (key 120) with number of runs 0.
    /// The game then runs fixed Act 1 rooms, fixed rewards and a forced first chest relic (spgn-spec design/ftue.md),
    /// which the engine does not model, so cairn-sim refuses the tape and seek by simulation is not offered.
    /// </summary>
    public static bool IsFirstRun(TapeHeader h) => h.FirstRunProfile || h.PlayerUnlocks.Values.Any(u => u.NumberOfRuns == 0);

    /// <summary>Record kind 14, ModState (E13 part B); the Spgn reader keeps it as a plain record.</summary>
    const int ModStateKind = 14;

    /// <summary>
    /// The loaded mods (E13 part A when the tape has it, else header key 3 without run metadata): id, version, and
    /// what the inventory says about each, <c>affects_gameplay</c> (absent = true) and the patched methods outside UI code.
    /// </summary>
    static List<Dictionary<string, object?>> ModsOf(SpgnTape t)
    {
        var inv = TapeModInventory.From(t);
        var mods = inv?.Mods ?? t.Header.Mods.Where(m => !m.IsRunMetadata).ToList();
        return mods.Select((m, i) =>
        {
            var b = inv?.Builds is { } bs && i < bs.Count ? bs[i] : null;
            var row = new Dictionary<string, object?> { ["id"] = m.Id, ["version"] = m.Version };
            if (b != null)
            {
                row["affects_gameplay"] = b.AffectsGameplay;
                row["patches_outside_ui"] = b.Patches?.NonUiMethods ?? 0;
            }
            return row;
        }).ToList();
    }

    /// <summary>
    /// The modifiers' saved model-ID settings (E10), same order as "modifiers", e.g. Character Cards'
    /// <c>{"model_ids": {"CharacterModel": "CHARACTER.REGENT"}}</c>; null where a modifier has none, and null for the
    /// whole list when no modifier has any. Spire Mentor's engine needs Character Cards' character from here on a
    /// custom run (a daily's it rolls itself).
    /// </summary>
    static List<Dictionary<string, object?>?>? ModifierModelIds(IReadOnlyList<TapeModifierProps?> props)
    {
        if (props.All(p => p is null || p.ModelIds.Count == 0)) return null;
        return props
            .Select(p => p is null || p.ModelIds.Count == 0
                ? null
                : new Dictionary<string, object?> { ["model_ids"] = p.ModelIds })
            .ToList();
    }

    /// <summary>
    /// Writes the header row and one row per record, each a JSON object on its own line.
    /// <paramref name="combatStates"/> decodes the combat state of checksum records (slow, and the driver doesn't read
    /// it); <paramref name="rawStates"/> adds their bytes and the game's text dump.
    /// A state read with another build's layout can ask for gigabytes (a list length read from the wrong bits): the first
    /// failed allocation ends the tape with <see cref="OutOfMemoryException"/> rather than writing rows past it.
    /// </summary>
    public static void Write(SpgnTape tape, string fileName, TextWriter w, bool combatStates = true, bool rawStates = false,
        IReadOnlyList<TapeModifierProps?>? modifierProps = null)
    {
        var owners = new Dictionary<ulong, int>();
        int Owner(ulong id) => owners.TryGetValue(id, out var i) ? i : owners[id] = owners.Count;
        w.WriteLine(JsonSerializer.Serialize(HeaderOf(tape, fileName, modifierProps), Json));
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
                    if (rawStates) { row["state_b64"] = k.StateBase64; row["state_text"] = k.StateText; }
                    if (combatStates && scope != null && k.StateBase64 is { Length: > 0 } b64)
                        row["combat"] = DecodeCombatState(b64, out var err) ?? (object?)new { error = err };
                    break;
                case NetIdTableRecord:
                    break; // the vocabulary itself; payloads above are already resolved through it
                case NetMessageRecord m:
                    row["type"] = m.TypeName; row["sender"] = Owner(m.Sender);
                    break;
                default:
                    row["fields"] = Plain(r, 0, skip: new() { "Raw", "Index", "Offset", "KindValue", "Kind", "Anchor", "Owner", "Sender", "PlayerUnlocks", "Table", "Text", "Result" });
                    if (r.GetType().GetProperty("Owner")?.GetValue(r) is ulong o) row["owner"] = Owner(o);
                    break;
            }
            if (row.GetValueOrDefault("error") is string e && e.Contains(nameof(OutOfMemoryException))) throw new OutOfMemoryException();
            w.WriteLine(JsonSerializer.Serialize(row, Json));
        }
    }

    /// <summary>The rows as one JSONL string.</summary>
    public static string ToJsonl(SpgnTape tape, string fileName, bool combatStates = false, IReadOnlyList<TapeModifierProps?>? modifierProps = null)
    {
        var sw = new StringWriter();
        Write(tape, fileName, sw, combatStates, modifierProps: modifierProps);
        return sw.ToString();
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
        if (v is byte[] bytes) return Convert.ToHexString(bytes);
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
            reader.Reset(Convert.FromBase64String(b64));
            _fullState.GetMethod("Deserialize", new[] { reader.GetType() })!.Invoke(state, new object[] { reader });
            return Plain(state, 0);
        }
        catch (Exception ex)
        {
            if ((ex.InnerException ?? ex) is OutOfMemoryException oom) throw oom; // ends this tape: see Write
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
