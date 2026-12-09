//! `plan.rs` against the engine, on a fresh run (no tape rows): a fight planned card by card.

use cairn_sim::driver::TapeDriver;

fn driver(name: &str) -> TapeDriver {
    let header = r#"{"t":"tape_header","file":"plan.spgn","seed":"PLANTEST","build":"v0.114.0","characters":["CHARACTER.IRONCLAD"],"ascension":0,"game_mode":1,"modifiers":[],"player_count":1}"#;
    let path = std::env::temp_dir().join(format!("cairn-plan-{}-{name}.jsonl", std::process::id()));
    std::fs::write(&path, format!("{header}\n")).expect("write tape");
    let tape = cairn_sim::tape::load(&path).expect("load");
    std::fs::remove_file(&path).ok();
    TapeDriver::new(tape, false, 0, None).expect("new")
}

fn fight(d: &mut TapeDriver) {
    for _ in 0..20 {
        if d.phase() == "combat" {
            return;
        }
        let first = d.actions()[0].clone();
        d.rm_take_action(&first).expect("action");
    }
    panic!("no fight reached");
}

fn lines(v: &[&str]) -> Vec<String> {
    v.iter().map(|s| (*s).to_string()).collect()
}

#[test]
fn a_fight_is_planned_to_its_end_in_draft_lines() {
    let d = &mut driver("fight");
    fight(d);
    let out = cairn_sim::plan::plan(d, &lines(&["@fight"]), 0).expect("plan");
    assert_ne!(d.phase(), "combat", "the fight is over: {out:#?}");
    assert_eq!(out[0], "@turnstart", "{out:#?}");
    assert!(out[1].starts_with("# engine: turn 1 "), "{out:#?}");
    assert!(out.iter().any(|l| l == "@turnstart 2"), "{out:#?}");
    let plays: Vec<&String> = out.iter().filter(|l| l.starts_with("@play ")).collect();
    assert!(!plays.is_empty(), "{out:#?}");
    for p in plays {
        // @play NUMBER CARD [TARGET]
        let w: Vec<&str> = p.split(' ').collect();
        assert!((3..=4).contains(&w.len()), "{p}");
        assert!(
            w[1].parse::<u32>().is_ok()
                && w[2]
                    .chars()
                    .all(|c| c.is_ascii_uppercase() || c == '_' || c.is_ascii_digit()),
            "{p}"
        );
    }
    assert!(out.iter().any(|l| l == "@end 1"), "{out:#?}");
    assert_eq!(
        out.last().map(String::as_str),
        Some("@combatend"),
        "{out:#?}"
    );
}

#[test]
fn the_same_tape_and_script_plan_the_same() {
    let a = {
        let d = &mut driver("same-a");
        fight(d);
        cairn_sim::plan::plan(d, &lines(&["@turn"]), 7).expect("plan")
    };
    let b = {
        let d = &mut driver("same-b");
        fight(d);
        cairn_sim::plan::plan(d, &lines(&["@turn"]), 7).expect("plan")
    };
    assert_eq!(a, b);
}

#[test]
fn console_lines_and_end_turn_pass_through() {
    let d = &mut driver("console");
    fight(d);
    let out = cairn_sim::plan::plan(
        d,
        &lines(&["# a comment", "godmode", "@end", "godmode", "@turn"]),
        0,
    )
    .expect("plan");
    // A turn start before the fight's first input, two after the end of turn (the enemies', the player's).
    assert_eq!(
        out[..6],
        lines(&[
            "# a comment",
            "@turnstart",
            "godmode",
            "@end 1",
            "@turnstart 2",
            "godmode"
        ])
    );
    assert!(!d.godmode);
}

#[test]
fn map_inputs_and_unmodelled_commands_are_refused() {
    let d = &mut driver("refused");
    fight(d);
    assert!(cairn_sim::plan::plan(d, &lines(&["@move 1 1"]), 0).is_err());
    let d = &mut driver("refused-2");
    fight(d);
    assert!(cairn_sim::plan::plan(d, &lines(&["act 2"]), 0).is_err());
    let d = &mut driver("refused-3");
    assert!(
        cairn_sim::plan::plan(d, &lines(&["@turn"]), 0).is_err(),
        "no fight to plan"
    );
}

#[test]
fn offers_lists_the_engines_actions_and_at_a_map_choice_the_map() {
    let d = &mut driver("offers");
    let out = cairn_sim::plan::plan(d, &lines(&["@offers"]), 0).expect("plan");
    assert!(
        out[0].starts_with(&format!("# engine: phase {}; ", d.phase())),
        "{out:#?}"
    );
    let offered: Vec<&String> = out
        .iter()
        .filter(|l| l.starts_with("# engine: offer "))
        .collect();
    assert_eq!(offered.len(), d.actions().len(), "{out:#?}");
    // Plays nothing: the run is where it was.
    let before = d.actions();
    cairn_sim::plan::plan(d, &lines(&["@offers"]), 0).expect("plan");
    assert_eq!(d.actions(), before);
    for _ in 0..20 {
        if d.phase() == "map_choice" {
            break;
        }
        let first = d.actions()[0].clone();
        d.rm_take_action(&first).expect("action");
    }
    assert_eq!(d.phase(), "map_choice");
    let out = cairn_sim::plan::plan(d, &lines(&["@offers"]), 0).expect("plan");
    assert!(
        out.iter().any(|l| l.starts_with("# engine: map [")),
        "{out:#?}"
    );
}
