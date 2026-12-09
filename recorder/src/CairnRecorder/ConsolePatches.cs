using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;

namespace CairnRecorder;

// E14: dev console commands. Every command the game runs, typed by the local player or received from a teammate,
// passes through the private DevConsole.ProcessCommand(Player, string, string[]) (game v0.114.0: the local path
// ProcessCommand(string) and the network path ProcessNetCommand(Player, string) both end there). Types are looked up
// by name, so a build without them only loses console recording.

/// <summary>Records each console command before it runs, so its record comes before the records of its effects.</summary>
[HarmonyPatch]
internal static class ConsoleCommandPatch
{
    private static readonly Type? DevConsoleType = AccessTools.TypeByName("MegaCrit.Sts2.Core.DevConsole.DevConsole");
    private static readonly FieldInfo? CommandsField = DevConsoleType == null ? null : AccessTools.Field(DevConsoleType, "_commands");

    private static MethodBase? Target() => DevConsoleType == null ? null
        : AccessTools.GetDeclaredMethods(DevConsoleType).FirstOrDefault(m => m.Name == "ProcessCommand"
            && m.GetParameters() is { Length: 3 } p && p[0].ParameterType == typeof(Player)
            && p[1].ParameterType == typeof(string) && p[2].ParameterType == typeof(string[]));

    private static bool Prepare()
    {
        if (Target() != null) return true;
        ModEntry.LogError("DevConsole.ProcessCommand(Player, string, string[]) not found; console commands are not recorded.");
        return false;
    }

    private static MethodBase TargetMethod() => Target()!;

    private static void Prefix(object __instance, Player? __0, string __1, string[] __2, out RecordingSession? __state)
    {
        __state = null;
        var session = RecordingSession.Current;
        if (session == null || __1 == null) return;
        __state = session;
        EncounterSeedPatch.Begin();
        // The same filter the game applies first.
        var args = (__2 ?? Array.Empty<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        bool? networked = null, debugOnly = null;
        try
        {
            if (CommandsField?.GetValue(__instance) is IDictionary commands && commands.Contains(__1.ToLowerInvariant())
                && commands[__1.ToLowerInvariant()] is { } command)
            {
                networked = Traverse.Create(command).Property("IsNetworked").GetValue() as bool?;
                debugOnly = Traverse.Create(command).Property("DebugOnly").GetValue() as bool?;
            }
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not look up console command '{__1}' (recorded without its flags): {ex.Message}");
        }
        session.RecordConsoleCommand(__1, args, __0?.NetId, ConsoleActionPatch.Running, networked, debugOnly);
    }

    /// <summary>
    /// E14 part B: the game's answer, once the command has returned (or thrown), into the session that recorded the command.
    /// A command with a task has run up to its first wait; how the task ends is not recorded.
    /// </summary>
    private static Exception? Finalizer(Exception? __exception, CmdResult __result, RecordingSession? __state)
    {
        ulong? seed = EncounterSeedPatch.End();
        if (__state == null) return __exception;
        try
        {
            if (__exception != null)
                __state.RecordConsoleResult(null, null, seed, __exception.GetType().FullName ?? __exception.GetType().Name);
            else
                __state.RecordConsoleResult(__result.success, __result.msg, seed, null);
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not record a console command's result: {ex.Message}");
        }
        return __exception;
    }
}

/// <summary>
/// E14 part B, key 4: the seed a console command gives an encounter's RNG. <c>EncounterModel.DebugRandomizeRng</c> rolls one
/// from the operating system's random source and returns it (game v0.113.0 on; v0.111.0 returns nothing and the seed
/// is not recorded); <c>DebugSetRng(ulong)</c> sets a given one. Only seeds set while a command runs are kept.
/// </summary>
[HarmonyPatch]
internal static class EncounterSeedPatch
{
    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static ulong? _seed;

    private static readonly Type? EncounterType = AccessTools.TypeByName("MegaCrit.Sts2.Core.Models.EncounterModel");

    internal static void Begin()
    {
        if (_depth++ == 0) _seed = null;
    }

    /// <summary>The seed set since <see cref="Begin"/>, the last one when several were.</summary>
    internal static ulong? End()
    {
        if (_depth == 0) return null;
        return --_depth == 0 ? _seed : null;
    }

    internal static void Note(ulong seed)
    {
        if (_depth > 0) _seed = seed;
    }

    internal static MethodBase? Method(string name, Type[] parameters, Type returnType) =>
        EncounterType != null && AccessTools.DeclaredMethod(EncounterType, name, parameters) is { } m && m.ReturnType == returnType
            ? m : null;

    private static MethodBase? Target() => Method("DebugRandomizeRng", Type.EmptyTypes, typeof(ulong));

    private static bool Prepare() => Target() != null;

    private static MethodBase TargetMethod() => Target()!;

    private static void Postfix(ulong __result) => Note(__result);
}

/// <summary>E14 part B, key 4 for <c>fight &lt;id&gt; &lt;seed&gt;</c>: the seed <c>EncounterModel.DebugSetRng(ulong)</c> sets.</summary>
[HarmonyPatch]
internal static class EncounterSetSeedPatch
{
    private static MethodBase? Target() => EncounterSeedPatch.Method("DebugSetRng", new[] { typeof(ulong) }, typeof(void));

    private static bool Prepare() => Target() != null;

    private static MethodBase TargetMethod() => Target()!;

    private static void Prefix(ulong __0) => EncounterSeedPatch.Note(__0);
}

/// <summary>
/// In co-op, a run-changing command travels as a <c>ConsoleCmdGameAction</c> and runs from its <c>ExecuteAction</c>
/// on every peer. This notes the action's ID while it starts, for the command record's key 5. The command runs before
/// the action's first await, so it runs between this prefix and postfix.
/// </summary>
[HarmonyPatch]
internal static class ConsoleActionPatch
{
    [ThreadStatic] internal static uint? Running;

    private static readonly Type? ActionType = AccessTools.TypeByName("MegaCrit.Sts2.Core.DevConsole.ConsoleCmdGameAction");

    private static MethodBase? Target() => ActionType == null ? null : AccessTools.DeclaredMethod(ActionType, "ExecuteAction");

    private static bool Prepare()
    {
        if (Target() != null) return true;
        ModEntry.LogError("ConsoleCmdGameAction.ExecuteAction not found; co-op console commands are recorded without their action ID.");
        return false;
    }

    private static MethodBase TargetMethod() => Target()!;

    private static void Prefix(GameAction __instance) => Running = __instance.Id;

    private static void Postfix() => Running = null;
}
