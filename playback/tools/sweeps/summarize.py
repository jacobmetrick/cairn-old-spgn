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

RESULTS = re.compile(r'^(clean|\d+-divergences|stuck|refused|taken-over|back-incomplete|missing|stalled)$')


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
    # The loader's trials (Invoke-Sweep -Trials): trial, label, F, N, steps, ok (1, 0 or err), ... The memento
    # trials (--cairn-measure-undo-memento) write a word in column 3 instead of a record and are left out.
    trials, trials_equal = collections.Counter(), collections.Counter()
    for c in m['trial']:
        if len(c) > 5 and c[3].isdigit() and c[5] in ('0', '1', 'err'):
            trials[c[1]] += 1
            trials_equal[c[1]] += c[5] == '1'
    writes = collections.Counter()
    for c in m['guard-end']:
        if len(c) > 4 and c[4].isdigit():
            writes[c[1]] += int(c[4])
    rows = []
    for check in checks:
        for r in read_check(check):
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
                'trials': trials.get(label_of(r), 0), 'trials_equal': trials_equal.get(label_of(r), 0),
                'detail': short(r['detail']),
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
    ms = [float(r['load_ms']) for r in jumped if r['load_ms']]
    if ms:
        lines.append(f'jump load ms: p50 {statistics.median(ms):.1f}, max {max(ms):.1f}')
    t = sum(int(r['trials']) for r in rows)
    if t:
        lines.append(f'trials: {sum(int(r["trials_equal"]) for r in rows)}/{t} loaded states checksum-equal')
        lines += [f'  {r["room"]}: {r["trials_equal"]}/{r["trials"]}' for r in rows if int(r['trials'])]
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


def trial_change(b, r):
    """-1 when the rate of checksum-equal trials fell (or no trial ran where the baseline had some), 1 when it rose."""
    bt = int(b.get('trials') or 0)
    if not bt:
        return 0
    rt = int(r.get('trials') or 0)
    if not rt:
        return -1
    rb = int(b.get('trials_equal') or 0) / bt
    rr = int(r.get('trials_equal') or 0) / rt
    return -1 if rr < rb else 1 if rr > rb else 0


def compare(kind, rows, baseline):
    key = lambda r: tuple(str(r.get(k, '')) for k in KEYS[kind])
    base = {key(r): r for r in read_tsv(baseline)}
    now = {key(r): r for r in rows}
    worse, better, gone = [], [], []
    for k, b in base.items():
        r = now.get(k)
        if r is None:
            gone.append(k)
            continue
        # A baseline row with trials (Invoke-Sweep -Trials) is also judged by its rate of checksum-equal trials.
        t = trial_change(b, r) if kind == 'loader' else 0
        if score(kind, r) < score(kind, b) or t < 0:
            worse.append((k, b, r))
        elif score(kind, r) > score(kind, b) or t > 0:
            better.append((k, b, r))
    new = [k for k in now if k not in base]
    lines = [f'against {os.path.basename(baseline)}: {len(worse)} worse, {len(better)} better, {len(gone)} not run, '
             f'{len(new)} not in the baseline']
    for title, items in (('worse', worse), ('better', better)):
        for k, b, r in items:
            lines.append(f'  {title}: {"/".join(k)}: {b.get("result")} -> {r.get("result")}'
                         + (f' (jump equal {b.get("jump_equal")} -> {r.get("jump_equal")})' if kind == 'loader' else '')
                         + (f' (trials equal {b.get("trials_equal")}/{b.get("trials")} -> {r.get("trials_equal")}/{r.get("trials")})'
                            if kind == 'loader' and int(b.get('trials') or 0) else '')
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
