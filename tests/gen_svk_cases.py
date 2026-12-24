# Generates tests/data/svk-cases.json: random and edge-case SVK answers with the result of MGU Plus's own parser
# (mgu7/diag.py parse_svk + detect_variant + Svk.find/is_nbt), used by HuSuite.Tests to check the C# port 1:1.
# Usage: python -I tests/gen_svk_cases.py <path of the mgu-plus checkout> <output json>
import json, random, struct, sys
sys.path.insert(0, sys.argv[1])
from mgu7 import diag, discovery

random.seed(20261130)
TYPES = [1, 5, 6, 8, 13]
KNOWN_IDS = [0x00003F36, 0x00001275, 0x00001FFD, 0x00005F31, 0x00005F32, 0x00003F2A, 0x00004A11]

def rec(t=None, ident=None, a=None, b=None, c=None):
    t = random.choice(TYPES + [2, 3, 7, 9]) if t is None else t
    ident = random.choice(KNOWN_IDS + [random.randrange(0, 0x10000)]) if ident is None else ident
    return bytes([t]) + struct.pack('>I', ident) + bytes([
        random.randrange(256) if a is None else a, random.randrange(256) if b is None else b, random.randrange(256) if c is None else c])

def case(payload):
    out = {'payload': payload.hex()}
    try:
        s = diag.parse_svk(payload)
        out['records'] = [str(r) for r in s.records]
        v = diag.detect_variant(s)
        out['variant'] = {k: v.get(k) for k in ('code', 'family', 'confidence', 'software', 'it', 'en')}
        out['is_nbt'] = s.is_nbt()
        out['is_supported_mgu'] = s.is_supported_mgu()
    except diag.DiagError as e:
        out['error'] = str(e)
    return out

cases = []
# fixed: strict MGU id7, ID8 by major 36, NBT, unknown, mixed unknown classes, empty, no marker, no pairs
cases.append(case(bytes.fromhex('62F101') + rec(1, 0x5F31, 30, 16, 2) + rec(6, 0x3F36, 1, 2, 3) + rec(8, 0x4A11, 30, 16, 2)))
cases.append(case(bytes.fromhex('62F101') + rec(1, 0x7000, 1, 1, 1) + rec(8, 0x4A11, 36, 0, 0)))
cases.append(case(bytes.fromhex('62F101') + rec(1, 0x1234, 1, 0, 0) + rec(6, 0x1275, 2, 3, 4) + rec(8, 0x1111, 5, 6, 7)))
cases.append(case(bytes.fromhex('62F101') + rec(1, 0x1234, 1, 0, 0) + rec(6, 0x1FFD, 2, 3, 4) + rec(6, 0x1275, 2, 3, 4)))
cases.append(case(bytes.fromhex('62F101') + rec(1, 0x2222, 9, 9, 9) + rec(6, 0x3333, 36, 1, 1)))
cases.append(case(bytes.fromhex('62F101') + rec(3, 0x1, 1, 1, 1) + rec(1, 0x2, 2, 2, 2) + rec(6, 0x3F36, 3, 3, 3)))
# hardware recognised as iDrive 7 only with software 030: every id of MGU Plus's list, with 030 and with 036
for ident in diag.ID7_HWEL_030:
    for major in (30, 36):
        cases.append(case(bytes.fromhex('62F101') + rec(1, int(ident, 16), 1, 1, 4) + rec(6, 0x3F36, major, 16, 6)))
cases.append(case(b''))
cases.append(case(bytes.fromhex('0102030405')))
cases.append(case(bytes.fromhex('62F101') + b'\xff' * 20))
cases.append(case(bytes.fromhex('62F10101020304')))
# answers with something in front (not strict) and with a tail that is not a multiple of 8
for i in range(400):
    n = random.randrange(0, 12)
    body = b''.join(rec() for _ in range(n))
    pre = bytes(random.randrange(256) for _ in range(random.choice([0, 0, 0, 1, 2, 5])))
    tail = bytes(random.randrange(256) for _ in range(random.choice([0, 0, 0, 1, 3, 7])))
    if random.random() < 0.1:
        body = bytes(random.randrange(256) for _ in range(random.randrange(0, 60)))
    cases.append(case(pre + bytes.fromhex('62F101') + body + tail))

replies = []
for p in [b'', b'\x00\x00\x00\x32\x00\x11DIAGADR10BMWMAC001A37D5A1E4BMWVINWMWXR31060TEST123',
          b'\x00\x00\x00\x10\x00\x11BMWVINWBA1', b'no marker here', b'\x00B\x00MWVIN\x00ABC\x00DEF\xc3\xa9GHIJKLMNOPQRS',
          b'BMWVIN' + bytes(range(0x80, 0x95))]:
    replies.append({'data': p.hex(), 'vin': discovery.parse_reply(p)})

json.dump({'svk': cases, 'replies': replies}, open(sys.argv[2], 'w'), indent=1, ensure_ascii=False)
print(len(cases), 'svk cases,', len(replies), 'replies')
