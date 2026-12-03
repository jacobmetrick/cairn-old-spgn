using System.Text.Json;

namespace Spgn.Codex;

/// <summary>
/// Translates a Spire Codex v10 co-op journal into a Cairn tape in memory, so a co-op journal replays through the same
/// co-op driver as a Cairn Recorder tape (docs/COOP-PLAN.md, "Spire Codex co-op journals"). Only what the driver reads
/// is translated:
/// <list type="bullet">
/// <item>The action stream (<c>action</c>, <c>choice</c>, <c>action_resume</c>, <c>hook_action</c>, <c>checksum</c>):
/// the game's own replay events for every player, the same as the tape's actions, choices, aux records and
/// checksums. Their payloads stay in the journal: <see cref="SpgnTape.JournalLines"/> maps each record to its line, and
/// the replayer builds the game's objects from the JSON.</item>
/// <item>The teammate's messages (<c>peer_msg</c>) as kind-13 records.</item>
/// <item>Out-of-combat decisions as the tape writes them for every player (Cairn E2): reward claims from
/// <c>resolve</c> rows (a card reward's card from its <c>acquire</c> row), a card reward skip from its
/// <c>outcome</c>, purchases from <c>buy</c> rows (Blitz entries as aux <c>shop_purchase</c>), rest-site options from
/// <c>rest</c> rows, and the recording player's event options from their <c>outcome</c> rows.</item>
/// <item>Boundaries the driver waits for or checks without per-player state: run start, room entries and exits,
/// combat starts and won combat ends, act entries, turn starts (one per side's turn), the run end; a save and quit
/// becomes a session record. Turn starts matter: the replayer waits for them before a combat input.</item>
/// </list>
/// The journal writes no net IDs (they are Steam IDs on Steam runs), so players get the IDs a <c>--fastmp</c> test lobby
/// gives them: 1 for the host (slot 0), 1000 + n for the others. Game state checksums include the players' net IDs, so
/// they match only when those are the recorded IDs; when a checksum context names another player ID (as an undone end
/// of turn does, "for player N"), the checksums are left out.
/// </summary>
public static class CodexCoopTape
{
    /// <summary>The net ID given to a slot (see the class remarks).</summary>
    public static ulong NetIdOfSlot(int slot) => slot == 0 ? 1UL : 1000UL + (ulong)(slot - 1);

    /// <summary>True when the journal is a co-op run with the action stream that drives every player.</summary>
    public static bool CanTranslate(CodexJournal journal) =>
        journal.PlayerCount > 1 && journal.ReplayVersion >= 10 && journal.Lines.Any(l => l.Type == "action");

    /// <summary>The tape for a co-op journal, or null for a single-player journal. Throws when a co-op journal cannot drive a replay.</summary>
    public static SpgnTape? TryBuild(CodexJournal journal)
    {
        if (journal.PlayerCount <= 1) return null;
        if (!CanTranslate(journal))
            throw new NotSupportedException(
                $"This Spire Codex journal is a {journal.PlayerCount}-player run without the action stream (action, choice and checksum rows), " +
                "so teammates' combat inputs are not in it; Spire Codex writes them from its v10 co-op build on. Replay the run's Cairn Recorder tape instead.");
        return new Builder(journal).Build();
    }

    private sealed class Builder
    {
        private readonly CodexJournal _journal;
        private readonly List<Dictionary<object, object?>> _maps = new();
        private readonly Dictionary<int, CodexLine> _lines = new();
        private readonly Dictionary<long, ulong> _actionOwners = new();
        private readonly Dictionary<int, CodexLine> _decisions = new();
        /// <summary>The card each player took from a card reward since their last card claim.</summary>
        private readonly Dictionary<ulong, string> _cardTaken = new();
        private readonly Dictionary<long, CodexLine> _buyStarts = new();
        private readonly ulong[] _netIds;
        private readonly ulong _local;
        private long _anchor;
        private long _lastRoomAnchor = -1;
        private bool _afterLeftRun;
        private int _sessions = 1;

        public Builder(CodexJournal journal)
        {
            _journal = journal;
            _netIds = Enumerable.Range(0, journal.PlayerCount).Select(NetIdOfSlot).ToArray();
            _checksumsComparable = ChecksumsComparable(journal, _netIds);
            int localSlot = journal.Header.Array("players")
                .Where(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("mine", out var m) && m.ValueKind == JsonValueKind.True)
                .Select(p => p.TryGetProperty("player_slot", out var s) && s.TryGetInt32(out int slot) ? slot : -1)
                .FirstOrDefault(-1);
            if (localSlot < 0 || localSlot >= _netIds.Length)
                throw new NotSupportedException("This Spire Codex co-op journal does not say which player wrote it (no players[] entry with mine:true).");
            _local = _netIds[localSlot];
        }

        private readonly bool _checksumsComparable;

        private static readonly System.Text.RegularExpressions.Regex ContextPlayer = new(@"\bfor player (\d+)\b");

        /// <summary>
        /// False when a checksum context names a player whose net ID is not one this translation gives (a Steam run's
        /// players are Steam IDs): the game hashes the net IDs into every checksum, so none would match.
        /// </summary>
        private static bool ChecksumsComparable(CodexJournal journal, ulong[] netIds) =>
            journal.Lines.Where(l => l.Type == "checksum")
                .Select(l => ContextPlayer.Match(l.Str("context") ?? ""))
                .Where(m => m.Success)
                .All(m => ulong.TryParse(m.Groups[1].Value, out ulong id) && netIds.Contains(id));

        private ulong? Owner(CodexLine line, string key = "player_slot")
        {
            if (line.Int(key) is { } slot && slot >= 0 && slot < _netIds.Length) return _netIds[slot];
            return null;
        }

        private int Add(Dictionary<object, object?> map, CodexLine? line = null)
        {
            map[1L] = _anchor;
            _maps.Add(map);
            if (line != null) _lines[_maps.Count - 1] = line;
            return _maps.Count - 1;
        }

        /// <summary>Moves the last record to <paramref name="to"/>, shifting the records after it (and their journal lines) by one.</summary>
        private void MoveLast(int to)
        {
            int last = _maps.Count - 1;
            if (to >= last) return;
            var map = _maps[last];
            _lines.Remove(last, out var lastLine);
            _maps.RemoveAt(last);
            _maps.Insert(to, map);
            for (int i = last; i > to; i--)
                if (_lines.Remove(i - 1, out var moved)) _lines[i] = moved;
            if (lastLine != null) _lines[to] = lastLine;
        }

        private static Dictionary<object, object?> Map(params (long Key, object? Value)[] entries)
        {
            var d = new Dictionary<object, object?>();
            foreach (var (k, v) in entries) if (v != null) d[k] = v;
            return d;
        }

        private int? _floor;
        private int? _act;
        private string? _room;
        private int? _roomFloor;

        private int Boundary(BoundaryType type, CodexLine line, params (long Key, object? Value)[] extra) =>
            Boundary(type, line.Int("floor") ?? _floor, line.Int("act") ?? _act, extra);

        private int Boundary(BoundaryType type, int? floor, int? act, params (long Key, object? Value)[] extra)
        {
            var map = Map((0L, (long)RecordKind.Boundary), (2L, (long)type), (5L, (long?)floor), (6L, act is { } a ? (long)(a - 1) : null));
            foreach (var (k, v) in extra) if (v != null) map[k] = v;
            return Add(map);
        }

        public SpgnTape Build()
        {
            var lines = _journal.Lines;
            foreach (var line in lines)
                if (line.Type == "buy_start" && line.Long("s") is { } s) _buyStarts[s] = line;
            int lastEnd = -1;
            for (int i = lines.Count - 1; i >= 0; i--) if (lines[i].Type == "end") { lastEnd = i; break; }
            bool seenHeader = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.Int("floor") is { } fl) _floor = fl;
                if (line.Int("act") is { } ac) _act = ac;
                switch (line.Type)
                {
                    case "header" when !seenHeader:
                        seenHeader = true;
                        Boundary(BoundaryType.RunStart, line);
                        break;
                    case "resume" when _afterLeftRun:
                        // A save and quit: the game reloaded the run (a death end before a resume is a Fairy in a Bottle revival).
                        _sessions++;
                        Add(Map((0L, (long)RecordKind.Session), (2L, line.Long("wall_clock") ?? 0L), (20L, UnlocksMap(line.Array("players")))));
                        // The tape counts the floors left behind: the room being reloaded (the last one entered) is not one yet. The joiner's resume row can name an earlier floor.
                        Boundary(BoundaryType.RunStart, _roomFloor is { } at and > 0 ? at - 1 : 0, line.Int("act"));
                        _afterLeftRun = false;
                        break;
                    case "end":
                        _afterLeftRun = line.Str("terminal_reason") == "left_run";
                        if (i == lastEnd && Result() != TapeResult.InProgress) Boundary(BoundaryType.RunEnd, line, (7L, _room));
                        break;
                    case "room":
                        Room(line);
                        break;
                    case "turn":
                        Turn(line);
                        break;
                    case "room_exit":
                        Boundary(BoundaryType.RoomExit, line);
                        break;
                    case "combat_start":
                        // The tape writes a combat start before its room entry.
                        int roomEnter = _maps.Count - 1;
                        Boundary(BoundaryType.CombatStart, line, (7L, "CombatRoom"), (8L, CodexJournal.Prefixed("ENCOUNTER.", line.Str("encounter") ?? "")));
                        if (roomEnter >= 0 && _maps[roomEnter].TryGetValue(0L, out var rk) && rk is long rkind && rkind == (long)RecordKind.Boundary
                            && _maps[roomEnter].TryGetValue(2L, out var bt) && bt is long t && t == (long)BoundaryType.RoomEnter)
                            MoveLast(roomEnter);
                        break;
                    case "combat_end" when line.Str("result") == "victory":
                        Boundary(BoundaryType.CombatEnd, line, (7L, "CombatRoom"));
                        break;
                    case "checksum" when _checksumsComparable:
                        Add(Map((0L, (long)RecordKind.Checksum), (2L, line.Long("checksum_id") ?? 0L), (3L, line.Long("checksum") ?? 0L), (4L, line.Str("context"))));
                        break;
                    case "action":
                        Action(line);
                        break;
                    case "choice":
                        Add(Map((0L, (long)RecordKind.Choice), (2L, line.Long("choice_id") ?? 0L), (3L, (long?)Owner(line)), (4L, Array.Empty<byte>()), (5L, -1L)), line);
                        break;
                    case "action_resume":
                        if (line.Long("action_id") is { } resumed && _actionOwners.TryGetValue(resumed, out var resumer))
                            Add(Map((0L, (long)RecordKind.Aux), (2L, AuxRecord.ActionResumed), (3L, (long)resumer), (8L, resumed)));
                        break;
                    case "hook_action":
                        Add(Map((0L, (long)RecordKind.Aux), (2L, AuxRecord.HookAction), (3L, (long?)Owner(line)), (8L, line.Long("action_id")),
                            (9L, line.Long("hook_id")), (10L, line.Str("action_type"))));
                        break;
                    case "peer_msg":
                        if (Owner(line, "sender_slot") is { } sender && line.Str("msg") is { Length: > 0 } msg)
                            Add(Map((0L, (long)RecordKind.NetMessage), (2L, (long)sender), (3L, msg), (4L, Array.Empty<byte>())), line);
                        break;
                    case "decision":
                        if (line.Int("decision_id") is { } did) _decisions[did] = line;
                        break;
                    case "outcome":
                        Outcome(line);
                        break;
                    case "acquire":
                        if (Owner(line) is { } taker && line.Int("decision_id") is { } cd && _decisions.TryGetValue(cd, out var dec)
                            && dec.Str("decision_type") == "card_reward" && line.Str("id") is { Length: > 0 } card)
                            _cardTaken[taker] = CodexJournal.Prefixed("CARD.", card);
                        break;
                    case "resolve":
                        Resolve(line);
                        break;
                    case "buy":
                        Buy(line);
                        break;
                    case "rest":
                        Rest(line);
                        break;
                }
            }

            var result = Result();
            var integrity = Map((1L, (long)_sessions), (4L, true), (8L, result == TapeResult.InProgress && _lastRoomAnchor >= 0 ? _lastRoomAnchor : null));
            var header = new TapeHeader(new CborMap(Map(
                (1L, _journal.Seed),
                (2L, _journal.GameVersion),
                (3L, _journal.Mods.Select(m => (object?)new List<object?> { m.Id, m.Version }).ToList()),
                (5L, Map((1L, _journal.Characters.Select(c => (object?)c).ToList()), (2L, (long)_journal.Ascension),
                    (4L, _journal.Modifiers.Select(m => (object?)m).ToList()), (6L, (long)_journal.PlayerCount))),
                (6L, new List<object?> { TapeProducers.CodexJournalName, _journal.Header.Str("mod_version") ?? "" }),
                (7L, Map((1L, (long)result), (2L, (long?)_journal.Lines.LastOrDefault(l => l.Int("floor") != null)?.Int("floor")))),
                (9L, integrity),
                (101L, _journal.GitCommit ?? ""),
                (120L, UnlocksMap(_journal.Header.Array("players"))))));
            var records = new List<TapeRecord>(_maps.Count);
            for (int i = 0; i < _maps.Count; i++)
                records.Add(TapeRecord.Create(i, -1, new CborMap(_maps[i]), header.Producer));
            return new SpgnTape(header, records, _netIds, _local, _journal, _lines);
        }

        /// <summary>
        /// The run's result. A run left without a later resume is a save and quit (in progress) unless it was abandoned
        /// (the game kills every player, <c>cause: "run_abandoned"</c>) or won.
        /// </summary>
        private TapeResult Result()
        {
            var end = _journal.Lines.LastOrDefault(l => l.Type == "end");
            if (end == null) return TapeResult.InProgress;
            if (end.Bool("victory") || _journal.Result == "victory") return TapeResult.Victory;
            if (end.Str("terminal_reason") == "death") return TapeResult.Defeat;
            int at = _journal.Lines.ToList().IndexOf(end);
            bool abandoned = _journal.Lines.Take(at).Reverse().TakeWhile(l => l.Type != "resume" && l.Type != "room")
                .Any(l => l.Type == "death" && l.Str("cause") == "run_abandoned");
            return abandoned ? TapeResult.Abandoned : TapeResult.InProgress;
        }

        private Dictionary<object, object?> UnlocksMap(IEnumerable<JsonElement> players)
        {
            var map = new Dictionary<object, object?>();
            foreach (var p in players)
            {
                if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("player_slot", out var s) || !s.TryGetInt32(out int slot)
                    || slot < 0 || slot >= _netIds.Length || !p.TryGetProperty("unlock_state", out var u) || u.ValueKind != JsonValueKind.Object
                    || !u.TryGetProperty("unlocked_epochs", out var epochs) || epochs.ValueKind != JsonValueKind.Array) continue;
                static List<object?> Strings(JsonElement list) => list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => (object?)e.GetString()).ToList();
                var entry = Map((1L, Strings(epochs)));
                if (u.TryGetProperty("encounters_seen", out var seen) && seen.ValueKind == JsonValueKind.Array) entry[2L] = Strings(seen);
                if (u.TryGetProperty("number_of_runs", out var runs) && runs.TryGetInt64(out long n)) entry[3L] = n;
                map[(long)_netIds[slot]] = entry;
            }
            return map;
        }

        private static string RoomClass(string? roomType) => roomType switch
        {
            "monster" or "elite" or "boss" => "CombatRoom",
            "event" => "EventRoom",
            "shop" => "MerchantRoom",
            "restsite" => "RestSiteRoom",
            "treasure" => "TreasureRoom",
            "map" => "MapRoom",
            _ => roomType ?? "",
        };

        private void Room(CodexLine line)
        {
            _anchor++;
            _lastRoomAnchor = _anchor;
            string room = RoomClass(line.Str("room_type"));
            _room = room;
            _roomFloor = line.Int("floor");
            string? ev = room == "EventRoom" && line.Str("id") is { Length: > 0 } id ? CodexJournal.Prefixed("EVENT.", id) : null;
            Boundary(BoundaryType.RoomEnter, line, (7L, room), (10L, ev));
            // The tape writes an act entry after the act's first room entry (RunManager.ActEntered).
            if (line.Int("act") is { } act && act != _enteredAct)
            {
                _enteredAct = act;
                Boundary(BoundaryType.ActEnter, line, (7L, room));
            }
        }

        private int? _enteredAct;
        private readonly HashSet<string> _turns = new();

        /// <summary>
        /// The tape writes one turn start per side's turn (CombatManager.TurnStarted); the journal writes a player-side
        /// <c>turn</c> row for every player and one for the enemies.
        /// </summary>
        private void Turn(CodexLine line)
        {
            string key = $"{_sessions}/{line.Str("combat_id")}/{line.Str("attempt_id")}/{line.Str("round")}/{line.Str("side")}";
            if (_turns.Add(key)) Boundary(BoundaryType.TurnStart, line, (7L, "CombatRoom"));
        }

        private void Action(CodexLine line)
        {
            if (line.Str("recordable") == "false" || line.Str("net_action") is not { Length: > 0 } type || Owner(line) is not { } owner) return;
            if (line.Long("action_id") is { } id) _actionOwners[id] = owner;
            Add(Map((0L, (long)RecordKind.Action), (3L, (long)owner), (4L, Array.Empty<byte>()), (5L, type), (6L, line.Long("action_id"))), line);
        }

        private void Outcome(CodexLine line)
        {
            if (Owner(line) is not { } owner) return;
            string type = line.Str("decision_type") ?? "";
            string outcome = line.Str("outcome") ?? "";
            if (type == "event" && outcome == "chosen" && owner == _local)
            {
                // A teammate's event options are their messages; the recording player's own are on the journal only as outcomes.
                var dec = line.Int("decision_id") is { } d && _decisions.TryGetValue(d, out var found) ? found : null;
                string? ev = dec?.Str("event_id");
                int? page = dec?.Int("page_index");
                int at = Add(Map((0L, (long)RecordKind.Aux), (2L, AuxRecord.EventOption), (3L, (long)owner),
                    (4L, ev != null ? CodexJournal.Prefixed("EVENT.", ev) : null), (5L, (long?)line.Int("option_index")), (6L, line.Str("option_id"))));
                // A shared event's outcome is written when the event resolves, after the teammates' votes and, on a
                // joiner's journal, the host's decision; the vote itself was cast before that decision (the tape writes
                // it then). The replaying game is the host and decides only once every vote is in, so the vote moves in
                // front of the shared-event messages of the same page just before it.
                int to = at;
                while (page != null && to > 0 && _lines.TryGetValue(to - 1, out var previous) && previous.Type == "peer_msg"
                       && previous.Str("msg") is "VotedForSharedEventOptionMessage" or "SharedEventOptionChosenMessage" && previous.Int("page_index") == page)
                    to--;
                MoveLast(to);
            }
            else if (type == "card_reward" && outcome == "skip")
            {
                int at = Add(Map((0L, (long)RecordKind.RewardClaim), (2L, 0L), (3L, (long)RewardType.Card), (6L, true), (9L, (long)owner)));
                // A reward left unclaimed is skipped when the room is left; the journal writes that after the room
                // exit, the tape before it (743C77T9VBXN joiner, floor 8).
                if (at > 0 && _maps[at - 1].TryGetValue(0L, out var k) && k is long kind && kind == (long)RecordKind.Boundary
                    && _maps[at - 1].TryGetValue(2L, out var b) && b is long bt && bt == (long)BoundaryType.RoomExit)
                    MoveLast(at - 1);
            }
        }

        private void Resolve(CodexLine line)
        {
            if (Owner(line) is not { } owner) return;
            (RewardType type, string? prefix) = line.Str("reward_kind") switch
            {
                "GoldReward" => (RewardType.Gold, null),
                "PotionReward" => (RewardType.Potion, "POTION."),
                "RelicReward" => (RewardType.Relic, "RELIC."),
                "SpecialCardReward" => (RewardType.SpecialCard, "CARD."),
                "CardReward" => (RewardType.Card, "CARD."),
                "CardRemovalReward" or "RemoveCardReward" => (RewardType.RemoveCard, null),
                _ => (RewardType.None, null),
            };
            if (type == RewardType.None) return;
            string? model = type == RewardType.Card ? (_cardTaken.Remove(owner, out var taken) ? taken : null)
                : prefix != null && line.Str("id") is { Length: > 0 } id ? CodexJournal.Prefixed(prefix, id) : null;
            Add(Map((0L, (long)RecordKind.RewardClaim), (2L, 0L), (3L, (long)type), (4L, model), (7L, (long?)line.Int("gold")), (9L, (long)owner)));
        }

        private void Buy(CodexLine line)
        {
            if (Owner(line) is not { } owner) return;
            string? kind = line.Str("kind");
            if (kind == "blitz")
            {
                Add(Map((0L, (long)RecordKind.Aux), (2L, AuxRecord.ShopPurchase), (3L, (long)owner), (4L, line.Str("entry_class"))));
                return;
            }
            bool parasol = line.Long("purchase_id") is { } start && _buyStarts.TryGetValue(start, out var bs) && bs.Bool("ignore_cost");
            ShopEntryKind entryKind = kind switch
            {
                "relic" => ShopEntryKind.Relic,
                "potion" => ShopEntryKind.Potion,
                "removal_service" => ShopEntryKind.CardRemoval,
                // The journal does not tell a colorless card from a character card; the entry ID finds it (ShopBuyRecord.EntryId).
                _ => ShopEntryKind.CharacterCard,
            };
            string? prefix = kind switch { "card" => "CARD.", "relic" => "RELIC.", "potion" => "POTION.", _ => null };
            string? model = prefix != null && line.Str("id") is { Length: > 0 } id ? CodexJournal.Prefixed(prefix, id) : null;
            Add(Map((0L, (long)RecordKind.ShopBuy), (2L, (long)entryKind), (3L, (long)(line.Int("slot") ?? (entryKind == ShopEntryKind.CardRemoval ? 0 : -1))),
                (4L, model), (5L, parasol ? 0L : (long?)line.Int("cost_current")), (8L, (long)owner), (9L, line.Long("entry_id"))));
        }

        private void Rest(CodexLine line)
        {
            // An event's rest (Dense Vegetation's Rest) writes rest rows marked mimicked: not a rest site option.
            if (line.Bool("mimicked") || Owner(line) is not { } owner || line.Str("option") is not { Length: > 0 } option) return;
            string id = option.ToUpperInvariant();
            Add(Map((0L, (long)RecordKind.Aux), (2L, AuxRecord.RestOption), (3L, (long)owner), (4L, id)));
            Add(Map((0L, (long)RecordKind.RestOption), (2L, id), (5L, (long)owner)));
        }
    }
}
