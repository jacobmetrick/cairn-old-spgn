using System.Collections;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace CairnPlayback;

/// <summary>
/// The player's orb nodes after the combat loader wrote the orbs (docs/UNDO-VIA-SIMULATOR.md §8.22). The game's orb
/// commands drive the nodes as they go: evoking an orb finds its node (<c>NOrbManager.EvokeOrbAnim</c>, a
/// <c>Last(node.Model == orb)</c> that throws when there is none), so an orb the loader made without one ended the
/// action that evoked it (N5WQALPVD6BR floor 22: Tempest channelled nothing after a load). The nodes are rebuilt
/// from the queue: one per slot, holding that slot's orb, or none.
/// </summary>
internal static class CombatLoadOrbNodes
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? NodesField = typeof(NOrbManager).GetField("_orbs", Any);
    private static readonly FieldInfo? ContainerField = typeof(NOrbManager).GetField("_orbContainer", Any);
    private static readonly MethodInfo? Layout = typeof(NOrbManager).GetMethod("TweenLayout", Any);

    internal static void Sync(Player player, List<string> gaps)
    {
        var manager = NCombatRoom.Instance?.GetCreatureNode(player.Creature)?.OrbManager;
        if (manager == null) return;
        if (NodesField?.GetValue(manager) is not List<NOrb> nodes || ContainerField?.GetValue(manager) is not Node container)
        {
            gaps.Add("orb-nodes");
            return;
        }
        var queue = player.PlayerCombatState!.OrbQueue;
        bool same = nodes.Count == queue.Capacity && nodes.Select(n => n.Model).Take(queue.Orbs.Count).SequenceEqual(queue.Orbs)
            && nodes.Skip(queue.Orbs.Count).All(n => n.Model == null);
        if (same) return;
        foreach (var n in nodes)
        {
            container.RemoveChild(n);
            n.QueueFree();
        }
        nodes.Clear();
        bool mine = LocalContext.IsMe(player);
        for (int i = 0; i < queue.Capacity; i++)
        {
            var node = NOrb.Create(mine, i < queue.Orbs.Count ? queue.Orbs[i] : null);
            container.AddChild(node);
            nodes.Add(node);
            node.Position = Vector2.Zero;
        }
        Layout?.Invoke(manager, null);
    }
}
