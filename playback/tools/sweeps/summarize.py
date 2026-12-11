"""Summarizes a combat-loader, step-back or Back sweep: one row per room (or case), totals, and a comparison with a
baseline. Reads the files a headless check wrote (check-*.txt and undo-measure-*.tsv, from sts2env.ps1's results\\game)
and writes rows.tsv and summary.txt into OUT. Exit code 1 when a row is worse than its baseline row.

  python summarize.py loader   OUT --check check-A.txt --measure undo-measure-A.tsv [--baseline baselines/loader.tsv]
  python summarize.py stepback OUT --check check-A.txt --measure undo-measure-A.tsv --pass in-fight [--check ... --pass rewards]
  python summarize.py back     OUT --check check-A.txt --case CASE_ID [--check ... --case ...] [--baseline ...]

Standard library only. Replaces the scratchpad scripts roomsum.py and loadsum.py of the combat-loader sessions
(docs/UNDO-VIA-SIMULATOR.md section 8).
"""
import argparse
import collections
import os
import re
import statistics
import sys

RESULTS = re.compile(r'^(clean|\d+-divergences|stuck|refused|taken-over|back-incomplete|attention-differs|attention-unchecked|missing|stalled)$')


def read_check(path):
    """The result lines of a Cairn Playback check file: dicts with result, steps, seconds, label, detail, start file."""
    out = []
    for line in open(path, encoding='utf-8-sig'):
        c = line.rstrip('\r\n').split('\t')
        if len(c) < 4 or not RESULTS.match(c[0]):
            continue
        label = c[3]
        m = re.search(r'^(\S+) from record #(\d+) \((\S+)\)$', label)
        out.append({
            'result': c[0], 'steps': c[1], 'seconds': c[2], 'label': label,
            'detail': c[4] if len(c) > 4 else '',
            'tape': (m.group(1) if m else label.split(' ')[0]),
            'start': int(m.group(2)) if m else None,
            'room': m.group(3).replace('.cairnstart.json', '') if m else label,
        })
    return out


def read_measure(paths):
    """undo-measure-*.tsv lines by kind: {kind: [columns]}; column 1 is the replay's label (TAPE@RECORD)."""
    by = collections.defaultdict(list)
    for p in paths:
        for line in open(p, encoding='utf-8-sig'):
            c = line.rstrip('\r\n').split('\t')
            if c and c[0]:
                by[c[0]].append(c)
    return by


def label_of(row):
    return f"{row['tape']}@{row['start']}" if row['start'] is not None else row['tape']


def divergence_record(detail):
    m = re.search(r'record #(\d+)', detail or '')
    return int(m.group(1)) if m else None


def short(text, n=160):
    text = (text or '').replace('\t', ' ')
    return text if len(text) <= n else text[:n - 3] + '...'


# ------------------------------------------------------------------ kinds

LOADER_COLS = ['room', 'tape', 'start', 'fight_first', 'jump_to', 'jump_equal', 'outcome', 'result', 'steps',
               'diverged_at', 'writes', 'load_ms', 'trials', 'trials_equal', 'detail']


def loader_rows(checks, measures):
    m = read_measure(measures)
    jumps = {c[1]: c for c in m['jump']}
    # Trials (the loader sweep's -Trials): a load at each of the fight's decisions from its first, compared with the
    # reference checksum there ('1' equal, '0' differs, 'err' threw).
    trials, trials_equal = collections.Counter(), collections.Counter()
    for c in m['trial']:
        trials[c[1]] += 1
        trials_equal[c[1]] += len(c) > 5 and c[5] == '1'
    writes = collections.Counter()
    for c in m['guard-end']:
        if len(c) > 4 and c[4].isdigit():
            writes[c[1]] += int(c[4])
    rows = []
    for check in checks:
        for r in read_check(check):
            if r['start'] is None:
                # A whole tape (Invoke-Sweep -WholeTape): one row per fight it loaded in.
                rows += fight_rows(r, m, writes)
                continue
            j = jumps.get(label_of(r))
            div = divergence_record(r['detail']) if r['result'] != 'clean' else None
            if j is None:
                outcome = 'no jump, ' + ('clean' if r['result'] == 'clean' else 'not clean')
            elif r['result'] == 'clean':
                outcome = 'jump, clean to room end' if j[4] == '1' else 'jump with checksum difference, yet clean'
            elif div is not None and div <= int(j[3]):
                outcome = 'diverged before the jump target'
            elif j[4] != '1':
                outcome = 'jump with checksum difference, diverged'
            else:
                outcome = 'jump equal, diverged later'
            rows.append({
                'room': r['room'], 'tape': r['tape'][:12], 'start': r['start'],
                'fight_first': j[2] if j else '', 'jump_to': j[3] if j else '', 'jump_equal': j[4] if j else '',
                'outcome': outcome, 'result': r['result'], 'steps': r['steps'], 'diverged_at': div or '',
                'writes': writes.get(label_of(r), 0), 'load_ms': j[5] if j else '',
                'trials': trials.get(label_of(r), ''), 'trials_equal': trials_equal.get(label_of(r), '') if label_of(r) in trials else '',
                'detail': short(r['detail']),
            })
    return rows


def fight_rows(r, m, writes):
    """The rows of a whole-tape replay (no start file), one per fight with a jump or trials: the measurement lines with
    the replay's label, grouped by the fight's first decision (column 2 of jump and trial lines). The room is
    TAPE@FIRST. A fight is clean if the replay is clean or first differs at or after the next fight's first decision;
    the fight it differs in gets the replay's result, and the fights after it 'after-divergence'."""
    label = label_of(r)
    jumps = {c[2]: c for c in m['jump'] if c[1] == label}
    trials, trials_equal = collections.Counter(), collections.Counter()
    for c in m['trial']:
        if c[1] == label:
            trials[c[2]] += 1
            trials_equal[c[2]] += len(c) > 5 and c[5] == '1'
    firsts = sorted(set(jumps) | set(trials), key=int)
    div = divergence_record(r['detail']) if r['result'] != 'clean' else None
    rows = []
    for i, first in enumerate(firsts):
        nxt = int(firsts[i + 1]) if i + 1 < len(firsts) else None
        here = div is not None and int(first) <= div and (nxt is None or div < nxt)
        if div is None or (nxt is not None and div >= nxt):
            result = 'clean'
        elif here:
            result = r['result']
        else:
            result = 'after-divergence'
        j = jumps.get(first)
        if result == 'after-divergence':
            outcome = 'after an earlier fight diverged'
        elif j is None:
            outcome = 'no jump, ' + ('clean' if result == 'clean' else 'not clean')
        elif result == 'clean':
            outcome = 'jump, clean to room end' if j[4] == '1' else 'jump with checksum difference, yet clean'
        elif here and div <= int(j[3]):
            outcome = 'diverged before the jump target'
        elif j[4] != '1':
            outcome = 'jump with checksum difference, diverged'
        else:
            outcome = 'jump equal, diverged later'
        rows.append({
            'room': f"{r['tape'][:12]}@{first}", 'tape': r['tape'][:12], 'start': '',
            'fight_first': first, 'jump_to': j[3] if j else '', 'jump_equal': j[4] if j else '',
            'outcome': outcome, 'result': result, 'steps': r['steps'], 'diverged_at': div if here else '',
            'writes': writes.get(label, 0) if i == 0 else 0, 'load_ms': j[5] if j else '',
            'trials': trials.get(first, ''), 'trials_equal': trials_equal.get(first, '') if first in trials else '',
            'detail': short(r['detail']) if here else '',
        })
    return rows


def loader_summary(rows):
    n = len(rows)
    clean = sum(r['result'] == 'clean' for r in rows)
    jumped = [r for r in rows if r['jump_to'] != '']
    equal = sum(r['jump_equal'] == '1' for r in jumped)
    lines = [f'{n} rooms: {clean}/{n} clean to the room end; {len(jumped)}/{n} jumped, {equal} of them checksum-equal '
             f'at the target; {sum(int(r["writes"]) for r in rows)} guard writes']
    for k, v in collections.Counter(r['outcome'] for r in rows).most_common():
        lines.append(f'  {v:4d} {k}')
    tried = [r for r in rows if r['trials'] != '']
    if tried:
        lines.append(f'trials: {sum(int(r["trials_equal"]) for r in tried)}/{sum(int(r["trials"]) for r in tried)} loads '
                     f'checksum-equal in {len(tried)} rooms; ' + ', '.join(f'{r["room"]} {r["trials_equal"]}/{r["trials"]}'
                                                                     for r in tried if r['trials_equal'] != r['trials']))
    ms = [float(r['load_ms']) for r in jumped if r['load_ms']]
    if ms:
        lines.append(f'jump load ms: p50 {statistics.median(ms):.1f}, max {max(ms):.1f}')
    return lines


STEPBACK_COLS = ['room', 'pass', 'tape', 'start', 'backs', 'equal', 'differ', 'unknown', 'copy', 'engine', 'game',
                 'ms_p50', 'ms_max', 'result', 'steps', 'detail']


def stepback_rows(checks, measures, passes):
    rows = []
    for check, measure, name in zip(checks, measures, passes):
        results = read_check(check)
        order = [label_of(r) for r in results]
        # A step back that loads a room starts a new replay with its own label (TAPE@ITS START, which can be another
        # room's), so lines go to the room whose replay began last: the rooms run in the check file's order, and the
        # measurement file is in time order.
        backs = collections.defaultdict(list)
        current, k = None, 0
        for line in open(measure, encoding='utf-8-sig'):
            c = line.rstrip('\r\n').split('\t')
            if len(c) > 1 and k < len(order) and c[1] == order[k]:
                current, k = order[k], k + 1
            if c[0] == 'stepback' and current:
                backs[current].append(c)
        for r in results:
            b = backs.get(label_of(r), [])
            ms = [float(c[5]) for c in b if c[5]]
            rows.append({
                'room': r['room'], 'pass': name, 'tape': r['tape'][:12], 'start': r['start'], 'backs': len(b),
                'equal': sum(c[6] == '1' for c in b), 'differ': sum(c[6] == '0' for c in b),
                'unknown': sum(c[6] == '-1' for c in b),
                'copy': sum(c[4].startswith('copy') for c in b), 'engine': sum(c[4] == 'engine' for c in b),
                'game': sum(c[4] == 'game' for c in b),
                'ms_p50': f'{statistics.median(ms):.0f}' if ms else '', 'ms_max': f'{max(ms):.0f}' if ms else '',
                'result': r['result'], 'steps': r['steps'], 'detail': short(r['detail']),
            })
    return rows


def stepback_summary(rows):
    lines = []
    for name in sorted(set(r['pass'] for r in rows)):
        p = [r for r in rows if r['pass'] == name]
        n = len(p)
        lines.append(f'{name}: {sum(r["result"] == "clean" for r in p)}/{n} rooms clean; {sum(r["backs"] for r in p)} '
                     f'Backs ({sum(r["copy"] for r in p)} from copies, {sum(r["engine"] for r in p)} engine, '
                     f'{sum(r["game"] for r in p)} game); checksum vs. reference: {sum(r["equal"] for r in p)} equal, '
                     f'{sum(r["differ"] for r in p)} differ, {sum(r["unknown"] for r in p)} not in the reference')
    return lines


BACK_COLS = ['case', 'tape', 'back', 'landed', 'result', 'steps', 'detail']


def back_rows(checks, cases):
    rows = []
    for check, case in zip(checks, cases):
        found = read_check(check)
        if not found:
            rows.append({'case': case, 'tape': '', 'back': '', 'landed': '', 'result': 'missing', 'steps': '',
                         'detail': f'no result line in {os.path.basename(check)}'})
        for r in found:
            m = re.match(r'back (\d+)/(\d+)', r['detail'])
            rows.append({'case': case, 'tape': r['tape'][:12], 'back': m.group(2) if m else '',
                         'landed': m.group(1) if m else '0', 'result': r['result'], 'steps': r['steps'],
                         'detail': short(r['detail'], 240)})
    return rows


def back_summary(rows):
    n = len(rows)
    return [f'{n} Back cases: {sum(r["result"] == "clean" for r in rows)}/{n} clean'] + [
        f'  {r["case"]:24} {r["result"]:16} {r["detail"]}' for r in rows]


# ------------------------------------------------------------------ baseline

KEYS = {'loader': ['room'], 'stepback': ['room', 'pass'], 'back': ['case']}


def read_tsv(path):
    lines = [l.rstrip('\r\n').split('\t') for l in open(path, encoding='utf-8-sig') if l.strip() and not l.startswith('#')]
    head = lines[0]
    return [dict(zip(head, l)) for l in lines[1:]]


def write_tsv(path, cols, rows):
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        f.write('\t'.join(cols) + '\n')
        for r in rows:
            f.write('\t'.join(str(r.get(c, '')) for c in cols) + '\n')


def score(kind, r):
    """Higher is better: clean, then (loader) a checksum-equal jump."""
    s = 2 if r.get('result') == 'clean' else 0
    if kind == 'loader' and r.get('jump_equal') == '1':
        s += 1
    return s


def trials_of(r):
    """(equal, of) for a loader row with trials, else None."""
    t, e = str(r.get('trials', '')), str(r.get('trials_equal', ''))
    return (int(e), int(t)) if t.isdigit() and e.isdigit() else None


def compare(kind, rows, baseline):
    key = lambda r: tuple(str(r.get(k, '')) for k in KEYS[kind])
    base = {key(r): r for r in read_tsv(baseline)}
    now = {key(r): r for r in rows}
    worse, better, gone = [], [], []
    for k, b in base.items():
        r = now.get(k)
        if r is None:
            gone.append(k)
        elif score(kind, r) < score(kind, b):
            worse.append((k, b, r))
        elif score(kind, r) > score(kind, b):
            better.append((k, b, r))
        elif kind == 'loader' and trials_of(b) and trials_of(r) and trials_of(r)[0] != trials_of(b)[0]:
            (worse if trials_of(r)[0] < trials_of(b)[0] else better).append((k, b, r))
    new = [k for k in now if k not in base]
    lines = [f'against {os.path.basename(baseline)}: {len(worse)} worse, {len(better)} better, {len(gone)} not run, '
             f'{len(new)} not in the baseline']
    for title, items in (('worse', worse), ('better', better)):
        for k, b, r in items:
            lines.append(f'  {title}: {"/".join(k)}: {b.get("result")} -> {r.get("result")}'
                         + (f' (jump equal {b.get("jump_equal")} -> {r.get("jump_equal")})' if kind == 'loader' else '')
                         + (f' (trials {"/".join(map(str, trials_of(b)))} -> {"/".join(map(str, trials_of(r)))})'
                            if kind == 'loader' and trials_of(b) and trials_of(r) else '')
                         + f' {r.get("detail", "")}')
    for k in gone:
        lines.append(f'  not run: {"/".join(k)}')
    return lines, len(worse)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('kind', choices=['loader', 'stepback', 'back'])
    ap.add_argument('out')
    ap.add_argument('--check', action='append', default=[], help='a check-*.txt (repeat for several launches)')
    ap.add_argument('--measure', action='append', default=[], help='an undo-measure-*.tsv (one per --check)')
    ap.add_argument('--pass', dest='passes', action='append', default=[], help='stepback: the pass of each --check')
    ap.add_argument('--case', action='append', default=[], help='back: the case of each --check')
    ap.add_argument('--baseline')
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    if a.kind == 'loader':
        rows, cols = loader_rows(a.check, a.measure), LOADER_COLS
        lines = loader_summary(rows)
    elif a.kind == 'stepback':
        rows, cols = stepback_rows(a.check, a.measure, a.passes), STEPBACK_COLS
        lines = stepback_summary(rows)
    else:
        rows, cols = back_rows(a.check, a.case), BACK_COLS
        lines = back_summary(rows)
    write_tsv(os.path.join(a.out, 'rows.tsv'), cols, rows)
    worse = 0
    if a.baseline and os.path.exists(a.baseline):
        more, worse = compare(a.kind, rows, a.baseline)
        lines += more
    elif a.baseline:
        lines.append(f'no baseline at {a.baseline}')
    if a.kind == 'loader':
        lines += [f'  {r["room"]}: {r["outcome"]} | F {r["fight_first"] or "-"} J {r["jump_to"] or "-"} '
                  f'div #{r["diverged_at"] or "-"} | {r["detail"]}' for r in rows if r['outcome'] != 'jump, clean to room end']
    text = '\n'.join(lines) + '\n'
    open(os.path.join(a.out, 'summary.txt'), 'w', encoding='utf-8', newline='\n').write(text)
    sys.stdout.write(text)
    return 1 if worse else 0


if __name__ == '__main__':
    sys.exit(main())
