using System.Collections;
using System.Reflection;
using HarmonyLib;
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

    private static void Prefix(object __instance, Player? __0, string __1, string[] __2)
    {
        var session = RecordingSession.Current;
        if (session == null || __1 == null) return;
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
