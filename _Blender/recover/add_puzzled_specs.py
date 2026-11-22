"""2026-11-22: add the "what was that?" reactions (RX_15-RX_18, FX_14) to ev_posture_build.py. Run once."""
import os

p = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "ev_posture_build.py")
t = open(p, encoding="utf8").read()
assert "RX_15_puzzled_tilt" not in t, "already added"

helper_anchor = "\n\nPOSTURES = {\n"
helper = '''

def _puzzled_neighbor(side):
    # "Did you follow that?" - a frown and a tilt at the speaker, a look across to the neighbour with the brows up,
    # then back to the speaker with the frown again and one small shake of the head.
    return P(
        length=7.4, hand={"F": side, "M": side}, hands=[], mouth="neutral",
        lean=lambda t: 1.5 * env(t, .4, 1.0, 1.6, 2.2),
        twist=lambda t: 6.0 * env(t, 1.7, 2.5, 3.9, 4.8),
        head=lambda t, e: dict(yaw_to_hand=32.0 * env(t, 1.6, 2.4, 3.8, 4.7)
                                           + 4.5 * math.sin(2 * math.pi * 1.0 * (t - 5.0)) * env(t, 5.0, 5.25, 5.9, 6.4),
                               pitch=-2.0 * env(t, 1.6, 2.4, 3.8, 4.7) - 2.5 * env(t, 4.7, 5.2, 6.2, 7.0),
                               roll_to_hand=-8.0 * env(t, .4, 1.0, 1.5, 2.0) + 3.0 * env(t, 1.6, 2.4, 3.8, 4.7)),
        face=P(base={}, events=[((0.4, 0.9, 1.4, 1.9), None, {"browDownLeft": .40, "browDownRight": .40, "eyeSquintLeft": .25,
                                                             "eyeSquintRight": .25}),
                                (1.45, 2.5, {"eyeToHand": .60}),
                                ((2.3, 2.8, 3.6, 4.1), None, {"eyeToHand": .25, "browInnerUp": .40, "browOuterUpLeft": .40,
                                                             "browOuterUpRight": .40, "mouthShrugLower": .20}),
                                (3.75, 4.05, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.9, 4.8, {"eyeToHand": -.30}),
                                ((4.6, 5.1, 6.1, 6.9), None, {"browDownLeft": .35, "browDownRight": .35, "mouthPressLeft": .35,
                                                             "mouthPressRight": .35})]),
        envelope=(0.4, 1.0, 6.0, 7.0))
'''
assert t.count(helper_anchor) == 1
t = t.replace(helper_anchor, helper + helper_anchor)

rx_anchor = "    # ---------------------------------------------------------------------------------------- face reactions\n"
rx = '''    # ------------------------------------------------------------------------- "what was that?" reactions
    # 15. "Huh?" - the head tips to one side and comes a little forward, one brow up and the other down, the lips
    #     part for a moment and close again. Not hostile: that did not add up, say it again.
    "RX_15_puzzled_tilt": P(
        length=5.0, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral", still=0.3,
        lean=lambda t: 2.5 * env(t, 0.5, 1.3, 3.0, 4.2),
        head=lambda t, e: dict(pitch=-2.0 * env(t, .45, 1.1, 3.0, 4.0) + 2.5 * bump(t, 1.0, 2.0),
                               yaw_to_hand=-5.0 * env(t, .5, 1.2, 3.0, 4.0),
                               roll_to_hand=12.0 * env(t, .45, 1.15, 3.0, 4.1)),
        face=P(base={}, events=[((0.4, 0.9, 2.9, 3.8), None, {"browOuterUpLeft": .55, "browInnerUp": .30, "browDownRight": .45,
                                                             "eyeSquintRight": .30, "eyeWideLeft": .12}),
                                ((0.9, 1.25, 1.7, 2.1), None, {"jawOpen": .10, "mouthFunnel": .06}),
                                ((2.0, 2.4, 3.2, 3.9), None, {"mouthPressLeft": .32, "mouthPressRight": .32, "mouthLeft": .12}),
                                (3.1, 3.4, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.45, 1.15, 3.0, 4.1)),
    # 16. A double take: the eyes had dropped to the desk; they come back up fast, the head following and coming
    #     forward with the brows up - "what was that?" - then the brows draw together while the look holds.
    "RX_16_double_take": P(
        length=5.6, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral",
        lean=lambda t: -1.0 * bump(t, 0.2, 1.1) + 4.0 * env(t, 1.15, 1.6, 3.4, 4.6),
        head=lambda t, e: dict(pitch=-9.0 * env(t, .25, .75, 1.05, 1.35) + 3.0 * env(t, 1.2, 1.5, 3.2, 4.2),
                               yaw_to_hand=7.0 * env(t, .25, .75, 1.05, 1.35),
                               roll_to_hand=3.0 * env(t, 1.5, 2.2, 3.4, 4.4)),
        face=P(base={}, events=[((0.2, 0.6, 1.0, 1.25), None, {"eyeLookDownLeft": .55, "eyeLookDownRight": .55, "eyeToHand": .25}),
                                ((1.1, 1.35, 1.9, 2.4), None, {"browInnerUp": .50, "browOuterUpLeft": .55, "browOuterUpRight": .55,
                                                               "eyeWideLeft": .40, "eyeWideRight": .40}),
                                (1.95, 2.2, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((2.0, 2.5, 3.4, 4.2), None, {"browDownLeft": .40, "browDownRight": .40, "eyeSquintLeft": .22,
                                                              "eyeSquintRight": .22, "mouthPressLeft": .28, "mouthPressRight": .28})]),
        envelope=(0.25, 0.8, 3.4, 4.6)),
    # 17. "Hmm, I am not so sure": the back goes into the chair, the chin tucks, the head tips, the mouth pulls to
    #     one side under a raised brow, and the shoulders give a small shrug before it all settles.
    "RX_17_lean_back_doubt": P(
        length=6.4, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral", still=0.3,
        lean=lambda t: -5.5 * env(t, 0.5, 1.6, 4.2, 5.6),
        shrug=lambda t: 1.6 * bump(t, 2.2, 3.4),
        head=lambda t, e: dict(pitch=-5.0 * env(t, .6, 1.5, 4.0, 5.3), yaw_to_hand=4.0 * env(t, .6, 1.5, 4.0, 5.3),
                               roll_to_hand=-7.0 * env(t, 1.1, 2.0, 4.0, 5.2)),
        face=P(base={}, events=[((0.7, 1.4, 3.9, 4.9), None, {"browOuterUpRight": .50, "browDownLeft": .35, "eyeSquintLeft": .28,
                                                             "mouthRight": .30, "mouthPressRight": .35, "mouthPressLeft": .20,
                                                             "mouthPucker": .12}),
                                (2.1, 3.3, {"mouthShrugLower": .30, "mouthShrugUpper": .12}),
                                (4.0, 4.3, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.6, 1.6, 4.1, 5.5)),
    # 18. Puzzled, then a look at the neighbour ("did you follow that?") and back with a small shake of the head.
    "RX_18_puzzled_neighbor_l": _puzzled_neighbor("l"),
    "RX_18_puzzled_neighbor_r": _puzzled_neighbor("r"),
'''
assert t.count(rx_anchor) == 1
t = t.replace(rx_anchor, rx + rx_anchor)

fx_anchor = "        envelope=(0.3, 0.75, 1.75, 2.2)),\n}\n"
fx = '''        envelope=(0.3, 0.75, 1.75, 2.2)),
    # 14. Puzzled, on the face only: the brows draw together with their inner ends up (it does not add up, not
    #     "I disagree"), a slight wrinkle beside the nose, one mouth corner pulled aside. One blink as it lets go.
    "FX_14_puzzled_frown": P(
        length=3.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.7, 2.2, 2.9), None, {"browDownLeft": .30, "browDownRight": .22, "browInnerUp": .26,
                                                             "eyeSquintLeft": .16, "eyeSquintRight": .12,
                                                             "noseSneerLeft": .12, "mouthLeft": .12, "mouthPressLeft": .16,
                                                             "mouthFrownRight": .12}),
                                (2.3, 2.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.7, 2.2, 2.9)),
}
'''
assert t.count(fx_anchor) == 1
t = t.replace(fx_anchor, fx)
old = '"FX_12", "FX_13"):'
assert t.count(old) == 1
t = t.replace(old, '"FX_12", "FX_13", "FX_14"):')
open(p, "w", encoding="utf8", newline="\n").write(t)
print("specs added")
