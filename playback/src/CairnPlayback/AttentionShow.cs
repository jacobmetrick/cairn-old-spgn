using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The replay option "Show attention" (spgn-spec E17): before a step is performed, shows what the players looked at
/// and signalled in the gap before its record and the records skipped since the last step. The recording player's
/// pile and deck views open as the game's own screens, for the recorded time scaled by the replay speed (at most
/// <see cref="MaxViewSeconds"/>), and close before the step; everything else, and the offers, are overlay lines.
/// Nothing reaches the run: only look screens open, and never during a seek (a headless check may ask for it).
/// </summary>
internal sealed class AttentionShow
{
    public const string Argument = "--cairn-show-attention";
    public const double MaxViewSeconds = 3.0;

    /// <summary>Also on when this environment variable is 1 (a headless check launched by a script).</summary>
    public const string EnvironmentVariable = "CAIRN_SHOW_ATTENTION";

    /// <summary>
    /// On when the command line or the environment asks for it; the overlay's toggle changes it for the running
    /// replay. Off by default.
    /// </summary>
    public static bool Enabled { get; set; } = OS.GetCmdlineUserArgs().Contains(Argument) || OS.GetCmdlineArgs().Contains(Argument)
        || System.Environment.GetEnvironmentVariable(EnvironmentVariable) == "1";

    private int _shownThrough = -1;

    /// <summary>The lines shown last, newest last, for the overlay.</summary>
    public List<string> Lines { get; } = new();

    public int ViewsOpened { get; private set; }
    public int EntriesShown { get; private set; }

    /// <summary>Shows the entries of every record up to and including <paramref name="recordIndex"/> not shown yet.</summary>
    public async Task ShowBeforeAsync(ReplayController controller, int recordIndex)
    {
        var tape = controller.Tape;
        if (tape == null) { _shownThrough = recordIndex; return; }
        int from = _shownThrough + 1;
        _shownThrough = Math.Max(_shownThrough, recordIndex);
        // Not during a seek, except a headless check that asked for it (to test the option).
        if (!Enabled || (controller.Seeking && !controller.CheckMode)) return;
        for (int i = from; i <= recordIndex && i < tape.Records.Count; i++)
        {
            var record = tape.Records[i];
            foreach (var offer in record.Offers()) AddLine(controller, DescribeOffer(offer, tape));
            foreach (var entry in record.Attention().OrderByDescending(e => e.AgoMs))
            {
                EntriesShown++;
                AddLine(controller, entry.Describe());
                if (entry.Type == AttentionEntry.Screen && entry.Slot == null) await OpenViewAsync(controller, entry);
            }
        }
    }

    private void AddLine(ReplayController controller, string line)
    {
        Lines.Add(line);
        if (Lines.Count > 4) Lines.RemoveAt(0);
        controller.Log.Line($"attention: {line}");
        controller.NotifyChanged();
    }

    /// <summary>Opens the recorded pile or deck view, waits, and closes it. Other screens are shown as lines only.</summary>
    private async Task OpenViewAsync(ReplayController controller, AttentionEntry entry)
    {
        Player? me = ReplayController.Me;
        if (me == null) return;
        int? screen = entry.Code(0);
        try
        {
            if (screen == 6 && entry.Code(1) is { } pileCode && pileCode is 1 or 3 or 4 && me.Creature?.CombatState != null)
                NCardPileScreen.ShowScreen(((PileType)pileCode).GetPile(me), Array.Empty<string>());
            else if (screen == 5) NDeckViewScreen.ShowScreen(me);
            else return;
        }
        catch (Exception ex)
        {
            controller.Log.Line($"attention: could not open the view ({ex.GetType().Name}: {ex.Message})");
            return;
        }
        ViewsOpened++;
        double seconds = Math.Min(MaxViewSeconds, (entry.DurationMs ?? 0) / 1000.0 / Math.Clamp(controller.Speed, 0.1, 50));
        var until = Time.GetTicksMsec() + (ulong)(seconds * 1000);
        while (!controller.IsStopped && Time.GetTicksMsec() < until) await controller.SleepAsync(0.05);
        try
        {
            if (NCapstoneContainer.Instance?.CurrentCapstoneScreen != null) NCapstoneContainer.Instance.Close();
        }
        catch (Exception ex) { controller.Log.Line($"attention: could not close the view ({ex.Message})"); }
    }

    private static string DescribeOffer(OfferEntry offer, SpgnTape tape)
    {
        string Models(IEnumerable<object?> items) => string.Join(", ", items.Select(i =>
            TapeSideData.Model(i, tape.NetIds) is { Entry: { } e } m ? (m.Upgrades > 0 ? $"{e}+{m.Upgrades}" : e) : $"{i}"));
        return offer.Type switch
        {
            OfferEntry.CardReward => $"offered cards: {Models(offer.Items)}",
            OfferEntry.ChooseACard => $"offered a card choice: {Models(offer.Items.Skip(1))}",
            OfferEntry.ChooseARelic or OfferEntry.TreasureRelics => $"offered relics: {Models(offer.Items)}",
            OfferEntry.Rewards => $"rewards: {offer.Items.Count}",
            OfferEntry.Shop => $"shop stock: {Models(offer.Items.OfType<List<object?>>().Where(e => e.Count > 1 && e[1] != null).Select(e => e[1]))}",
            OfferEntry.EventOptions => $"event options: {string.Join(", ", offer.Items.Select(o => o is List<object?> a && a.Count > 0 ? a[0] : o))}",
            _ => $"offer type {offer.Type}",
        };
    }
}
