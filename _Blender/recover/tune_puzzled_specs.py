"""2026-11-22: the first builds of RX_15-RX_18 read too small from a seat away; raise tilt / lean by about a third."""
import os

p = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "ev_posture_build.py")
t = open(p, encoding="utf8").read()
swaps = [
    # RX_15 puzzled tilt
    ("lean=lambda t: 2.5 * env(t, 0.5, 1.3, 3.0, 4.2),", "lean=lambda t: 4.0 * env(t, 0.5, 1.3, 3.0, 4.2),"),
    ("roll_to_hand=12.0 * env(t, .45, 1.15, 3.0, 4.1)),", "roll_to_hand=16.0 * env(t, .45, 1.15, 3.0, 4.1)),"),
    # RX_16 double take
    ("lean=lambda t: -1.0 * bump(t, 0.2, 1.1) + 4.0 * env(t, 1.15, 1.6, 3.4, 4.6),", "lean=lambda t: -1.5 * bump(t, 0.2, 1.1) + 5.5 * env(t, 1.15, 1.6, 3.4, 4.6),"),
    ("pitch=-9.0 * env(t, .25, .75, 1.05, 1.35) + 3.0 * env(t, 1.2, 1.5, 3.2, 4.2),", "pitch=-12.0 * env(t, .25, .75, 1.05, 1.35) + 4.0 * env(t, 1.2, 1.5, 3.2, 4.2),"),
    # RX_17 lean back doubt
    ("lean=lambda t: -5.5 * env(t, 0.5, 1.6, 4.2, 5.6),", "lean=lambda t: -8.0 * env(t, 0.5, 1.6, 4.2, 5.6),"),
    ("shrug=lambda t: 1.6 * bump(t, 2.2, 3.4),", "shrug=lambda t: 2.2 * bump(t, 2.2, 3.4),"),
    ("pitch=-5.0 * env(t, .6, 1.5, 4.0, 5.3), yaw_to_hand=4.0 * env(t, .6, 1.5, 4.0, 5.3),", "pitch=-6.0 * env(t, .6, 1.5, 4.0, 5.3), yaw_to_hand=5.0 * env(t, .6, 1.5, 4.0, 5.3),"),
    ("roll_to_hand=-7.0 * env(t, 1.1, 2.0, 4.0, 5.2)),", "roll_to_hand=-10.0 * env(t, 1.1, 2.0, 4.0, 5.2)),"),
    # RX_18 puzzled neighbour
    ("roll_to_hand=-8.0 * env(t, .4, 1.0, 1.5, 2.0) + 3.0 * env(t, 1.6, 2.4, 3.8, 4.7)),", "roll_to_hand=-11.0 * env(t, .4, 1.0, 1.5, 2.0) + 3.0 * env(t, 1.6, 2.4, 3.8, 4.7)),"),
    ("lean=lambda t: 1.5 * env(t, .4, 1.0, 1.6, 2.2),", "lean=lambda t: 2.5 * env(t, .4, 1.0, 1.6, 2.2),"),
]
for old, new in swaps:
    assert t.count(old) == 1, (t.count(old), old)
    t = t.replace(old, new)
# in place, without truncating first: another process (a file search that memory-maps sources) can hold the file
with open(p, "r+", encoding="utf8", newline="\n") as f:
    f.write(t)
    f.truncate()
print("tuned", len(swaps))
