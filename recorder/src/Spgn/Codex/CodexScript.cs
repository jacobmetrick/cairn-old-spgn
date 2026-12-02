using System.Text.Json;

namespace Spgn.Codex;

/// <summary>
/// Turns a Spire Codex journal into the replay script Cairn Playback runs. Best effort: the journal has fewer
/// checkpoints than a .spgn tape (room entries, combat starts with RNG counters and the deck, turn starts and
/// combat ends), and card and creature references are resolved against the live game at replay time.
/// </summary>
public static class CodexScript
{
    private static readonly HashSet<string> DeckSelectTypes = new(StringComparer.Ordinal)
    {
        "deck_select_upgrade", "deck_select_enchant", "deck_select_remove", "deck_select_transform",
    };

    public static ReplayScript Build(CodexJournal journal)
    {
        journal.RequireSinglePlayer();
        var (records, roles) = BuildRecords(journal);
        return ReplayScript.FromRecords(journal.ToSource(), records, roles);
    }

    public static (List<TapeRecord> Records, List<StepRole> Roles) BuildRecords(CodexJournal journal)
    {
        var b = new Builder(journal);
        b.Run();
        return (b.Records, b.Roles);
    }

    /// <summary>
    /// Lines the game undid by save and quit. The game saves at room entry and when a combat ends; after a
    /// reload it continues from the latest save, so lines after that save point up to the <c>end</c> line with
    /// terminal reason <c>left_run</c> never happened in the continued run. A <c>left_run</c> with no
    /// <c>resume</c> after it is the final exit (for example after the Architect on 3MJEV8H4U1DM), not a save and quit.
    /// A <c>death</c> end followed by a resume is a Fairy in a Bottle revival (EJQXA03K2YT8, HGWQA098V9NV: the run
    /// time goes on and the next row uses the potion): nothing is undone, and that resume is not a reload.
    /// </summary>
    public static HashSet<int> DiscardedLines(CodexJournal journal)
    {
        var lines = journal.Lines;
        var discarded = new HashSet<int>();
        int floor = 0;
        bool reload = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Type == "resume" && reload) floor = i + 1;
            if (lines[i].Type != "end") continue;
            reload = lines[i].Str("terminal_reason") == "left_run";
            if (!reload) continue;
            if (!lines.Skip(i + 1).Any(l => l.Type == "resume")) continue;
            // With no save point since the latest reload, the game saved before it (the rows after that resume up
            // to here are undone). Before this, the search fell back to line 0.
            int save = floor - 1;
            for (int j = i - 1; j >= floor; j--)
                if (lines[j].Type is "room" or "combat_end" or "map_room") { save = j; break; }
            for (int j = save + 1; j <= i; j++) discarded.Add(lines[j].Number);
        }
        return discarded;
    }

    private sealed class Builder
    {
        private readonly CodexJournal _journal;
        private readonly HashSet<int> _discarded;
        private readonly Dictionary<int, CodexLine> _decisions = new();
        private readonly Dictionary<int, bool> _decisionAnswered = new();
        private readonly List<int> _deckIds = new();
        private readonly List<DeckCrc.DeckCard> _deck = new();
        private readonly List<(int Cid, string Id)> _enemies = new();
        private readonly HashSet<int> _restsDriven = new();
        private int? _pendingDeckSelect;
        private int? _openRest;
        private bool _seenRoom;
        private bool _actChanged;
        private string? _lastRoomType;
        private bool _actLineSinceRoom;
        private int _acts;
        private readonly string _characterBare;

        public readonly List<TapeRecord> Records = new();
        public readonly List<StepRole> Roles = new();

        public Builder(CodexJournal journal)
        {
            _journal = journal;
            _discarded = DiscardedLines(journal);
            _characterBare = journal.Header.Str("character") ?? "";
            foreach (var line in journal.Lines)
                if (line.Type == "buy" && !_discarded.Contains(line.Number) && line.Long("purchase_id") is { } start)
                    _buyByStart[start] = line;
        }

        private bool _resumed;
        private (int Col, int Row)? _lastRoomCoord;
        private int? _lastRoomFloor;
        /// <summary>The player turn in progress (its <c>n</c>), or null outside one.</summary>
        private int? _playerTurn;
        private bool _inputThisTurn;
        private bool _orbPassiveSinceInput;

        /// <summary>v9 buy rows by their purchase_id, the <c>s</c> of the buy_start row that began them.</summary>
        private readonly Dictionary<long, CodexLine> _buyByStart = new();
        /// <summary>Buy lines already turned into a step (or a note) at their buy_start.</summary>
        private readonly HashSet<int> _placedBuys = new();

        private void Add(CodexLine line, CodexOp op, StepRole role, Func<int, CodexLine, CodexOp, CodexRecord>? make = null)
        {
            var record = make != null ? make(Records.Count, line, op) : new CodexRecord(Records.Count, line, op);
            Records.Add(record);
            Roles.Add(role);
        }

        /// <summary>
        /// A shop purchase. v8 writes <c>"kind": "other"</c> with only the price paid: the replayer buys the one
        /// stocked entry at that price and asks for a hand purchase when the price is shared (every Blitz entry
        /// costs 0). v9 also names the entry (entry_id, entry_class, kind, slot, card, relic or potion ID).
        /// </summary>
        private void AddBuy(CodexLine buy, CodexLine? start)
        {
            string? kind = buy.Str("kind");
            string? prefix = kind switch { "card" => "CARD.", "relic" => "RELIC.", "potion" => "POTION.", _ => null };
            string? model = prefix != null && buy.Str("id") is { Length: > 0 } id ? CodexJournal.Prefixed(prefix, id) : null;
            Add(buy, CodexOp.ShopBuy, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
            {
                Text = kind == "blitz" && buy.Str("blitz_entry") is { } be ? $"blitz {be}" : kind,
                Model = model,
                Price = start?.Int("price") ?? buy.Int("cost_current"),
                EntryId = buy.Long("entry_id") is { } e and >= 0 and <= uint.MaxValue ? (uint)e : null,
                EntryClass = buy.Str("entry_class"),
                Slot = buy.Int("slot"),
            });
        }

        private void Note(CodexLine line, string text, StepRole role = StepRole.Info) =>
            Add(line, CodexOp.Note, role, (i, l, o) => new CodexRecord(i, l, o) { Text = text });

        public void Run()
        {
            var lines = _journal.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (_discarded.Contains(line.Number))
                {
                    if (line.Type is "decision" or "outcome" or "pick" or "acquire" or "resolve" or "play" or "end_turn" or "potion_start" or "rest" or "room" or "end")
                        Note(line, $"undone by save and quit: {line.Type}", StepRole.Discarded);
                    continue;
                }
                Handle(i, line);
            }
            MoveBuysBeforeTheirEffects();
        }

        /// <summary>
        /// Like the .spgn tape, the journal writes a shop purchase after what it led to (the card reward pick, relic
        /// claims or deck selection; seen at the Blitz merchants on 5N4GN1NF8L8Y). Move each purchase in front of the
        /// choices and claims written since the previous purchase, so it happens first.
        /// </summary>
        private void MoveBuysBeforeTheirEffects()
        {
            int previous = -1;
            for (int p = 0; p < Records.Count; p++)
            {
                if (Records[p] is not CodexRecord { Line.Type: "buy", Op: CodexOp.ShopBuy } buy) continue;
                // A v9 buy placed at its buy_start is already in front of its effects.
                if (_placedBuys.Contains(buy.Line.Number)) { previous = buy.Index; continue; }
                int start = p;
                while (start > 0 && Records[start - 1] is CodexRecord prev && prev.Index > previous
                    && prev.Op is CodexOp.CardReward or CodexOp.ClaimReward or CodexOp.DeckSelect or CodexOp.CardsById or CodexOp.Note)
                    start--;
                previous = buy.Index;
                if (start == p) continue;
                var role = Roles[p];
                Records.RemoveAt(p);
                Roles.RemoveAt(p);
                Records.Insert(start, buy);
                Roles.Insert(start, role);
            }
        }

        private void Handle(int i, CodexLine line)
        {
            switch (line.Type)
            {
                case "deck":
                    _deckIds.Clear();
                    _deck.Clear();
                    foreach (var c in line.Array("cards"))
                    {
                        _deckIds.Add(c.TryGetProperty("c", out var cid) ? cid.GetInt32() : -1);
                        string id = CodexJournal.Prefixed("CARD.", Prop(c, "id") ?? "");
                        int up = c.TryGetProperty("up", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt32() : 0;
                        string? ench = Prop(c, "enchantment") is { Length: > 0 } e ? CodexJournal.Prefixed("ENCHANTMENT.", e) : null;
                        int amount = c.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
                        _deck.Add(new DeckCrc.DeckCard(id, up, ench, amount));
                    }
                    break;

                case "act":
                    if (_acts++ > 0)
                    {
                        Add(line, CodexOp.NextAct, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Text = line.Str("name") });
                        _actChanged = true;
                        _actLineSinceRoom = true;
                    }
                    break;

                case "map_room":
                    // A standard act starts in the map room; the ancient's room then follows a map vote.
                    _actChanged = false;
                    Add(line, CodexOp.RoomEnter, StepRole.Checkpoint, (n, l, o) => new CodexRecord(n, l, o) { Text = "MapRoom" });
                    break;

                case "room":
                {
                    var coord = ParseCoord(line.Str("coord"));
                    // The run's first room (Neow) is entered at embark. In Blitz the next act starts in its ancient's
                    // room with no map room and no vote (the .spgn tape of 5N4GN1NF8L8Y agrees). Every other room
                    // follows a map vote.
                    string roomType = line.Str("room_type") ?? line.Str("kind") ?? "";
                    // After the last act's boss the game moves on with an act-change vote into the Architect's event
                    // room; the journal writes no act line there (the .spgn tape of 3MJEV8H4U1DM has the vote).
                    if (_lastRoomType == "boss" && !_actLineSinceRoom && roomType == "event")
                    {
                        Add(line, CodexOp.NextAct, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Text = line.Str("id") });
                        _actChanged = true;
                    }
                    // Two rows need no vote: the saved room entered again after a reload (9LJM56441HVB floor 35, a save
                    // and quit in combat), and an event that starts a combat on the same map point (Battleworn Dummy,
                    // 9LJM56441HVB floor 45). The .spgn tape has no vote for either.
                    bool samePoint = coord != null && coord == _lastRoomCoord && line.Int("floor") == _lastRoomFloor;
                    bool resumed = _resumed && samePoint;
                    _resumed = false;
                    if (resumed)
                    {
                        // The replay does not reload, so the game enters the room once; the first room row checks it.
                        Note(line, $"room entered again on reload: {line.Str("id") ?? roomType}", StepRole.ResumeEcho);
                        break;
                    }
                    _lastRoomCoord = coord;
                    _lastRoomFloor = line.Int("floor");
                    if (_seenRoom && !_actChanged && coord != null && !samePoint)
                        Add(line, CodexOp.MapVote, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Coord = coord });
                    _seenRoom = true;
                    _actChanged = false;
                    _lastRoomType = roomType;
                    _actLineSinceRoom = false;
                    string? model = line.Str("id") is { Length: > 0 } id
                        ? CodexJournal.Prefixed(line.Str("kind") == "combat" ? "ENCOUNTER." : roomType == "event" ? "EVENT." : "", id)
                        : null;
                    Add(line, CodexOp.RoomEnter, StepRole.Checkpoint, (n, l, o) => new CodexRecord(n, l, o) { Text = roomType, Model = model, Coord = coord });
                    break;
                }

                case "combat_start":
                    _enemies.Clear();
                    foreach (var e in line.Array("enemies"))
                        _enemies.Add((e.TryGetProperty("cid", out var cid) ? cid.GetInt32() : -1, Prop(e, "id") ?? ""));
                    Add(line, CodexOp.CombatStart, StepRole.Checkpoint, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Model = CodexJournal.Prefixed("ENCOUNTER.", line.Str("encounter") ?? ""),
                        Rng = ReadRng(line),
                        DeckCrc = _deck.Count > 0 ? DeckCrc.Compute(_deck) : null,
                        DeckCount = _deck.Count,
                    });
                    break;

                case "spawn":
                    if (line.Str("side") is null or "enemy" && line.Int("cid") is { } spawned)
                        _enemies.Add((spawned, line.Str("id") ?? ""));
                    break;

                case "turn":
                    if (line.Str("side") == "player")
                    {
                        _playerTurn = line.Int("n");
                        _inputThisTurn = false;
                        _orbPassiveSinceInput = false;
                    }
                    else _playerTurn = null;
                    Add(line, CodexOp.TurnStart, StepRole.Checkpoint, (n, l, o) => new CodexRecord(n, l, o) { Text = line.Str("side"), Turn = line.Int("n") });
                    break;

                case "orb_passive":
                    // Plasma triggers at the start of the turn; the others at its end, after the player ends it.
                    if (line.Str("id") != "PLASMA_ORB") _orbPassiveSinceInput = true;
                    break;

                case "combat_end":
                    // The game raises its combat-ended event for won combats only (the .spgn tape of the same run agrees).
                    if (line.Str("result") == "victory")
                    {
                        // The player's end_turn row is written after the end-of-turn effects. When those win the combat
                        // (Lightning orbs on N5WQALPVD6BR floor 24, where the .spgn tape has the end turn) the journal has
                        // no end_turn. Inferred from an end-of-turn orb passive after the turn's last play.
                        bool inTurn = _playerTurn != null && _inputThisTurn;
                        if (inTurn && _orbPassiveSinceInput)
                        {
                            Add(line, CodexOp.EndTurn, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Turn = _playerTurn, Text = "inferred: end-of-turn effects won the combat" });
                            inTurn = false;
                        }
                        // Other end-of-turn effects leave no such marker (an Ironclad block gain with no card that
                        // Juggernaut turns into the killing hit on 0QMW9DE588F4), so the replayer decides at run time.
                        Add(line, CodexOp.CombatEnd, StepRole.Checkpoint, (n, l, o) => new CodexRecord(n, l, o) { InPlayerTurn = inTurn });
                    }
                    _playerTurn = null;
                    break;

                case "relic":
                    // On v0.114 Spire Codex v1.4.1 writes no outcome row for a treasure pick (N5WQALPVD6BR,
                    // 9LJM56441HVB); the relic row still names the treasure decision, so the pick is taken from it.
                    if (line.Int("decision_id") is { } rdid && !_decisionAnswered.GetValueOrDefault(rdid)
                        && _decisions.TryGetValue(rdid, out var treasure) && treasure.Str("decision_type") == "treasure")
                    {
                        _decisionAnswered[rdid] = true;
                        string? relicId = line.Str("id");
                        int index = treasure.Array("options").Select((o, k) => (o, k))
                            .FirstOrDefault(p => Prop(p.o, "option_id") == relicId, (default, -1)).Item2;
                        Add(line, CodexOp.TreasurePick, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                        {
                            OptionIndex = index >= 0 ? index : 0,
                            Model = CodexJournal.Prefixed("RELIC.", relicId ?? ""),
                            Text = "from the relic row",
                        });
                    }
                    break;

                case "play":
                {
                    if (line.Bool("auto")) { Note(line, $"automatic play of {line.Str("id")}"); break; }
                    // A card played again by an effect (play_count 2) writes a second row with play_index 1; the
                    // player played it once (the .spgn tape of N5WQALPVD6BR has one action).
                    if (line.Int("play_index") is > 0) { Note(line, $"repeat play of {line.Str("id")} ({line.Int("play_index") + 1} of {line.Int("play_count")})"); break; }
                    _inputThisTurn = true;
                    _orbPassiveSinceInput = false;
                    int? deckIndex = line.Int("deck_c") is { } deckC && _deckIds.IndexOf(deckC) is int at and >= 0 ? at : null;
                    Add(line, CodexOp.PlayCard, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Model = CodexJournal.Prefixed("CARD.", line.Str("id") ?? ""),
                        Upgrade = line.Int("up"),
                        DeckIndex = deckIndex,
                        Target = TargetOf(line),
                        TargetsSelf = IsSelf(line),
                        Turn = line.Int("turn"),
                    });
                    break;
                }

                case "end_turn":
                    if (line.Str("side") == "player") _playerTurn = null;
                    if (line.Str("side") == "player")
                        Add(line, CodexOp.EndTurn, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Turn = line.Int("n") });
                    break;

                case "potion_start":
                    // Fairy in a Bottle uses itself when the player dies: its potion_start comes just before the death
                    // end row (EJQXA03K2YT8, HGWQA098V9NV, where the .spgn tape has no potion action).
                    if (i + 1 < _journal.Lines.Count && _journal.Lines[i + 1] is { Type: "end" } next && next.Str("terminal_reason") == "death")
                    {
                        Note(line, $"used by itself at death: {line.Str("id")}");
                        break;
                    }
                    _inputThisTurn = true;
                    _orbPassiveSinceInput = false;
                    // potion_start comes before any choice the potion asks for; potion_used comes after it.
                    Add(line, CodexOp.UsePotion, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Model = CodexJournal.Prefixed("POTION.", line.Str("id") ?? ""),
                        Target = TargetOf(line),
                        TargetsSelf = IsSelf(line),
                    });
                    break;

                case "decision":
                    Decision(i, line);
                    break;

                case "pick":
                    Pick(line);
                    break;

                case "outcome":
                    Outcome(line);
                    break;

                case "acquire":
                    if (line.Int("decision_id") is { } did && _decisions.TryGetValue(did, out var dec) && dec.Str("decision_type") == "card_reward")
                    {
                        _decisionAnswered[did] = true;
                        Add(line, CodexOp.CardReward, StepRole.Choice, (n, l, o) => new CodexRecord(n, l, o)
                        {
                            Indexes = new[] { line.Int("option_index") ?? -1 },
                            CardIds = new[] { CodexJournal.Prefixed("CARD.", line.Str("id") ?? "") },
                            OfferedCount = dec.Int("n_presented"),
                        });
                    }
                    break;

                case "resolve":
                {
                    string? kind = line.Str("reward_kind");
                    (string? type, string? prefix) = kind switch
                    {
                        "GoldReward" => ("Gold", null),
                        "PotionReward" => ("Potion", "POTION."),
                        "RelicReward" => ("Relic", "RELIC."),
                        "SpecialCardReward" => ("SpecialCard", "CARD."),
                        _ => ((string?)null, (string?)null),
                    };
                    if (type == null) break;
                    string? model = prefix != null && line.Str("id") is { Length: > 0 } rid ? CodexJournal.Prefixed(prefix, rid) : null;
                    Add(line, CodexOp.ClaimReward, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Text = type, Model = model });
                    break;
                }

                case "buy_start":
                    // v9 writes buy_start when a purchase begins, before the card reward, relic claim or deck
                    // selection it opens, and the buy row when it completes; the buy's purchase_id is the start's s.
                    // The purchase step goes here, so it comes before what it caused.
                    if (line.Long("s") is { } start && _buyByStart.TryGetValue(start, out var completed))
                    {
                        _placedBuys.Add(completed.Number);
                        if (line.Bool("ignore_cost"))
                            // Only Lord's Parasol buys with ignoreCost (LordsParasol.PurchaseEverythingLocked, v0.114),
                            // and it buys the whole shop by itself when the merchant opens: nothing to drive.
                            Note(completed, $"bought by Lord's Parasol: {completed.Str("kind")} {completed.Str("id")}".TrimEnd());
                        else
                            AddBuy(completed, line);
                    }
                    break;

                case "buy":
                    if (_placedBuys.Contains(line.Number)) break;
                    AddBuy(line, null);
                    break;

                case "potion_dropped":
                    // An event option that takes a potion (Stone of All Time's Drink and Lift, Ranwid's offer on
                    // N5WQALPVD6BR) drops it right after the outcome row, within a few milliseconds; the option does
                    // that, not the player. A discard to make room for an event's potion (Potion Courier on
                    // 9LJM56441HVB) also follows the outcome, but seconds later. The 100 ms bound is inferred.
                    if (i > 0 && _journal.Lines[i - 1] is { Type: "outcome" } prev && prev.Str("decision_type") == "event"
                        && line.Long("ms") - prev.Long("ms") is >= 0 and <= 100)
                    {
                        Note(line, $"potion taken by the event option: {line.Str("id")}");
                        break;
                    }
                    Add(line, CodexOp.DiscardPotion, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Model = CodexJournal.Prefixed("POTION.", line.Str("id") ?? ""),
                    });
                    break;

                case "rest":
                    // Already driven from the rest decision; the site closes here.
                    _openRest = null;
                    break;

                case "resume":
                    _resumed = true;
                    Note(line, "game reloaded after save and quit; the replay continues without reloading");
                    break;

                case "handed_off":
                    // Spire Codex journals a Cairn Playback replay aside and keeps it when the replay hands the run
                    // over: the lines before this row are the replay, the ones after it the player's own play. One run.
                    Note(line, $"a replay of {line.Str("source")} handed the run to the player here ({line.Str("reason")})");
                    break;

                case "end":
                    Note(line, "run ended: " + line.Str("terminal_reason"));
                    break;
            }
        }

        private void Decision(int i, CodexLine line)
        {
            if (line.Int("decision_id") is not { } id) return;
            _decisions[id] = line;
            string type = line.Str("decision_type") ?? "";
            if (DeckSelectTypes.Contains(type)) _pendingDeckSelect = id;
            if (type != "rest") return;
            // The rest option is written after any card choice it opens, so look ahead and click it now.
            var lines = _journal.Lines;
            for (int j = i + 1; j < lines.Count && j < i + 400; j++)
            {
                if (lines[j].Type == "rest" && lines[j].Int("decision_id") == id)
                {
                    string option = (lines[j].Str("option") ?? "").ToUpperInvariant();
                    _openRest = id;
                    _restsDriven.Add(id);
                    Add(lines[j], CodexOp.RestOption, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Text = option, OptionIndex = lines[j].Int("option_index") });
                    return;
                }
                if (lines[j].Type == "room") break;
            }
            Add(line, CodexOp.Unsupported, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o) { Text = "rest site with no recorded option" });
        }

        private void Pick(CodexLine line)
        {
            int? did = line.Int("decision_id");
            if (did == null && _pendingDeckSelect is { } pending && !_decisionAnswered.GetValueOrDefault(pending)) did = pending;
            var cards = line.Array("cards").ToList();
            if (did is { } id && _decisions.TryGetValue(id, out var dec) && DeckSelectTypes.Contains(dec.Str("decision_type") ?? ""))
            {
                _decisionAnswered[id] = true;
                if (_pendingDeckSelect == id) _pendingDeckSelect = null;
                if (cards.Count == 0 && _openRest != null)
                {
                    // A Smith opened and then cancelled before resting: replaying only the final option has the same effect.
                    Note(line, "card choice cancelled at the rest site");
                    return;
                }
                Add(line, CodexOp.DeckSelect, StepRole.Choice, (n, l, o) => new CodexRecord(n, l, o)
                {
                    Indexes = cards.Select(c => c.TryGetProperty("option_index", out var oi) ? oi.GetInt32() : -1).ToList(),
                    CardIds = cards.Select(c => CodexJournal.Prefixed("CARD.", Prop(c, "id") ?? "")).ToList(),
                    OfferedCount = dec.Int("n_presented"),
                    Text = dec.Str("decision_type"),
                });
                return;
            }
            // In combat (a potion or card that offers generated cards) the options are not recorded.
            Add(line, CodexOp.CardsById, StepRole.Choice, (n, l, o) => new CodexRecord(n, l, o)
            {
                CardIds = cards.Select(c => CodexJournal.Prefixed("CARD.", Prop(c, "id") ?? "")).ToList(),
            });
        }

        private void Outcome(CodexLine line)
        {
            int? id = line.Int("decision_id");
            string type = line.Str("decision_type") ?? (id is { } d && _decisions.TryGetValue(d, out var dl) ? dl.Str("decision_type") ?? "" : "");
            string outcome = line.Str("outcome") ?? "";
            if (id is { } answered) _decisionAnswered[answered] = true;
            switch (type)
            {
                case "event" when outcome == "chosen":
                    Add(line, CodexOp.EventOption, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Text = line.Str("option_id"),
                        OptionIndex = line.Int("option_index"),
                    });
                    break;
                case "card_reward" when outcome == "skip":
                {
                    int offered = id is { } cid && _decisions.TryGetValue(cid, out var dec) ? dec.Int("n_presented") ?? 3 : 3;
                    // The card reward screen reports a skip as the first alternative, index = card count (as .spgn records it).
                    Add(line, CodexOp.CardReward, StepRole.Choice, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        Indexes = new[] { offered },
                        CardIds = Array.Empty<string>(),
                        OfferedCount = offered,
                        Text = "skip",
                    });
                    break;
                }
                case "treasure" when outcome == "select":
                {
                    var sel = line.Ints("selected_option_indices");
                    Add(line, CodexOp.TreasurePick, StepRole.Input, (n, l, o) => new CodexRecord(n, l, o)
                    {
                        OptionIndex = sel.Count > 0 ? sel[0] : line.Int("option_index"),
                        Model = CodexJournal.Prefixed("RELIC.", line.Str("option_id") ?? ""),
                    });
                    break;
                }
                case var t when DeckSelectTypes.Contains(t) && outcome == "decline" && id is { } did:
                    if (_pendingDeckSelect == did) _pendingDeckSelect = null;
                    break;
            }
            if (type == "rest" || (id is { } r && _restsDriven.Contains(r))) _openRest = null;
        }

        private CodexTarget? TargetOf(CodexLine line)
        {
            if (line.Int("target_cid") is not { } cid) return null;
            int at = _enemies.FindIndex(e => e.Cid == cid);
            string id = at >= 0 ? _enemies[at].Id : line.Str("target") ?? "";
            int ordinal = at >= 0 ? _enemies.Take(at).Count(e => e.Id == id) : 0;
            return new CodexTarget(cid, CodexJournal.Prefixed("MONSTER.", id), ordinal);
        }

        private bool IsSelf(CodexLine line) => line.Int("target_cid") == null && line.Str("target") is { } t && t == _characterBare;
    }

    private static (int Col, int Row)? ParseCoord(string? text)
    {
        var parts = text?.Split(',');
        return parts is { Length: 2 } && int.TryParse(parts[0], out int col) && int.TryParse(parts[1], out int row) ? (col, row) : null;
    }

    private static Dictionary<string, long> ReadRng(CodexLine line)
    {
        var rng = new Dictionary<string, long>(StringComparer.Ordinal);
        if (line.Json.TryGetProperty("rng_state", out var state) && state.ValueKind == JsonValueKind.Object)
            foreach (var p in state.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number) rng[p.Name] = p.Value.GetInt64();
        return rng;
    }

    private static string? Prop(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
