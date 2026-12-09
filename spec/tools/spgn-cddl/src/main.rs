// SPDX-License-Identifier: MIT
//! Validates many CBOR items against named rules of one CDDL file, for tools/check-schemas.py.
//!
//!   spgn-cddl SCHEMA.cddl JOBS
//!
//! JOBS is one CBOR array of [rule, item] pairs, `item` a byte string holding one encoded CBOR item. Prints one line
//! per pair, in order: `OK` or `ERR <message>`. Exit code 2 if the schema does not parse or a rule is unknown.

use std::{env, fs, process};

use cddl_cat::context::BasicContext;
use cddl_cat::flatten::flatten_from_str;
use ciborium::value::Value;

fn main() {
    let args: Vec<String> = env::args().collect();
    if args.len() != 3 {
        fail("usage: spgn-cddl SCHEMA.cddl JOBS");
    }
    let schema = fs::read_to_string(&args[1]).unwrap_or_else(|e| fail(&format!("{}: {e}", args[1])));
    let rules = flatten_from_str(&schema).unwrap_or_else(|e| fail(&format!("{}: {e}", args[1])));
    let ctx = BasicContext::new(rules);
    let jobs = fs::read(&args[2]).unwrap_or_else(|e| fail(&format!("{}: {e}", args[2])));
    let jobs: Value = ciborium::de::from_reader(&jobs[..]).unwrap_or_else(|e| fail(&format!("jobs: {e}")));
    let Value::Array(jobs) = jobs else { fail("jobs: not an array") };
    let mut out = String::new();
    for job in jobs {
        let (rule, item) = match job {
            Value::Array(v) => match (v.first(), v.get(1)) {
                (Some(Value::Text(r)), Some(Value::Bytes(b))) => (r.clone(), b.clone()),
                _ => fail("jobs: an entry is not [rule, bytes]"),
            },
            _ => fail("jobs: an entry is not [rule, bytes]"),
        };
        let def = ctx.rules.get(&rule).unwrap_or_else(|| fail(&format!("no rule {rule} in {}", args[1])));
        let result = match ciborium::de::from_reader::<Value, _>(&item[..]) {
            Ok(value) => cddl_cat::validate_cbor(def, &value, &ctx).map_err(|e| e.to_string()),
            Err(e) => Err(format!("not well-formed CBOR: {e}")),
        };
        match result {
            Ok(()) => out.push_str("OK\n"),
            Err(e) => out.push_str(&format!("ERR {}\n", e.replace('\n', " "))),
        }
    }
    print!("{out}");
}

fn fail(msg: &str) -> ! {
    eprintln!("spgn-cddl: {msg}");
    process::exit(2);
}
