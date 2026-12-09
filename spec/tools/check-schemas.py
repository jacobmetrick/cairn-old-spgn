# /// script
# requires-python = ">=3.11"
# dependencies = ["cbor2==5.6.5", "pyyaml==6.0.2"]
# ///
"""Validates tapes against the spec's schemas: schema/container.ksy for the framing, schema/spgn.cddl for the header
and every record.

  uv run --script tools/check-schemas.py [--vectors] [TAPE-OR-FOLDER ...] [--sample N] [--list] [--cddl-exe EXE]

--vectors (the default with no paths) checks every vectors/*.spgn against its .json (CRC validity, record count), then
broken copies of the vectors, each of which a schema must reject at the place it was broken, so a schema or validator
that accepts anything fails the check. Paths are .spgn files or folders searched recursively; --sample N takes N of a
folder's tapes spread over its sorted list. Every tape is copied to a temporary folder before it is read.

The container: the .ksy is interpreted field by field (magic, u1/u4 little-endian, sized blobs, `valid`), not compiled
(no Kaitai compiler needs a JVM here); a construct the interpreter does not know fails the check rather than being
skipped. The CRC-32C, which Kaitai cannot express, and that the file ends after it are checked here too.

The CBOR: the header against `spgn-header`, each record against the rule its key 0 selects (kind 3 -> `boundary`, ...;
kinds 13 to 16 only when header key 6 names Cairn, core.md 9.3; any other kind -> `unknown-record`), because the
`record` choice is no test of a kind-13-to-16 record (see spgn.cddl). The validator is cddl-cat, through the small Rust
program tools/spgn-cddl that cargo builds into a target folder shared by every checkout (--cddl-exe to use another
build). cddl-cat follows RFC 8610; the `cddl` crate (0.10.7, and pycddl 0.6 built on an older one) was tried first and
dropped: it accepts a wrong value in an array position that has a type choice, and rejects valid data in a map keyed by
`net-id` and in a map of maps, all of which the schema uses.

Exit code 1 if any tape or broken copy gives the wrong answer.
"""
import argparse, io, json, os, re, shutil, struct, subprocess, sys, tempfile, time
from pathlib import Path

import cbor2, yaml

SPEC = Path(__file__).resolve().parent.parent
KSY = SPEC / 'schema' / 'container.ksy'
CDDL = SPEC / 'schema' / 'spgn.cddl'

CORE_KINDS = {0: 'preamble', 1: 'action', 2: 'choice', 3: 'boundary', 4: 'session', 5: 'aux', 6: 'fault',
              7: 'checksum', 8: 'reward-claim', 9: 'shop-buy', 10: 'rest-option', 11: 'net-id-table',
              12: 'play-resolved'}
CAIRN_KINDS = {13: 'net-message', 14: 'mod-state', 15: 'console-command', 16: 'mod-choice'}
CAIRN_PRODUCERS = ('cairn-recorder', 'spgn-recorder')

# What a tape uses, for the summary of what a sample covered: (label, test of a record or the header).
FEATURES = [
    ('E1 kind 13', lambda rule, r: rule == 'net-message'),
    ('E3 boundary key 12', lambda rule, r: rule == 'boundary' and 12 in r),
    ('E5 action_resumed', lambda rule, r: rule == 'aux' and r.get(2) == 'action_resumed'),
    ('E12 key 23', lambda rule, r: 23 in r),
    ('E13 kind 14', lambda rule, r: rule == 'mod-state'),
    ('E13 kind 14 key 4', lambda rule, r: rule == 'mod-state' and 4 in r),
    ('E13 kind 14 key 7', lambda rule, r: rule == 'mod-state' and 7 in r),
    ('E13 preamble key 30', lambda rule, r: rule == 'preamble' and 30 in r),
    ('E13 boundary key 30', lambda rule, r: rule == 'boundary' and 30 in r),
    ('E13 kind 16', lambda rule, r: rule == 'mod-choice'),
    ('E14 kind 15', lambda rule, r: rule == 'console-command'),
    ('E14 header key 132', lambda rule, r: rule == 'spgn-header' and 132 in r),
    ('E16 run params key 9', lambda rule, r: rule == 'preamble' and isinstance(r.get(5), dict) and 9 in r[5]),
    ('E17 key 33', lambda rule, r: 33 in r),
    ('E17 key 34', lambda rule, r: 34 in r),
    ('E18 action_cancelled', lambda rule, r: rule == 'aux' and r.get(2) == 'action_cancelled'),
    ('E19 run params key 10', lambda rule, r: rule == 'preamble' and isinstance(r.get(5), dict) and 10 in r[5]),
    ('E20 preamble key 36', lambda rule, r: rule == 'preamble' and 36 in r),
]


# ---------------------------------------------------------------------------------------------------- Kaitai (.ksy)
class KsyError(Exception):
    pass


def ksy_parse(ksy, data):
    """Reads `data` with the .ksy's top-level seq. Returns {id: value} and the offset after the last field."""
    endian = ksy.get('meta', {}).get('endian')
    known_meta = {'id', 'title', 'file-extension', 'endian', 'license'}
    if set(ksy.get('meta', {})) - known_meta or set(ksy) - {'meta', 'doc', 'seq'}:
        raise KsyError('construct the interpreter does not know: '
                       + ', '.join(sorted((set(ksy.get('meta', {})) - known_meta) | (set(ksy) - {'meta', 'doc', 'seq'}))))
    ints = {'u1': 'B', 'u2': 'H', 'u4': 'I', 'u8': 'Q', 's1': 'b', 's2': 'h', 's4': 'i', 's8': 'q'}
    out, pos = {}, 0
    for f in ksy['seq']:
        fid = f['id']
        unknown = set(f) - {'id', 'type', 'contents', 'size', 'valid', 'doc'}
        if unknown:
            raise KsyError(f'{fid}: construct the interpreter does not know: {", ".join(sorted(unknown))}')
        if 'contents' in f:
            want = f['contents'].encode() if isinstance(f['contents'], str) else bytes(f['contents'])
            got = data[pos:pos + len(want)]
            if got != want:
                raise KsyError(f'{fid}: expected {want!r} at {pos}, got {got!r}')
            out[fid], pos = got, pos + len(want)
        elif 'type' in f:
            t = f['type']
            if t not in ints or (t[1:] != '1' and endian not in ('le', 'be')):
                raise KsyError(f'{fid}: type {t} the interpreter does not know')
            fmt = ('<' if endian == 'le' else '>') + ints[t]
            n = struct.calcsize(fmt)
            if pos + n > len(data):
                raise KsyError(f'{fid}: end of file at {pos}')
            out[fid], pos = struct.unpack_from(fmt, data, pos)[0], pos + n
        elif 'size' in f:
            size = f['size']
            n = size if isinstance(size, int) else out.get(size)
            if not isinstance(n, int):
                raise KsyError(f'{fid}: size {size!r} the interpreter cannot evaluate')
            if pos + n > len(data):
                raise KsyError(f'{fid}: {n} bytes at {pos} run past the end of file ({len(data)})')
            out[fid], pos = data[pos:pos + n], pos + n
        else:
            raise KsyError(f'{fid}: no type, contents or size')
        if 'valid' in f:
            v = f['valid']
            want = v.get('eq') if isinstance(v, dict) else v
            if isinstance(v, dict) and set(v) != {'eq'}:
                raise KsyError(f'{fid}: valid {v!r} the interpreter does not know')
            if out[fid] != want:
                raise KsyError(f'{fid}: {out[fid]!r} is not the valid value {want!r}')
    return out, pos


# ---------------------------------------------------------------------------------------------------- CRC-32C
def _crc_table():
    t = []
    for i in range(256):
        c = i
        for _ in range(8):
            c = (c >> 1) ^ 0x82F63B78 if c & 1 else c >> 1
        t.append(c)
    return t


_CRC = _crc_table()


def crc32c(data):
    c = 0xFFFFFFFF
    for b in data:
        c = _CRC[(c ^ b) & 0xFF] ^ (c >> 8)
    return c ^ 0xFFFFFFFF


assert crc32c(b'123456789') == 0xE3069283


# ---------------------------------------------------------------------------------------------------- CDDL
HELPER = Path(__file__).resolve().parent / 'spgn-cddl'


def helper_exe(given):
    """tools/spgn-cddl (cddl-cat), built with cargo into a target folder shared by every checkout, or --cddl-exe."""
    if given or os.environ.get('SPGN_CDDL_EXE'):
        return given or os.environ['SPGN_CDDL_EXE']
    if not shutil.which('cargo'):
        sys.exit('check-schemas needs cargo to build tools/spgn-cddl (install Rust), or --cddl-exe')
    if os.name == 'nt':
        cache = Path(os.environ.get('LOCALAPPDATA', Path.home())) / 'spgn-tools'
    else:
        cache = Path(os.environ.get('XDG_CACHE_HOME', Path.home() / '.cache')) / 'spgn-tools'
    target = Path(os.environ.get('SPGN_CDDL_TARGET', cache / 'target'))
    p = subprocess.run(['cargo', 'build', '--release', '--locked', '--quiet', '--manifest-path',
                        str(HELPER / 'Cargo.toml'), '--target-dir', str(target)], capture_output=True, text=True)
    if p.returncode:
        sys.exit(f'cargo build of tools/spgn-cddl failed:\n{p.stdout}{p.stderr}')
    return str(target / 'release' / ('spgn-cddl.exe' if os.name == 'nt' else 'spgn-cddl'))


class Cddl:
    """Validates many CBOR items, each against a named rule of spgn.cddl, in one call of tools/spgn-cddl."""

    def __init__(self, exe, schema, workdir):
        self.exe, self.schema, self.dir = exe, str(schema), Path(workdir)

    def validate(self, jobs):
        """jobs: [(rule, raw bytes)]. Returns one error (str) or None per job."""
        if not jobs:
            return []
        path = self.dir / 'jobs.cbor'
        path.write_bytes(cbor2.dumps([[rule, raw] for rule, raw in jobs]))
        p = subprocess.run([self.exe, self.schema, str(path)], capture_output=True, text=True,
                           encoding='utf-8', errors='replace')
        lines = p.stdout.splitlines()
        if p.returncode or len(lines) != len(jobs):
            sys.exit(f'spgn-cddl failed (exit {p.returncode}): {p.stderr.strip() or p.stdout[-500:]}')
        return [None if line == 'OK' else ' '.join(line[4:].split())[:400] for line in lines]


def body_items(body):
    """The body's definite array head, then each item's raw bytes. Raises ValueError if not one definite array."""
    if not body:
        raise ValueError('empty body')
    major, ai = body[0] >> 5, body[0] & 0x1F
    if major != 4:
        raise ValueError(f'body is CBOR major type {major}, not an array')
    if ai < 24:
        n, pos = ai, 1
    elif ai in (24, 25, 26, 27):
        size = 1 << (ai - 24)
        n, pos = int.from_bytes(body[1:1 + size], 'big'), 1 + size
    else:
        raise ValueError('body array has no definite length (core.md 2)')
    stream = io.BytesIO(body)
    stream.seek(pos)
    dec = cbor2.CBORDecoder(stream)
    items = []
    for i in range(n):
        start = stream.tell()
        try:
            value = dec.decode()
        except Exception as e:
            raise ValueError(f'record {i} is not well-formed CBOR at body offset {start}: {e}')
        items.append((value, body[start:stream.tell()]))
    if stream.tell() != len(body):
        raise ValueError(f'records end at body offset {stream.tell()}, the body is {len(body)} bytes')
    return items


def decode_one(raw, what):
    stream = io.BytesIO(raw)
    value = cbor2.CBORDecoder(stream).decode()
    if stream.tell() != len(raw):
        raise ValueError(f'{what} ends at {stream.tell()} of {len(raw)} bytes')
    return value


# ---------------------------------------------------------------------------------------------------- one tape
def read_tape(data, ksy):
    """Reads the container and the CBOR items. Returns {crc_valid, records, kinds, errors, jobs, where}: `jobs` are the
    (rule, raw, value) to validate and `where` names each for an error message."""
    r = {'crc_valid': None, 'records': 0, 'kinds': {}, 'errors': [], 'jobs': [], 'where': [], 'features': set()}
    try:
        f, end = ksy_parse(ksy, data)
    except KsyError as e:
        r['errors'].append(f'container.ksy: {e}')
        return r
    if end != len(data):
        r['errors'].append(f'container: {len(data) - end} bytes after the CRC (core.md 2: the file ends after it)')
    r['crc_valid'] = crc32c(data[:end - 4]) == f['crc32c']
    try:
        header = decode_one(f['header_cbor'], 'header')
    except Exception as e:
        r['errors'].append(f'header: {e}')
        return r
    r['jobs'].append(('spgn-header', f['header_cbor']))
    note_features(r, 'spgn-header', header)
    r['where'].append('header')
    recorder = header.get(6) if isinstance(header, dict) else None
    cairn = isinstance(recorder, list) and recorder and recorder[0] in CAIRN_PRODUCERS
    r['producer'] = recorder[0] if isinstance(recorder, list) and recorder else '?'
    try:
        items = body_items(f['body_cbor'])
    except ValueError as e:
        r['errors'].append(f'body: {e}')
        return r
    for i, (rec, raw) in enumerate(items):
        kind = rec.get(0) if isinstance(rec, dict) else None
        rule = CORE_KINDS.get(kind) or (CAIRN_KINDS.get(kind) if cairn else None) or 'unknown-record'
        r['kinds'][rule] = r['kinds'].get(rule, 0) + 1
        r['jobs'].append((rule, raw))
        note_features(r, rule, rec)
        r['where'].append(f'record {i} (kind {kind}, {rule})')
    if not items or not isinstance(items[0][0], dict) or items[0][0].get(0) != 0:
        r['errors'].append('record 0 is not the preamble (core.md 5.2)')
    r['records'] = len(items)
    return r


def note_features(r, rule, value):
    if isinstance(value, dict):
        for label, test in FEATURES:
            if label not in r['features'] and test(rule, value):
                r['features'].add(label)


def check_tapes(datas, ksy, cddl, max_errors=20):
    """Reads every tape, validates all their CBOR items in one batch, and returns each tape's result."""
    tapes = [read_tape(d, ksy) for d in datas]
    jobs = [j for t in tapes for j in t['jobs']]
    errs = iter(cddl.validate(jobs))
    for t in tapes:
        found = [f'{w}: {e}' for w, e in zip(t['where'], (next(errs) for _ in t['jobs'])) if e]
        if len(found) > max_errors:
            found = found[:max_errors] + [f'... {len(found) - max_errors} more errors not shown']
        t['errors'] = t['errors'] + found       # what the container or the body's framing broke first
        del t['jobs'], t['where']
    return tapes


# ---------------------------------------------------------------------------------------------------- broken copies
def _rebuild(header, records):
    """A container around the given header and records (each a Python value), with a valid CRC."""
    h = cbor2.dumps(header)
    body = cbor2.dumps(records)
    head = b'SPGN\x00\x02' + struct.pack('<I', len(h)) + h + b'V' + struct.pack('<I', len(body)) + body
    return head + struct.pack('<I', crc32c(head))


def broken_copies(vectors, ksy):
    """(name, bytes, where) triples a schema must reject, `where` being the start of the first error expected."""
    def load(name):
        data = (vectors / name).read_bytes()
        f, _ = ksy_parse(ksy, data)
        return data, cbor2.loads(f['header_cbor']), [r for r, _ in body_items(f['body_cbor'])]

    def first(records, kind, key=None):
        return next(i for i, r in enumerate(records) if r.get(0) == kind and (key is None or key in r))

    def broken(name, fn):
        _, header, records = load(name)
        fn(header, records)
        return _rebuild(header, records)

    coop = 'cairn-coop-inprogress.spgn'
    data, _, records = load(coop)
    hlen = struct.unpack_from('<I', data, 6)[0]
    act, bnd, aux = first(records, 1), first(records, 3, 9), first(records, 5)
    yield 'magic SPGX', b'SPGX' + data[4:], 'container.ksy: magic'
    yield 'format major 1', data[:4] + b'\x01' + data[5:], 'container.ksy: format_major'
    yield 'body profile C', data[:10 + hlen] + b'C' + data[11 + hlen:], 'container.ksy: body_profile'
    yield 'truncated', data[:-9], 'container.ksy: body_cbor'
    yield 'header key 1 (seed) an integer', broken(coop, lambda h, rs: h.__setitem__(1, 12345)), 'header'
    yield 'header key 9 (integrity) missing', broken(coop, lambda h, rs: h.pop(9)), 'header'
    yield 'action key 4 (payload) text', broken(coop, lambda h, rs: rs[act].__setitem__(4, 'x')), f'record {act} '
    yield 'boundary key 5 (floor) negative', broken(coop, lambda h, rs: rs[bnd].__setitem__(5, -1)), f'record {bnd} '
    yield 'boundary key 9 (state) without HP', broken(coop, lambda h, rs: rs[bnd][9].pop(1)), f'record {bnd} '
    yield 'boundary without key 2 (type)', broken(coop, lambda h, rs: rs[bnd].pop(2)), f'record {bnd} '
    yield 'record time (key 23) text', broken(coop, lambda h, rs: rs[act].__setitem__(23, '5')), f'record {act} '
    yield 'record kind as text', broken(coop, lambda h, rs: rs[act].__setitem__(0, 'one')), f'record {act} '
    yield 'aux key 3 (owner) text', broken(coop, lambda h, rs: rs[aux].__setitem__(3, 'me')), f'record {aux} '
    msg = first(records, 13)
    yield 'net message (E1) key 4 text', broken(coop, lambda h, rs: rs[msg].__setitem__(4, 'x')), f'record {msg} '
    yield 'body as a map', _rebuild_body(data, hlen, cbor2.dumps({0: 0})), 'body'
    yield 'indefinite-length body', _rebuild_body(data, hlen, b'\x9f' + b''.join(
        cbor2.dumps(r) for r in records) + b'\xff'), 'body'

    att = 'cairn-attention.spgn'
    _, _, records = load(att)
    seen, offered = first(records, 1, 33), first(records, 3, 34)
    yield 'attention (E17) screen as a list', broken(
        att, lambda h, rs: rs[seen][33][0].__setitem__(4, [6])), f'record {seen} '
    yield 'attention (E17) hover without duration', broken(
        att, lambda h, rs: rs[seen][33][1].pop(2)), f'record {seen} '
    yield 'offer (E17) card reward card as true', broken(
        att, lambda h, rs: rs[offered][34][1].append(True)), f'record {offered} '
    linux = 'cairn-linux-build.spgn'
    yield 'game build (E20) hash as text', broken(linux, lambda h, rs: rs[0][36].__setitem__(2, '-18123171')), 'record 0 '
    yield 'game build (E20) header platform as int', broken(linux, lambda h, rs: h[122].__setitem__(1, 1)), 'header'
    con = 'cairn-console.spgn'
    _, _, records = load(con)
    cmd = first(records, 15)
    yield 'console command (E14) without name', broken(con, lambda h, rs: rs[cmd].pop(2)), f'record {cmd} '


def _rebuild_body(vector_bytes, hlen, body):
    head = vector_bytes[:11 + hlen] + struct.pack('<I', len(body)) + body
    return head + struct.pack('<I', crc32c(head))


# ---------------------------------------------------------------------------------------------------- main
def tapes_in(paths, sample):
    out = []
    for p in paths:
        p = Path(p)
        if p.is_dir():
            found = sorted(x for x in p.rglob('*.spgn') if x.is_file())
            if sample and len(found) > sample:
                step = len(found) / sample
                found = [found[int(i * step)] for i in range(sample)]
            out.extend(found)
        elif p.is_file():
            out.append(p)
        else:
            sys.exit(f'not found: {p}')
    return out


def summary(r):
    kinds = ', '.join(f'{k} {n}' for k, n in sorted(r['kinds'].items(), key=lambda kv: -kv[1]))
    return f"{r['records']} records ({kinds})"


def main():
    sys.stdout.reconfigure(errors='replace')
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('paths', nargs='*')
    ap.add_argument('--vectors', action='store_true', help='check vectors/ and the broken copies (default with no paths)')
    ap.add_argument('--sample', type=int, default=0, help='at most N tapes from each folder, spread over it')
    ap.add_argument('--list', action='store_true', help='print every tape, not only those that fail')
    ap.add_argument('--cddl-exe', help='a built tools/spgn-cddl to use (default: build it with cargo)')
    a = ap.parse_args()
    watch = time.monotonic()
    ksy = yaml.safe_load(KSY.read_text(encoding='utf-8'))
    exe = helper_exe(a.cddl_exe)
    failed = 0
    with tempfile.TemporaryDirectory(prefix='spgn-check-schemas-') as tmp:
        work = Path(tmp) / 'cddl'
        work.mkdir()
        cddl = Cddl(exe, CDDL, work)

        if a.vectors or not a.paths:
            vectors = sorted((SPEC / 'vectors').glob('*.spgn'))
            copies = list(broken_copies(SPEC / 'vectors', ksy))
            results = check_tapes([v.read_bytes() for v in vectors] + [c[1] for c in copies], ksy, cddl)
            for v, r in zip(vectors, results):
                expect = json.loads(v.with_suffix('.json').read_text(encoding='utf-8'))
                bad = list(r['errors'])
                if r['crc_valid'] != expect['container']['crc_valid']:
                    bad.append(f"CRC valid {r['crc_valid']}, the .json says {expect['container']['crc_valid']}")
                if r['records'] != len(expect['records']):
                    bad.append(f"{r['records']} records, the .json has {len(expect['records'])}")
                if bad:
                    failed += 1
                    print(f'schema   FAIL     {v.name}: ' + '\n                  '.join(bad))
                elif a.list:
                    print(f'schema   OK       {v.name}: {summary(r)}, CRC {"valid" if r["crc_valid"] else "invalid (expected)"}')
            for (name, _, where), r in zip(copies, results[len(vectors):]):
                if not r['errors']:
                    failed += 1
                    print(f'schema   FAIL     broken copy "{name}" was accepted')
                elif not r['errors'][0].startswith(where):
                    failed += 1
                    print(f'schema   FAIL     broken copy "{name}" rejected for another reason (expected {where.strip()}): '
                          f'{r["errors"][0][:300]}')
                elif a.list:
                    print(f'schema   OK       broken copy "{name}" rejected: {r["errors"][0][:150]}')
            print(f'schema   {"FAIL" if failed else "OK":<8} {len(vectors)} vectors and {len(copies)} broken copies of '
                  f'them against container.ksy and spgn.cddl{f", {failed} wrong" if failed else ""} '
                  f'({time.monotonic() - watch:.0f} s)')

        if a.paths:
            tapes = tapes_in(a.paths, a.sample)
            datas = []
            for t in tapes:
                # Read a copy, never the tape itself.
                copy = Path(tmp) / 'tape.spgn'
                shutil.copyfile(t, copy)
                datas.append(copy.read_bytes())
            bad_tapes = 0
            results = check_tapes(datas, ksy, cddl)
            for t, r in zip(tapes, results):
                bad = list(r['errors'])
                if r['crc_valid'] is False:
                    bad.append('CRC mismatch')
                if bad:
                    bad_tapes += 1
                    print(f'tape     FAIL     {t}: ' + '\n                  '.join(bad))
                elif a.list:
                    print(f'tape     OK       {t}: {summary(r)}')
            failed += bad_tapes
            size = sum(len(d) for d in datas)
            print(f'tapes    {"FAIL" if bad_tapes else "OK":<8} {len(tapes) - bad_tapes} of {len(tapes)} tapes '
                  f'({size / 1e6:.0f} MB) pass container.ksy and spgn.cddl ({time.monotonic() - watch:.0f} s)')
            producers = {}
            for r in results:
                producers[r.get('producer', '?')] = producers.get(r.get('producer', '?'), 0) + 1
            print('         producers: ' + ', '.join(f'{k} {n}' for k, n in sorted(producers.items())))
            seen = {label: sum(label in r['features'] for r in results) for label, _ in FEATURES}
            print('         tapes using: ' + ', '.join(f'{k} {n}' for k, n in seen.items() if n))
            if any(not n for n in seen.values()):
                print('         used by none: ' + ', '.join(k for k, n in seen.items() if not n))
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
