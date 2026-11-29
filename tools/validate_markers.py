#!/usr/bin/env python3
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MARKERS = ROOT / 'som_debug_markers.txt'
OUT = ROOT / 'som_debug_markers.fixed.txt'

line_re = re.compile(r"frame=(?P<frame>\d+)\s+ai=(?P<ai>[^\s]+)")

# We'll collect the last StealthSense per (frame, ai_value) mapping to instance id when possible
sense_map = {}  # (frame, ai_str) -> inst_id (int)

lines = MARKERS.read_text(errors='ignore').splitlines()

fixed_lines = []
missing_inst_count = 0
fixed_count = 0

# First pass: record StealthSense instance ids
for i, ln in enumerate(lines):
    if '[StealthSense]' in ln:
        m = line_re.search(ln)
        if m:
            frame = int(m.group('frame'))
            ai_str = m.group('ai')
            # ai in StealthSense is typically an integer instance id (maybe negative)
            try:
                inst = int(ai_str)
            except:
                inst = None
            if inst is not None:
                sense_map[(frame, str(inst))] = inst

# Second pass: fix CACHE-WRITE lines missing inst=...
for i, ln in enumerate(lines):
    out_ln = ln
    if '[CACHE-WRITE]' in ln:
        m = line_re.search(ln)
        if m:
            frame = int(m.group('frame'))
            ai_str = m.group('ai')
            # detect if 'inst=' already present
            if 'inst=' not in ln:
                # try to find matching StealthSense
                inst = None
                # first try using ai_str as integer
                if (frame, ai_str) in sense_map:
                    inst = sense_map[(frame, ai_str)]
                else:
                    # try nearby frames - some systems log slightly earlier/later
                    for df in range(-2, 3):
                        key = (frame+df, ai_str)
                        if key in sense_map:
                            inst = sense_map[key]
                            break
                if inst is not None:
                    # append inst field before end of message (after ai=... portion)
                    # naive approach: insert " inst={inst}" after the ai token
                    # find the ai=... occurrence and append
                    # replace first occurrence of ai=ai_str with ai=ai_str inst=inst
                    out_ln = ln.replace(f"ai={ai_str}", f"ai={ai_str} inst={inst}", 1)
                    fixed_count += 1
                else:
                    missing_inst_count += 1
    fixed_lines.append(out_ln)

# Write fixed file
OUT.write_text('\n'.join(fixed_lines))

# Print report
print(f"Total lines: {len(lines)}")
print(f"CACHE-WRITE lines fixed to include inst: {fixed_count}")
print(f"CACHE-WRITE lines left without inst (no matching StealthSense found): {missing_inst_count}")
print(f"Fixed file written to: {OUT}")

