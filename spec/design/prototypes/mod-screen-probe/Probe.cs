using System.Collections;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;

namespace ModScreenProbe;

// Prototype for spgn-spec design/mod-screen-choices.md. Generic: knows no mod by name.
// On NOverlayStack.Push of a screen whose type is not from the game's assembly:
//  - finds TaskCompletionSource<T> instance fields on the screen (the "await point"),
//  - logs the result when the task completes (what a recorder would write),
//  - if answer.txt exists next to the DLL, completes the TCS itself after 20 ms with the first
//    candidate it can find on the screen (what Playback would do with a recorded result).
[ModInitializer(nameof(Initialize))]
public static class Probe
{
    static string _dir = "";
    static bool _answer;

    public static void Initialize()
    {
        _dir = Path.GetDirectoryName(typeof(Probe).Assembly.Location) ?? ".";
        _answer = File.Exists(Path.Combine(_dir, "answer.txt"));
        Log($"init answer={_answer}");
        new Harmony("modscreenprobe").PatchAll(typeof(Probe).Assembly);
    }

    internal static void Log(string s)
    {
        try { File.AppendAllText(Path.Combine(_dir, "probe.log"), $"{DateTime.Now:HH:mm:ss.fff} {s}\n"); } catch { }
    }

    internal static string Describe(object? v) => v switch
    {
        null => "null",
        AbstractModel m => m.Id.ToString(),
        string s => '"' + s + '"',
        IEnumerable e => "[" + string.Join(",", e.Cast<object?>().Select(Describe)) + "]",
        _ => v.ToString() ?? "?",
    };

    internal static IEnumerable<FieldInfo> TcsFields(Type t)
    {
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(TaskCompletionSource<>))
                    yield return f;
    }

    internal static void OnPush(IOverlayScreen screen)
    {
        var t = screen.GetType();
        if (t.Assembly == typeof(NOverlayStack).Assembly) { Log($"push game screen {t.Name}"); return; }
        var fields = TcsFields(t).ToList();
        Log($"push MOD screen {t.FullName} asm={t.Assembly.GetName().Name} tcs=[{string.Join(",", fields.Select(f => f.Name + ":" + f.FieldType.GetGenericArguments()[0].Name))}]");
        foreach (var f in fields)
        {
            var tcs = f.GetValue(screen);
            if (tcs == null) { Log($"  {f.Name} is null at push"); continue; }
            var task = (Task)tcs.GetType().GetProperty("Task")!.GetValue(tcs)!;
            var name = f.Name;
            task.ContinueWith(done =>
            {
                var result = done.Status == TaskStatus.RanToCompletion ? done.GetType().GetProperty("Result")!.GetValue(done) : done.Status;
                Log($"  RESULT {t.Name}.{name} = {Describe(result)}");
            });
            if (_answer) ScheduleAnswer(screen, tcs, f);
        }
    }

    static void ScheduleAnswer(IOverlayScreen screen, object tcs, FieldInfo f)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        tree.CreateTimer(0.02).Timeout += () =>
        {
            try
            {
                var tArg = f.FieldType.GetGenericArguments()[0];
                var value = Candidate(screen, tArg);
                Log($"  ANSWER {f.Name} <- {Describe(value)}");
                var ok = (bool)tcs.GetType().GetMethod("TrySetResult")!.Invoke(tcs, [value])!;
                Log($"  TrySetResult -> {ok}");
            }
            catch (Exception e) { Log("  answer failed: " + e); }
        };
    }

    // T = IEnumerable<X>: take the first X held in a list-like member of the screen. T = bool: true.
    static object? Candidate(object screen, Type tArg)
    {
        if (tArg == typeof(bool)) return true;
        if (!tArg.IsGenericType || tArg.GetGenericTypeDefinition() != typeof(IEnumerable<>)) return null;
        var elem = tArg.GetGenericArguments()[0];
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        for (var c = screen.GetType(); c != null && c != typeof(object); c = c.BaseType)
        {
            var members = c.GetFields(all | BindingFlags.DeclaredOnly).Select(x => (x.Name, x.FieldType, Get: (Func<object?>)(() => x.GetValue(screen))))
                .Concat(c.GetProperties(all | BindingFlags.DeclaredOnly).Where(p => p.GetIndexParameters().Length == 0)
                    .Select(p => (p.Name, p.PropertyType, Get: (Func<object?>)(() => p.GetValue(screen)))));
            foreach (var (name, type, get) in members)
            {
                if (type == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(type)) continue;
                if (!type.GetInterfaces().Concat([type]).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && elem.IsAssignableFrom(i.GetGenericArguments()[0]))) continue;
                object? first = null;
                try { first = ((IEnumerable?)get())?.Cast<object>().FirstOrDefault(); } catch { }
                if (first == null) continue;
                Log($"  candidate from {c.Name}.{name}");
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elem))!;
                list.Add(first);
                return list;
            }
        }
        return null;
    }
}

[HarmonyPatch(typeof(NOverlayStack), nameof(NOverlayStack.Push))]
static class PushPatch
{
    static void Postfix(IOverlayScreen screen) { try { Probe.OnPush(screen); } catch (Exception e) { Probe.Log("push hook failed: " + e); } }
}

[HarmonyPatch(typeof(NOverlayStack), nameof(NOverlayStack.Remove))]
static class RemovePatch
{
    static void Postfix(IOverlayScreen screen) { Probe.Log($"remove {screen.GetType().Name}"); }
}
