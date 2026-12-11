# Where Back still loads the room

Back (the replay panel's step back) takes the fastest way to the previous decision that it can. In order
(`StepBack.RequestAsync`):

1. **A fight copy.** Inside the current fight, the in-memory copy taken before the target's action is written back
   (`FightCopies.RestoreAsync`). It takes milliseconds and is exact.
2. **A room copy.** Outside a fight, in the current room, the copy taken before the target decision is written back
   (`FightCopies.RestoreInRoomAsync`). This works on a won fight's reward screen, in a rest site, a shop (the Fake
   Merchant's rug included), an event (ancients such as Neow included) and on a rewards screen an option offered
   (UNDO-VIA-SIMULATOR.md §8.18, §8.21, §8.28).
3. **An event's copy over its fight.** From an event's fight to the event's decisions before it, the fight is ended and
   the event's copy is written back (§8.33).
4. **The fight's first copy, then the game.** Inside a fight with no copy of the target, the fight's earliest copy is
   written back and the game replays the actions up to the target, fast (§8.24). This takes 1.3–3.6 s.
5. **A room load.** Everything else. The replay stops, loads a save of the target's room in place, and fast-forwards
   to the target. The save is the game's own save from this session (the room's entry, or a fight's end) or one the
   engine makes. In a fight, the engine's state for the target is written at the fight's first action (§8.11), when
   engine states are on; by default they are off, and the fight is replayed from its start in the game. The screen is
   covered meanwhile. Since 0.9.116 the load skips the game's asset preloads and the fast-forward runs with a check's
   switches (§8.37). Medians headless on v0.114.0 (each load logs its phases: `room load timings`):
   - a room load that lands without a fight to replay (back-cases): 0.45 s (0.70 s before 0.9.116);
   - a Back from a fight's reward screen into the fight, replayed from the room's start (stepback-rooms with engine
     states off): 1.08 s, at most 3.4 s (1.57 s, at most 4.1 s before). Of a median load, about 0.28 s is the save's
     load (`NGame.LoadRun`), 0.6 s the fast-forward, and 0.2 s picking the save and reading the tape again.

This page lists the cases that reach step 5, and why. It was compiled from the code on 2026-12-09 (Playback 0.9.111)
and from the Back logs of the sweeps. Each row says whether it is **seen** in a log or **from the code** only.

## Across rooms

| Case | Why there's no copy | Example | Source |
|---|---|---|---|
| The target is in an earlier room | Copies are kept for the current room only. Each room entry drops them (`FightCopies.OnRoomEntered`), because keeping every copy of a run costs over a gigabyte (§8.2). The one exception: an event's copies are kept over the fight that event starts (§8.33). | ER0ZY92QYFGU: from the Wuppy event (#55) to #51 in the room before. LHDBKP9JATAT `into-rewards`: from #179 to the previous fight's rewards (#172), which is a room load landing on the reward screen (later Backs there are from copies). **Seen** | §8.2, §8.21 |
| Between acts | The decisions at an act change (the vote to go on to the next act, the new act's first map vote) are in no room the copies know. | 0VSKKWZQY9D2: #1256 (act 2's first map vote) and #1247 (the vote to move on). **Seen** (`act-boundary` case) | `RoomScreens.Kind` |
| Earlier than the last room load | A room load starts a new replay, which drops every copy. A chain of Backs that goes on past where a load landed loads again, unless the target is in the same fight (step 4). | LHDBKP9JATAT floors 12 and 14, chains from the reward screen. **Seen** | §8.18, §8.24 |

## Inside a fight

| Case | Why there's no copy | Example | Source |
|---|---|---|---|
| From a won fight's reward screen into the fight | The fight's turn loop has ended. Its end hooks have run, its history is cleared, and the combat screen is gone. A copy from before the last action can't make the fight run again. After the one room load, every further Back inside the fight is from copies again. | §8.18's chains from the reward screen (`--cairn-measure-stepback-from-rewards`): one room load per room, 1.8–6.6 s. **Seen** | §8.18 |
| From an event fight's rewards screen | The rewards screen is over the fight, and step 3 needs the fight with nothing over it. | **From the code** (`CanRestoreOverEventFight`) | §8.33 |
| Paused at a choice inside an action (a card picked from the hand, a discard pick) | The action is suspended waiting for the pick. Writing a copy back under it left that action waiting, and the turn never ended (LHDBKP9JATAT #910). | `card-choice` case (LHDBKP9JATAT #152 → #151). **Seen** | §8.24 |
| The target is before the fight's earliest copy | At most 80 copies are kept (`FightCopies.Max`), and the oldest fight copy goes first, so the first decisions of a fight longer than that have none. A fight entered by a room load mid-fight has copies only from where the load landed. Step 4 needs a copy before the target. | **From the code** | `FightCopies.Trim`, §8.24 |

## Outside a fight

| Case | Why there's no copy | Example | Source |
|---|---|---|---|
| A room kind without copies | Copies are taken only in rest sites, shops, events and on a won fight's reward screen. A treasure room's relic pick, and any other room `RoomScreens.Kind` doesn't name, gets none. | **From the code** | `RoomScreens.Kind` |
| A decision inside an option's own screen | A mini-game holds the option's progress in its nodes, which a copy doesn't hold. Examples are Crystal Sphere's digs and any other custom event screen (`ICustomEventNode`) that isn't a merchant's rug. Leaving the room after such an option is covered: the screen is closed and the event's copy written back (§8.28). | 29NTCMDF6R1Q: Crystal Sphere's digs. **From the code** | §8.28 |
| A screen open over the room at the decision | A copy is taken only with nothing on the overlay stack. Offered rewards screens are the exception. This covers, for example, a mod's overlay screen still open, or a deck view. | **From the code** (`CaptureInRoomAsync`) | §8.21 |
| The room isn't idle at the decision | The previous decision's effects are still running after 5 s (a rest's animation, a purchase), or an event option's task is still pending without a choice or rewards screen of its own. | **From the code** | §8.21 |

## Not a room load, but untested

- **Co-op.** The copies and the Back paths above have not been tried on a co-op tape (sts2-envs `TESTING.md`: "co-op
  Back untested").
- **Checks without a Back.** A headless check takes no copies unless it measures or tests Backs (`FightCopies.On`).
  That is a cost saving for checks, not something a person watching a replay meets.

## What could be covered next

- **Into a fight from its reward screen.** This is the most common room load a person meets after the room change
  itself. It would mean restarting the game's private turn loop and making the combat screen again (§8.18 explains
  why it wasn't done).
- **A choice inside an action.** The action's own progress would have to be held, or the action restarted.
- **The previous room.** Keeping the copies of the room before the current one (one room back) would turn the most
  frequent room load into a write-back. The cost is memory: one room's copies, up to 80.
- **Treasure rooms.** These look like the simplest new room kind: one pick and a proceed.
