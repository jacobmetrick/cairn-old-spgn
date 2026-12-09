//! `cairn-sim plan`: play a fight card by card for a drafted tape (sts2-envs `docs/SYNTHETIC-TAPES.md`).
//!
//! A synthetic tape is drafted as lines (console commands and `@` inputs, sts2-envs `tools/spgn-splice`) and
//! replayed in the game, which writes the real tape. A card play names a card by the game's combat card number and
//! a target by creature id, which exist only in the replayed state, so the draft can't hold them until something
//! knows the hand. `plan` replays a tape (a draft's prefix, or the game's re-record of it) through the engine, then
//! reads a script of lines to come and writes them back with every planned turn spelled out:
//!
//! - a console line: applied to the engine ([`crate::console::apply`]) and passed on;
//! - `@turn`: the engine's policy plays this turn's cards and ends it;
//! - `@fight`: `@turn` until the fight is over;
//! - `@end`: end the turn without playing;
//! - `@offers`: `# engine:` lines with what the engine offers at this point (Neow's options, a reward screen, a card
//!   reward, a shop's stock): its available actions, for planning a draft's picks outside fights;
//! - `#` comments and blank lines: passed on.
//!
//! Out come `@play NUMBER CARD [TARGET]` (the card's combat number, its model entry, the target's creature id),
//! `@turnstart [N]` and `@combatend` (checkpoints Playback waits for: a TurnStart before a fight's first input, two
//! after an end of turn, the enemies' and the player's; a CombatEnd where the engine ends the fight), and
//! `@end TURN` lines, with `# engine:` comments of the state each turn starts from. The engine is not the judge:
//! the game's replay of the draft is, and where the engine was wrong the replay diverges.

use serde_json::Value;

use crate::driver::{describe, err, Stop, TapeDriver, R};
use crate::py::{as_int, get, items, py_str};

/// The policy's seed for one decision: fixed per tape position, so a plan is a pure function of the tape and
/// script.
fn decision_seed(base: u64, n: u64) -> u64 {
    base ^ n.wrapping_mul(0x9E37_79B9_7F4A_7C15)
}

/// Plan the script after the tape's end. Returns the expanded lines.
///
/// # Errors
/// The tape doesn't replay to its end in the engine, a console line isn't modelled, or a turn can't be planned.
pub fn plan(d: &mut TapeDriver, script: &[String], seed: u64) -> Result<Vec<String>, String> {
    let res = d.run();
    if res.status != "end" {
        let why: Vec<String> = res.divergences.iter().map(ToString::to_string).collect();
        return Err(format!(
            "the tape does not replay to its end in the engine ({}): {}",
            res.status,
            why.join("; ")
        ));
    }
    let mut out = Vec::new();
    let mut n = 0u64;
    // The fight whose first turn start is already on the tape or in `out` (by its opening draw order).
    let mut announced = tape_turn_started(d).then(|| opening_order(d));
    for raw in script {
        let line = raw.trim();
        if line.is_empty() || line.starts_with('#') {
            out.push(raw.clone());
            continue;
        }
        // Playback waits at a TurnStart boundary until the game has started that turn; without one before a fight's
        // first input it would play into a turn still being dealt.
        if in_fight(d) && announced.as_ref() != Some(&opening_order(d)) {
            out.push("@turnstart".into());
            announced = Some(opening_order(d));
        }
        let mut words = line.split_whitespace().map(String::from);
        let head = words.next().unwrap_or_default();
        let args: Vec<String> = words.collect();
        let fighting = in_fight(d);
        let r = match head.as_str() {
            "@turn" => turn(d, seed, &mut n, &mut out),
            "@fight" => fight(d, seed, &mut n, &mut out),
            "@end" => end_turn(d, &mut out),
            "@offers" => {
                offers(d, &mut out);
                Ok(())
            }
            h if h.starts_with('@') => {
                return Err(format!(
                    "\"{line}\": plan takes @turn, @fight, @end, @offers and console lines; put other inputs in the draft before it"
                ))
            }
            _ => {
                out.push(line.to_string());
                match crate::console::apply(d, &head, &args) {
                    Ok(None) => Ok(()),
                    Ok(Some(why)) => return Err(format!("\"{line}\": not modelled: {why}")),
                    Err(e) => Err(e),
                }
            }
        };
        if let Err(e) = r {
            return Err(format!(
                "{}\n(planned until then:)\n{}",
                stop_text(&e, line),
                out.join("\n")
            ));
        }
        // The engine says the fight is over: a CombatEnd checkpoint, so the replay waits for the game to end it too
        // (and diverges if the game's fight goes on).
        if fighting && !in_fight(d) {
            out.push("@combatend".into());
        }
    }
    Ok(out)
}

fn stop_text(e: &Stop, line: &str) -> String {
    match e {
        Stop::Div(d) => format!("\"{line}\": {}", describe(d)),
        Stop::Error(name, msg) => format!("\"{line}\": {name}: {msg}"),
        Stop::Captured => format!("\"{line}\": stopped"),
    }
}

fn in_fight(d: &TapeDriver) -> bool {
    d.phase() == "combat" && d.rm.combat.as_ref().is_some_and(|c| !c.is_over)
}

/// The live fight's opening draw order: what tells one fight from the next.
fn opening_order(d: &TapeDriver) -> Vec<i64> {
    d.rm.combat
        .as_ref()
        .and_then(|c| c.combat_log.opening_draw_order.as_deref())
        .map(|o| o.iter().map(|u| i64::from(u.get())).collect())
        .unwrap_or_default()
}

/// The tape already holds a turn start of its last fight: a TurnStart boundary after whatever entered that fight's
/// room (its CombatStart or RoomEnter boundary, or, in a draft, which has neither, the map move or console command).
fn tape_turn_started(d: &TapeDriver) -> bool {
    for r in d.j.rows.iter().rev() {
        match get(r, "t").as_str() {
            Some("Boundary_TurnStart") => return true,
            Some(
                "Boundary_CombatStart" | "Boundary_RoomEnter" | "Action_NetMoveToMapCoordAction",
            ) => return false,
            Some("ConsoleCommand")
                if matches!(
                    get(get(r, "fields"), "Command").as_str(),
                    Some("fight" | "room" | "event" | "ancient" | "act")
                ) =>
            {
                return false
            }
            _ => {}
        }
    }
    false
}

/// Number the fight's cards if this fight has not been numbered (a draft's fight has no combat-start row).
fn ensure_numbered(d: &mut TapeDriver) -> R {
    let order = opening_order(d);
    if order != d.numbered_order {
        d.number_opening_cards()?;
    }
    d.number_new_cards()
}

/// `# engine:` line: the turn, energy, HP and hand (card numbers), and the enemies (creature id, HP, intent).
fn describe_turn(d: &TapeDriver) -> R<String> {
    let st = d.combat()?;
    let (by_sid, _) = d.card_numbers()?;
    let c = d.rm.combat.as_ref().expect("in a fight");
    let hand: Vec<String> = d
        .hand()?
        .iter()
        .zip(c.player.hand.iter())
        .map(|(k, u)| {
            let sid = i64::from(u.get());
            format!(
                "{}{}#{}",
                k.0,
                if k.1 > 0 { "+" } else { "" },
                by_sid.get(&sid).map_or("?".into(), ToString::to_string)
            )
        })
        .collect();
    let player = get(&st, "player");
    let enemies: Vec<String> = d
        .enemies()?
        .iter()
        .enumerate()
        .map(|(i, e)| {
            format!(
                "{}@{} {}hp{}",
                py_str(get(e, "id")),
                target_id(d, i).map_or("?".into(), |t| t.to_string()),
                py_str(get(e, "hp")),
                if get(e, "is_alive").as_bool() == Some(false) {
                    " dead"
                } else {
                    ""
                }
            )
        })
        .collect();
    Ok(format!(
        "# engine: turn {} energy {} hp {} block {}; hand {}; enemies {}",
        c.round,
        py_str(get(player, "energy")),
        py_str(get(player, "hp")),
        py_str(get(player, "block")),
        hand.join(" "),
        enemies.join(", ")
    ))
}

/// The game's creature id of the engine's enemy slot: the engine's creature uids are the game's ids one up
/// (the inverse of the driver's `enemy_index`).
fn target_id(d: &TapeDriver, slot: usize) -> Option<i64> {
    let sd = sts2_wire::emit::combat_state_to_value(d.rm.combat.as_ref()?).ok()?;
    let enc = items(get(&sd, "encounter"));
    as_int(get(enc.get(slot)?, "uid")).map(|u| u - 1)
}

/// `@offers`: the phase, HP and gold, then one `# engine: offer` line per available action (Neow's options, a reward
/// screen's rewards, a card reward's cards, a shop's stock with prices; at a map choice, the act's map), so a draft's
/// picks can be planned from them.
fn offers(d: &TapeDriver, out: &mut Vec<String>) {
    use sts2_wire::emit::run_manager as emit_rm;
    out.push(format!(
        "# engine: phase {}; room {}; gold {}; deck {}; relics {}; potions {}",
        d.phase(),
        emit_rm::current_room(&d.rm),
        emit_rm::gold(&d.rm),
        emit_rm::master_deck(&d.rm).join(" "),
        emit_rm::relics(&d.rm).join(" "),
        emit_rm::potions(&d.rm).join(" ")
    ));
    if let Some((a, b, c)) = emit_rm::neow_offers(&d.rm) {
        out.push(format!("# engine: neow {a} | {b} | {c}"));
    }
    for (name, v) in [
        ("rewards", emit_rm::reward_screen(&d.rm)),
        ("card reward", emit_rm::card_reward_options(&d.rm)),
        ("shop", emit_rm::shop_inventory(&d.rm)),
    ] {
        if !v.is_null() && v != Value::Array(Vec::new()) {
            out.push(format!("# engine: {name} {v}"));
        }
    }
    if d.phase() == "map_choice" {
        out.push(format!("# engine: map {}", emit_rm::act_map(&d.rm)));
    }
    for a in d.actions() {
        out.push(format!("# engine: offer {a}"));
    }
}

/// End the turn: `@end TURN` (the game's turn number is the fight's round).
fn end_turn(d: &mut TapeDriver, out: &mut Vec<String>) -> R {
    if !in_fight(d) {
        return err(
            "RuntimeError",
            format!("no fight to end a turn in (phase {})", d.phase()),
        );
    }
    let round = d.rm.combat.as_ref().map_or(0, |c| c.round);
    d.take(serde_json::json!({"action": "end_turn"}))?;
    out.push(format!("@end {round}"));
    if in_fight(d) {
        // The enemies' turn starts, then the player's next one.
        out.push("@turnstart 2".into());
    }
    Ok(())
}

/// The policy plays this turn's cards, then ends it (or the fight ends first).
fn turn(d: &mut TapeDriver, seed: u64, n: &mut u64, out: &mut Vec<String>) -> R {
    if !in_fight(d) {
        return err(
            "RuntimeError",
            format!("no fight to plan a turn in (phase {})", d.phase()),
        );
    }
    ensure_numbered(d)?;
    out.push(describe_turn(d)?);
    let round = d.rm.combat.as_ref().map_or(0, |c| c.round);
    loop {
        if !in_fight(d) {
            out.push(format!("# engine: the fight is over (phase {})", d.phase()));
            return Ok(());
        }
        if d.rm.combat.as_ref().map_or(0, |c| c.round) != round {
            // The turn ended without an end-turn (a card that ends it).
            return Ok(());
        }
        ensure_numbered(d)?;
        let state = d.rm.combat.as_ref().expect("in a fight");
        // Card plays and end turn only, and no play that opens a choice (a draft has no line for its answer):
        // each play is tried on a copy of the run first.
        let legal: Vec<sts2_core::Action> = sts2_core::legal_actions(state)
            .into_iter()
            .filter(|a| match a {
                sts2_core::Action::EndTurn => true,
                sts2_core::Action::PlayCard { hand_index, target } => {
                    let mut probe = d.rm.clone();
                    let _ = probe.take_action(sts2_core::run_manager::RunAction::PlayCard {
                        hand_idx: usize::from(*hand_index),
                        target: target.map(u32::from),
                    });
                    probe
                        .combat
                        .as_ref()
                        .is_none_or(|c| sts2_wire::emit::pending_choice(c).is_none())
                }
                _ => false,
            })
            .collect();
        if legal.is_empty() {
            let shown: Vec<Value> = d.actions().into_iter().take(8).collect();
            return err(
                "RuntimeError",
                format!(
                    "the engine offers no card play or end turn (a choice is open?): {}",
                    Value::from(shown)
                ),
            );
        }
        *n += 1;
        let pick = sts2_mcts::expert::teammate_policy(state, &legal, decision_seed(seed, *n));
        match legal[pick] {
            sts2_core::Action::EndTurn => return end_turn(d, out),
            sts2_core::Action::PlayCard { hand_index, target } => {
                let hi = usize::from(hand_index);
                let (by_sid, _) = d.card_numbers()?;
                let sid = i64::from(state.player.hand[hi].get());
                let Some(number) = by_sid.get(&sid).copied() else {
                    return err(
                        "RuntimeError",
                        format!("hand card {hi} has no combat number"),
                    );
                };
                let card = d.hand()?[hi].0.clone();
                let tid = match target {
                    Some(t) => match target_id(d, usize::from(t)) {
                        Some(id) => format!(" {id}"),
                        None => {
                            return err(
                                "RuntimeError",
                                format!("enemy slot {t} has no creature id"),
                            )
                        }
                    },
                    None => String::new(),
                };
                d.take(serde_json::json!({
                    "action": "play_card", "hand_idx": hi, "target_index": target.map(usize::from),
                }))?;
                out.push(format!("@play {number} {card}{tid}"));
            }
            _ => unreachable!("filtered to plays and end turn"),
        }
    }
}

/// `@turn` until the fight is over (at most 60 turns).
fn fight(d: &mut TapeDriver, seed: u64, n: &mut u64, out: &mut Vec<String>) -> R {
    for _ in 0..60 {
        if !in_fight(d) {
            out.push(format!("# engine: fight over, phase {}", d.phase()));
            return Ok(());
        }
        turn(d, seed, n, out)?;
    }
    err("RuntimeError", "the fight lasted more than 60 turns")
}
