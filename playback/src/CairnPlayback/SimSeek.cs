using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Models;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Seek by simulation: Spire Mentor's engine (the native library <c>cairn_sim</c> in the mod folder, built from the
/// jacobmetrick/spire-mentor fork, MIT) runs the tape up to the map move into the target floor and writes the game
/// save there. The replay then starts from that save instead of fast-forwarding through every earlier floor.
/// <para>
/// Every failure is a refusal: no library, a co-op tape, a tape from another game build than the running one, a
/// modifier or game mode the engine doesn't model, a modded run (the engine decides from the header row's
/// mods and mod records, spgn-spec E13 "Replaying a modded run without the mods"; no mod is named), a divergence
/// between the engine and the tape before the target, or an engine panic (caught in the library). The caller then fast-forwards as before.
/// </para>
/// </summary>
internal static class SimSeek
{
    public const string LibraryName = "cairn_sim";

    /// <summary>Why the library can't be used, or null once it loaded.</summary>
    private static string? _unavailable;
    private static bool _resolverSet;

    /// <summary>Points <c>[DllImport("cairn_sim")]</c> at the mod's own folder. Called once from ModEntry.</summary>
    public static void Register()
    {
        if (_resolverSet) return;
        _resolverSet = true;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(SimSeek).Assembly, Resolve);
        }
        catch (Exception ex)
        {
            _unavailable = $"could not register the engine library resolver: {ex.Message}";
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != LibraryName) return IntPtr.Zero;
        string? file = LibraryPath();
        return file != null && NativeLibrary.TryLoad(file, out var handle) ? handle : IntPtr.Zero;
    }

    /// <summary>The library's file next to CairnPlayback.dll for this OS, or null when the mod folder is unknown.</summary>
    public static string? LibraryPath()
    {
        string? dir = Path.GetDirectoryName(typeof(SimSeek).Assembly.Location);
        if (string.IsNullOrEmpty(dir)) return null;
        string file = OperatingSystem.IsWindows() ? "cairn_sim.dll"
            : OperatingSystem.IsMacOS() ? "libcairn_sim.dylib" : "libcairn_sim.so";
        return Path.Combine(dir, file);
    }

    [DllImport(LibraryName, EntryPoint = "cairn_sim_call", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeCall([MarshalAs(UnmanagedType.LPUTF8Str)] string method, byte[] request, UIntPtr requestLen,
        out IntPtr response, out UIntPtr responseLen);

    [DllImport(LibraryName, EntryPoint = "cairn_sim_free", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NativeFree(IntPtr response, UIntPtr responseLen);

    /// <summary>One engine call: 0 = ok, 1 = refused or failed (the JSON has "error"), 2 = the engine panicked.</summary>
    public static (int Code, string Json) Call(string method, string request)
    {
        if (_unavailable != null) return (1, ErrorJson(_unavailable));
        byte[] req = Encoding.UTF8.GetBytes(request);
        try
        {
            int code = NativeCall(method, req, (UIntPtr)req.Length, out var resp, out var len);
            string json = resp == IntPtr.Zero ? "{}" : Marshal.PtrToStringUTF8(resp, checked((int)len.ToUInt64())) ?? "{}";
            if (resp != IntPtr.Zero) NativeFree(resp, len);
            return (code, json);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _unavailable = $"the engine library is not usable ({LibraryPath() ?? LibraryName}): {ex.Message}";
            return (1, ErrorJson(_unavailable));
        }
    }

    private static string ErrorJson(string message) => new JsonObject { ["error"] = message }.ToJsonString();

    /// <summary>The engine's version answer (commit, builds, modifiers), or null when the library can't be loaded.</summary>
    public static string? Version()
    {
        var (code, json) = Call("version", "{}");
        return code == 0 ? json : null;
    }

    /// <summary>
    /// A start point at the map move into <paramref name="floor"/>, made by the engine, or null with the reason the
    /// seek falls back to fast-forwarding. Runs off the game thread.
    /// </summary>
    public static Task<(StartPoint? Start, string Note)> TryAsync(SpgnTape tape, string tapePath, int floor) =>
        TryAsync(tape, tapePath, floor, null);

    /// <summary>
    /// A start point at tape record <paramref name="record"/>, the record right after a fight's CombatEnd: the
    /// engine's save at that fight's end, with the room finished, whose load puts the run on the fight's reward screen
    /// (<c>cairn_sim_call("fight_end_save")</c>). Null with the reason when the engine refuses or fails.
    /// </summary>
    public static Task<(StartPoint? Start, string Note)> TryFightEndAsync(SpgnTape tape, string tapePath, int record) =>
        TryAsync(tape, tapePath, 0, record);

    private static async Task<(StartPoint? Start, string Note)> TryAsync(SpgnTape tape, string tapePath, int floor, int? fightEnd)
    {
        var h = tape.Header;
        if (h.Multiplayer || h.RunParams.PlayerCount > 1) return (null, "co-op tapes are not simulated");
        string? running = GameBuild.RunningVersion;
        // The version alone: a tape from the same version on another platform (spgn-spec E20) is simulated as usual.
        if (!GameBuild.SameGameVersion(h.GameVersion, running))
            return (null, $"the tape is from game {h.GameVersion}, this game is {running ?? "unknown"}");
        if (tape.NetIds == null) return (null, "the tape has no net-ID table, so its actions can't be decoded");
        // The profile's first run (STS2's tutorial run) has fixed rooms, card rewards and a forced first relic, all keyed
        // on the player's number of runs being 0 (spgn-spec design/ftue.md). The engine models no unlock state, so it
        // would simulate a different run.
        if (TapeRows.IsFirstRun(h))
            return (null, "the tape is the profile's first run (the tutorial run), which the engine does not model");
        // A tape that starts mid-run needs the run's history, from this computer's save folder (read-only).
        RunHistoryLookup.Match? history = null;
        if (RunHistoryLookup.StartsMidRun(tape))
        {
            try { history = await Task.Run(() => RunHistoryLookup.FindInGame(RunHistoryLookup.KeyOf(tape, tapePath))); }
            catch (Exception ex) { return (null, $"the run history could not be read: {ex.Message}"); }
            if (history == null) return (null, RunHistoryLookup.NotFound);
        }
        // Character Cards' character when the tape leaves it out (CharacterCardsInference), on the game thread: the
        // engine rolls a daily's itself but can't read ahead for a custom run's.
        IReadOnlyList<TapeModifierProps?>? props = null;
        string inferredNote = "";
        try
        {
            var characters = h.RunParams.Characters.Select(id => ModelDb.GetByIdOrNull<CharacterModel>(ModelId.Deserialize(id))).ToList();
            if (characters.All(c => c != null))
            {
                var (completed, notes) = CharacterCardsInference.Complete(h.Seed, h.RunParams.Modifiers, h.RunParams.ModifierProps,
                    characters!, Array.Empty<ulong>(), tape);
                if (!ReferenceEquals(completed, h.RunParams.ModifierProps)) props = completed;
                inferredNote = string.Join(" ", notes);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            inferredNote = $"Character Cards' character could not be inferred: {ex.Message}";
        }
        try
        {
            return await Task.Run(() =>
            {
                string rows = TapeRows.ToJsonl(tape, tapePath, modifierProps: props);
                var req = new JsonObject { ["rows"] = rows, ["game_version"] = running };
                if (fightEnd is int r) req["record"] = r;
                else req["floor"] = floor;
                if (history != null) req["history"] = history.History; // the game's file, as is
                var (code, json) = Call(fightEnd != null ? "fight_end_save" : "seek", req.ToJsonString());
                var resp = JsonNode.Parse(json) as JsonObject;
                if (code != 0 || resp == null)
                    return ((StartPoint?)null, (code == 2 ? "the engine failed: " : "") + (resp?["error"]?.GetValue<string>() ?? $"engine code {code}"));
                int record = resp["record"]?.GetValue<int>() ?? throw new InvalidDataException("engine answer has no record");
                var save = resp["save"] as JsonObject ?? throw new InvalidDataException("engine answer has no save");
                string source = resp["source"]?.GetValue<string>() ?? "Spire Mentor's engine";
                string note = resp["note"]?.GetValue<string>() ?? "";
                if (history != null) note = $"floors before the tape from run history {history.FileName}" + (note.Length > 0 ? "; " + note : "");
                if (inferredNote.Length > 0) note = inferredNote.TrimEnd('.') + (note.Length > 0 ? "; " + note : "");
                return (new StartPoint(record, save.ToJsonString(), source), note);
            });
        }
        catch (Exception ex)
        {
            return (null, $"the engine's answer could not be used: {ex.Message}");
        }
    }
}
