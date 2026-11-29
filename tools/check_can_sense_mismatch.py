#!/usr/bin/env python3
import re
from pathlib import Path

log = Path(__file__).resolve().parent.parent / 'Player.log'
if not log.exists():
    print('Player.log not found')
    raise SystemExit(1)

ss_re = re.compile(r"\[StealthSense\].*frame=(?P<frame>\d+) ai=(?P<ai>[^\s]+) inst=(?P<inst>-?\d+).*canSense=(?P<canSense>True|False)")
cache_re = re.compile(r"\[CACHE-WRITE\].*frame=(?P<frame>\d+) ai=(?P<ai>[^\s]+) inst=(?P<inst>-?\d+).*CanSense=(?P<canSense>True|False)")

sense_map = {}  # (frame, ai, inst) -> canSense (bool)

with log.open('r', errors='ignore') as f:
    for ln in f:
        m = ss_re.search(ln)
        if m:
            key = (int(m.group('frame')), m.group('ai'), int(m.group('inst')))
            sense_map[key] = m.group('canSense') == 'True'

mismatches = []
with log.open('r', errors='ignore') as f:
    for ln in f:
        m = cache_re.search(ln)
        if m:
            key = (int(m.group('frame')), m.group('ai'), int(m.group('inst')))
            cache_val = m.group('canSense') == 'True'
            sense_val = sense_map.get(key)
            if sense_val is not None and sense_val != cache_val:
                mismatches.append((key, sense_val, cache_val, ln.strip()))

print(f'Total mismatches: {len(mismatches)}')
for key, sense_val, cache_val, line in mismatches[:200]:
    frame, ai, inst = key
    print(f'frame={frame} ai={ai} inst={inst} StealthSense={sense_val} CACHE={cache_val} -> {line}')

if len(mismatches) > 200:
    print('...truncated')

