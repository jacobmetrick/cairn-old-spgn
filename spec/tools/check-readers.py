# /// script
# requires-python = ">=3.11"
# ///
"""The two independent readers agree: Cairn Playback's `spgn-info` (playback/tools/spgn-info, the production reader)
and this spec's `spgn-dump` (tools/spgn-dump, written from the spec). TESTING.md section 5.

  uv run --script tools/check-readers.py [TAPE-OR-FOLDER ...] [--playback DIR]

With no paths it reads every vectors/*.spgn; paths are .spgn files or folders (each tape is copied before it is read).
Both readers are built once into a folder under %TEMP%; Playback comes from ../playback (the same checkout or worktree)
unless --playback names another. For each tape it compares what spgn-info prints with spgn-dump's JSON: seed, game
version and commit, CRC validity, the producer and how it is read (core.md 9.3), the result (a value the producer does
not define is unknown), the claimed floor, the resume anchor (Cairn E6 only), characters, ascension, sessions, and the
number of records of each kind (kinds 13, 15 and 16 by name only on a Cairn tape).

Exit code 1 if they disagree on any tape.
"""
import argparse, json, os, re, shutil, subprocess, sys, tempfile, time
from pathlib import Path

SPEC = Path(__file__).resolve().parent.parent
CORE = ['Preamble', 'Action', 'Choice', 'Boundary', 'Session', 'Aux', 'Fault', 'Checksum', 'RewardClaim', 'ShopBuy',
        'RestOption', 'NetIdTable', 'PlayResolved']
OURS = {13: 'NetMessage', 15: 'ConsoleCommand', 16: 'ModChoice', 17: 'ConsoleResult'}   # Playback's RecordKind beyond the core
RESULTS = {0: 'Victory', 1: 'Defeat', 2: 'Abandoned'}


def build(project, out):
    p = subprocess.run(['dotnet', 'build', str(project), '-c', 'Release', '-o', str(out), '-nologo', '-v', 'q'],
                       capture_output=True, text=True)
    if p.returncode:
        sys.exit(f'dotnet build {project} failed:\n{p.stdout[-2000:]}{p.stderr[-1000:]}')
    return out / (project.stem + '.dll')


def expected(dump):
    """What spgn-info should print, from spgn-dump's JSON and the spec's rules."""
    h = dump['header']
    rec = h.get('6') or []
    name = rec[0] if rec else None
    producer = 'Ours' if name in ('cairn-recorder', 'spgn-recorder') else 'Spirebird' if name == 'spirebird-recorder' else 'Unknown'
    claims, integrity, params = h.get('7', {}), h.get('9', {}), h.get('5', {})
    value = claims.get('1')
    results = {**RESULTS, **({3: 'InProgress'} if producer == 'Ours' else {})}
    kinds = {}
    for r in dump['records']:
        k = r.get('0')
        label = CORE[k] if isinstance(k, int) and k < len(CORE) else OURS.get(k) if producer == 'Ours' and k in OURS else str(k)
        kinds[label] = kinds.get(label, 0) + 1
    return {
        'seed': h.get('1'), 'version': h.get('2'), 'commit': h.get('101'),
        'result': results.get(value, ''), 'floor': str(claims.get('2')),
        'crc': 'ok' if dump['container']['crc_valid'] else 'BAD',
        'resume anchor': str(integrity['8']) if producer == 'Ours' and '8' in integrity else None,
        'recorder': f'{name or "(none)"} {rec[1] if len(rec) > 1 else ""}'.rstrip(), 'read as': producer,
        'characters': ','.join(params.get('1', [])), 'ascension': str(params.get('2')),
        'sessions': str(integrity.get('1', 1)), 'records': str(len(dump['records'])), 'kinds': kinds,
    }


def parsed(text):
    """The same fields from spgn-info's output."""
    lines = text.splitlines()
    out = {}
    m = re.match(r'Seed (\S*)  (\S*) \((\S*)\)  result (\S*)  floor (\S*)  crc (\S+)(?:  resume anchor (\d+))?$', lines[0])
    if not m:
        raise ValueError(f'first line: {lines[0]!r}')
    out.update(zip(['seed', 'version', 'commit', 'result', 'floor', 'crc', 'resume anchor'], m.groups()))
    m = re.match(r'Recorder (.*?)  read as (\w+)', lines[1])
    out['recorder'], out['read as'] = m.group(1).rstrip(), m.group(2)
    m = re.match(r'Characters (\S*)  A(\d+)', lines[2])
    out['characters'], out['ascension'] = m.group(1), m.group(2)
    out['sessions'] = re.search(r'sessions (\d+)$', lines[3]).group(1)
    m = re.match(r'Records (\d+): (.*)$', lines[4])
    out['records'] = m.group(1)
    out['kinds'] = {k: int(n) for k, n in (part.rsplit(' ', 1) for part in m.group(2).split(', ') if part)}
    return out


def tapes_in(paths):
    out = []
    for p in map(Path, paths):
        if p.is_dir():
            out.extend(sorted(x for x in p.rglob('*.spgn') if x.is_file()))
        elif p.is_file():
            out.append(p)
        else:
            sys.exit(f'not found: {p}')
    return out


def main():
    sys.stdout.reconfigure(errors='replace')
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('paths', nargs='*')
    ap.add_argument('--playback', default=str(SPEC.parent / 'playback'), help='Cairn Playback folder (default ../playback)')
    a = ap.parse_args()
    watch = time.monotonic()
    info_proj = Path(a.playback) / 'tools' / 'spgn-info' / 'spgn-info.csproj'
    if not info_proj.is_file():
        print(f'readers  SKIPPED  no spgn-info at {info_proj}')
        return 0
    out = Path(tempfile.gettempdir()) / 'spgn-check-readers'
    info = build(info_proj, out / 'spgn-info')
    dump = build(SPEC / 'tools' / 'spgn-dump' / 'spgn-dump.csproj', out / 'spgn-dump')
    tapes = tapes_in(a.paths) if a.paths else sorted((SPEC / 'vectors').glob('*.spgn'))
    bad = 0
    with tempfile.TemporaryDirectory(prefix='spgn-check-readers-') as tmp:
        copy = Path(tmp) / 'tape.spgn'
        for t in tapes:
            shutil.copyfile(t, copy)     # read a copy, never the tape itself
            pi = subprocess.run(['dotnet', str(info), str(copy)], capture_output=True, text=True, encoding='utf-8')
            pd = subprocess.run(['dotnet', str(dump), 'dump', str(copy), '--max-bytes', '0'], capture_output=True,
                                text=True, encoding='utf-8')
            try:
                # spgn-dump exits 1 on a bad CRC or a problem it reports, after writing the JSON.
                if pi.returncode or not pd.stdout.strip():
                    raise ValueError(f'spgn-info exit {pi.returncode}, spgn-dump exit {pd.returncode}: '
                                     f'{(pi.stderr + pd.stderr).strip()[:300]}')
                want, got = expected(json.loads(pd.stdout)), parsed(pi.stdout)
                diff = [f'{k}: spgn-dump {want[k]!r}, spgn-info {got.get(k)!r}' for k in want if want[k] != got.get(k)]
            except Exception as e:
                diff = [f'{type(e).__name__}: {e}']
            if diff:
                bad += 1
                print(f'readers  FAIL     {t.name}: ' + '\n                  '.join(diff))
    print(f'readers  {"FAIL" if bad else "OK":<8} spgn-info and spgn-dump agree on {len(tapes) - bad} of {len(tapes)} '
          f'{"tapes" if a.paths else "vectors"} ({time.monotonic() - watch:.0f} s)')
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main())
