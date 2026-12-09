using System.Collections;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>What a room copy was taken on (<see cref="FightCopies"/>).</summary>
internal enum CopyKind { Fight, Rewards, RestSite, Shop, Event }

/// <summary>
/// The rooms besides fights where a step back writes back an in-memory copy (docs/UNDO-VIA-SIMULATOR.md §8.21): rest
/// sites, shops and events. For each: which kind the current room is, when it is idle (nothing of a decision still
/// under way), what of its screen must be noted with a copy, and how its screen is made to follow the model after a
/// write-back. The screens are rebuilt through the game's own code where it has a method for it (a rest site's options,
/// an event's page, a shop slot's visual), on the same room node.
/// </summary>
internal static class RoomScreens
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>The kind of the current room when a copy can be taken or written back there, or null.</summary>
    public static CopyKind? Kind()
    {
        // In an event's fight the event's room is still under the combat room (§8.32): not a room copy's kind.
        if (CombatManager.Instance.IsInProgress || GameBuild.IsChangingRooms || FightCopies.InEventFight()) return null;
        if (NRestSiteRoom.Instance is { } rest && GodotObject.IsInstanceValid(rest) && rest.IsInsideTree()) return CopyKind.RestSite;
        // A shop, or a custom event screen that is a shop (it shows a merchant's stock on the game's own rug).
        if (Rug() != null) return CopyKind.Shop;
        // An event's page: in the game's standard layout, or in its combat layout before the fight starts there (§8.32).
        // Another custom event screen is not rebuilt.
        if (NEventRoom.Instance is { Layout: { } layout } ev && GodotObject.IsInstanceValid(ev) && ev.IsInsideTree()
            && ev.CustomEventNode == null && layout is not NCombatEventLayout { HasCombatStarted: true }) return CopyKind.Event;
        return null;
    }

    /// <summary>The merchant's rug of the current room with its stock: a shop's, or one on a custom event screen.</summary>
    public static NMerchantInventory? Rug()
    {
        if (NMerchantRoom.Instance is { } shop && GodotObject.IsInstanceValid(shop) && shop.IsInsideTree())
            return shop.Inventory?.Inventory != null ? shop.Inventory : null;
        if (NEventRoom.Instance is { } ev && GodotObject.IsInstanceValid(ev) && ev.IsInsideTree() && ev.CustomEventNode is Node custom
            && GodotObject.IsInstanceValid(custom))
            return UiDriver.FindAll<NMerchantInventory>(custom).FirstOrDefault(r => GodotObject.IsInstanceValid(r) && r.Inventory != null);
        return null;
    }

    /// <summary>Nothing under way in the room: no game action, no screen open over it, and the room's own work done
    /// (a shop purchase, an event option's task, a rest site option's effects).</summary>
    public static bool Idle(CopyKind kind)
    {
        if (RunManager.Instance.ActionExecutor.IsRunning || NOverlayStack.Instance?.Peek() != null || GameBuild.IsChangingRooms) return false;
        switch (kind)
        {
            case CopyKind.RestSite:
            {
                if (NRestSiteRoom.Instance is not { } room) return false;
                var buttons = room.GetNodeOrNull<Control>("%ChoicesContainer")?.GetChildren().OfType<MegaCrit.Sts2.Core.Nodes.RestSite.NRestSiteButton>()
                    .Where(b => !b.IsQueuedForDeletion()).ToList() ?? new();
                // Before an option: its buttons enabled. After it: the proceed button, once the option's effects end.
                return room.ProceedButton.IsEnabled || (buttons.Count > 0 && buttons.All(b => b.IsEnabled));
            }
            case CopyKind.Shop:
                return Rug()?.Inventory is { } inv && !GameBuild.PurchaseInFlight(inv);
            case CopyKind.Event:
            {
                var sync = RunManager.Instance.EventSynchronizer;
                if (sync.GetType().GetField("_pendingOptionTasks", Inst)?.GetValue(sync) is IEnumerable tasks
                    && tasks.OfType<Task>().Any(t => !t.IsCompleted)) return false;
                return NEventRoom.Instance?.Layout?.OptionButtons.Any() == true;
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// An option of the room is still under way (its own work, not counting a screen open over the room): an event
    /// option's task not completed, a rest site option whose effects haven't ended, a shop purchase in flight. A decision
    /// the replay reaches meanwhile (a card choice the option asks for, a reward the option offers) is inside it.
    /// </summary>
    public static bool OptionUnderWay(CopyKind kind)
    {
        switch (kind)
        {
            case CopyKind.RestSite:
            {
                if (NRestSiteRoom.Instance is not { } room) return false;
                var buttons = room.GetNodeOrNull<Control>("%ChoicesContainer")?.GetChildren().OfType<MegaCrit.Sts2.Core.Nodes.RestSite.NRestSiteButton>()
                    .Where(b => !b.IsQueuedForDeletion()).ToList() ?? new();
                return !room.ProceedButton.IsEnabled && !(buttons.Count > 0 && buttons.All(b => b.IsEnabled));
            }
            case CopyKind.Shop:
                return Rug()?.Inventory is { } inv && GameBuild.PurchaseInFlight(inv);
            case CopyKind.Event:
            {
                var sync = RunManager.Instance.EventSynchronizer;
                return sync.GetType().GetField("_pendingOptionTasks", Inst)?.GetValue(sync) is IEnumerable tasks
                       && tasks.OfType<Task>().Any(t => !t.IsCompleted);
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// A screen an option opened and left open after the option ended (a mini-game's, kept until the room is left), on
    /// top of the overlays, with nothing under way: closed before a copy from before the option is written back. Null
    /// when there is none, or the room is still busy.
    /// </summary>
    public static IOverlayScreen? LeftOpen(CopyKind kind)
    {
        if (RunManager.Instance.ActionExecutor.IsRunning || OptionUnderWay(kind)
            || NOverlayStack.Instance?.Peek() is not { } top || top is MegaCrit.Sts2.Core.Nodes.Screens.NRewardsScreen) return null;
        return top is Node n && GodotObject.IsInstanceValid(n) && n.GetParent() is not null ? top : null;
    }

    /// <summary>Closes what <see cref="LeftOpen"/> finds, as the overlay stack closes a screen. False if one stays.</summary>
    public static async Task<bool> CloseLeftOpenAsync(ReplayController rc, CopyKind kind)
    {
        for (int i = 0; i < 3 && LeftOpen(kind) is { } top; i++)
        {
            NOverlayStack.Instance!.Remove(top);
            await rc.WaitUntilAsync(() => NOverlayStack.Instance?.Peek() != top, 2);
        }
        return NOverlayStack.Instance?.Peek() == null;
    }

    /// <summary>What of the room's screen a copy notes, besides the model: the nodes there are (to take away what a
    /// decision added after it), and each shop slot's own state.</summary>
    public sealed class Screen
    {
        public HashSet<ulong> Children = new();
        public List<(Control Slot, bool Visible, Control.MouseFilterEnum Mouse, Control.FocusModeEnum Focus, Dictionary<FieldInfo, object?> Fields, Dictionary<AnimationPlayer, string> Anims)> Slots = new();
    }

    private static Node? EffectsParent(CopyKind kind) => kind switch
    {
        CopyKind.RestSite => NRestSiteRoom.Instance,
        CopyKind.Event => NEventRoom.Instance?.VfxContainer,
        _ => null,
    };

    public static Screen Note(CopyKind kind)
    {
        var s = new Screen();
        if (EffectsParent(kind) is { } parent)
            foreach (var c in parent.GetChildren()) s.Children.Add(c.GetInstanceId());
        if (kind == CopyKind.Shop && Rug() is { } rug)
            foreach (var slot in UiDriver.FindAll<NMerchantSlot>(rug).Where(sl => sl.Entry != null))
                s.Slots.Add((slot, slot.Visible, slot.MouseFilter, slot.FocusMode, SlotFields(slot),
                    slot.FindChildren("*", nameof(AnimationPlayer), true, false).OfType<AnimationPlayer>().ToDictionary(p => p, p => p.AssignedAnimation.ToString())));
        return s;
    }

    /// <summary>A slot's own fields of plain types (a used card removal's lock, for one): Godot objects, events and the
    /// entry it shows are left alone.</summary>
    private static Dictionary<FieldInfo, object?> SlotFields(Control slot)
    {
        var d = new Dictionary<FieldInfo, object?>();
        for (var t = slot.GetType(); t != null && t != typeof(Control); t = t.BaseType)
            foreach (var f in t.GetFields(Inst | BindingFlags.DeclaredOnly))
                if (f.FieldType.IsPrimitive || f.FieldType.IsEnum) d[f] = f.GetValue(slot);
        return d;
    }

    /// <summary>
    /// After an event's copy is written back over the event's fight (§8.32): the event's room node made again, as the
    /// game does when the fight ends and the event resumes (<c>EventRoom.Resume</c>: a new <see cref="NEventRoom"/> for
    /// the local event), map travel off while the event isn't finished, the room's music and the top bar. Returns what
    /// could not be done.
    /// </summary>
    public static List<string> RebuildEventRoom()
    {
        var fails = new List<string>();
        try
        {
            var state = RunManager.Instance.DebugOnlyGetState();
            if (state?.CurrentRoom is not MegaCrit.Sts2.Core.Rooms.EventRoom room) throw new InvalidOperationException("not in the event's room");
            var ev = RunManager.Instance.EventSynchronizer.GetLocalEvent();
            bool preFinished = room.GetType().GetField("_isPreFinished", Inst)?.GetValue(room) is true;
            MegaCrit.Sts2.Core.Nodes.NRun.Instance?.SetCurrentRoom(NEventRoom.Create(ev, state, preFinished));
            if (!ev.IsFinished) NMapScreen.Instance?.SetTravelEnabled(enabled: false);
            MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController.Instance?.UpdateTrack();
        }
        catch (Exception ex) { fails.Add("event-room:" + (ex.InnerException ?? ex).GetType().Name); }
        fails.AddRange(RewardScreen.RefreshTopBar());
        return fails;
    }

    private static readonly MethodInfo? UpdateRestOptions = typeof(NRestSiteRoom).GetMethod("UpdateRestSiteOptions", Inst);
    private static readonly MethodInfo? RefreshEvent = typeof(NEventRoom).GetMethod("RefreshEventState", Inst);
    private static readonly MethodInfo? SlotUpdate = typeof(NMerchantSlot).GetMethod("UpdateVisual", Inst);

    /// <summary>After a write-back: the room's screen made to follow the model. Returns what could not be done.</summary>
    public static List<string> Rebuild(CopyKind kind, Screen screen)
    {
        var fails = new List<string>();
        void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { fails.Add(what + ":" + (ex.InnerException ?? ex).GetType().Name); }
        }
        // Effects a later decision added (a rest's smoke and desaturation, an event's effects) go.
        if (EffectsParent(kind) is { } parent)
            Try("effects", () =>
            {
                foreach (var c in parent.GetChildren().Where(c => !screen.Children.Contains(c.GetInstanceId())).ToList())
                {
                    parent.RemoveChild(c);
                    c.QueueFree();
                }
            });
        switch (kind)
        {
            case CopyKind.RestSite: Try("rest", RebuildRestSite); break;
            case CopyKind.Shop:
                foreach (var (slot, visible, mouse, focus, fields, anims) in screen.Slots)
                    Try("slot", () =>
                    {
                        if (!GodotObject.IsInstanceValid(slot)) return;
                        foreach (var (f, v) in fields) f.SetValue(slot, v);
                        slot.Visible = visible;
                        slot.MouseFilter = mouse;
                        slot.FocusMode = focus;
                        // An animation a slot started after the copy (a used card removal's): back to its first frame.
                        foreach (var (player, before) in anims)
                            if (GodotObject.IsInstanceValid(player) && before.Length == 0 && player.AssignedAnimation.ToString().Length > 0)
                            {
                                player.Seek(0, true);
                                player.Stop(true);
                            }
                        SlotUpdate?.Invoke(slot, null);
                    });
                break;
            case CopyKind.Event:
                Try("event", () =>
                {
                    if (NEventRoom.Instance is not { } room || room.GetType().GetField("_event", Inst)?.GetValue(room) is not { } ev) throw new InvalidOperationException("no event");
                    RefreshEvent?.Invoke(room, new[] { ev });
                    // A screen the option left open (a mini-game's) turned map travel on when it ended; before the
                    // option the event isn't finished, and travel is off.
                    if (ev is MegaCrit.Sts2.Core.Models.EventModel { IsFinished: false }) NMapScreen.Instance?.SetTravelEnabled(enabled: false);
                });
                break;
        }
        fails.AddRange(RewardScreen.RefreshTopBar());
        return fails;
    }

    /// <summary>
    /// A rest site after a write-back to before an option: its option buttons made again from the restored options (the
    /// room's own <c>UpdateRestSiteOptions</c>), the choices shown, the proceed button and map travel off while options
    /// remain, and the fire lit again (the room puts it out when the last option is used).
    /// </summary>
    private static void RebuildRestSite()
    {
        if (NRestSiteRoom.Instance is not { } room) return;
        var t = typeof(NRestSiteRoom);
        UpdateRestOptions?.Invoke(room, null);
        (t.GetField("_choicesTween", Inst)?.GetValue(room) as Tween)?.Kill();
        if (room.Options.Count == 0) return;
        if (t.GetField("_choicesScreen", Inst)?.GetValue(room) is Control choices) choices.Modulate = Colors.White;
        t.GetField("_lastFocused", Inst)?.SetValue(room, null);
        if (t.GetProperty("Description", Inst)?.GetValue(room) is Control description)
        {
            (t.GetField("_descriptionTween", Inst)?.GetValue(room) as Tween)?.Kill();
            (t.GetField("_descriptionPositionTween", Inst)?.GetValue(room) as Tween)?.Kill();
            description.Modulate = Colors.Transparent;
            if (t.GetField("_originalDescriptionYPos", Inst)?.GetValue(room) is float y) description.Position = new Vector2(description.Position.X, y);
        }
        if (room.ProceedButton.IsEnabled)
        {
            room.ProceedButton.Disable();
            NMapScreen.Instance?.SetTravelEnabled(enabled: false);
        }
        if (t.GetField("_restSiteLighting", Inst)?.GetValue(room) is Control lighting && !lighting.Visible)
        {
            lighting.Visible = true;
            if (t.GetField("_characterContainers", Inst)?.GetValue(room) is IEnumerable containers)
                foreach (var c in containers.OfType<Control>()) c.Modulate = Colors.White;
            // The characters' flame glow was turned off on animation track 1 (HideFlameGlow): empty that track.
            var spines = typeof(MegaCrit.Sts2.Core.Nodes.RestSite.NRestSiteCharacter).GetMethod("GetChildSpineNodes", Inst);
            foreach (var ch in room.Characters)
                if (spines?.Invoke(ch, null) is IEnumerable nodes)
                    foreach (var n in nodes.OfType<Node2D>())
                        new MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaSprite(n).GetAnimationState().AddEmptyAnimation(1);
            MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController.Instance?.UpdateTrack();
        }
    }
}
