"""EV evaluative listening postures.

Each posture starts and ends on the BL_01 neutral listening loop of its gender and layers a lean, head work, hands
placed against the face / the table / the lap / the other arm, finger shapes and a serious "weighing it" face on top.

Hands
- Contacts are solved against the character's own head skin (BVH in head-bone space) and thigh surface.
- Fingers are posed by joint angle, measured in world space every frame: each joint's flexion (bend towards the palm,
  never backwards) is set to a target, the spread between fingers is scaled (fingers close together as they curl),
  and the thumb tip is aimed at a point on the hand (over the curled fingers, along the index finger, ...).
  Neighbouring fingers that come too close are spread again.
- Arms: the elbow direction is searched around the shoulder-wrist axis for the least forearm twist, so a hand turned
  over does not wring the forearm.

blender -b --python ev_posture_build.py -- <out.blend> <posture label> [F|M|FM]
"""
import bpy, math, os, re, sys, json
from mathutils import Vector, Matrix, Quaternion
from mathutils.bvhtree import BVHTree

sys.path.insert(0, r"D:\Github\ReHear\_Blender")
import claude_review_lib as L
from claude_review_lib import UP, FWD, LEFT, SIDE, ss, sms, clamp01

args = sys.argv[sys.argv.index("--") + 1:]
OUT, LABEL = args[0], args[1]
TAGS = list(args[2]) if len(args) > 2 else ["F", "M"]
FPS = 30
F4 = ("index", "middle", "ring", "pinky")
BACK = -FWD
TABLE_Z = 67.0           # table top in armature space (measured from ACT_09 note-taking forearms)
ELBOW_ON_TABLE = 4.3     # elbow joint centre above the table top when the elbow rests on it


def env(t, a0, a1, b0, b1):
    return sms((t - a0) / (a1 - a0)) * (1.0 - sms((t - b0) / (b1 - b0)))


def bump(t, a, b):
    if t <= a or t >= b: return 0.0
    return math.sin(math.pi * (t - a) / (b - a)) ** 2


# ------------------------------------------------------------------------------------------------ hand shapes
# flex: (knuckle, middle joint, end joint) degrees per finger; spread: absolute degrees at the knuckle, + towards the
# pinky side, relative to the finger's own metacarpal (fists and flat hands close up); thumb: (aim, knuckle, end flex)
SHAPES = {
    "point_up": dict(flex={"index": (6, 10, 6), "middle": (82, 98, 52), "ring": (86, 100, 54), "pinky": (88, 98, 50)},
                     spread={"index": 0, "middle": 0, "ring": -4, "pinky": -8}, thumb=("over_fingers", 20, 25)),
    "evaluate": dict(flex={"index": (2, 5, 3), "middle": (72, 84, 42), "ring": (84, 96, 52), "pinky": (86, 96, 50)},
                     spread={"index": 0, "middle": 0, "ring": -4, "pinky": -8}, thumb=("base", 10, 15)),
    "lip_hook": dict(flex={"index": (38, 62, 28), "middle": (80, 96, 50), "ring": (84, 98, 52), "pinky": (86, 96, 50)},
                     spread={"index": 2, "middle": 0, "ring": -4, "pinky": -8}, thumb=("base", 8, 12)),
    "wrap_mouth": dict(flex={"index": (10, 16, 10), "middle": (12, 18, 10), "ring": (16, 20, 10), "pinky": (20, 22, 12)},
                       spread={"index": 5, "middle": 0, "ring": -7, "pinky": -14}, thumb=("base", 6, 8)),
    "loose_fist": dict(flex={"index": (55, 78, 42), "middle": (64, 86, 46), "ring": (70, 90, 46), "pinky": (76, 90, 44)},
                       spread={"index": 3, "middle": 0, "ring": -3, "pinky": -7}, thumb=("along_index", 15, 20)),
    "knuckle_fist": dict(flex={"index": (66, 92, 48), "middle": (80, 98, 52), "ring": (84, 100, 52), "pinky": (86, 98, 50)},
                         spread={"index": 4, "middle": 0, "ring": -4, "pinky": -8}, thumb=("along_index", 20, 25)),
    "flat_together": dict(flex={"index": (8, 10, 5), "middle": (6, 8, 4), "ring": (8, 10, 5), "pinky": (10, 12, 6)},
                          spread={"index": 7, "middle": 0, "ring": -9, "pinky": -18}, thumb=("beside", 8, 8)),
    "cup": dict(flex={"index": (42, 48, 26), "middle": (46, 52, 28), "ring": (48, 52, 28), "pinky": (50, 50, 26)},
                spread={"index": 6, "middle": 0, "ring": -6, "pinky": -10}, thumb=("along_index", 10, 12)),
    "rest_under": dict(flex={"index": (18, 24, 12), "middle": (20, 26, 12), "ring": (22, 28, 14), "pinky": (25, 28, 14)},
                       spread={"index": 4, "middle": 0, "ring": -6, "pinky": -12}, thumb=("base", 0, 0)),
    "rest_over": dict(flex={"index": (10, 14, 8), "middle": (12, 15, 8), "ring": (14, 16, 9), "pinky": (16, 18, 10)},
                      spread={"index": 6, "middle": 0, "ring": -8, "pinky": -15}, thumb=("base", 0, 0)),
    "relaxed": dict(flex={"index": (26, 36, 20), "middle": (32, 42, 22), "ring": (36, 44, 24), "pinky": (40, 44, 24)},
                    spread={"index": 3, "middle": 0, "ring": -4, "pinky": -8}, thumb=("base", 0, 0)),
    "hair_fingers": dict(flex={"index": (12, 18, 10), "middle": (14, 20, 10), "ring": (34, 42, 24), "pinky": (42, 46, 24)},
                         spread={"index": 4, "middle": 0, "ring": -4, "pinky": -9}, thumb=("base", 0, 0)),
    "claw": dict(flex={"index": (26, 46, 30), "middle": (28, 50, 32), "ring": (30, 50, 32), "pinky": (34, 48, 30)},
                 spread={"index": -3, "middle": 0, "ring": 4, "pinky": 9}, thumb=("base", 0, 0)),
    "nails_out": dict(flex={"index": (10, 8, 5), "middle": (8, 6, 4), "ring": (10, 8, 5), "pinky": (14, 10, 6)},
                      spread={"index": 2, "middle": 0, "ring": -2, "pinky": -4}, thumb=("base", 0, 0)),
    "half_fist": dict(flex={"index": (40, 52, 28), "middle": (44, 56, 30), "ring": (48, 58, 30), "pinky": (52, 56, 28)},
                      spread={"index": 4, "middle": 0, "ring": -5, "pinky": -10}, thumb=("along_index", 10, 12)),
    "tuck_hair": dict(flex={"index": (42, 46, 24), "middle": (44, 48, 24), "ring": (56, 60, 30), "pinky": (62, 60, 30)},
                      spread={"index": 3, "middle": 0, "ring": -4, "pinky": -9}, thumb=("base", 0, 0)),
    "scratch": dict(flex={"index": (44, 56, 30), "middle": (46, 58, 32), "ring": (48, 58, 32), "pinky": (52, 56, 30)},
                    spread={"index": 4, "middle": 0, "ring": -5, "pinky": -10}, thumb=("base", 0, 0)),
    "drape": dict(flex={"index": (24, 30, 16), "middle": (26, 32, 16), "ring": (28, 32, 16), "pinky": (30, 32, 16)},
                  spread={"index": 5, "middle": 0, "ring": -6, "pinky": -11}, thumb=("base", 6, 8)),
    "show_nails": dict(flex={"index": (46, 58, 30), "middle": (50, 60, 30), "ring": (52, 60, 30), "pinky": (54, 58, 28)},
                       spread={"index": 4, "middle": 0, "ring": -4, "pinky": -8}, thumb=("base", 6, 8)),
    "pick": dict(flex={"index": (40, 44, 22), "middle": (58, 66, 34), "ring": (62, 68, 34), "pinky": (64, 66, 32)},
                 spread={"index": 2, "middle": 0, "ring": -4, "pinky": -8}, thumb=("along_index", 14, 16)),
    "speak": dict(flex={"index": (10, 16, 9), "middle": (20, 28, 15), "ring": (28, 36, 19), "pinky": (34, 40, 21)},
                  spread={"index": 4, "middle": 0, "ring": -5, "pinky": -10}, thumb=("base", 0, 0)),
    "interlace": dict(flex={"index": (74, 58, 24), "middle": (76, 60, 26), "ring": (78, 60, 26), "pinky": (80, 58, 24)},
                      spread={"index": -9, "middle": -3, "ring": 4, "pinky": 11}, thumb=("clasp", 10, 12)),
}


SMILE_SHAPES = ("mouthSmileLeft", "mouthSmileRight", "mouthDimpleLeft", "mouthDimpleRight", "cheekSquintLeft", "cheekSquintRight")
SERIOUS_MOUTH = {"F": {"mouthFrownLeft": .42, "mouthFrownRight": .42, "mouthShrugUpper": .06},
                 "M": {"mouthFrownLeft": .34, "mouthFrownRight": .34, "mouthShrugUpper": .05}}


def P(**k): return k


def _neighbor_glance(side):
    return P(
        length=6.4, hand={"F": side, "M": side}, hands=[], mouth="neutral",
        lean=lambda t: 0.0,
        twist=lambda t: 7.0 * env(t, .7, 1.6, 3.4, 4.4),
        head=lambda t, e: dict(yaw_to_hand=34.0 * env(t, .6, 1.5, 3.3, 4.3),
                               pitch=-2.0 * env(t, .6, 1.5, 3.3, 4.3) - 4.5 * bump(t, 2.1, 3.0),
                               roll_to_hand=3.0 * env(t, .6, 1.5, 3.3, 4.3)),
        face=P(base={}, events=[(0.35, 1.5, {"eyeToHand": .60}),
                                ((1.3, 1.8, 2.9, 3.4), None, {"eyeToHand": .25, "browInnerUp": .22, "browOuterUpLeft": .25,
                                                             "browOuterUpRight": .25}),
                                ((1.8, 2.2, 3.0, 3.5), None, {"mouthPressLeft": .40, "mouthPressRight": .40}),
                                (3.1, 3.4, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.2, 4.2, {"eyeToHand": -.30})]),
        envelope=(0.6, 1.5, 3.4, 4.4))


def _puzzled_neighbor(side):
    # "Did you follow that?" - a frown and a tilt at the speaker, a look across to the neighbour with the brows up,
    # then back to the speaker with the frown again and one small shake of the head.
    return P(
        length=7.4, hand={"F": side, "M": side}, hands=[], mouth="neutral",
        lean=lambda t: 2.5 * env(t, .4, 1.0, 1.6, 2.2),
        twist=lambda t: 6.0 * env(t, 1.7, 2.5, 3.9, 4.8),
        head=lambda t, e: dict(yaw_to_hand=32.0 * env(t, 1.6, 2.4, 3.8, 4.7)
                                           + 4.5 * math.sin(2 * math.pi * 1.0 * (t - 5.0)) * env(t, 5.0, 5.25, 5.9, 6.4),
                               pitch=-2.0 * env(t, 1.6, 2.4, 3.8, 4.7) - 2.5 * env(t, 4.7, 5.2, 6.2, 7.0),
                               roll_to_hand=-11.0 * env(t, .4, 1.0, 1.5, 2.0) + 3.0 * env(t, 1.6, 2.4, 3.8, 4.7)),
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


POSTURES = {
    # 1. The "critical evaluation" hand: index finger up along the cheek, the other fingers curled under the chin with
    #    the thumb over them, the other hand under that elbow. Eyes narrow on the speaker; a slow small head tilt.
    "EV_01_evaluating_cheek": P(
        length=8.6, hand={"F": "r", "M": "l"},
        hands=[P(side="T", kind="face", a=("index_tip", "cheekmid", (0.0, 0.0, 0.0), 0.85),
                 b=("index_01", "chin", (-0.6, 0.6, -3.2)), palm=(0.0, -0.15, 1.0),
                 thumb_at=("under_chin", (-1.0, 0.0, 0.0)), elbow=(0.02, 0.82, 0.58),
                 shape="evaluate", win=(0.55, 1.95, 6.7, 8.1)),
               P(side="S", kind="cup", shape="cup", win=(0.85, 2.1, 6.5, 8.0))],
        lean=lambda t: 0.0,
        head=lambda t, e: dict(pitch=-2.0 * e, roll=3.0 * e + 3.5 * bump(t, 3.4, 6.0), yaw=1.5 * bump(t, 3.4, 6.0)),
        face=P(base={"browDownLeft": .26, "browDownRight": .22, "eyeSquintLeft": .30, "eyeSquintRight": .28,
                     "mouthPressLeft": .16, "mouthPressRight": .16, "mouthRollLower": .08, "cheekSquintLeft": .05,
                     "cheekSquintRight": .05},
               events=[(3.6, 5.2, {"eyeLookDownLeft": .22, "eyeLookDownRight": .22, "browDownLeft": .08})]),
        envelope=(0.4, 1.8, 6.6, 8.2)),
    # 2. Stroking the chin with a loose fist while deciding: two slow strokes, a single slow "hm" nod at the end.
    "EV_02_chin_stroke": P(
        length=9.0, hand={"F": "l", "M": "r"},
        hands=[P(side="T", kind="face", a=("index_02", "chin", (0.6, 0.5, 0.0), 0.9),
                 b=("index_01", "chin", (-1.2, -0.3, -3.6)), wrist=(-0.80, 0.40, -0.45),
                 thumb_at=("under_chin", (-0.9, 0.3, 0.6)), elbow=(0.12, 0.78, 0.62),
                 shape="loose_fist", win=(0.6, 1.9, 7.0, 8.5),
                 stroke=lambda t: -1.6 * bump(t, 2.2, 3.8) - 1.6 * bump(t, 4.1, 5.7))],
        lean=lambda t: 2.0 * env(t, .5, 2.0, 7.0, 8.6),
        head=lambda t, e: dict(pitch=-4.0 * e - 5.5 * bump(t, 6.0, 7.1), roll=-1.5 * e, yaw=-2.0 * e),
        face=P(base={"browDownLeft": .30, "browDownRight": .30, "eyeSquintLeft": .20, "eyeSquintRight": .22,
                     "mouthPressLeft": .12, "mouthPressRight": .12, "mouthShrugLower": .14,
                     "eyeLookUpLeft": .16, "eyeLookUpRight": .16},
               events=[(5.9, 7.2, {"mouthShrugLower": .10, "eyeSquintLeft": .06, "eyeSquintRight": .06})]),
        envelope=(0.4, 1.9, 7.0, 8.7)),
    # 3. The knuckle of a closed hand against the lips: thinking it over, the eyes drop away to the side and come back.
    "EV_03_finger_to_lips": P(
        length=8.2, hand={"F": "r", "M": "r"},
        hands=[P(side="T", kind="face", a=("index_02", "lips", (-0.5, 0.2, -1.6), 0.95),
                 b=("index_tip", "lips", (-0.7, -0.3, 1.6)), wrist=(-0.82, 0.30, -0.48),
                 thumb_at=("under_chin", (-1.0, 0.0, -0.6)), elbow=(0.06, 0.80, 0.60),
                 shape="lip_hook", win=(0.5, 1.8, 6.4, 7.8))],
        lean=lambda t: 1.5 * env(t, .5, 2.0, 6.4, 8.0),
        head=lambda t, e: dict(pitch=-1.5 * e - 5.0 * bump(t, 2.3, 5.0), yaw=7.0 * bump(t, 2.3, 5.0), roll=1.5 * e),
        face=P(base={"mouthRollLower": .18, "mouthPressLeft": .14, "mouthPressRight": .14, "browDownLeft": .20,
                     "browDownRight": .22, "eyeSquintLeft": .14, "eyeSquintRight": .14},
               events=[(2.3, 5.0, {"eyeLookDownLeft": .40, "eyeLookDownRight": .40, "eyeLookOutLeft": .30,
                                    "eyeLookInRight": .30, "eyeSquintLeft": -.08, "eyeSquintRight": -.08}),
                       (5.0, 6.6, {"eyeSquintLeft": .14, "eyeSquintRight": .14})]),
        envelope=(0.4, 1.7, 6.4, 7.9)),
    # 4. Elbows on the table, fingers interlaced, the chin resting on the clasped hands, looking at the speaker.
    "EV_04_chin_on_clasped_hands": P(
        length=9.0, hand={"F": "r", "M": "l"},
        hands=[P(side="T", kind="clasp", shape="interlace", win=(0.6, 2.2, 6.9, 8.5)),
               P(side="S", kind="clasp", shape="interlace", win=(0.6, 2.2, 6.9, 8.5))],
        lean="clasp",
        head=lambda t, e: dict(pitch=-3.0 * e + 3.0 * bump(t, 4.2, 5.6), roll=1.5 * bump(t, 4.2, 6.2), yaw=0.0),
        face=P(base={"browDownLeft": .28, "browDownRight": .26, "eyeSquintLeft": .26, "eyeSquintRight": .26,
                     "mouthPressLeft": .18, "mouthPressRight": .18, "eyeLookUpLeft": .10, "eyeLookUpRight": .10},
               events=[(4.0, 5.6, {"browDownLeft": .08, "browDownRight": .06})]),
        envelope=(0.5, 2.2, 6.9, 8.6)),
    # 5. Sitting back, one arm across the body holding the other elbow, the knuckles of a loosely closed hand resting
    #    against the mouth; the head tilts slowly while weighing it.
    "EV_05_lean_back_weigh": P(
        length=9.0, hand={"F": "l", "M": "r"},
        hands=[P(side="T", kind="face", a=("index_02", "lips", (-0.3, 0.3, -0.3), 0.95),
                 b=("index_01", "lips", (-2.2, 0.6, -3.4)), wrist=(-0.84, 0.36, -0.40),
                 elbow=(0.02, 0.82, 0.58), shape="loose_fist", win=(0.7, 2.1, 7.0, 8.5)),
               P(side="S", kind="cup", shape="cup", win=(0.95, 2.3, 6.8, 8.4))],
        lean=lambda t: -6.0 * env(t, .4, 2.4, 6.9, 8.8),
        head=lambda t, e: dict(pitch=1.0 * e, roll=-5.5 * bump(t, 3.0, 6.6), yaw=3.0 * bump(t, 3.0, 6.6)),
        face=P(base={"browDownLeft": .18, "browDownRight": .24, "eyeSquintLeft": .30, "eyeSquintRight": .30,
                     "mouthPucker": .10, "mouthPressLeft": .14, "mouthPressRight": .14},
               events=[(3.2, 6.2, {"browDownRight": .10, "eyeLookDownLeft": .10, "eyeLookDownRight": .10})]),
        envelope=(0.5, 2.2, 7.0, 8.7)),
    # 6. Leaning in with the hands loosely together on the thighs: close scrutiny, one slow nod.
    "EV_06_lean_in_clasped": P(
        length=8.6, hand={"F": "l", "M": "r"},
        hands=[P(side="T", kind="lap", lap=(4.5, 0.62), clear=1.9, shape="rest_under", win=(0.6, 2.1, 6.6, 8.2)),
               P(side="S", kind="onhand", shape="rest_over", win=(0.8, 2.3, 6.4, 8.0))],
        lean=lambda t: 11.0 * env(t, .5, 2.4, 6.5, 8.4),
        head=lambda t, e: dict(pitch=-2.0 * e - 5.0 * bump(t, 4.8, 5.9), roll=0.0, yaw=0.0),
        face=P(base={"browDownLeft": .26, "browDownRight": .24, "eyeSquintLeft": .32, "eyeSquintRight": .30,
                     "mouthPressLeft": .18, "mouthPressRight": .18, "eyeLookUpLeft": .08, "eyeLookUpRight": .08},
               events=[(4.6, 6.0, {"mouthPressLeft": .06, "mouthPressRight": .06})]),
        envelope=(0.5, 2.2, 6.6, 8.3)),
    # 7. No hands: sits up a little and goes very still, staring straight at the speaker; a slow nod at the end.
    "EV_07_still_scrutiny": P(
        length=8.0, hand={"F": "r", "M": "l"}, hands=[], still=0.75,
        lean=lambda t: -4.0 * env(t, .4, 1.8, 6.4, 7.8),
        head=lambda t, e: dict(pitch=-4.0 * e - 7.0 * bump(t, 5.3, 6.7), roll=0.0, yaw=0.0),
        face=P(base={"browDownLeft": .34, "browDownRight": .34, "eyeSquintLeft": .32, "eyeSquintRight": .32,
                     "mouthPressLeft": .24, "mouthPressRight": .24, "mouthRollLower": .10,
                     "eyeLookUpLeft": .10, "eyeLookUpRight": .10},
               events=[(5.4, 6.7, {"mouthPressLeft": .06, "mouthPressRight": .06, "eyeSquintLeft": .05})]),
        envelope=(0.3, 1.6, 6.4, 7.9)),
    # 8. No hands: lips pushed to one side, uneven brows, a glance off to the slide, a slow head tilt back.
    "EV_08_hmm_tilt": P(
        length=8.2, hand={"F": "r", "M": "l"}, hands=[], still=0.2,
        lean=lambda t: 0.0,
        head=lambda t, e: dict(yaw=13.0 * bump(t, 1.2, 3.6), pitch=-3.0 * bump(t, 1.2, 3.6),
                               roll=8.0 * env(t, 3.4, 4.9, 6.5, 7.9)),
        face=P(base={"mouthLeft": .14, "mouthPucker": .22, "mouthPressLeft": .10, "mouthPressRight": .10,
                     "browDownLeft": .36, "browDownRight": .22, "eyeSquintLeft": .20, "eyeSquintRight": .17},
               events=[(1.2, 3.6, {"eyeLookOutLeft": .45, "eyeLookInRight": .45})]),
        envelope=(0.5, 1.6, 6.6, 8.0)),
    # ---------------------------------------------------------------------------------------- off-task motions
    # What a listener does when attention has drifted: short, ordinary, never aimed at the speaker.
    # 1. A look at the watch: the left forearm comes up across the chest, the eyes go down to the wrist.
    "DX_01_watch_check": P(
        length=5.6, hand={"F": "l", "M": "l"}, mouth="neutral",
        hands=[P(side="T", kind="body", at=("spine_05", (-2.0, 21.0, -12.0)), contact="wrist",
                 points=(-0.78, 0.30, 0.55), palm=(0.15, 0.45, -0.88), elbow=(0.50, 0.35, 0.80),
                 shape="half_fist", win=(0.45, 1.5, 3.5, 4.9))],
        lean=lambda t: 2.0 * env(t, .5, 1.6, 3.5, 5.0),
        head=lambda t, e: dict(pitch=-21.0 * env(t, .7, 1.6, 3.3, 4.3), roll=0.0, yaw_to_hand=2.0 * env(t, .7, 1.6, 3.3, 4.3)),
        face=P(base={"eyeLookDownLeft": .30, "eyeLookDownRight": .30},
               events=[(1.0, 3.9, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35, "eyeBlinkLeft": .12, "eyeBlinkRight": .12})]),
        envelope=(0.6, 1.5, 3.4, 4.5)),
    # 2. Rubbing a tired eye.
    "DX_02_eye_rub": P(
        length=6.4, hand={"F": "r", "M": "l"}, mouth="neutral",
        # the knuckle of a loosely closed hand rubs the eye on its own side in small circles; the head bows a little
        hands=[P(side="T", kind="face", a=("index_02", "eye", (0.0, 0.4, 0.0), 1.0),
                 b=("index_01", "eye", (-2.2, 0.7, -3.0)), wrist=(-0.84, 0.36, -0.40),
                 elbow=(0.04, 0.82, 0.58), shape="loose_fist", win=(0.5, 1.7, 4.0, 5.4),
                 move=lambda t: (0.55 * math.sin(2 * math.pi * 2.0 * (t - 1.8)) * env(t, 1.8, 2.0, 3.5, 3.8), 0.0,
                                 0.65 * math.cos(2 * math.pi * 2.0 * (t - 1.8)) * env(t, 1.8, 2.0, 3.5, 3.8)))],
        lean=lambda t: 0.0,
        head=lambda t, e: dict(pitch=-7.0 * env(t, .8, 1.8, 3.8, 5.0), roll_to_hand=4.0 * env(t, .8, 1.8, 3.8, 5.0), yaw=0.0),
        face=P(base={}, events=[(1.3, 4.3, {"eyeBlinkLeft": .92, "eyeBlinkRight": .92, "eyeSquintLeft": .25, "eyeSquintRight": .25,
                                             "browDownLeft": .15, "browDownRight": .15}),
                                (4.6, 4.9, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (5.2, 5.5, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.6, 1.7, 4.0, 5.3)),
    # 3. A hand to the hair. She runs two fingertips back over the ear, twice, tucking the hair behind it; he
    #    scratches the side of the head above the ear with the fingertips, the knuckles standing off the head.
    "DX_03_hair_touch": P(
        length=5.8, hand={"F": "r", "M": "r"}, mouth="neutral",
        hands={"F": [P(side="T", kind="face", a=("index_tip", "ear", (2.6, 2.2, 0.0), 1.8),
                       b=("index_01", "ear", (-2.6, 6.2, -1.6)), palm=(0.0, 0.0, 1.0), elbow=(0.50, 0.55, 0.66),
                       shape="hair_fingers", win=(0.4, 1.5, 3.7, 5.0),
                       move=lambda t: tuple(v * (sms((t - 1.5) / .8) - .7 * sms((t - 2.3) / .5) + .7 * sms((t - 2.8) / .6))
                                            for v in (-3.2, -5.5, 0.0)))],
               "M": [P(side="T", kind="face", a=("middle_tip", "ear", (6.0, -1.0, 0.0), 1.6),
                       b=("middle_01", "ear", (2.2, 2.4, -4.6)), palm=(0.0, 0.0, 1.0), elbow=(0.55, 0.50, 0.66),
                       shape="claw", win=(0.4, 1.6, 3.6, 5.0),
                       move=lambda t: (1.1 * math.sin(2 * math.pi * 2.6 * (t - 1.7)) * env(t, 1.7, 1.9, 3.2, 3.5), 0.0, 0.0),
                       wiggle=lambda t: {nm: 9.0 * math.sin(2 * math.pi * 2.6 * (t - 1.7)) * env(t, 1.7, 1.9, 3.2, 3.5)
                                         for nm in ("index", "middle", "ring", "pinky")})]},
        lean=lambda t: 0.0,
        head=lambda t, e: dict(pitch=-3.0 * e, roll_to_hand=5.0 * e, yaw_to_hand=-4.0 * e),
        face=P(base={"eyeLookDownLeft": .12, "eyeLookDownRight": .12}, events=[]),
        envelope=(0.5, 1.5, 3.7, 4.9)),
    # 4. Slumped onto a fist: elbow on the table, the cheek resting on the knuckles, heavy eyes, the gaze drifting.
    "DX_04_cheek_slump": P(
        length=10.0, hand={"F": "l", "M": "r"}, mouth="neutral",
        hands=[P(side="T", kind="prop", anchor=("jaw", (2.0, 1.0, 0.0)), clear=1.9, contact="knuckle",
                 elbow_out=5.0, elbow_y=-19.0, shape="knuckle_fist", win=(0.8, 2.7, 7.6, 9.4))],
        lean="table", sway=lambda t: 9.0 * env(t, .8, 2.8, 7.5, 9.4),
        head=lambda t, e: dict(pitch=-3.0 * e, roll_to_hand=17.0 * e, yaw_to_hand=-4.0 * e + 4.0 * bump(t, 4.2, 6.8)),
        face=P(base={"eyeBlinkLeft": .30, "eyeBlinkRight": .30, "eyeLookDownLeft": .10, "eyeLookDownRight": .10},
               events=[(4.2, 6.8, {"eyeToHand": .30}), (6.0, 6.5, {"eyeBlinkLeft": .5, "eyeBlinkRight": .5})]),
        envelope=(0.8, 2.6, 7.6, 9.3)),
    # 5. Looking at the fingernails. She holds the hand out palm down with the fingers stretched; he turns a loose
    #    fist towards himself. The eyes stay on the hand, the fingers fidget, one glance back up at the speaker.
    "DX_05_nail_check": P(
        length=7.6, hand={"F": "l", "M": "r"}, mouth="neutral",
        hands={"F": [P(side="T", kind="body", at=("spine_05", (-1.0, 23.0, -16.0)), contact="knuckle",
                       points=(-0.30, 0.55, 0.78), palm=(0.0, -0.80, 0.60), elbow=(0.45, 0.30, 0.84),
                       shape="show_nails", win=(0.5, 1.8, 5.6, 7.1),
                       wiggle=lambda t: {"index": 8.0 * bump(t, 2.4, 3.1), "middle": 8.0 * bump(t, 2.7, 3.4),
                                         "ring": 8.0 * bump(t, 3.0, 3.7), "pinky": 9.0 * bump(t, 3.3, 4.0)})],
               "M": [P(side="T", kind="body", at=("spine_05", (-2.0, 25.0, -15.0)), contact="knuckle",
                       points=(-0.35, 0.60, 0.72), palm=(0.0, -0.75, 0.65), elbow=(0.45, 0.30, 0.84),
                       shape="show_nails", win=(0.5, 1.8, 5.6, 7.1),
                       wiggle=lambda t: {nm: 7.0 * math.sin(2 * math.pi * 1.2 * t + i) * env(t, 2.2, 2.6, 5.0, 5.4)
                                         for i, nm in enumerate(("index", "middle", "ring", "pinky"))})]},
        lean=lambda t: 1.5 * env(t, .6, 1.9, 5.6, 7.1),
        head=lambda t, e: dict(pitch=-17.0 * env(t, .7, 1.9, 5.3, 6.6) + 14.0 * bump(t, 3.9, 5.0), roll=0.0,
                               yaw_to_hand=3.0 * env(t, .7, 1.9, 5.3, 6.6)),
        face=P(base={"eyeLookDownLeft": .30, "eyeLookDownRight": .30},
               events=[(3.9, 5.0, {"eyeLookDownLeft": -.30, "eyeLookDownRight": -.30, "eyeLookUpLeft": .10, "eyeLookUpRight": .10})]),
        envelope=(0.7, 1.9, 5.5, 6.8)),
    # 6. Looking around the room: the eyes lead, the head and shoulders follow to one side, then the other.
    "DX_06_look_around": P(
        length=7.2, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral",
        lean=lambda t: 0.0,
        twist=lambda t: 9.0 * env(t, .5, 1.5, 2.9, 3.7) - 5.0 * env(t, 3.7, 4.5, 5.3, 6.3),
        head=lambda t, e: dict(yaw_to_hand=38.0 * env(t, .4, 1.4, 2.9, 3.7) - 24.0 * env(t, 3.7, 4.5, 5.3, 6.4),
                               pitch=3.0 * bump(t, .4, 3.7) - 2.0 * bump(t, 3.7, 6.4), roll=0.0),
        face=P(base={}, events=[(0.25, 1.5, {"eyeToHand": .55}), (3.5, 4.5, {"eyeToHand": -.50}),
                                (2.0, 2.3, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8})]),
        envelope=(0.4, 1.3, 5.6, 6.6)),
    # ------------------------------------------------------------------------------------ evaluative reactions
    # 1. Writing: the pen stops on the paper, the eyes come up first, then the head; a look at the speaker, back
    #    down, and the writing goes on along the same line (the writing loop is paused, not restarted).
    "RX_01_pen_pause_look": P(
        length=6.4, hand={"F": "r", "M": "r"}, hands=[], mouth="neutral", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        base_time=lambda t: t - _pause(t, 0.8, 3.9, 0.45),
        lean=lambda t: -5.0 * env(t, 1.2, 1.9, 3.2, 4.0),
        head=lambda t, e: dict(pitch=31.0 * env(t, 1.15, 1.75, 3.2, 3.85), yaw=0.0, roll=1.5 * env(t, 1.15, 1.75, 3.2, 3.85)),
        face=P(base={}, events=[(0.85, 1.75, {"eyeLookUpLeft": .55, "eyeLookUpRight": .55}),
                                (1.3, 3.5, {"browInnerUp": .10, "eyeWideLeft": .08, "eyeWideRight": .08}),
                                (1.65, 1.9, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.2, 3.9, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.9, 1.7, 3.3, 4.0)),
    # 2. Typing: the hands stop, one stays on the keys and the other lifts off; the eyes go from the laptop to the
    #    slide on the wall, back to the laptop, to the slide once more - comparing - and the typing picks up again.
    "RX_02_typing_compare": P(
        length=7.6, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral", base="ACT_01_LaptopTyping",
        base_start={"F": 1.0, "M": 2.4},
        base_time=lambda t: t - _pause(t, 0.7, 5.6, 0.4),
        # the typing face (eyes down and narrowed, jaw set) is let go while the eyes are on the slide and comes back
        # with each look at the laptop
        face_release=lambda t: max(env(t, 0.85, 1.4, 2.4, 2.9), env(t, 3.45, 4.0, 4.7, 5.2)),
        hand_lift={"T": lambda t: (0.0, 3.5 * env(t, 0.9, 1.5, 5.2, 5.8), 5.0 * env(t, 0.9, 1.5, 5.2, 5.8))},
        lean=lambda t: -2.5 * env(t, 1.0, 1.7, 4.9, 5.6),
        head=lambda t, e: dict(pitch=25.0 * (env(t, 1.0, 1.55, 2.5, 2.95) + env(t, 3.6, 4.1, 4.8, 5.3)),
                               yaw_to_hand=-5.0 * (env(t, 1.0, 1.55, 2.5, 2.95) + env(t, 3.6, 4.1, 4.8, 5.3)), roll=0.0),
        face=P(base={"browDownLeft": .16, "browDownRight": .16, "eyeSquintLeft": .12, "eyeSquintRight": .12},
               events=[(0.8, 1.5, {"eyeLookUpLeft": .5, "eyeLookUpRight": .5}), (2.3, 2.9, {"eyeLookDownLeft": .15, "eyeLookDownRight": .15}),
                       (3.4, 4.0, {"eyeLookUpLeft": .5, "eyeLookUpRight": .5}), (4.7, 5.3, {"eyeLookDownLeft": .15, "eyeLookDownRight": .15}),
                       (2.95, 3.15, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8})]),
        envelope=(0.9, 1.6, 5.0, 5.7)),
    # 3. Hands on the knees, working it through: brows drawn, the eyes on one point of the slide and then another,
    #    then - lips closed - back to the speaker.
    "RX_03_slide_crosscheck": P(
        length=8.0, hand={"F": "r", "M": "l"}, hands=[], still=0.5,
        lean=lambda t: 3.5 * env(t, 0.5, 1.6, 6.2, 7.6),
        head=lambda t, e: dict(pitch=9.0 * env(t, 0.7, 1.4, 2.6, 3.0) + 5.0 * env(t, 3.0, 3.4, 4.5, 5.1) - 2.0 * env(t, 5.1, 5.7, 6.4, 7.4),
                               yaw_to_hand=11.0 * env(t, 0.7, 1.4, 2.6, 3.0) + 3.0 * env(t, 3.0, 3.4, 4.5, 5.1),
                               roll_to_hand=2.5 * env(t, 3.0, 3.6, 6.0, 7.2)),
        face=P(base={"browDownLeft": .34, "browDownRight": .34, "eyeSquintLeft": .26, "eyeSquintRight": .26,
                     "mouthPressLeft": .20, "mouthPressRight": .20},
               events=[(0.5, 1.4, {"eyeLookUpLeft": .25, "eyeLookUpRight": .25, "eyeToHand": .35}),
                       (2.8, 3.4, {"eyeToHand": -.30, "eyeLookDownLeft": .12, "eyeLookDownRight": .12}),
                       (2.9, 3.1, {"eyeBlinkLeft": .7, "eyeBlinkRight": .7}),
                       (5.0, 6.6, {"mouthRollLower": .14, "mouthPressLeft": .10, "mouthPressRight": .10})]),
        envelope=(0.5, 1.5, 6.2, 7.5)),
    # 4. The moment it is accepted: a small breath in, then the shoulders come down and the back settles, the gaze
    #    stays on the speaker, one small nod.
    "RX_04_tension_release": P(
        length=5.8, hand={"F": "r", "M": "l"}, hands=[], mouth="keep",
        shrug=lambda t: 1.5 * bump(t, 0.15, 1.35) - 3.0 * env(t, 0.95, 2.1, 3.9, 5.4),
        lean=lambda t: 2.0 * bump(t, 0.15, 1.35) - 4.5 * env(t, 0.95, 2.2, 3.9, 5.4),
        head=lambda t, e: dict(pitch=2.0 * bump(t, 0.15, 1.25) - 7.5 * bump(t, 1.6, 2.7), yaw=0.0, roll=0.0),
        face=P(base={"browInnerUp": .08}, events=[(0.2, 1.1, {"browDownLeft": .12, "browDownRight": .12, "eyeSquintLeft": .10, "eyeSquintRight": .10}),
                                                  (1.5, 1.8, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                                  (1.6, 3.8, {"mouthSmileLeft": .07, "mouthSmileRight": .07})]),
        envelope=(1.0, 2.0, 3.6, 4.9)),
    # 5. About to cut in, then thinking better of it: a breath in, the body comes forward, a hand starts up and the
    #    lips part - and the listener lets it go: lips closed, the hand back down, settling back.
    "RX_05_almost_interject": P(
        length=6.2, hand={"F": "r", "M": "r"}, mouth="neutral",
        # the forearm swings up from the elbow, the hand carrying on along it, open, the index a little ahead
        hands=[P(side="T", kind="body", at=("spine_05", (11.0, 30.0, -11.0)), contact="knuckle",
                 points=(-0.18, 0.89, 0.42), palm=(-0.85, -0.05, -0.52), elbow=(0.45, 0.30, 0.84),
                 shape="speak", pole_fixed=True, win=(0.7, 1.6, 2.5, 3.9))],
        shrug=lambda t: 1.4 * bump(t, 0.3, 1.9),
        lean=lambda t: 5.5 * env(t, 0.5, 1.5, 2.6, 4.2) - 2.0 * bump(t, 3.6, 5.8),
        head=lambda t, e: dict(pitch=4.0 * env(t, .5, 1.4, 2.3, 3.0) - 5.0 * bump(t, 3.0, 4.4), yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.6, 1.2, 2.3, 3.0), None, {"browInnerUp": .30, "browOuterUpLeft": .18, "browOuterUpRight": .18,
                                                             "eyeWideLeft": .12, "eyeWideRight": .12}),
                                ((1.1, 1.5, 2.2, 2.7), None, {"jawOpen": .16, "mouthFunnel": .10}),
                                ((2.6, 3.0, 3.9, 4.8), None, {"mouthPressLeft": .5, "mouthPressRight": .5, "mouthRollLower": .14}),
                                (2.85, 3.15, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.0, 4.3, {"eyeLookDownLeft": .22, "eyeLookDownRight": .22})]),
        envelope=(0.5, 1.5, 2.8, 4.2)),
    # 6. A small shake of the head - not convinced. Chin a touch down, brows together, two short turns that die out.
    "RX_06_small_head_shake": P(
        length=5.0, hand={"F": "r", "M": "l"}, hands=[], still=0.4,
        lean=lambda t: -1.5 * env(t, 0.5, 1.4, 3.4, 4.5),
        head=lambda t, e: dict(pitch=-3.0 * env(t, .5, 1.2, 3.3, 4.3),
                               yaw=6.0 * math.sin(2 * math.pi * 0.95 * (t - 1.15)) * env(t, 1.15, 1.45, 2.75, 3.35),
                               roll=1.5 * env(t, .5, 1.2, 3.3, 4.3)),
        face=P(base={"browDownLeft": .26, "browDownRight": .26, "eyeSquintLeft": .16, "eyeSquintRight": .16,
                     "mouthPressLeft": .22, "mouthPressRight": .22},
               events=[(0.95, 1.2, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}), (2.9, 3.9, {"mouthRollLower": .10})]),
        envelope=(0.5, 1.3, 3.3, 4.4)),
    # 7. Writing: a look up at the point just made, back down, and it gets underlined - two firm strokes of the pen
    #    along the line with a small nod - before the writing goes on.
    "RX_07_underline": P(
        length=6.8, hand={"F": "r", "M": "r"}, hands=[], mouth="neutral", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        base_time=lambda t: t - _pause(t, 0.5, 4.9, 0.4),
        hand_lift={"T": lambda t: (3.0 * sms((t - 2.2) / .45) - 7.5 * sms((t - 2.7) / .55) + 7.5 * sms((t - 3.3) / .4)
                                   - 7.5 * sms((t - 3.75) / .5) + 4.5 * sms((t - 4.3) / .6), 0.0,
                                   0.7 * (bump(t, 2.2, 2.65) + bump(t, 3.3, 3.7) + bump(t, 4.3, 4.9)))},
        lean=lambda t: -3.0 * env(t, 0.7, 1.2, 1.7, 2.3),
        head=lambda t, e: dict(pitch=26.0 * env(t, 0.6, 1.15, 1.7, 2.3) - 4.0 * bump(t, 3.5, 4.3), yaw=0.0, roll=0.0),
        face=P(base={}, events=[(0.45, 1.2, {"eyeLookUpLeft": .5, "eyeLookUpRight": .5}),
                                ((0.8, 1.2, 1.7, 2.1), None, {"browInnerUp": .12}),
                                (1.6, 2.3, {"eyeLookDownLeft": .30, "eyeLookDownRight": .30}),
                                (2.2, 2.45, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                ((2.6, 2.9, 4.0, 4.5), None, {"browDownLeft": .14, "browDownRight": .14,
                                                             "mouthPressLeft": .3, "mouthPressRight": .3})]),
        envelope=(0.6, 1.2, 4.2, 4.9)),
    # 8. Writing: the pen comes off the paper and rests, the listener sits back and just listens, weighing it, and
    #    after a while bends over the notes again.
    "RX_08_pen_rest_lean_back": P(
        length=8.4, hand={"F": "r", "M": "r"}, hands=[], mouth="neutral", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        base_time=lambda t: t - _pause(t, 0.5, 6.6, 0.5),
        hand_lift={"T": lambda t: (-2.0 * env(t, 0.9, 1.9, 5.6, 6.6), 5.0 * env(t, 0.9, 1.9, 5.6, 6.6),
                                   0.9 * (bump(t, 0.9, 1.9) + bump(t, 5.6, 6.6)))},
        lean=lambda t: -8.0 * env(t, 1.0, 2.4, 5.4, 6.8),
        head=lambda t, e: dict(pitch=30.0 * env(t, 0.9, 1.9, 5.5, 6.5), yaw=0.0, roll_to_hand=3.0 * env(t, 1.6, 2.6, 5.2, 6.2)),
        face=P(base={}, events=[(0.7, 1.7, {"eyeLookUpLeft": .5, "eyeLookUpRight": .5}),
                                ((1.6, 2.4, 5.0, 5.8), None, {"browDownLeft": .22, "browDownRight": .22, "eyeSquintLeft": .15,
                                                             "eyeSquintRight": .15, "mouthPressLeft": .3, "mouthPressRight": .3}),
                                (1.85, 2.1, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.9, 4.15, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (5.4, 6.3, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.9, 1.9, 5.5, 6.5)),
    # 9. A look across at the neighbour: the eyes go first, the head and shoulders follow, raised brows and pressed
    #    lips - "did you hear that?" - a small nod, and back to the speaker.
    "RX_09_neighbor_glance_l": _neighbor_glance("l"),
    "RX_09_neighbor_glance_r": _neighbor_glance("r"),
    # 10. Waiting the speaker out, kindly: leaning in a little, the head tipped, a soft smile and two slow nods.
    "RX_10_encouraging_wait": P(
        length=6.6, hand={"F": "r", "M": "l"}, hands=[], mouth="soft",
        # the loop's own face (the male loop already smiles) is let go, so the soft smile is the clip's and no more
        face_release=lambda t: env(t, 0.4, 1.0, 5.0, 5.9),
        lean=lambda t: 3.0 * env(t, 0.5, 1.8, 4.8, 6.1),
        head=lambda t, e: dict(pitch=-6.5 * bump(t, 1.7, 2.9) - 4.5 * bump(t, 2.9, 4.0), yaw=0.0,
                               roll_to_hand=3.5 * env(t, .5, 1.6, 4.8, 6.0)),
        face=P(base={"browInnerUp": .16},
               events=[((0.6, 1.5, 4.6, 5.8), None, {"mouthSmileLeft": .26, "mouthSmileRight": .26,
                                                     "cheekSquintLeft": .10, "cheekSquintRight": .10}),
                       (1.6, 1.95, {"eyeBlinkLeft": .7, "eyeBlinkRight": .7}), (3.9, 4.25, {"eyeBlinkLeft": .7, "eyeBlinkRight": .7}),
                       (5.2, 5.5, {"eyeBlinkLeft": .7, "eyeBlinkRight": .7})]),
        envelope=(0.5, 1.6, 4.8, 6.0)),
    # ------------------------------------------------------------------------------------ verdict: accepted
    # The listener has judged the point and lets it show. Each is a different way of saying "yes, that holds".
    # 11. Conceding the point: brows up for a moment, then the lips pressed and the lower lip pushed up ("not bad")
    #     through one slow deep nod and a smaller one, the eyes on the speaker.
    "RX_11_approving_nod": P(
        length=5.4, hand={"F": "r", "M": "l"}, mouth="soft",
        face_release=lambda t: env(t, 0.4, 0.9, 3.9, 4.8),
        # the hands change with the verdict: she lets go of her clasped hands and lays one on each thigh; he brings
        # his hands together, one over the other
        hands={"F": [P(side="T", kind="lap", lap=(11.5, 0.55), clear=1.9, shape="drape", pole_fixed=True, win=(0.4, 1.6, 3.5, 4.9)),
                     P(side="S", kind="lap", lap=(10.5, 0.44), clear=1.9, shape="relaxed", pole_fixed=True, win=(0.5, 1.7, 3.4, 4.8))],
               "M": [P(side="T", kind="lap", lap=(4.5, 0.60), clear=1.9, shape="rest_under", win=(0.4, 1.6, 3.5, 4.9)),
                     P(side="S", kind="onhand", shape="rest_over", win=(0.6, 1.8, 3.3, 4.7))]},
        lean=lambda t: 2.0 * env(t, 0.5, 1.4, 3.4, 4.6),
        head=lambda t, e: dict(pitch=2.0 * bump(t, 0.5, 1.2) - 11.0 * bump(t, 1.1, 2.3) - 6.0 * bump(t, 2.3, 3.3),
                               yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.5, 0.9, 1.4, 1.9), None, {"browInnerUp": .25, "browOuterUpLeft": .20, "browOuterUpRight": .20}),
                                ((0.9, 1.4, 3.2, 4.2), None, {"mouthPressLeft": .55, "mouthPressRight": .55,
                                                             "mouthShrugLower": .26, "mouthShrugUpper": .08}),
                                (1.5, 1.9, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}), (3.5, 3.8, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                ((3.0, 3.6, 4.2, 4.9), None, {"mouthSmileLeft": .10, "mouthSmileRight": .10})]),
        envelope=(0.5, 1.3, 3.4, 4.6)),
    # 12. Checked and confirmed: the eyes go to the slide and read, come back to the speaker, and then the nod -
    #     the nod belongs to what was just checked.
    "RX_12_slide_to_speaker_nod": P(
        length=6.6, hand={"F": "r", "M": "l"}, mouth="soft", still=0.3,
        face_release=lambda t: env(t, 0.3, 0.8, 5.0, 5.9),
        # leaning in to read: she slides one hand forward along the thigh and leaves the other by the hip; he puts the
        # far hand on the knee and draws the near one in
        hands={"F": [P(side="T", kind="lap", lap=(12.0, 0.56), clear=1.9, shape="rest_under", pole_fixed=True, win=(0.4, 1.5, 4.7, 6.0)),
                     P(side="S", kind="lap", lap=(8.5, 0.34), clear=1.9, shape="relaxed", pole_fixed=True, win=(0.5, 1.6, 4.6, 5.9))],
               "M": [P(side="T", kind="lap", lap=(8.0, 0.40), clear=1.9, shape="relaxed", win=(0.4, 1.5, 4.7, 6.0)),
                     P(side="S", kind="lap", lap=(13.5, 0.80), clear=1.9, shape="drape", win=(0.5, 1.6, 4.6, 5.9))]},
        lean=lambda t: 2.0 * env(t, 0.5, 1.4, 2.4, 3.2),
        head=lambda t, e: dict(pitch=8.0 * env(t, 0.6, 1.3, 2.3, 2.9) - 9.0 * bump(t, 3.1, 4.0) - 5.0 * bump(t, 4.0, 4.8),
                               yaw_to_hand=12.0 * env(t, 0.6, 1.3, 2.3, 2.9), roll=0.0),
        face=P(base={}, events=[(0.4, 1.3, {"eyeToHand": .40, "eyeLookUpLeft": .25, "eyeLookUpRight": .25}),
                                ((0.9, 1.3, 2.2, 2.6), None, {"browDownLeft": .22, "browDownRight": .22,
                                                             "eyeSquintLeft": .16, "eyeSquintRight": .16}),
                                (2.2, 2.9, {"eyeToHand": -.25}),
                                (2.5, 2.8, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (4.5, 4.8, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                ((2.8, 3.2, 3.9, 4.6), None, {"browInnerUp": .20, "browOuterUpLeft": .16, "browOuterUpRight": .16}),
                                ((3.0, 3.5, 4.6, 5.6), None, {"mouthPressLeft": .40, "mouthPressRight": .40,
                                                             "mouthSmileLeft": .10, "mouthSmileRight": .10})]),
        envelope=(0.5, 1.3, 4.6, 5.8)),
    # 13. Writing: the pen stops, the head comes up to the speaker, two nods - the pen dipping with them - and the
    #     point goes down on paper.
    "RX_13_note_nod": P(
        length=6.6, hand={"F": "r", "M": "r"}, hands=[], mouth="soft", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        base_time=lambda t: t - _pause(t, 0.5, 4.3, 0.4),
        # the writing face (eyes down, the loop's own mouth) is let go while the listener looks at the speaker
        face_release=lambda t: env(t, 0.5, 1.1, 3.2, 3.9),
        hand_lift={"T": lambda t: (0.0, 0.0, 1.6 * env(t, 0.8, 1.4, 3.2, 3.9) - 1.0 * bump(t, 1.6, 2.3) - 0.7 * bump(t, 2.4, 3.0))},
        lean=lambda t: -3.0 * env(t, 0.7, 1.3, 3.2, 3.9),
        head=lambda t, e: dict(pitch=33.0 * env(t, 0.6, 1.2, 3.2, 3.9) - 8.0 * bump(t, 1.5, 2.3) - 5.0 * bump(t, 2.3, 3.0),
                               yaw=0.0, roll=0.0),
        face=P(base={}, events=[(0.45, 1.2, {"eyeLookUpLeft": .40, "eyeLookUpRight": .40}),
                                ((0.9, 1.3, 3.0, 3.5), None, {"eyeLookUpLeft": .22, "eyeLookUpRight": .22}),
                                (2.6, 2.9, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                ((1.0, 1.4, 2.8, 3.3), None, {"browInnerUp": .18, "browOuterUpLeft": .14, "browOuterUpRight": .14,
                                                             "mouthPressLeft": .40, "mouthPressRight": .40,
                                                             "mouthSmileLeft": .08, "mouthSmileRight": .08}),
                                (1.6, 1.9, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.1, 3.9, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.6, 1.2, 3.3, 4.0)),
    # 14. Typing: the hands rest on the keys, the head comes up over the laptop to the speaker, two nods, and the
    #     typing goes on.
    "RX_14_typing_nod": P(
        length=6.2, hand={"F": "r", "M": "l"}, hands=[], mouth="soft", base="ACT_01_LaptopTyping",
        base_start={"F": 1.0, "M": 2.4},
        base_time=lambda t: t - _pause(t, 0.5, 4.0, 0.4),
        # the typing face (eyes down and narrowed, jaw set) is let go while the listener looks at the speaker
        face_release=lambda t: env(t, 0.6, 1.2, 3.1, 3.8),
        lean=lambda t: -2.5 * env(t, 0.8, 1.4, 3.1, 3.8),
        head=lambda t, e: dict(pitch=24.0 * env(t, 0.7, 1.3, 3.1, 3.7) - 8.0 * bump(t, 1.6, 2.4) - 5.0 * bump(t, 2.4, 3.1),
                               yaw=0.0, roll=0.0),
        face=P(base={}, events=[(0.55, 1.3, {"eyeLookUpLeft": .35, "eyeLookUpRight": .35}),
                                ((1.0, 1.4, 2.9, 3.4), None, {"eyeLookUpLeft": .15, "eyeLookUpRight": .15}),
                                (2.6, 2.9, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                ((1.1, 1.5, 2.8, 3.3), None, {"browInnerUp": .18, "browOuterUpLeft": .14, "browOuterUpRight": .14,
                                                             "mouthPressLeft": .40, "mouthPressRight": .40,
                                                             "mouthSmileLeft": .08, "mouthSmileRight": .08}),
                                (1.7, 2.0, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (3.0, 3.8, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.7, 1.3, 3.2, 3.9)),
    # ------------------------------------------------------------------------- "what was that?" reactions
    # 15. "Huh?" - the head tips to one side and comes a little forward, one brow up and the other down, the lips
    #     part for a moment and close again. Not hostile: that did not add up, say it again.
    "RX_15_puzzled_tilt": P(
        length=5.0, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral", still=0.3,
        lean=lambda t: 4.0 * env(t, 0.5, 1.3, 3.0, 4.2),
        head=lambda t, e: dict(pitch=-2.0 * env(t, .45, 1.1, 3.0, 4.0) + 2.5 * bump(t, 1.0, 2.0),
                               yaw_to_hand=-5.0 * env(t, .5, 1.2, 3.0, 4.0),
                               roll_to_hand=16.0 * env(t, .45, 1.15, 3.0, 4.1)),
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
        lean=lambda t: -1.5 * bump(t, 0.2, 1.1) + 5.5 * env(t, 1.15, 1.6, 3.4, 4.6),
        head=lambda t, e: dict(pitch=-12.0 * env(t, .25, .75, 1.05, 1.35) + 4.0 * env(t, 1.2, 1.5, 3.2, 4.2),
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
        lean=lambda t: -8.0 * env(t, 0.5, 1.6, 4.2, 5.6),
        shrug=lambda t: 2.2 * bump(t, 2.2, 3.4),
        head=lambda t, e: dict(pitch=-6.0 * env(t, .6, 1.5, 4.0, 5.3), yaw_to_hand=5.0 * env(t, .6, 1.5, 4.0, 5.3),
                               roll_to_hand=-10.0 * env(t, 1.1, 2.0, 4.0, 5.2)),
        face=P(base={}, events=[((0.7, 1.4, 3.9, 4.9), None, {"browOuterUpRight": .50, "browDownLeft": .35, "eyeSquintLeft": .28,
                                                             "mouthRight": .30, "mouthPressRight": .35, "mouthPressLeft": .20,
                                                             "mouthPucker": .12}),
                                (2.1, 3.3, {"mouthShrugLower": .30, "mouthShrugUpper": .12}),
                                (4.0, 4.3, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.6, 1.6, 4.1, 5.5)),
    # 18. Puzzled, then a look at the neighbour ("did you follow that?") and back with a small shake of the head.
    "RX_18_puzzled_neighbor_l": _puzzled_neighbor("l"),
    "RX_18_puzzled_neighbor_r": _puzzled_neighbor("r"),
    # ------------------------------------------------------------------- strong reactions (survey, 2026-11-22)
    # Participants asked for expression changes that read as changes: clear disagreement, and "oh, I get it / I like
    # that / that is fun". These go in fast, move through two or three phases and use the whole upper body.
    # 19. "No, I do not agree": the back goes into the chair and the chin tucks, the brows come down hard and the
    #     mouth corners drop, then three clear turns of the head that die out, the frown holding to the end.
    "RX_19_firm_disagree": P(
        length=5.8, face_gain={"M": 1.5}, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral", still=0.3,
        face_release=lambda t: env(t, 0.3, 0.7, 4.3, 5.2),
        lean=lambda t: -5.5 * env(t, 0.35, 1.0, 3.9, 5.1),
        head=lambda t, e: dict(pitch=-5.0 * env(t, .4, .95, 3.8, 4.9),
                               yaw=10.5 * math.sin(2 * math.pi * 1.2 * (t - 1.2)) * env(t, 1.2, 1.4, 2.7, 3.6),
                               roll_to_hand=3.0 * env(t, .4, 1.0, 3.8, 4.8)),
        face=P(base={}, events=[((0.3, 0.6, 3.7, 4.6), None, {"browDownLeft": .75, "browDownRight": .75, "eyeSquintLeft": .38,
                                                             "eyeSquintRight": .38, "noseSneerLeft": .20, "noseSneerRight": .14}),
                                ((0.55, 0.95, 3.4, 4.4), None, {"mouthFrownLeft": .50, "mouthFrownRight": .50, "mouthPressLeft": .55,
                                                               "mouthPressRight": .55, "mouthShrugLower": .28}),
                                (1.0, 1.25, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.6, 3.9, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.35, 1.0, 3.9, 5.0)),
    # 20. "Oh, come on - really?": the head goes back and tips, one brow shoots up over a narrowed eye, the eyes go off
    #     to the side and up with a short puff of breath, then back to the speaker with the mouth pulled to one
    #     side and one turn of the head.
    "RX_20_skeptical_really": P(
        length=5.8, face_gain={"M": 1.5}, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral", still=0.3,
        face_release=lambda t: env(t, 0.3, 0.7, 4.3, 5.2),
        lean=lambda t: -6.5 * env(t, 0.35, 0.95, 3.7, 5.0),
        shrug=lambda t: 1.8 * bump(t, 0.4, 1.6),
        head=lambda t, e: dict(pitch=5.0 * env(t, .4, .85, 1.9, 2.5) - 4.0 * env(t, 2.4, 3.0, 3.8, 4.8),
                               yaw_to_hand=15.0 * env(t, .95, 1.45, 2.1, 2.7)
                                           + 6.0 * math.sin(2 * math.pi * 1.1 * (t - 3.0)) * env(t, 3.0, 3.2, 3.8, 4.4),
                               roll_to_hand=-9.0 * env(t, .4, .9, 3.6, 4.7)),
        face=P(base={}, events=[((0.35, 0.65, 3.5, 4.4), None, {"browOuterUpRight": .85, "browInnerUp": .20, "browDownLeft": .60,
                                                               "eyeSquintLeft": .42, "eyeWideRight": .18}),
                                ((0.9, 1.35, 2.0, 2.6), None, {"eyeToHand": .55, "eyeLookUpLeft": .40, "eyeLookUpRight": .40}),
                                ((1.15, 1.4, 1.75, 2.15), None, {"jawOpen": .10, "mouthFunnel": .28, "cheekPuff": .30}),
                                (2.15, 2.4, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((2.2, 2.7, 3.6, 4.5), None, {"mouthRight": .38, "mouthPressRight": .50, "mouthPressLeft": .25,
                                                             "mouthFrownLeft": .30, "mouthDimpleRight": .20}),
                                (4.1, 4.4, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.35, 0.95, 3.7, 4.9)),
    # 21. "Ohh - I see!": a breath in, the head lifts, the brows shoot up and the mouth rounds; then it lands - the
    #     listener comes forward with an open smile and three quick nods that get smaller.
    "RX_21_oh_i_see": P(
        length=5.8, hand={"F": "r", "M": "l"}, hands=[], mouth="soft",
        face_release=lambda t: env(t, 0.25, 0.6, 4.5, 5.4),
        shrug=lambda t: 1.6 * bump(t, 0.3, 1.5),
        lean=lambda t: -2.5 * bump(t, 0.3, 1.35) + 6.5 * env(t, 1.2, 1.9, 3.9, 5.2),
        head=lambda t, e: dict(pitch=6.5 * bump(t, .3, 1.45) - 11.0 * bump(t, 1.5, 2.2) - 8.0 * bump(t, 2.2, 2.85)
                                     - 5.0 * bump(t, 2.85, 3.45),
                               yaw=0.0, roll_to_hand=3.5 * env(t, 1.4, 2.0, 3.8, 4.8)),
        face=P(base={}, events=[((0.3, 0.55, 1.3, 1.8), None, {"browInnerUp": .75, "browOuterUpLeft": .80, "browOuterUpRight": .80,
                                                               "eyeWideLeft": .60, "eyeWideRight": .60}),
                                ((0.4, 0.7, 1.2, 1.6), None, {"jawOpen": .28, "mouthFunnel": .50, "mouthPucker": .12}),
                                (1.45, 1.75, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((1.3, 1.8, 3.9, 4.9), None, {"mouthSmileLeft": .62, "mouthSmileRight": .62, "cheekSquintLeft": .35,
                                                             "cheekSquintRight": .35, "eyeSquintLeft": .20, "eyeSquintRight": .20,
                                                             "browInnerUp": .22, "browOuterUpLeft": .22, "browOuterUpRight": .22,
                                                             "jawOpen": .07}),
                                (3.6, 3.9, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.8, 3.9, 5.1)),
    # 22. "Yes - I like that": a quick flash of the brows, a broad smile breaking out as the head tips to one side,
    #     two brisk nods and a smaller one, the shoulders easing; the smile lingers.
    "RX_22_bright_agree": P(
        length=5.4, hand={"F": "l", "M": "r"}, hands=[], mouth="soft",
        face_release=lambda t: env(t, 0.25, 0.6, 4.1, 5.0),
        shrug=lambda t: 1.2 * bump(t, 0.3, 1.2) - 1.5 * env(t, 1.0, 1.9, 3.6, 4.8),
        lean=lambda t: 4.5 * env(t, 0.4, 1.2, 3.5, 4.8),
        head=lambda t, e: dict(pitch=3.0 * bump(t, .3, 1.0) - 10.0 * bump(t, 1.0, 1.7) - 8.0 * bump(t, 1.7, 2.35)
                                     - 4.5 * bump(t, 2.35, 2.95),
                               yaw=0.0, roll_to_hand=8.0 * env(t, .4, 1.0, 3.3, 4.4)),
        face=P(base={}, events=[((0.3, 0.5, 0.85, 1.3), None, {"browInnerUp": .50, "browOuterUpLeft": .60, "browOuterUpRight": .60,
                                                              "eyeWideLeft": .25, "eyeWideRight": .25}),
                                ((0.45, 0.95, 3.5, 4.6), None, {"mouthSmileLeft": .68, "mouthSmileRight": .60, "cheekSquintLeft": .42,
                                                               "cheekSquintRight": .38, "eyeSquintLeft": .26, "eyeSquintRight": .24,
                                                               "browInnerUp": .15, "jawOpen": .06}),
                                (1.0, 1.3, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.2, 3.5, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.9, 3.5, 4.7)),
    # 23. "Ha, that is fun": the smile grows into a silent chuckle - the mouth opens, the eyes close to crescents, the
    #     head dips to one side and the shoulders bounce a few times - then the head comes back up, still smiling.
    "RX_23_amused_chuckle": P(
        length=6.0, hand={"F": "r", "M": "l"}, hands=[], mouth="soft",
        face_release=lambda t: env(t, 0.25, 0.6, 4.6, 5.6),
        shrug=lambda t: 1.1 * (.5 + .5 * math.sin(2 * math.pi * 3.4 * (t - 1.3))) * env(t, 1.25, 1.45, 2.6, 3.2),
        lean=lambda t: 3.5 * env(t, 0.6, 1.4, 3.6, 5.0) + 1.3 * math.sin(2 * math.pi * 3.4 * (t - 1.3)) * env(t, 1.25, 1.45, 2.6, 3.2),
        head=lambda t, e: dict(pitch=3.5 * bump(t, .35, 1.2) - 9.0 * env(t, 1.1, 1.7, 2.8, 3.6)
                                     - 2.2 * math.sin(2 * math.pi * 3.4 * (t - 1.3)) * env(t, 1.25, 1.45, 2.6, 3.2),
                               yaw_to_hand=6.0 * env(t, 1.0, 1.7, 3.0, 4.0), roll_to_hand=6.5 * env(t, 1.0, 1.7, 3.1, 4.2)),
        face=P(base={}, events=[((0.35, 0.6, 1.0, 1.4), None, {"browInnerUp": .40, "browOuterUpLeft": .45, "browOuterUpRight": .45}),
                                ((0.4, 0.95, 4.0, 5.2), None, {"mouthSmileLeft": .70, "mouthSmileRight": .70, "cheekSquintLeft": .50,
                                                              "cheekSquintRight": .50}),
                                ((1.1, 1.5, 2.7, 3.3), None, {"jawOpen": .22, "eyeSquintLeft": .50, "eyeSquintRight": .50,
                                                             "eyeBlinkLeft": .28, "eyeBlinkRight": .28, "eyeLookDownLeft": .20,
                                                             "eyeLookDownRight": .20, "browInnerUp": .18,
                                                             "mouthUpperUpLeft": .14, "mouthUpperUpRight": .14}),
                                (3.3, 3.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.35, 0.95, 3.9, 5.1)),
    # 24. A slow, wide shake of the head - "no... that is not right" - with a face that is uncomfortable rather than
    #     angry. The face goes first: the inner brows knit and lift (one side lower than the other), one side of the
    #     nose wrinkles, the lips press and roll in and one corner pulls sideways. A breath lifts the shoulders, the
    #     eyes close for the first long swing, the breath goes out through tight lips and the shoulders drop; the
    #     eyes open looking down and away for the second swing, the head dying down, then a blink back to the speaker
    #     with the frown only letting go at the very end.
    "RX_24_slow_head_shake": P(
        length=6.6, face_gain={"M": 1.5}, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral", still=0.3,
        face_release=lambda t: env(t, 0.25, 0.6, 4.9, 6.0),
        lean=lambda t: -3.5 * env(t, 0.4, 1.1, 4.3, 5.7),
        shrug=lambda t: 1.5 * bump(t, 0.35, 1.3) - 1.0 * env(t, 1.9, 2.6, 4.4, 5.6),
        head=lambda t, e: dict(pitch=-6.5 * env(t, .45, 1.05, 4.3, 5.5) - 2.0 * env(t, 2.0, 2.5, 3.6, 4.4),
                               yaw=17.0 * math.exp(-0.16 * max(0.0, t - 1.0)) * math.sin(2 * math.pi * 0.62 * (t - 1.0))
                                   * env(t, 1.0, 1.35, 3.6, 4.85),
                               roll=2.4 * math.sin(2 * math.pi * 0.62 * (t - 1.0) - 0.6) * env(t, 1.0, 1.4, 3.5, 4.7),
                               roll_to_hand=2.5 * env(t, .45, 1.1, 4.2, 5.4)),
        face=P(base={}, events=[((0.25, 0.55, 4.5, 5.7), None, {"browDownLeft": .70, "browDownRight": .54, "browInnerUp": .50,
                                                               "eyeSquintLeft": .34, "eyeSquintRight": .22, "cheekSquintLeft": .22,
                                                               "cheekSquintRight": .10, "noseSneerLeft": .36, "noseSneerRight": .14,
                                                               "mouthUpperUpLeft": .14}),
                                ((0.4, 0.8, 4.2, 5.4), None, {"mouthPressLeft": .70, "mouthPressRight": .60, "mouthRollLower": .22,
                                                             "mouthRollUpper": .14, "mouthStretchLeft": .24, "mouthLeft": .18,
                                                             "mouthFrownLeft": .36, "mouthFrownRight": .44, "mouthShrugLower": .22}),
                                ((0.95, 1.2, 1.7, 2.0), None, {"eyeBlinkLeft": .94, "eyeBlinkRight": .94}),
                                ((1.85, 2.15, 2.55, 3.0), None, {"jawOpen": .07, "mouthFunnel": .14, "cheekPuff": .20}),
                                # eyes open again but not on the speaker: off to the side and a little down
                                ((1.9, 2.3, 3.5, 4.1), None, {"eyeLookDownLeft": .26, "eyeLookDownRight": .26, "eyeToHand": .42}),
                                ((3.2, 3.6, 4.0, 4.6), None, {"mouthDimpleLeft": .26, "mouthPressLeft": .30}),
                                (4.25, 4.55, {"eyeBlinkLeft": .88, "eyeBlinkRight": .88})]),
        envelope=(0.4, 1.05, 4.3, 5.6)),
    # 25. Writing, one flowing check: the pen stops, slides back up the page to an earlier line and rests its tip
    #     there, the eyes read it, then the head comes up to the speaker - brows a little drawn, lips pressed,
    #     weighing what was said against what was written - and goes back down to the notes, the pen back to the line.
    "RX_25_pen_check_look_up": P(
        length=7.4, hand={"F": "r", "M": "r"}, hands=[], mouth="neutral", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        base_time=lambda t: t - _pause(t, 0.45, 5.7, 0.35),
        # the writing face is let go while the listener looks at the speaker
        face_release=lambda t: env(t, 2.3, 2.9, 4.8, 5.5),
        # the pen comes up off the paper, travels up the page (forward) and a little to the left, touches the earlier
        # line, stays there as a place-marker while the head is up, and comes back down to the writing line
        hand_lift={"T": lambda t: (3.2 * env(t, 0.9, 1.7, 5.0, 5.8), -7.5 * env(t, 0.85, 1.75, 5.0, 5.8),
                                   1.6 * env(t, 0.5, 0.85, 5.3, 5.9) - 1.0 * env(t, 1.6, 1.85, 5.0, 5.3)
                                   + 0.8 * bump(t, 5.0, 5.6))},
        lean=lambda t: 1.5 * env(t, 0.9, 1.6, 2.2, 2.7) - 3.0 * env(t, 2.3, 3.0, 4.8, 5.6),
        head=lambda t, e: dict(pitch=5.0 * env(t, 0.9, 1.7, 2.2, 2.6) + 30.0 * env(t, 2.35, 2.95, 4.8, 5.5)
                                     - 2.0 * env(t, 3.4, 3.9, 4.4, 4.9),
                               yaw_to_hand=4.0 * env(t, 0.9, 1.7, 2.2, 2.7),
                               roll_to_hand=2.5 * env(t, 2.8, 3.5, 4.6, 5.3)),
        face=P(base={}, events=[((0.9, 1.4, 2.1, 2.5), None, {"browDownLeft": .20, "browDownRight": .20,
                                                             "eyeSquintLeft": .16, "eyeSquintRight": .16, "eyeToHand": .20}),
                                (1.0, 1.25, {"eyeBlinkLeft": .6, "eyeBlinkRight": .6}),
                                (2.2, 2.95, {"eyeLookUpLeft": .40, "eyeLookUpRight": .40}),
                                ((2.8, 3.2, 4.5, 5.0), None, {"browDownLeft": .18, "browDownRight": .14, "browInnerUp": .10,
                                                             "eyeSquintLeft": .10, "eyeSquintRight": .10,
                                                             "mouthPressLeft": .42, "mouthPressRight": .36,
                                                             "mouthRollLower": .12}),
                                (3.85, 4.15, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8}),
                                (4.8, 5.5, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.85, 1.7, 4.9, 5.6)),
    # ------------------------------------------------------- evaluative reactions for VR (audit, 2026-11-24)
    # In the headset sessions listeners who were writing or typing when a verdict landed could only change their
    # face, and there was nothing between "reserved" and "doubt" or beyond "agree". These are written larger than
    # the earlier clips: seen from the stage through a headset, small moves do not read as a judgement.
    # 26. Writing, not convinced: the pen stops and lifts, the head comes up to the speaker with the brows down and
    #     the mouth pulled aside, two short shakes of the head with the head tipped, then back down - and the pen
    #     writes again, as if noting the problem.
    "RX_26_note_doubt": P(
        length=7.0, face_gain={"F": 1.2, "M": 1.5}, hand={"F": "r", "M": "r"}, hands=[], mouth="neutral", base="ACT_09_NoteTaking_{tag}",
        base_start={"F": 0.9, "M": 1.3},
        # 2026-11-25: the shake began 1.9 s in, so the doubt read only after the speaker had moved on. The head now
        # starts up at once and takes 0.65 s (a 0.3 s lift looked like a jerk), the brows come down on the way, and
        # the first shake starts at 1.0 s. The eyes stay raised to the speaker, and the squint is light enough that
        # the male face (x1.5) does not look drowsy.
        base_time=lambda t: t - _pause(t, 0.15, 4.6, 0.35),
        face_release=lambda t: env(t, 0.15, 0.6, 3.6, 4.3),
        hand_lift={"T": lambda t: (0.0, 1.5 * env(t, 0.3, 0.9, 3.9, 4.6), 2.2 * env(t, 0.25, 0.85, 3.9, 4.6))},
        lean=lambda t: -5.5 * env(t, 0.3, 1.1, 3.5, 4.4),
        head=lambda t, e: dict(pitch=31.0 * env(t, 0.15, 0.8, 3.6, 4.3) - 3.0 * env(t, 1.2, 1.6, 2.8, 3.4),
                               yaw=10.0 * math.sin(2 * math.pi * 1.05 * (t - 1.0)) * env(t, 1.0, 1.15, 2.6, 3.1),
                               roll_to_hand=-7.0 * env(t, 0.7, 1.3, 3.3, 4.1)),
        face=P(base={}, events=[(0.15, 0.8, {"eyeLookUpLeft": .40, "eyeLookUpRight": .40}),
                                ((0.6, 0.9, 3.3, 3.8), None, {"eyeLookUpLeft": .16, "eyeLookUpRight": .16}),
                                ((0.3, 0.7, 3.4, 4.1), None, {"browDownLeft": .85, "browDownRight": .75, "browInnerUp": .18,
                                                             "eyeSquintLeft": .28, "eyeSquintRight": .24, "noseSneerLeft": .24,
                                                             "noseSneerRight": .12}),
                                # corners down and lips pressed: a sideways pull alone reads as a smirk
                                ((0.5, 0.9, 3.2, 4.0), None, {"mouthRight": .16, "mouthPressRight": .55, "mouthPressLeft": .50,
                                                             "mouthFrownLeft": .58, "mouthFrownRight": .52, "mouthShrugLower": .32}),
                                (3.0, 3.3, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.6, 4.4, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.15, 0.85, 3.6, 4.4)),
    # 27. Typing, not convinced: the hands stop on the keys, the head comes up over the laptop and tips, one brow up
    #     over a narrowed eye, the mouth pulled aside, one slow turn of the head, and the typing goes on.
    "RX_27_typing_doubt": P(
        length=6.6, face_gain={"F": 1.2, "M": 1.5}, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral", base="ACT_01_LaptopTyping",
        base_start={"F": 1.0, "M": 2.4},
        # 2026-11-25: as RX_26, the head starts up at once and the turn begins at 1.05 s instead of 2.0 s.
        base_time=lambda t: t - _pause(t, 0.15, 4.1, 0.35),
        face_release=lambda t: env(t, 0.15, 0.6, 3.2, 3.9),
        lean=lambda t: -5.0 * env(t, 0.3, 1.0, 3.1, 4.0),
        head=lambda t, e: dict(pitch=24.0 * env(t, 0.15, 0.8, 3.2, 3.9),
                               yaw=9.0 * math.sin(2 * math.pi * 0.75 * (t - 1.05)) * env(t, 1.05, 1.3, 2.3, 2.8),
                               roll_to_hand=-10.0 * env(t, 0.5, 1.15, 3.0, 3.8)),
        face=P(base={}, events=[(0.15, 0.8, {"eyeLookUpLeft": .36, "eyeLookUpRight": .36}),
                                ((0.6, 0.9, 2.9, 3.4), None, {"eyeLookUpLeft": .14, "eyeLookUpRight": .14}),
                                ((0.3, 0.7, 3.0, 3.8), None, {"browOuterUpRight": .80, "browInnerUp": .18, "browDownLeft": .78,
                                                              "eyeSquintLeft": .30, "eyeSquintRight": .12, "noseSneerLeft": .20}),
                                # the mouth comes with the brows: a raised brow over a resting mouth read as pleased
                                # surprise on the female face. Corners clearly down, hardly any sideways pull.
                                ((0.3, 0.75, 2.9, 3.7), None, {"mouthLeft": .08, "mouthPressLeft": .52, "mouthPressRight": .48,
                                                             "mouthFrownLeft": .62, "mouthFrownRight": .62, "mouthShrugLower": .32}),
                                (2.85, 3.15, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.2, 4.0, {"eyeLookDownLeft": .35, "eyeLookDownRight": .35})]),
        envelope=(0.15, 0.85, 3.2, 4.0)),
    # 28. "Well... maybe, maybe not": the lower lip pushes up and the mouth corners drop, the brows lift in the
    #     middle, the shoulders come up in a shrug while the head rocks from one side to the other and back, the eyes
    #     going up and aside for a moment; the shoulders drop and the head settles with the lips still pressed.
    "RX_28_not_sure_wobble": P(
        length=5.8, face_gain={"M": 1.4}, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral", still=0.3,
        face_release=lambda t: env(t, 0.3, 0.7, 4.2, 5.1),
        lean=lambda t: -3.0 * env(t, 0.4, 1.2, 3.8, 5.0),
        shrug=lambda t: 3.2 * env(t, 0.7, 1.3, 2.7, 3.5),
        head=lambda t, e: dict(pitch=-3.5 * env(t, .4, 1.0, 3.7, 4.7),
                               roll=13.0 * math.sin(2 * math.pi * 0.72 * (t - 0.95)) * env(t, 0.95, 1.25, 3.0, 3.8),
                               yaw=3.0 * math.sin(2 * math.pi * 0.72 * (t - 0.95) + 1.2) * env(t, 0.95, 1.3, 3.0, 3.7)),
        face=P(base={}, events=[((0.3, 0.6, 3.8, 4.7), None, {"browInnerUp": .62, "browOuterUpLeft": .30, "browDownRight": .22,
                                                             "eyeSquintLeft": .14, "eyeSquintRight": .22}),
                                ((0.45, 0.9, 3.6, 4.6), None, {"mouthShrugLower": .85, "mouthShrugUpper": .28, "mouthPressLeft": .50,
                                                              "mouthPressRight": .50, "mouthFrownLeft": .58, "mouthFrownRight": .58}),
                                ((1.0, 1.4, 2.0, 2.5), None, {"eyeLookUpLeft": .35, "eyeLookUpRight": .35, "eyeToHand": .40}),
                                (2.4, 2.65, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((2.6, 3.0, 3.6, 4.3), None, {"mouthLeft": .16}),
                                (4.3, 4.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.4, 1.1, 3.8, 5.0)),
    # 29. "Oh? Go on": the brows go up and the eyes open, the lips part, and the whole upper body comes forward to
    #     the speaker and stays there; the mouth closes into a small smile with two interested nods before the
    #     listener sits back.
    "RX_29_interested_lean_in": P(
        length=6.6, hand={"F": "r", "M": "l"}, hands=[], mouth="soft",
        face_release=lambda t: env(t, 0.25, 0.6, 5.0, 5.9),
        shrug=lambda t: 1.2 * bump(t, 0.3, 1.3),
        lean=lambda t: -1.5 * bump(t, 0.25, 1.0) + 8.5 * env(t, 0.7, 1.7, 4.6, 6.0),
        head=lambda t, e: dict(pitch=4.0 * bump(t, .3, 1.1) + 4.5 * env(t, .9, 1.7, 4.5, 5.7)
                                     - 8.0 * bump(t, 2.5, 3.2) - 5.5 * bump(t, 3.2, 3.85),
                               yaw=0.0, roll_to_hand=5.5 * env(t, .9, 1.7, 4.3, 5.5)),
        face=P(base={}, events=[((0.3, 0.55, 1.6, 2.2), None, {"browInnerUp": .70, "browOuterUpLeft": .72, "browOuterUpRight": .72,
                                                              "eyeWideLeft": .50, "eyeWideRight": .50}),
                                ((0.4, 0.7, 1.4, 1.9), None, {"jawOpen": .20, "mouthFunnel": .30}),
                                (1.6, 1.85, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((1.6, 2.2, 4.5, 5.6), None, {"browInnerUp": .30, "browOuterUpLeft": .32, "browOuterUpRight": .32,
                                                             "eyeWideLeft": .14, "eyeWideRight": .14, "mouthSmileLeft": .42,
                                                             "mouthSmileRight": .38, "cheekSquintLeft": .22, "cheekSquintRight": .20}),
                                (4.2, 4.5, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 1.0, 4.6, 5.9)),
    # 30. Let down: a breath in lifts the shoulders, then it goes out through loose lips as the shoulders fall, the
    #     head sinks and turns away with the eyes closing; the eyes open on the desk, the lips press, and the head
    #     comes back to the speaker late and flat.
    "RX_30_disappointed_sigh": P(
        length=6.8, face_gain={"M": 1.5}, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral", still=0.3,
        face_release=lambda t: env(t, 0.25, 0.6, 5.0, 6.0),
        shrug=lambda t: 2.8 * bump(t, 0.3, 1.6) - 2.4 * env(t, 1.4, 2.3, 4.6, 5.8),
        lean=lambda t: -2.0 * bump(t, 0.3, 1.5) + 4.0 * env(t, 1.4, 2.5, 4.4, 5.8),
        head=lambda t, e: dict(pitch=4.0 * bump(t, .3, 1.4) - 13.0 * env(t, 1.35, 2.3, 3.9, 5.0),
                               yaw_to_hand=14.0 * env(t, 1.5, 2.4, 3.7, 4.7),
                               roll_to_hand=4.0 * env(t, 1.5, 2.4, 3.9, 4.9)),
        face=P(base={}, events=[((0.3, 0.7, 4.6, 5.6), None, {"browInnerUp": .62, "browDownLeft": .34, "browDownRight": .30,
                                                             "eyeSquintLeft": .16, "eyeSquintRight": .16}),
                                ((1.3, 1.6, 2.1, 2.6), None, {"jawOpen": .10, "mouthFunnel": .34, "cheekPuff": .42, "mouthPucker": .14}),
                                ((1.35, 1.75, 2.3, 2.8), None, {"eyeBlinkLeft": .92, "eyeBlinkRight": .92}),
                                ((2.3, 2.8, 4.4, 5.3), None, {"mouthPressLeft": .55, "mouthPressRight": .55, "mouthFrownLeft": .48,
                                                             "mouthFrownRight": .48, "mouthRollLower": .16}),
                                ((2.6, 3.0, 3.7, 4.3), None, {"eyeLookDownLeft": .42, "eyeLookDownRight": .42, "eyeToHand": .30}),
                                (4.3, 4.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 1.0, 4.5, 5.7)),
    # ---------------------------------------------------------------------------------------- face reactions
    # Short expressions with next to no body movement, to judge the face on its own.
    # 1. Surprise: both brows up, the eyes open, the head back a touch.
    "FX_01_brow_surprise": P(
        length=4.2, hand={"F": "r", "M": "l"}, hands=[], mouth="neutral",
        lean=lambda t: -1.5 * env(t, 0.4, 0.9, 2.2, 3.2),
        head=lambda t, e: dict(pitch=3.0 * env(t, 0.4, 0.8, 2.2, 3.0), yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.35, 0.7, 2.1, 2.9), None, {"browInnerUp": .70, "browOuterUpLeft": .75, "browOuterUpRight": .75,
                                                             "eyeWideLeft": .60, "eyeWideRight": .60, "jawOpen": .10,
                                                             "mouthFunnel": .10}),
                                (2.3, 2.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.35, 0.8, 2.1, 3.0)),
    # 2. Doubt: one brow up and the other down, the eye under it narrowed, lips closed, the head tipped.
    "FX_02_one_brow_doubt": P(
        length=5.0, hand={"F": "r", "M": "l"}, hands=[],
        lean=lambda t: 0.0,
        head=lambda t, e: dict(pitch=-3.0 * e, yaw=4.0 * e, roll=6.0 * e),
        face=P(base={}, events=[((0.5, 1.1, 3.2, 4.0), None, {"browOuterUpLeft": .90, "browInnerUp": .15, "browDownRight": .65,
                                                             "eyeWideLeft": .20, "eyeSquintRight": .50,
                                                             "mouthPressLeft": .40, "mouthPressRight": .40, "mouthPucker": .16}),
                                (3.3, 3.6, {"eyeBlinkLeft": .8, "eyeBlinkRight": .8})]),
        envelope=(0.5, 1.1, 3.2, 4.0)),
    # 3. "Ah": brows up and the mouth opening on the moment of getting it, then a nod and the mouth closing content.
    "FX_03_aha": P(
        length=4.6, hand={"F": "r", "M": "l"}, hands=[], mouth="keep",
        lean=lambda t: 1.5 * env(t, 0.4, 1.0, 3.0, 4.0),
        head=lambda t, e: dict(pitch=4.0 * bump(t, 0.4, 1.6) - 6.0 * bump(t, 1.5, 2.5) - 3.0 * bump(t, 2.5, 3.3), yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.4, 0.8, 1.5, 2.0), None, {"browInnerUp": .55, "browOuterUpLeft": .50, "browOuterUpRight": .50,
                                                             "eyeWideLeft": .40, "eyeWideRight": .40, "jawOpen": .20, "mouthFunnel": .40,
                                                             "mouthPucker": .10}),
                                ((1.7, 2.2, 3.2, 4.0), None, {"mouthSmileLeft": .14, "mouthSmileRight": .14, "browInnerUp": .10}),
                                (1.6, 1.9, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.4, 0.9, 3.0, 4.0)),
    # 4. Looking away, embarrassed for the speaker: the eyes drop to one side, the head follows a little, lips pressed
    #    and pulled wide, quick blinks, and back.
    "FX_04_awkward_look_away": P(
        length=5.4, hand={"F": "l", "M": "r"}, hands=[], mouth="neutral",
        lean=lambda t: 0.0,
        head=lambda t, e: dict(pitch=-7.0 * env(t, 0.6, 1.4, 3.0, 4.0), yaw_to_hand=12.0 * env(t, 0.6, 1.4, 3.0, 4.0), roll=0.0),
        face=P(base={}, events=[((0.4, 1.0, 2.9, 3.7), None, {"eyeToHand": .55, "eyeLookDownLeft": .30, "eyeLookDownRight": .30,
                                                             "mouthPressLeft": .50, "mouthPressRight": .50,
                                                             "mouthStretchLeft": .12, "mouthStretchRight": .12, "browInnerUp": .20}),
                                (1.0, 1.25, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (1.5, 1.75, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (3.6, 3.9, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.5, 1.2, 3.0, 4.0)),
    # ---------------------------------------------------------------------------------------- micro expressions
    # Passing expressions of a listener between reactions: under 2.5 s, face only (no head or lean), weaker than
    # FX_01-04. The body keeps its listening loop; the loop's own face is taken out ("face_release" 1), so the clip's
    # face curves hold nothing but the expression and Unity adds them to whatever face the listener has at the time.
    # 5. Brow flash: a quick lift of both brows, as at a point that catches the listener's interest.
    "FX_05_brow_flash": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.5, 0.9, 1.45), None, {"browInnerUp": .38, "browOuterUpLeft": .42, "browOuterUpRight": .38,
                                                              "eyeWideLeft": .14, "eyeWideRight": .14}),
                                (1.6, 1.85, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.5, 0.9, 1.45)),
    # 6. Faint smile: the corners of the mouth come up a little, one side more, the cheeks follow.
    "FX_06_faint_smile": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.9, 1.6, 2.2), None, {"mouthSmileLeft": .26, "mouthSmileRight": .18,
                                                             "cheekSquintLeft": .12, "cheekSquintRight": .08,
                                                             "eyeSquintLeft": .07, "eyeSquintRight": .05}),
                                (1.8, 2.05, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.9, 1.6, 2.2)),
    # 7. Thinking it over: the lips pushed to one side and pursed, the eyes up a moment.
    "FX_07_lip_purse_think": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.8, 1.6, 2.2), None, {"mouthPucker": .18, "mouthLeft": .24, "mouthPressLeft": .30,
                                                             "browDownLeft": .12, "browInnerUp": .12}),
                                ((0.4, 0.8, 1.3, 1.8), None, {"eyeLookUpLeft": .22, "eyeLookUpRight": .22}),
                                (1.85, 2.1, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.8, 1.6, 2.2)),
    # 8. Focus: brows drawn together and down, eyes narrowed, lips closed.
    "FX_08_brow_knit_focus": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.8, 1.7, 2.2), None, {"browDownLeft": .30, "browDownRight": .24, "browInnerUp": .08,
                                                             "eyeSquintLeft": .20, "eyeSquintRight": .15,
                                                             "mouthPressLeft": .32, "mouthPressRight": .28})]),
        envelope=(0.3, 0.8, 1.7, 2.2)),
    # 9. Weighing it: one eye narrowed, the brow over it down and the other up a little, one corner of the mouth drawn back.
    "FX_09_assess_squint": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.8, 1.6, 2.2), None, {"eyeSquintLeft": .34, "cheekSquintLeft": .10, "browDownLeft": .22,
                                                             "browOuterUpRight": .16, "mouthStretchLeft": .10,
                                                             "mouthPressLeft": .32, "mouthDimpleLeft": .08}),
                                (1.9, 2.15, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.8, 1.6, 2.2)),
    # 10. Lip roll: the lips drawn in and let go, then a blink; a listener settling, no judgement in it.
    "FX_10_lip_roll": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.55, 1.1, 1.6), None, {"mouthRollLower": .36, "mouthRollUpper": .18, "mouthShrugLower": .10,
                                                               "mouthPressLeft": .20, "mouthPressRight": .20}),
                                (1.45, 1.75, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.55, 1.1, 1.6)),
    # 11. Not quite convinced: one corner of the mouth pulled down and back, the opposite brow up a touch.
    "FX_11_corner_doubt": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.8, 1.6, 2.2), None, {"mouthFrownRight": .28, "mouthStretchRight": .12, "mouthPressRight": .32,
                                                             "browOuterUpLeft": .16, "browDownRight": .10, "eyeSquintRight": .10})]),
        envelope=(0.3, 0.8, 1.6, 2.2)),
    # 12. Glance and blink: the eyes slip aside and down, a blink, and back with a second blink.
    "FX_12_glance_blink": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.5, 1.2, 1.6), None, {"eyeToHand": .38, "eyeLookDownLeft": .14, "eyeLookDownRight": .14,
                                                              "browInnerUp": .06}),
                                (0.55, 0.8, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                (1.55, 1.8, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.5, 1.2, 1.6)),
    # 13. Absorbed: interest that looks serious. The eyes open a little and stay on the speaker without a blink, the
    # brows draw together slightly while their inner ends lift (attention, not doubt: no squint, no lowered lids),
    # the lips close lightly and the jaw sets forward a touch. No smile. One slow blink as it lets go.
    "FX_13_absorbed_focus": P(
        length=2.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.3, 0.75, 1.75, 2.2), None, {"eyeWideLeft": .21, "eyeWideRight": .19,
                                                               "browInnerUp": .24, "browDownLeft": .20, "browDownRight": .15,
                                                               "mouthPressLeft": .16, "mouthPressRight": .14,
                                                               "mouthClose": .05, "jawForward": .10}),
                                (1.95, 2.25, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.3, 0.75, 1.75, 2.2)),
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
    # ------------------------------------------------------------------- strong face changes (survey, 2026-11-22)
    # Face only, like FX_05-14, but written at full strength (not in the MICRO_GAIN list) and in two beats, so the
    # change itself is what is seen. 3.4 s: they need their whole length, not the 1.6 s face cap.
    # 15. Disagreement: the brows come down hard, the nose wrinkles, the mouth corners drop and the lips press; the
    #     lower lip pushes up as it holds.
    "FX_15_disagree_scowl": P(
        length=3.4, face_gain={"M": 1.5}, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.55, 2.2, 2.9), None, {"browDownLeft": .80, "browDownRight": .72, "eyeSquintLeft": .40,
                                                               "eyeSquintRight": .36, "noseSneerLeft": .24, "noseSneerRight": .16}),
                                ((0.45, 0.85, 2.1, 2.8), None, {"mouthFrownLeft": .55, "mouthFrownRight": .50, "mouthPressLeft": .60,
                                                               "mouthPressRight": .60}),
                                ((1.0, 1.4, 2.0, 2.6), None, {"mouthShrugLower": .35, "mouthShrugUpper": .10}),
                                (2.3, 2.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.55, 2.2, 2.9)),
    # 16. "Oh!" into a smile: the brows shoot up with the eyes open and the mouth rounded, a blink, and the face
    #     breaks into a broad smile with the cheeks up.
    "FX_16_oh_to_smile": P(
        length=3.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.45, 1.0, 1.45), None, {"browInnerUp": .75, "browOuterUpLeft": .80, "browOuterUpRight": .80,
                                                                "eyeWideLeft": .60, "eyeWideRight": .60}),
                                ((0.3, 0.55, 0.95, 1.3), None, {"jawOpen": .26, "mouthFunnel": .50, "mouthPucker": .10}),
                                (1.1, 1.4, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((1.0, 1.45, 2.3, 3.0), None, {"mouthSmileLeft": .66, "mouthSmileRight": .62, "cheekSquintLeft": .40,
                                                              "cheekSquintRight": .38, "eyeSquintLeft": .22, "eyeSquintRight": .20,
                                                              "browInnerUp": .20, "browOuterUpLeft": .18, "browOuterUpRight": .18,
                                                              "jawOpen": .06})]),
        envelope=(0.25, 0.5, 2.3, 3.0)),
    # 17. Amused: a grin that opens for a breath of a laugh, the eyes narrowing to crescents, then closing to a smile.
    "FX_17_amused_grin": P(
        length=3.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.7, 2.3, 3.0), None, {"mouthSmileLeft": .74, "mouthSmileRight": .66, "cheekSquintLeft": .52,
                                                              "cheekSquintRight": .48}),
                                ((0.6, 0.95, 1.7, 2.2), None, {"jawOpen": .20, "eyeSquintLeft": .50, "eyeSquintRight": .50,
                                                              "eyeBlinkLeft": .25, "eyeBlinkRight": .25, "browInnerUp": .22,
                                                              "mouthUpperUpLeft": .14, "mouthUpperUpRight": .14}),
                                (2.3, 2.6, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.7, 2.3, 3.0)),
    # 18. "Not bad": the brows go up and stay, the mouth corners turn down and the lower lip pushes up - impressed,
    #     conceding the point - for listeners near the one who nods.
    "FX_18_impressed_not_bad": P(
        length=3.4, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.5, 2.2, 2.9), None, {"browInnerUp": .80, "browOuterUpLeft": .90, "browOuterUpRight": .90,
                                                              "eyeWideLeft": .32, "eyeWideRight": .32}),
                                ((0.45, 0.85, 2.1, 2.8), None, {"mouthShrugLower": .90, "mouthShrugUpper": .30, "mouthFrownLeft": .62,
                                                               "mouthFrownRight": .62, "mouthPressLeft": .45, "mouthPressRight": .45}),
                                (1.3, 1.55, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85}),
                                ((2.0, 2.4, 2.8, 3.2), None, {"mouthSmileLeft": .22, "mouthSmileRight": .22})]),
        envelope=(0.25, 0.55, 2.2, 2.9)),
    # 19. Side-eye: the eyes narrow and slide off to the side and back under one raised brow, the mouth pulled flat
    #     to one corner - "hm, is that so" - for listeners near the one who doubts.
    "FX_19_sidelong_doubt": P(
        length=3.4, face_gain={"F": 1.2, "M": 1.4}, hand={"F": "r", "M": "l"}, hands=[], mouth="keep", face_release=lambda t: 1.0,
        lean=lambda t: 0.0, head=lambda t, e: dict(pitch=0.0, yaw=0.0, roll=0.0),
        face=P(base={}, events=[((0.25, 0.55, 2.3, 3.0), None, {"browOuterUpRight": .75, "browDownLeft": .65, "eyeSquintLeft": .52,
                                                               "eyeSquintRight": .36}),
                                ((0.5, 0.9, 1.6, 2.1), None, {"eyeToHand": .78}),
                                ((0.6, 1.0, 2.2, 2.9), None, {"mouthLeft": .14, "mouthPressLeft": .55, "mouthPressRight": .45,
                                                             "mouthFrownLeft": .42, "mouthFrownRight": .50}),
                                (2.1, 2.35, {"eyeBlinkLeft": .85, "eyeBlinkRight": .85})]),
        envelope=(0.25, 0.6, 2.3, 3.0)),
}


# The micro expressions are written at the strength they should read at; seen from a seat away (and before Unity's
# own intensity scaling) they need nearly twice that. Blinks stay as they are.
MICRO_GAIN = 1.8
for _label, _spec in POSTURES.items():
    if _label[:5] in ("FX_05", "FX_06", "FX_07", "FX_08", "FX_09", "FX_10", "FX_11", "FX_12", "FX_13", "FX_14"):
        _spec["face"]["events"] = [(a, b, {sh: v if sh.startswith("eyeBlink") else min(.9, v * MICRO_GAIN) for sh, v in dd.items()})
                                   for a, b, dd in _spec["face"]["events"]]


def _pause(t, start, end, ease):
    """Seconds of the base loop held back by a pause from `start` to `end` (eased in and out over `ease`)."""
    def held(x):       # integral of a smooth 0..1 ramp
        u = clamp01(x / ease)
        return ease * (u ** 4) * (2.5 - 3 * u + u * u) if x < ease else x - ease * .5
    return held(t - start) * (t > start) - held(t - end) * (t > end)


# ------------------------------------------------------------------------------------------------ helpers
def frame3(d, nrm):
    d = d.normalized(); nrm = (nrm - d * nrm.dot(d)).normalized()
    return Matrix((d, nrm, d.cross(nrm))).transposed()


def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)


def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a


def orth(v, n): return (v - n * v.dot(n)).normalized()


def seg_dist(a0, a1, b0, b1):
    best = 1e9
    for i in range(7):
        p = a0.lerp(a1, i / 6)
        d = b1 - b0; t = max(0.0, min(1.0, (p - b0).dot(d) / max(d.length_squared, 1e-9)))
        best = min(best, (p - (b0 + d * t)).length)
    return best


def mesh_bvh(obj, to_space, keep_poly=None):
    dg = bpy.context.evaluated_depsgraph_get(); dg.update()
    ev = obj.evaluated_get(dg); me = ev.to_mesh()
    M = to_space @ obj.matrix_world
    verts = [M @ v.co for v in me.vertices]
    polys = [list(p.vertices) for p in me.polygons if keep_poly is None or keep_poly(p)]
    ev.to_mesh_clear()
    return BVHTree.FromPolygons(verts, polys), verts


def build(tag, label, spec, x):
    # The clip a posture starts from and returns to: the listening loop, or a prop loop (writing, typing).
    base_name = spec.get("base", "BL_01_neutral_listening")
    if "{tag}" in base_name or base_name.startswith("BL_"):
        root = base_name.startswith("ACT_")
        base_path = (os.path.join(L.CLIPS, base_name.format(tag=tag) + ".fbx") if root
                     else L.gpath(tag, base_name.replace("_{tag}", "")))
        src_path = base_path
    else:   # one file shared by both genders (a female-rig file): the male character carries the same bone motion
        base_path = os.path.join(L.CLIPS, base_name + ".fbx")
        src_path = base_path if tag == "F" else L.gpath("M", "BL_01_neutral_listening")
    arm, meshes, col = L.container(tag, label + "_" + tag, x=x, src=src_path)
    base = L.Clip(base_path)
    W = L.Work(arm); pbs = W.pbs; vl = W.vl
    if not base_name.startswith("BL_"):
        # A prop loop may carry its own pose of the face bones (the male writing loop holds 179 of them away from
        # the listening face: a pinched chin with a crease on either side, a hard jaw line). The face is the
        # character's, not the loop's: every bone under the head keeps the pose of the listening loop.
        listen = L.Clip(L.gpath(tag, "BL_01_neutral_listening")).at(0)
        face_bones = {b.name: listen[b.name] for b in pbs["head"].children_recursive if b.name in listen}
        for frame in base.frames: frame.update({b: v for b, v in face_bones.items() if b in frame})
        print("[EV] face bones from the listening loop:", len(face_bones), flush=True)
    n = int(round(spec["length"] * FPS)) + 1
    last = base.n - 1
    cycles = max(1, round((n - 1) / last))
    base_time = spec.get("base_time")       # seconds into the base loop at clip time t (lets the loop pause)
    base_start = spec.get("base_start", {}).get(tag, 0.0) if isinstance(spec.get("base_start"), dict) else spec.get("base_start", 0.0)

    def base_index(k): return int(round(k * cycles * last / (n - 1))) % last if k < n - 1 else 0

    def base_pose(k):
        if base_time is None: return base.at(base_index(k))
        f = (base_start + base_time(k / FPS)) * FPS
        k0 = int(math.floor(f)); u = f - k0
        return L.blend_pose(base.at(k0 % last), base.at((k0 + 1) % last), u)

    def base_face(k):
        if base_time is None: raw = base.face_at(base_index(k))
        else: raw = base.face_at(int(round((base_start + base_time(k / FPS)) * FPS)) % last)
        # by shape name, onto this character's own face meshes (the base may come from the other gender's file)
        by_shape = {}
        for key_, v in raw.items():
            mb_, sh_ = key_.split("|", 1)
            if "Skin_Head" in mb_ or sh_ not in by_shape: by_shape[sh_] = v
        out = {}
        for o in meshes:
            key = o.data.shape_keys
            if not key: continue
            mb_ = L.base_name(o.name)
            for sh_, v in by_shape.items():
                if sh_ in key.key_blocks and (mb_ + "|" + sh_ in raw or not any(k2.startswith(mb_ + "|") for k2 in raw)):
                    out[mb_ + "|" + sh_] = v
        return out
    T = spec["hand"][tag]; S = "r" if T == "l" else "l"
    hands = spec["hands"][tag] if isinstance(spec["hands"], dict) else spec["hands"]
    head = W.head; rot = W.rot

    # ---------------- head axes, skin in head space, face landmarks
    W.set(base.at(0))
    for o in meshes: o.hide_viewport = False
    vl.update()
    Hm = pbs["head"].matrix.copy(); R = Hm.to_3x3()
    axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
    fi = max(range(3), key=lambda i: abs((R @ axes[i]).y)); face_l = axes[fi] * (1 if (R @ axes[fi]).y < 0 else -1)
    ui = max((i for i in range(3) if i != fi), key=lambda i: abs((R @ axes[i]).z)); up_l = axes[ui] * (1 if (R @ axes[ui]).z > 0 else -1)
    left_l = up_l.cross(face_l)
    if (R @ left_l).x < 0: left_l = -left_l
    head_mesh = next(o for o in meshes if "Skin_Head" in o.name)
    hbvh, _ = mesh_bvh(head_mesh, Hm.inverted() @ arm.matrix_world.inverted())

    def cast(drop, lateral=0.0):
        hit = hbvh.ray_cast(face_l * 30.0 - up_l * drop + left_l * lateral, -face_l)
        return hit[0]
    profile = []; d = -10.0
    while d < 16.0:
        h = cast(d); profile.append((d, h.dot(face_l) if h is not None else -99.0, h)); d += 0.25
    chin = None
    for a, b in zip(profile, profile[1:]):
        if a[0] > 0.5 and a[1] > -50 and b[1] < a[1] - 1.5: chin = a; break
    assert chin is not None, ("no chin", [(p[0], round(p[1], 1)) for p in profile])
    nose = max((p for p in profile if chin[0] - 11 < p[0] < chin[0] - 3.5), key=lambda p: p[1])
    lips = max((p for p in profile if nose[0] + 1.5 < p[0] < chin[0] - 1.8), key=lambda p: p[1])
    land = {"nose": nose[2], "chin": chin[2], "lips": lips[2], "mouthchin": (lips[2] + chin[2]) * .5}
    measures = {}
    for s in ("l", "r"):
        c = cast(nose[0] + 0.6, SIDE[s] * 4.2)
        land["cheek_" + s] = c if c is not None else nose[2] + left_l * SIDE[s] * 4.2
    for s in ("l", "r"):
        c = cast(nose[0] - 1.6, SIDE[s] * 6.0)                 # cheekbone, out towards the temple
        land["cheekbone_" + s] = c if c is not None else land["cheek_" + s] + left_l * SIDE[s] * 1.5 + up_l * 2.0
        c = cast(nose[0] + 1.0, SIDE[s] * 4.8)
        land["cheekside_" + s] = c if c is not None else land["cheek_" + s]
    for s in ("l", "r"):
        c = cast(chin[0] - 1.2, SIDE[s] * 4.6)
        land["jaw_" + s] = c if c is not None else chin[2] + left_l * SIDE[s] * 4.6 - face_l * 2.5 + up_l * 1.2
    for s in ("l", "r"):
        c = cast(nose[0] + 0.0, SIDE[s] * 5.4)                 # middle of the cheek, level with the tip of the nose
        land["cheekmid_" + s] = c if c is not None else land["cheek_" + s]
        c = cast(chin[0] - 0.4, SIDE[s] * 4.2)                 # lower edge of the jaw beside the chin
        land["jawlow_" + s] = c if c is not None else land["jaw_" + s]
    for s in ("l", "r"):
        # just above and in front of the ear: where a hand goes to tuck hair or scratch
        c = hbvh.ray_cast(left_l * SIDE[s] * 30.0 - up_l * (nose[0] - 2.5) + face_l * (nose[1] - 8.5), -left_l * SIDE[s])[0]
        land["ear_" + s] = c if c is not None else land["cheekbone_" + s] - face_l * 5.0 + up_l * 1.0
    # back of the neck: the lowest point of the head skin that a ray from behind still meets behind the head bone
    nape = None
    for extra in (3.0, 2.0, 1.0, 0.0, -1.0, -2.0):
        hit = hbvh.ray_cast(-face_l * 30.0 - up_l * (chin[0] + extra), face_l)[0]
        if hit is not None and hit.dot(face_l) < -3.0:
            nape = hit; measures["nape_drop"] = chin[0] + extra; break
    land["nape"] = nape if nape is not None else -face_l * 7.0 - up_l * chin[0]
    for s in ("l", "r"):
        c = cast(nose[0] - 3.8, SIDE[s] * 3.1)                 # the eye
        land["eye_" + s] = c if c is not None else nose[2] + up_l * 3.8 + left_l * SIDE[s] * 3.1 - face_l * 2.0
    nb = cast(lips[0] - 1.3)
    land["nose_base"] = nb if nb is not None else lips[2] + up_l * 1.3
    uc = hbvh.ray_cast(chin[2] - up_l * 9.0 - face_l * 2.2, up_l)[0]
    land["under_chin"] = uc if uc is not None else chin[2] - up_l * 1.5 - face_l * 2.2
    measures.update({"nose_drop": nose[0], "lips_drop": lips[0], "chin_drop": chin[0]})

    # ---------------- thigh surface
    to_arm = arm.matrix_world.inverted(); thigh_bvhs = []
    for o in meshes:
        groups = {g.index: g.name for g in o.vertex_groups}
        if not any(re.match(r"thigh_", nm) for nm in groups.values()): continue
        dom = {}
        for v in o.data.vertices:
            if v.groups:
                g = max(v.groups, key=lambda g: g.weight); dom[v.index] = groups.get(g.group, "")
        keep = lambda p, dom=dom: all(dom.get(i, "").startswith("thigh_") for i in p.vertices)
        thigh_bvhs.append(mesh_bvh(o, to_arm, keep)[0])
    top_bvhs = []
    for o in meshes:
        if any(k in o.name for k in ("Skin_Head", "EYE", "Eyelash", "Teeth", "Tongue", "Hair", "Scalp")): continue
        top_bvhs.append(mesh_bvh(o, to_arm)[0])

    def body_top(p):
        """Height of the body surface (clothes, skin) straight under a point, on the listening pose."""
        best = None
        for b in top_bvhs:
            h = b.ray_cast(Vector((p.x, p.y, p.z + 30.0)), Vector((0, 0, -1)))
            if h[0] is not None and (best is None or h[0].z > best): best = h[0].z
        return best

    def thigh_top(xy, z_from):
        best = None
        for b in thigh_bvhs:
            h = b.ray_cast(Vector((xy[0], xy[1], z_from)), Vector((0, 0, -1)))
            if h[0] is not None and (best is None or h[0].z > best.z): best = h[0]
        return best
    # ---------------- torso as elliptic slices in spine_03 space (elbows and forearms must stay outside it)
    S3 = pbs["spine_03"].matrix.copy(); R3i = S3.to_3x3().inverted()
    ax_u, ax_f, ax_l = (R3i @ UP).normalized(), (R3i @ FWD).normalized(), (R3i @ LEFT).normalized()
    slices = {}
    dg = bpy.context.evaluated_depsgraph_get(); dg.update()
    for o in meshes:
        groups = {g.index: g.name for g in o.vertex_groups}
        if not any(nm.startswith("spine_") for nm in groups.values()): continue
        ev = o.evaluated_get(dg); me = ev.to_mesh(); M = S3.inverted() @ to_arm @ o.matrix_world
        for v in o.data.vertices:
            if not v.groups: continue
            g = max(v.groups, key=lambda g: g.weight)
            if not groups.get(g.group, "").startswith(("spine_", "pelvis")): continue
            q = M @ me.vertices[v.index].co
            slices.setdefault(int(q.dot(ax_u) // 3), []).append((q.dot(ax_l), q.dot(ax_f)))
        ev.to_mesh_clear()
    torso = {}
    for k, pts in slices.items():
        if len(pts) < 20: continue
        ls = [p[0] for p in pts]; fs = [p[1] for p in pts]
        torso[k] = ((max(ls) + min(ls)) / 2, (max(ls) - min(ls)) / 2, (max(fs) + min(fs)) / 2, (max(fs) - min(fs)) / 2)
    def torso_signed(p):
        """Approximate distance (cm) outside the torso slice at that height (negative inside)."""
        q = pbs["spine_03"].matrix.inverted() @ p
        k = int(q.dot(ax_u) // 3)
        if k not in torso: return 99.0
        cl, rl, cf, rf = torso[k]
        x, y = (q.dot(ax_l) - cl) / rl, (q.dot(ax_f) - cf) / rf
        r = math.sqrt(x * x + y * y)
        return (r - 1.0) * (rl * rf * r) / max(1e-6, math.sqrt((rf * x) ** 2 + (rl * y) ** 2)) if r > 1e-6 else -min(rl, rf)
    for o in meshes: o.hide_viewport = True
    vl.update()

    # ---------------- hand calibration on the base pose
    rest = arm.data.bones
    cal = {}
    for s in ("l", "r"):
        lo = rest[f"lowerarm_{s}"]; hb = rest[f"hand_{s}"]
        cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
        tw = sorted([bn for bn in rest if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)],
                    key=lambda bn: (bn.head_local - hb.head_local).length)
        cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac)
                             for bn, frac in zip(tw, (0.7, 0.35))]
        H = head(f"hand_{s}"); a = head(f"middle_01_{s}") - H
        nrm = (head(f"index_01_{s}") - H).cross(head(f"pinky_01_{s}") - H)
        bent = sum(((head(f"{nm}_03_{s}") - head(f"{nm}_01_{s}")) for nm in F4), Vector())
        bent -= a.normalized() * bent.dot(a.normalized())
        if nrm.dot(bent) < 0: nrm = -nrm
        Rh = pbs[f"hand_{s}"].matrix.to_3x3().inverted()
        cal[f"fd_{s}"] = Rh @ a.normalized()
        cal[f"pn_{s}"] = Rh @ (nrm - a.normalized() * nrm.dot(a.normalized())).normalized()
        cal[f"kd_{s}"] = a.length
        # handedness: palm side = sgn * (finger direction x across), with across = index knuckle -> pinky knuckle
        fd = a.normalized(); across = orth(head(f"pinky_01_{s}") - head(f"index_01_{s}"), fd)
        guess = 1.0 if fd.cross(across).dot(pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"pn_{s}"]) > 0 else -1.0
        # anatomy: a left hand with its fingers forward and the index finger towards the middle has the palm down
        # when (finger direction x index->pinky) points up, so the palm side is minus that cross product for the
        # left hand and plus it for the right hand
        cal[f"sgn_{s}"] = -1.0 if s == "l" else 1.0
        print("[EV] palm side", tag, s, "bent-finger guess", guess, "anatomy", cal[f"sgn_{s}"], flush=True)
        # every calibration that used the palm normal now follows the anatomical side
        cal[f"pn_{s}"] = pbs[f"hand_{s}"].matrix.to_3x3().inverted() @ (fd.cross(across) * cal[f"sgn_{s}"]).normalized()
        # distal segments: direction in the bone's own space, taken as continuing the middle segment at rest
        for nm in F4 + ("thumb",):
            b3 = rest[f"{nm}_03_{s}"]; b2 = rest[f"{nm}_02_{s}"]
            cal[f"d3_{nm}_{s}"] = b3.matrix_local.to_3x3().inverted() @ (b3.head_local - b2.head_local).normalized()
            cal[f"l3_{nm}_{s}"] = (b3.head_local - b2.head_local).length * .85
    adjacent_min = {"F": 1.22, "M": 1.42}[tag]     # finger centres closer than this means the skin overlaps
    THUMB_CLEAR = {"F": 1.55, "M": 1.75}[tag]

    def hand_frame(s):
        H = head(f"hand_{s}"); fd = (head(f"middle_01_{s}") - H).normalized()
        across = orth(head(f"pinky_01_{s}") - head(f"index_01_{s}"), fd)
        pn = fd.cross(across) * cal[f"sgn_{s}"]
        return H, fd, across, pn

    def chain(s, nm):
        """Joint heads and the estimated tip of a finger (armature space)."""
        p1, p2, p3 = (head(f"{nm}_0{k}_{s}") for k in (1, 2, 3))
        tip = p3 + rot(f"{nm}_03_{s}") @ cal[f"d3_{nm}_{s}"] * cal[f"l3_{nm}_{s}"]
        return [p1, p2, p3, tip]

    def seg_dirs(s, nm):
        c = chain(s, nm)
        d0 = (c[0] - head(f"{nm}_metacarpal_{s}")).normalized() if nm != "thumb" else None
        return [d0, (c[1] - c[0]).normalized(), (c[2] - c[1]).normalized(), (c[3] - c[2]).normalized()]

    hinge = {}

    def calibrate_hinges():
        """Each joint's flexion axis in its own bone's space, taken on the listening pose (fingers nearly straight).
        Measuring the axis again on a curled finger is unstable: near 90 degrees its sign flips and the next joint
        bends sideways or backwards."""
        for s in ("l", "r"):
            H, fd, across, pn = hand_frame(s)
            for nm in F4:
                d = seg_dirs(s, nm)
                n_hat = d[0].cross(across).normalized()
                a2, b2 = orth(d[0], n_hat), orth(d[1], n_hat)
                sigma0 = math.atan2(a2.cross(b2).dot(n_hat), a2.dot(b2))
                ax0 = orth(across, d[0])
                if ax0.cross(d[0]).dot(pn) < 0: ax0 = -ax0
                ax_mcp = (Matrix.Rotation(sigma0, 3, n_hat) @ ax0).normalized()
                for j in range(3):
                    bone = f"{nm}_0{j + 1}_{s}"
                    hinge[bone] = rot(bone).to_matrix().inverted() @ ax_mcp
            dt = seg_dirs(s, "thumb")
            for j in (1, 2):
                bone = f"thumb_0{j + 1}_{s}"
                ax = orth(dt[j].cross(pn), dt[j])
                if ax.cross(dt[j]).dot(pn) < 0: ax = -ax
                hinge[bone] = rot(bone).to_matrix().inverted() @ ax

    def hinge_w(bone): return (rot(bone).to_matrix() @ hinge[bone]).normalized()

    def flex_j(s, nm, j, d=None):
        """Flexion (deg, + towards the palm) of joint j of a finger and the axis to turn it about."""
        d = d or seg_dirs(s, nm)
        ax = orth(hinge_w(f"{nm}_0{j + 1}_{s}"), d[j])
        return math.degrees(math.atan2(d[j].cross(d[j + 1]).dot(ax), d[j].dot(d[j + 1]))), ax

    def spread_j(s, nm):
        """Spread (deg, + towards the pinky side) of a finger at its knuckle, read from the knuckle's hinge so it
        does not depend on how far the finger is curled; and the axis to turn it about."""
        H, fd, across, pn = hand_frame(s); d = seg_dirs(s, nm)
        n_hat = d[0].cross(across).normalized()
        ref = orth(across, d[0])
        if ref.cross(d[0]).dot(pn) < 0: ref = -ref
        ref = orth(ref, n_hat); cur = orth(hinge_w(f"{nm}_01_{s}"), n_hat)
        return math.degrees(math.atan2(ref.cross(cur).dot(n_hat), ref.dot(cur))), n_hat

    def measure_fingers(s):
        """Flexion of every joint and the spread at every knuckle, now."""
        out = {}
        for nm in F4:
            d = seg_dirs(s, nm)
            out[nm] = dict(flex=[flex_j(s, nm, j, d)[0] for j in range(3)], spread=spread_j(s, nm)[0])
        dt = seg_dirs(s, "thumb")
        out["thumb"] = dict(flex=[flex_j(s, "thumb", j, dt)[0] for j in (1, 2)])
        return out

    def thumb_tip_target(s, kind):
        H, fd, across, pn = hand_frame(s)
        ci, cm = chain(s, "index"), chain(s, "middle")
        if kind == "over_fingers":
            mid = (ci[1] + cm[1]) * .5
            return mid + (mid - (H + head(f"middle_01_{s}")) * .5).normalized() * 1.3 - across * 0.4
        if kind == "along_index":
            return ci[1] - across * 1.5 - pn * 0.2 + fd * 0.3
        if kind == "beside":
            return ci[0] + fd * 2.2 - across * 2.4 + pn * 1.0
        return None

    def set_fingers(s, shape, base_m, e, spread_extra=None):
        """Fingers to the shape, a share e of the way from the pose measured in base_m."""
        sh = SHAPES[shape]
        spread_extra = spread_extra or {}
        for nm in F4:
            cur, ax_s = spread_j(s, nm)
            want = sh["spread"][nm] + spread_extra.get(nm, 0.0)
            goal = base_m[nm]["spread"] + (want - base_m[nm]["spread"]) * e
            W.rotate_about_head(f"{nm}_01_{s}", Matrix.Rotation(math.radians(goal - cur), 3, ax_s))
            for j in range(3):
                cur, ax = flex_j(s, nm, j)
                goal = base_m[nm]["flex"][j] + (sh["flex"][nm][j] - base_m[nm]["flex"][j]) * e
                W.rotate_about_head(f"{nm}_0{j + 1}_{s}", Matrix.Rotation(math.radians(max(goal, -5.0) - cur), 3, ax))
        aim, t2, t3 = sh["thumb"]
        if (aim == "base" and not (t2 or t3)) or aim == "clasp":
            return
        for j, tgt in ((1, t2), (2, t3)):
            cur, ax = flex_j(s, "thumb", j)
            goal = base_m["thumb"]["flex"][j - 1] + (tgt - base_m["thumb"]["flex"][j - 1]) * e
            W.rotate_about_head(f"thumb_0{j + 1}_{s}", Matrix.Rotation(math.radians(goal - cur), 3, ax))
        if aim != "base": aim_thumb(s, thumb_tip_target(s, aim), e)

    def aim_thumb(s, target, e, limit=70.0):
        if target is None: return
        for _ in range(3):
            aim_once(s, target, e, limit)
            ct = chain(s, "thumb"); worst = None
            for nm in F4:
                cf = chain(s, nm)
                for i in (1, 2):
                    for j in (0, 1, 2):
                        for u in (0.0, 0.5, 1.0):
                            p = ct[i].lerp(ct[i + 1], u); dv = cf[j + 1] - cf[j]
                            tt = max(0.0, min(1.0, (p - cf[j]).dot(dv) / max(dv.length_squared, 1e-9))); q = cf[j] + dv * tt
                            if worst is None or (p - q).length < worst[0]: worst = ((p - q).length, p - q)
            if worst is None or worst[0] >= THUMB_CLEAR: return
            target = target + worst[1].normalized() * (THUMB_CLEAR - worst[0] + 0.2)

    def aim_once(s, target, e, limit):
        for _ in range(2):
            h1 = head(f"thumb_01_{s}"); tip = chain(s, "thumb")[3]
            a, b = tip - h1, target - h1
            if a.length < 1e-4 or b.length < 1e-4: return
            q = a.rotation_difference(b); ang = min(math.degrees(q.angle), limit) * e
            if ang < .2: return
            W.rotate_about_head(f"thumb_01_{s}", Matrix.Rotation(math.radians(ang), 3, q.axis))

    def shape_hand(s, shape, base_m, e_pos, w_final, extra=None):
        """Loosely curled as soon as the hand leaves its rest, the final shape only near the goal."""
        set_fingers(s, "relaxed", base_m, sms(e_pos / .35))
        mid = measure_fingers(s)
        set_fingers(s, shape, mid, w_final, extra)
        fix_adjacent(s, shape, mid, w_final)

    def wiggle_fingers(s, amounts):
        """Add a little flexion (degrees) to the knuckle and middle joint of the named fingers."""
        for nm, deg in amounts.items():
            if abs(deg) < .05: continue
            for j, share in ((0, .6), (1, .4)):
                cur, ax = flex_j(s, nm, j)
                W.rotate_about_head(f"{nm}_0{j + 1}_{s}", Matrix.Rotation(math.radians(deg * share), 3, ax))

    def thumb_out_of_face(s, target, w):
        """Re-aim the thumb until it no longer sits inside the skin."""
        for _ in range(5):
            c = chain(s, "thumb"); worst = min((head_signed(p_)[0], i) for i, p_ in enumerate(c[1:], 1))
            if worst[0] >= 0.8: return
            dw, nw = head_signed(c[worst[1]])
            target = target + nw * (0.9 - dw + 0.2)
            aim_once(s, target, w, 70.0)

    def fix_adjacent(s, shape, base_m, e):
        """Spread neighbouring fingers again where they come closer than the listening pose allows."""
        extra = {}
        for _ in range(3):
            worst = None
            for a, b in (("index", "middle"), ("middle", "ring"), ("ring", "pinky")):
                ca, cb = chain(s, a), chain(s, b)
                dmin = min(seg_dist(ca[i], ca[i + 1], cb[i], cb[i + 1]) for i in (0, 1, 2))
                if dmin < adjacent_min and (worst is None or dmin < worst[0]): worst = (dmin, a, b)
            if worst is None: return extra
            # move the finger further from the middle finger outwards: index towards the thumb (-), ring/pinky (+)
            outer = {("index", "middle"): "index", ("middle", "ring"): "ring", ("ring", "pinky"): "pinky"}[(worst[1], worst[2])]
            extra[outer] = extra.get(outer, 0.0) + (-3.0 if outer == "index" else 3.0)
            set_fingers(s, shape, base_m, e, extra)
        return extra

    def twist_fix(s, ref_hqb):
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) -
                    twist_angle(ref_hqb, cal[f"hand_axis_{s}"]))
        last = state["tw_last"].get(s)
        if last is not None:              # stay on the same turn as the previous frame (no flip at +-180 degrees)
            while d_tw - last > math.pi: d_tw -= 2 * math.pi
            while d_tw - last < -math.pi: d_tw += 2 * math.pi
        state["tw_now"][s] = d_tw
        for name, axis, frac in cal[f"twist_{s}"]:
            # absolute: the frame's base twist plus a share of the hand's (re-solving must not add up)
            pbs[name].rotation_quaternion = twist_ref[name] @ Quaternion(axis, frac * d_tw)
        vl.update()
        return math.degrees(d_tw)

    def head_signed(p):
        Hc = pbs["head"].matrix; pl = Hc.inverted() @ p
        loc, nor, idx, dist = hbvh.find_nearest(pl)
        if loc is None: return 99.0, Vector((0, 0, 1))
        sd = (1.0 if (pl - loc).dot(nor) >= 0 else -1.0) * dist
        if dist > 4.0: sd = dist            # a hand point inside the head never lies that deep: inner faces mislead
        if sd < 0:      # inside: go out through the nearest point of the skin
            return sd, (Hc.to_3x3() @ (loc - pl)).normalized()
        return sd, (Hc.to_3x3() @ nor).normalized()

    twist_ref = {}
    arm_bones = {s: [f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}"] + [t[0] for t in cal[f"twist_{s}"]] for s in ("l", "r")}

    def solve_arm(s, wrist, hand_q, pole_pref, ref_hqb, prev, fixed=None, roll_axis=None, roll_max=0, table=0.0,
                  elbow_drop=4.0, pole_rate=0):
        """IK with the elbow direction searched around the shoulder-wrist axis, and (optionally) the hand rolled about
        its own finger direction, for the least forearm twist. Returns ((pole angle, roll), twist in degrees)."""
        keep = {b: pbs[b].matrix_basis.copy() for b in arm_bones[s]}
        Sh = head(f"upperarm_{s}"); axis = (wrist - Sh).normalized()
        def attempt(ang, roll):
            for b, m in keep.items(): pbs[b].matrix_basis = m
            vl.update()
            pole = Matrix.Rotation(math.radians(ang), 3, axis) @ pole_pref
            W.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", wrist, pole)
            q = (Quaternion(roll_axis, math.radians(roll)) @ hand_q) if roll_axis is not None and roll else hand_q
            W.set_world_rot(f"hand_{s}", q)
            d_tw = math.degrees(wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) -
                                     twist_angle(ref_hqb, cal[f"hand_axis_{s}"])))
            el = head(f"lowerarm_{s}")
            cost = abs(d_tw) * .5 + max(0.0, abs(d_tw) - 60) * 3 + 0.35 * abs(ang) + 0.6 * abs(roll)
            if prev is not None: cost += 0.6 * abs(ang - prev[0]) + 0.8 * abs(roll - prev[1])
            if SIDE[s] * el.x < 1.5: cost += 150
            # the elbow stays this far below the shoulder (more for motions that must not cover the face)
            over = el.z - (head(f"upperarm_{s}").z - elbow_drop)
            if over > 0: cost += 120 if elbow_drop == 4.0 else over * 14.0
            for u_ in (.5, .75):             # the forearm does not pass through the head or neck
                d_ = head_signed(el.lerp(head(f"hand_{s}"), u_))[0]
                if d_ < 4.5: cost += (4.5 - d_) * 30.0
            wr = head(f"hand_{s}")
            fd_w = (pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"fd_{s}"]).normalized()
            bend = math.degrees((wr - el).angle(fd_w))               # wrist: the hand should roughly continue the forearm
            cost += max(0.0, bend - 25.0) * 2.2
            cost += max(0.0, SIDE[s] * el.x - (SIDE[s] * Sh.x + 6.0)) * 5.0    # elbow flung out past the shoulder
            if table:        # the elbow rests on the table: at its height, out in front of the body
                cost += (abs(el.z - (TABLE_Z + ELBOW_ON_TABLE)) * 6.0 + max(0.0, el.y + 15.0) * 4.0) * table
            for p_, need in ((el, 4.5), (el.lerp(wr, .4), 3.5)):     # elbow and forearm outside the body
                d_ = torso_signed(p_)
                if d_ < need: cost += (need - d_) * 40
            return cost
        if fixed is None and pole_rate and prev is not None:
            # follow the previous frame's elbow direction: no jump from one solution to another
            ang = min([a for a in range(int(prev[0]) - pole_rate, int(prev[0]) + pole_rate + 1, 4) if -130 <= a <= 130],
                      key=lambda a: attempt(a, prev[1]))
            roll = prev[1]
        elif fixed is None:
            ang = min(range(-120, 121, 20), key=lambda a: attempt(a, 0))
            roll = 0
            if roll_axis is not None and roll_max:
                rolls = [r for r in range(-roll_max, roll_max + 1, 10)]
                roll = min(rolls, key=lambda r: attempt(ang, r))
            for step in (10, 5):
                ang = min((ang - step, ang, ang + step), key=lambda a: attempt(a, roll))
            if roll_axis is not None and roll_max:
                roll = min((roll - 5, roll, roll + 5), key=lambda r: attempt(ang, r) if abs(r) <= roll_max else 1e9)
        else:
            ang, roll = fixed
        attempt(ang, roll)
        return (ang, roll), twist_fix(s, ref_hqb)

    def hand_points(s):
        pts = {}
        for nm in F4 + ("thumb",):
            c = chain(s, nm)
            for k in (1, 2, 3): pts[f"{nm}_0{k}"] = c[k - 1]
            pts[f"{nm}_tip"] = c[3]
        H, fd, across, pn = hand_frame(s)
        pts["knuckle"] = head(f"middle_01_{s}")
        pts["palm"] = (H + pts["knuckle"]) * .5 + pn * 1.0
        pts["wrist"] = H.copy()
        return pts

    def goal_rot(s, points, palm):
        return (frame3(points, palm) @ frame3(cal[f"fd_{s}"], cal[f"pn_{s}"]).transposed()).to_quaternion()

    calibrate_hinges()

    # ---------------- one frame
    report = {"min_face_clear": 99.0, "contact_gap": [], "max_twist_deg": {}, "adjacent_cm": 99.0, "thumb_index_cm": 99.0,
              "clasp_cross_cm": 99.0}
    state = {"pole": {}, "lean": 0.0, "tw_last": {}, "tw_now": {}}
    still = spec.get("still", 0.0); held_base = base.at(0)

    def pose_frame(k, lean_override=None, clasp=None, record=True):
        t = k / FPS
        bp = base_pose(k)
        e_all = env(t, *spec["envelope"])
        if still:
            bp = L.blend_pose(bp, held_base, lambda b: 0.0 if L.is_leg(b) else still * e_all)
        W.set(bp)
        if record:
            state["tw_last"] = dict(state["tw_now"]); state["tw_now"] = {}
        ref = {}
        for s in ("l", "r"):
            for name, axis, frac in cal[f"twist_{s}"]: twist_ref[name] = pbs[name].rotation_quaternion.copy()
            ref[f"wrist_{s}"] = head(f"hand_{s}").copy(); ref[f"hq_{s}"] = rot(f"hand_{s}").copy()
            ref[f"hqb_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
            ref[f"bend_{s}"] = W.bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
            ref[f"fing_{s}"] = measure_fingers(s)
        if spec["lean"] in ("clasp", "table"):
            lean = (lean_override if lean_override is not None else state["lean"]) * e_all
        else:
            lean = spec["lean"](t)
        sway = spec["sway"](t) if "sway" in spec else 0.0       # + = towards the main hand's side
        twist = spec["twist"](t) if "twist" in spec else 0.0    # + = shoulders turn towards the main hand's side
        if abs(lean) > 1e-4 or abs(sway) > 1e-4 or abs(twist) > 1e-4:
            for b in ("spine_01", "spine_02", "spine_03", "spine_04", "spine_05"):
                W.rotate_about_head(b, Matrix.Rotation(math.radians(SIDE[T] * twist / 5.0), 3, UP) @
                                    Matrix.Rotation(math.radians(-SIDE[T] * sway / 5.0), 3, FWD) @
                                    Matrix.Rotation(math.radians(lean / 5.0), 3, LEFT))
        shrug = spec["shrug"](t) if "shrug" in spec else 0.0     # cm, + = shoulders up
        if abs(shrug) > 1e-4:
            for s_ in ("l", "r"):
                cl = f"clavicle_{s_}"
                reach = (head(f"upperarm_{s_}") - head(cl)).length
                W.rotate_about_head(cl, Matrix.Rotation(SIDE[s_] * shrug / max(reach, 1.0), 3, FWD))
        hd = dict(spec["head"](t, e_all))
        # "to hand" values are mirrored for the main hand's side (+x is the listener's left)
        hd["roll"] = hd.get("roll", 0.0) - SIDE[T] * hd.get("roll_to_hand", 0.0)
        hd["yaw"] = hd.get("yaw", 0.0) + SIDE[T] * hd.get("yaw_to_hand", 0.0) - twist * SIDE[T] * 0.0
        pitch = hd.get("pitch", 0.0) + lean * 0.85
        for b, share in (("neck_01", .35), ("head", .65)):
            Rx = Matrix.Rotation(math.radians(-pitch * share), 3, LEFT)
            Rz = Matrix.Rotation(math.radians(hd.get("yaw", 0.0) * share), 3, UP)
            Ry = Matrix.Rotation(math.radians(hd.get("roll", 0.0) * share), 3, FWD)
            W.rotate_about_head(b, Rz @ Ry @ Rx)
        Hc = pbs["head"].matrix; Rh = Hc.to_3x3()
        up_w, face_w, left_w = [(Rh @ v).normalized() for v in (up_l, face_l, left_l)]

        solved = {}; info = {}
        for hs in hands:
            s = T if hs["side"] == "T" else S
            a0, a1, b0, b1 = hs["win"]
            u_in = clamp01((t - a0) / (a1 - a0)); u_out = clamp01((t - b0) / (b1 - b0))
            e = sms(u_in) * (1 - sms(u_out))
            travel = math.sin(math.pi * sms(u_in)) if u_out == 0 else math.sin(math.pi * sms(u_out))
            if e <= 1e-4: continue
            inward = -left_w * SIDE[s]
            def fr(v): return up_w * v[0] + face_w * v[1] + inward * v[2]
            prev = state["pole"].get(s) if record else None
            # the hand takes its shape only near where it is going; on the way it stays a relaxed hand
            w_shape = sms((u_in - .5) / .5) * (1.0 - sms(u_out / .5))
            def lm_point(name, off):
                other = "r" if s == "l" else "l"
                key = {"cheekbone": "cheekbone_" + s, "cheek": "cheek_" + s, "jaw": "jaw_" + s, "cheekmid": "cheekmid_" + s,
                       "jawlow": "jawlow_" + s, "ear": "ear_" + s, "eye": "eye_" + s, "cheek_far": "cheekside_" + other}.get(name, name)
                return Hc @ land[key] + fr(off)
            if hs["kind"] == "face":
                shape_hand(s, hs["shape"], ref[f"fing_{s}"], e, w_shape)
                (ca, la, oa, clear_a), (cb_, lb, ob) = hs["a"], hs["b"]
                anchor = lm_point(la, oa); tB = lm_point(lb, ob)
                if "stroke" in hs: anchor = anchor + up_w * hs["stroke"](t)
                if "move" in hs:
                    shift_ = fr(hs["move"](t)); anchor = anchor + shift_; tB = tB + shift_
                if "wiggle" in hs: wiggle_fingers(s, {nm: v * w_shape for nm, v in hs["wiggle"](t).items()})
                # orientation from two contacts: the hand's a->b line lies on the face's a->b line, palm as told
                Rh_i = pbs[f"hand_{s}"].matrix.to_3x3().inverted(); pts0 = hand_points(s)
                v_local = (Rh_i @ (pts0[cb_] - pts0[ca])).normalized()
                if "wrist" in hs:      # curled hands: say where the wrist hangs from the contact instead of the palm
                    w_local = (Rh_i @ (head(f"hand_{s}") - pts0[ca])).normalized()
                    goal_q = (frame3(tB - anchor, fr(hs["wrist"])) @ frame3(v_local, w_local).transposed()).to_quaternion()
                else:
                    goal_q = (frame3(tB - anchor, fr(hs["palm"])) @ frame3(v_local, cal[f"pn_{s}"]).transposed()).to_quaternion()
                hand_q = ref[f"hq_{s}"].slerp(goal_q if ref[f"hq_{s}"].dot(goal_q) >= 0 else -goal_q, sms((e - .05) / .9))
                W.set_world_rot(f"hand_{s}", goal_q)
                off = hand_points(s)[ca] - head(f"hand_{s}")
                hs = dict(hs, contact=ca, clear=clear_a)
                hang = Vector((SIDE[s] * hs["elbow"][0], -hs["elbow"][1], -hs["elbow"][2])).normalized()
                pole = ref[f"bend_{s}"].lerp(hang, e).normalized()
                if "via" in hs:
                    # travel around a point (e.g. outside the ear) instead of straight through the face or neck
                    A_, B_ = ref[f"wrist_{s}"], anchor - off
                    C_ = lm_point(*hs["via"]) * 2.0 - (A_ + B_) * .5
                    target = A_ * (1 - e) ** 2 + C_ * (2 * e * (1 - e)) + B_ * (e * e)
                else:
                    target = ref[f"wrist_{s}"].lerp(anchor - off, e) + FWD * (3.0 * travel) + UP * (2.0 * travel)
                arm_opts = dict(table=e if hs.get("table") else 0.0, elbow_drop=4.0 + (hs.get("elbow_drop", 4.0) - 4.0) * e,
                                pole_rate=hs.get("pole_rate", 0))
                ang, tw = solve_arm(s, target, hand_q, pole, ref[f"hqb_{s}"], prev, **arm_opts)
                if "thumb_at" in hs:
                    aim_thumb(s, lm_point(*hs["thumb_at"]), w_shape)
                    thumb_out_of_face(s, lm_point(*hs["thumb_at"]), w_shape)
                for it in range(8):
                    pts = hand_points(s)
                    dc, nc = head_signed(pts[hs["contact"]])
                    shift = nc * ((hs["clear"] - dc) * ss((e - .55) / .4)) if dc < 6 else Vector()
                    worst = min(((head_signed(p)[0], nm) for nm, p in pts.items() if not ("thumb_at" in hs and nm in ("thumb_03", "thumb_tip"))), default=(99, ""))
                    if worst[0] < 0.85:          # nothing may sink into the face: that comes before the contact
                        dw, nw = head_signed(pts[worst[1]]); shift = nw * (0.85 - dw + 0.1)
                    if shift.length < 0.05: break
                    target = target + shift
                    ang, tw = solve_arm(s, target, hand_q, pole, ref[f"hqb_{s}"], prev, fixed=ang, **arm_opts)
                for it in range(8):              # final pass: only push out whatever is still inside the face
                    pts = hand_points(s)
                    worst = min((head_signed(p)[0], nm) for nm, p in pts.items() if not ("thumb_at" in hs and nm in ("thumb_03", "thumb_tip")))
                    if worst[0] >= 0.75: break
                    dw, nw = head_signed(pts[worst[1]])
                    target = target + nw * (0.85 - dw + 0.15)
                    ang, tw = solve_arm(s, target, hand_q, pole, ref[f"hqb_{s}"], prev, fixed=ang, **arm_opts)
                if "thumb_at" in hs: thumb_out_of_face(s, lm_point(*hs["thumb_at"]), w_shape)
                pts = hand_points(s)
                if record:
                    mc = min((head_signed(p)[0], nm) for nm, p in pts.items())
                    if mc[0] < report["min_face_clear"]:
                        report["min_face_clear"] = round(mc[0], 2); report["min_face_at"] = f"{mc[1]} t={t:.2f} e={e:.2f}"
                    if e > .98: report["contact_gap"].append(round(head_signed(pts[hs["contact"]])[0], 2))
                state["pole"][s] = ang; info[s] = tw; solved[s] = True
            elif hs["kind"] == "prop":
                # Deterministic (no search): the elbow is aimed at a spot on the table, the hand continues the
                # forearm with its palm to the face, and the knuckles sit just off the skin at the anchor.
                shape_hand(s, hs["shape"], ref[f"fing_{s}"], e, w_shape)
                lm_name, lm_off = hs["anchor"]
                surface = lm_point(lm_name, lm_off)
                normal = head_signed(surface + (surface - Hc.to_translation()).normalized() * 2.0)[1]
                anchor = surface + normal * hs["clear"]
                sh_ = head(f"upperarm_{s}")
                elbow_t = Vector((sh_.x + SIDE[s] * hs["elbow_out"], hs["elbow_y"], TABLE_Z + ELBOW_ON_TABLE))
                fdv = (anchor - elbow_t).normalized()
                for it in range(4):
                    goal_q = goal_rot(s, fdv, -normal)
                    W.set_world_rot(f"hand_{s}", goal_q)
                    off = hand_points(s)[hs.get("contact", "knuckle")] - head(f"hand_{s}")
                    wrist_goal = anchor - off
                    pole_goal = (elbow_t - (sh_ + wrist_goal) * .5).normalized()
                    pole = ref[f"bend_{s}"].lerp(pole_goal, e).normalized()
                    hand_q = ref[f"hq_{s}"].slerp(goal_q if ref[f"hq_{s}"].dot(goal_q) >= 0 else -goal_q, sms((e - .05) / .9))
                    target = ref[f"wrist_{s}"].lerp(wrist_goal, e) + FWD * (3.0 * travel) + UP * (2.0 * travel)
                    W.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", target, pole)
                    W.set_world_rot(f"hand_{s}", hand_q)
                    fdv = (head(f"hand_{s}") - head(f"lowerarm_{s}")).normalized() if e > .5 else fdv
                info[s] = twist_fix(s, ref[f"hqb_{s}"]); solved[s] = True
                if record:
                    pts = hand_points(s)
                    mc = min((head_signed(p_)[0], nm) for nm, p_ in pts.items())
                    if mc[0] < report["min_face_clear"]:
                        report["min_face_clear"] = round(mc[0], 2); report["min_face_at"] = f"{mc[1]} t={t:.2f} e={e:.2f}"
                    if e > .98: report["contact_gap"].append(round(head_signed(pts[hs.get("contact", "knuckle")])[0], 2))
            elif hs["kind"] == "body":
                # a hand placed relative to the body: (out, forward, up) from a bone, "out" being this hand's own side
                def bv(v): return Vector((SIDE[s] * v[0], -v[1], v[2]))
                other = "r" if s == "l" else "l"
                shape_hand(s, hs["shape"], ref[f"fing_{s}"], e, w_shape)
                if "wiggle" in hs: wiggle_fingers(s, {nm: v * w_shape for nm, v in hs["wiggle"](t).items()})
                bone, off_b = hs["at"]
                anchor = head(bone.format(o=other, s=s)) + bv(off_b)
                if "move" in hs: anchor = anchor + bv(hs["move"](t))
                points_v = bv(hs["points"]).normalized() if "points" in hs else None
                if "surface" in hs:
                    # lay the hand on the body: the palm on the surface under the anchor, the fingers following
                    # the surface in the given horizontal direction (they hang about 3 cm below a straight hand)
                    z = body_top(anchor)
                    if z is not None: anchor.z = z + hs["surface"]
                    hdir = Vector((SIDE[s] * hs["fingers_to"][0], -hs["fingers_to"][1], 0.0)).normalized()
                    tip = anchor + hdir * 9.0
                    zt = body_top(tip)
                    tip.z = (zt if zt is not None else anchor.z - 4.0) + 3.5
                    points_v = (tip - anchor).normalized()
                goal_q = goal_rot(s, points_v, bv(hs["palm"]).normalized())
                hand_q = ref[f"hq_{s}"].slerp(goal_q if ref[f"hq_{s}"].dot(goal_q) >= 0 else -goal_q, sms((e - .05) / .9))
                W.set_world_rot(f"hand_{s}", goal_q)
                off = hand_points(s)[hs.get("contact", "palm")] - head(f"hand_{s}")
                hang = bv((hs["elbow"][0], hs["elbow"][1], -hs["elbow"][2])).normalized()
                pole = ref[f"bend_{s}"].lerp(hang, e).normalized()
                target = ref[f"wrist_{s}"].lerp(anchor - off, e) + FWD * (2.0 * travel) + UP * (2.5 * travel)
                ang, tw = solve_arm(s, target, hand_q, pole, ref[f"hqb_{s}"], prev,
                                    fixed=(0.0, 0.0) if hs.get("pole_fixed") else None,
                                    elbow_drop=4.0 + (hs.get("elbow_drop", 4.0) - 4.0) * e)
                state["pole"][s] = ang; info[s] = tw; solved[s] = True
            elif hs["kind"] == "cup":
                w_cup = sms((u_in - .35) / .65) * (1.0 - sms(u_out / .6))
                shape_hand(s, hs["shape"], ref[f"fing_{s}"], e, w_cup)
                o = T; elbow = head(f"lowerarm_{o}")
                dirv = Vector((SIDE[o], -.15, .12)).normalized()
                # palm up and turned back towards the body; the elbow sits in the palm and the fingers come up
                # around its outside, so nothing sticks out past the arm
                cup_q = goal_rot(s, dirv, (UP * .78 + BACK * .50).normalized())
                hand_q = ref[f"hq_{s}"].slerp(cup_q if ref[f"hq_{s}"].dot(cup_q) >= 0 else -cup_q, sms((e - .05) / .9))
                W.set_world_rot(f"hand_{s}", cup_q)
                pts_c = hand_points(s)
                grip = (pts_c["palm"] + pts_c["middle_02"]) * .5 - head(f"hand_{s}")     # where the elbow rests
                cup_pt = elbow + Vector((0.0, 0.5, -3.6))
                target = ref[f"wrist_{s}"].lerp(cup_pt - grip, e) + FWD * (5.0 * travel)
                ang, tw = solve_arm(s, target, hand_q, ref[f"bend_{s}"], ref[f"hqb_{s}"], prev, roll_axis=dirv, roll_max=50)
                state["pole"][s] = ang; info[s] = tw; solved[s] = True
            elif hs["kind"] in ("lap", "onhand"):
                set_fingers(s, hs["shape"], ref[f"fing_{s}"], e)
                fix_adjacent(s, hs["shape"], ref[f"fing_{s}"], e)
                if hs["kind"] == "lap":
                    lx, ly = hs["lap"]
                    knee = head(f"calf_{s}"); hip = head(f"thigh_{s}")
                    xy = hip.lerp(knee, ly); px = SIDE[s] * lx
                    top = thigh_top((px, xy.y), 120.0) or Vector((px, xy.y, xy.z + 8))
                    goal_q = goal_rot(s, Vector((-SIDE[s] * .55, -.83, -.1)).normalized(), Vector((0, 0, -1)))
                    W.set_world_rot(f"hand_{s}", goal_q)
                    wrist_goal = top + UP * hs.get("clear", 1.9) - (hand_points(s)["palm"] - head(f"hand_{s}"))
                else:
                    o = T; under = hand_points(o)
                    H_o, fd_o, ac_o, pn_o = hand_frame(o)
                    back = (H_o + under["knuckle"]) * .5 - pn_o * 1.2
                    goal_q = goal_rot(s, Vector((SIDE[o] * .65, -.74, -.15)).normalized(), Vector((0, 0, -1)))
                    W.set_world_rot(f"hand_{s}", goal_q)
                    wrist_goal = back + UP * 2.6 - (hand_points(s)["palm"] - head(f"hand_{s}"))
                hand_q = ref[f"hq_{s}"].slerp(goal_q if ref[f"hq_{s}"].dot(goal_q) >= 0 else -goal_q, sms((e - .05) / .9))
                target = ref[f"wrist_{s}"].lerp(wrist_goal, e) + UP * (3.0 * travel)
                # "pole_fixed": the elbow keeps its listening direction (no search, so no jump on the first solved frame)
                ang, tw = solve_arm(s, target, hand_q, ref[f"bend_{s}"], ref[f"hqb_{s}"], prev, roll_axis=Vector((0, 0, 1)), roll_max=30,
                                    fixed=(0.0, 0.0) if hs.get("pole_fixed") else None)
                state["pole"][s] = ang; info[s] = tw; solved[s] = True
            elif hs["kind"] == "clasp":
                # palms together, fingers interlaced over the backs of the other hand; the knuckle ridge on top
                # carries the chin, the thumbs rise under the jaw, the forearms run down to the elbows on the table
                c = clasp or state["clasp"]
                e1 = sms(clamp01(e / .55)); e2 = sms(clamp01((e - .30) / .70))      # join, then rise (overlapping)
                shape_hand(s, hs["shape"], ref[f"fing_{s}"], e, e1,
                           {"index": -c["fan"], "middle": -c["fan"] / 3, "ring": c["fan"] / 3, "pinky": c["fan"]})
                out = Vector((SIDE[s], 0, 0))
                chin_under = Hc @ land["chin"] - up_w * 1.0
                knuckle = Vector((Hc.to_translation().x + SIDE[s] * c["half"],
                                  chin_under.y + c["fwd"] + c["stagger"] * (1 if s == "l" else -1),
                                  chin_under.z - c["drop"]))
                elbow_t = Vector((SIDE[s] * c["elbow_x"], c["elbow_y"], TABLE_Z + ELBOW_ON_TABLE))
                fdv = (UP + FWD * math.tan(math.radians(c["tilt"]))).normalized()
                for it in range(4):
                    # the hand continues the forearm (no bent-back wrist), tipped by "tilt"
                    goal_q = goal_rot(s, fdv, -out)
                    W.set_world_rot(f"hand_{s}", goal_q)
                    off = head(f"middle_01_{s}") - head(f"hand_{s}")
                    sh = head(f"upperarm_{s}")
                    pole_goal = (elbow_t - (sh + (knuckle - off)) * .5).normalized()
                    pole = ref[f"bend_{s}"].lerp(pole_goal, e2).normalized()      # elbows go to the table as the hands rise
                    hand_q = ref[f"hq_{s}"].slerp(goal_q if ref[f"hq_{s}"].dot(goal_q) >= 0 else -goal_q, e1)
                    # where the two hands come together: low, close in front of the body, a little above the lap
                    low = Vector((knuckle.x, min(ref["wrist_l"].y, ref["wrist_r"].y) * .5 + knuckle.y * .5,
                                  max(ref["wrist_l"].z, ref["wrist_r"].z) + 9.0))
                    target = ref[f"wrist_{s}"].lerp(low - off, e1).lerp(knuckle - off, e2)
                    W.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", target, pole)
                    W.set_world_rot(f"hand_{s}", hand_q)
                    fore = (head(f"hand_{s}") - head(f"lowerarm_{s}")).normalized()
                    fdv = (fore + FWD * math.tan(math.radians(c["tilt"]))).normalized()   # V: hands lean in with the forearms
                info[s] = twist_fix(s, ref[f"hqb_{s}"]); solved[s] = True
                aim_thumb(s, chin_under + BACK * 2.3 + out * 1.6 - UP * 1.2, e)
        for s in ("l", "r"):
            hl_ = spec.get("hand_lift", {})
            key_ = s if s in hl_ else ("T" if s == T else "S")
            lift = hl_[key_](t) if key_ in hl_ else None
            if s not in solved and (abs(lean) > 1e-4 or abs(sway) > 1e-4 or abs(twist) > 1e-4 or abs(shrug) > 1e-4
                                    or lift is not None):
                goal_w = ref[f"wrist_{s}"] + (Vector(lift) if lift is not None else Vector())
                W.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", goal_w, ref[f"bend_{s}"])
                W.set_world_rot(f"hand_{s}", ref[f"hq_{s}"]); twist_fix(s, ref[f"hqb_{s}"])
        if record:
            for s, tw in info.items():
                report["max_twist_deg"][s] = max(report["max_twist_deg"].get(s, 0.0), round(abs(tw), 1))
                bend_ = math.degrees((head(f"hand_{s}") - head(f"lowerarm_{s}")).angle(pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"fd_{s}"]))
                if e_all > .98: report.setdefault("max_wrist_bend", {})[s] = max(report.get("max_wrist_bend", {}).get(s, 0.0), round(bend_, 1))
                d_ = torso_signed(head(f"lowerarm_{s}"))
                if d_ < report.get("elbow_body_cm", 99): report["elbow_body_cm"] = round(d_, 1); report["elbow_body_at"] = f"{s} t={t:.2f}"
            for s in solved:
                for a, b in (("index", "middle"), ("middle", "ring"), ("ring", "pinky")):
                    ca, cb = chain(s, a), chain(s, b)
                    report["adjacent_cm"] = min(report["adjacent_cm"], round(min(seg_dist(ca[i], ca[i + 1], cb[i], cb[i + 1]) for i in (0, 1, 2)), 2))
                ct, ci = chain(s, "thumb"), chain(s, "index")
                report["thumb_index_cm"] = min(report["thumb_index_cm"], round(min(seg_dist(ct[i], ct[i + 1], ci[j], ci[j + 1]) for i in (1, 2) for j in (0, 1, 2)), 2))
        return e_all, up_w

    def clasp_metrics():
        """Elbows over the table, closest approach of the two hands' fingers, chin to hand, wrist bend."""
        el = [head(f"lowerarm_{s}") for s in ("l", "r")]
        cross = 99.0
        for a in F4:
            for b in F4:
                ca, cb = chain("l", a), chain("r", b)
                cross = min(cross, min(seg_dist(ca[i], ca[i + 1], cb[j], cb[j + 1]) for i in (0, 1, 2) for j in (0, 1, 2)))
        pts = list(hand_points("l").values()) + list(hand_points("r").values())
        chin_gap = min(head_signed(p)[0] for p in pts)
        bend = max(math.degrees((head(f"hand_{s}") - head(f"lowerarm_{s}")).angle(head(f"middle_01_{s}") - head(f"hand_{s}")))
                   for s in ("l", "r"))
        return dict(elbow_over_table=round(sum(e.z for e in el) / 2 - TABLE_Z, 2), elbow_y=round(sum(e.y for e in el) / 2, 1),
                    cross=round(cross, 2), chin_gap=round(chin_gap, 2), wrist_bend=round(bend, 1))

    if spec["lean"] == "clasp":
        hold = int(4.0 * FPS)
        shx = abs(head("upperarm_l").x)
        base_c = dict(fan=4.0, half=1.6, stagger=0.95, fwd=0.0, drop=1.8, tilt=-15.0, elbow_x=shx * .80, elbow_y=-26.0)
        best = None
        for lean in range(0, 31, 3):
            for tilt in (-10.0, 0.0, 10.0):
                for drop in (1.4, 2.0, 2.6):
                    c = dict(base_c, tilt=tilt, drop=drop)
                    pose_frame(hold, lean_override=float(lean), clasp=c, record=False)
                    m = clasp_metrics()
                    cost = (abs(m["elbow_over_table"] - ELBOW_ON_TABLE) * 3 + max(0.0, m["elbow_y"] + 21.0) * 3
                            + abs(m["chin_gap"] - 0.9) * 2 + lean * .12 + max(0.0, m["wrist_bend"] - 25) * .15)
                    if best is None or cost < best[0]: best = (cost, lean, c, m)
        _, lean, c0, m0 = best
        bestc = None
        for fan in (0.0, 6.0, 12.0):
            for stagger in (0.8, 1.1, 1.4):
                for half, extra_drop in ((1.6, 0.0), (2.0, 0.0), (2.4, 0.0), (2.0, 0.7), (2.4, 0.7)):
                    c = dict(c0, fan=fan, stagger=stagger, half=half, drop=c0["drop"] + extra_drop)
                    pose_frame(hold, lean_override=float(lean), clasp=c, record=False)
                    m = clasp_metrics()
                    cost = (-min(m["cross"], 1.6) * 10 + abs(m["chin_gap"] - 0.9) * 2 + max(0.0, 0.6 - m["chin_gap"]) * 20
                            + abs(m["elbow_over_table"] - ELBOW_ON_TABLE))
                    if bestc is None or cost < bestc[0]: bestc = (cost, c, m)
        state["lean"] = float(lean); state["clasp"] = bestc[1]
        report["clasp"] = dict(lean=lean, params={k: round(v, 2) for k, v in bestc[1].items()}, at_hold=bestc[2], first=m0)

    if spec["lean"] == "table":
        # lean forward just far enough that the propped elbow comes down onto the table
        hold = int(spec["length"] * .5 * FPS); best = None
        for lean2 in range(0, 57, 3):
            lean = lean2 / 2.0
            state["pole"].clear()
            pose_frame(hold, lean_override=float(lean), record=False)
            el = head(f"lowerarm_{T}")
            err = abs(el.z - (TABLE_Z + ELBOW_ON_TABLE)) + max(0.0, el.y + 15.0) * .5
            bend = math.degrees((head(f"hand_{T}") - el).angle(pbs[f"hand_{T}"].matrix.to_3x3() @ cal[f"fd_{T}"]))
            cost = err * 3 + max(0.0, bend - 35) * .2 + lean * .04
            if best is None or cost < best[0]: best = (cost, lean, round(el.z - TABLE_Z, 1), round(el.y, 1), round(bend))
        state["lean"] = float(best[1]); state["pole"].clear()
        report["table"] = dict(lean=best[1], elbow_over_table=best[2], elbow_y=best[3], wrist_bend=best[4])

    poses, faces = [], []
    for k in range(n):
        t = k / FPS
        e_all, _ = pose_frame(k)
        if spec["lean"] == "clasp" and k % 10 == 0 and env(t, *spec["envelope"]) > .98:
            report["clasp_cross_cm"] = min(report["clasp_cross_cm"], clasp_metrics()["cross"])
        poses.append(W.get())
        fb = dict(base_face(k))
        # A serious mouth: the listening loop's smile is taken out, the corners of the mouth come down (the
        # characters' neutral mouth already curves up), and pressing the lips is kept light because it widens
        # the mouth and reads as a held-back smile.
        # "face_release": the base loop's own face (the working face of writing or typing, a listening loop's
        # smile or passing expression) fades out, so the clip's expression is not stacked on top of it
        if spec.get("face_release") is not None:
            keep_ = 1.0 - clamp01(spec["face_release"](t))
            for key_ in fb: fb[key_] *= keep_
        for key_ in list(fb):
            if spec.get("mouth") != "keep" and key_.split("|", 1)[1] in SMILE_SHAPES: fb[key_] *= (1.0 - e_all)
        add = {sh: v * e_all for sh, v in spec["face"]["base"].items() if sh not in SMILE_SHAPES}
        # "face_gain": the same expression needs more of the shapes on one sex (the male brow and mouth-corner
        # shapes move far less skin than the female ones); blinks and eye direction are left as written
        gain_ = spec.get("face_gain", {}).get(tag, 1.0)
        for a, b, dd in spec["face"]["events"]:
            w = env(t, *a) if isinstance(a, tuple) else bump(t, a, b)
            for sh, v in dd.items():
                add[sh] = add.get(sh, 0.0) + v * w * (1.0 if sh.startswith(("eyeBlink", "eyeLook", "eyeTo")) else gain_)
        for sh in ("mouthPressLeft", "mouthPressRight"):
            if sh in add: add[sh] *= 0.45
        # eyes towards the main hand's side (negative: away from it)
        to_hand = add.pop("eyeToHand", 0.0)
        if abs(to_hand) > 1e-4:
            left = (T == "l") == (to_hand > 0)
            for sh in (("eyeLookOutLeft", "eyeLookInRight") if left else ("eyeLookOutRight", "eyeLookInLeft")):
                add[sh] = add.get(sh, 0.0) + abs(to_hand)
        # an off-task face is slack rather than stern: only a little of the corner-lowering
        # "soft": the loop's smile goes, but no stern corners are added (the clip brings its own mouth)
        mouth_gain = {"neutral": .35, "keep": 0.0, "soft": 0.0}.get(spec.get("mouth"), 1.0)
        for sh, v in SERIOUS_MOUTH[tag].items(): add[sh] = add.get(sh, 0.0) + v * e_all * mouth_gain
        for o in meshes:
            key = o.data.shape_keys
            if not key: continue
            mb = L.base_name(o.name)
            if not ("Skin_Head" in mb or "Eyelash" in mb or "EYE" in mb): continue
            for sh, v in add.items():
                if sh in key.key_blocks:
                    fb[mb + "|" + sh] = clamp01(fb.get(mb + "|" + sh, 0.0) + v)
        faces.append(fb)

    for o in meshes:
        key = o.data.shape_keys
        if not key: continue
        mb = L.base_name(o.name)
        if not ("Skin_Head" in mb or "Eyelash" in mb or "EYE" in mb): continue
        if not key.animation_data or not key.animation_data.action:
            shape = next((sh for sh in list(spec["face"]["base"]) + ["eyeBlinkLeft"] if sh in key.key_blocks), None)
            if shape: key.key_blocks[shape].keyframe_insert("value", frame=1)
    have = {(c.data_path.split('"')[1]) for c in L.fcurves_of(arm.animation_data.action) if c.data_path.startswith("pose.bones")}
    for pb in pbs:
        if pb.name not in have:
            pb.keyframe_insert("location", frame=1); pb.keyframe_insert("rotation_quaternion", frame=1); pb.keyframe_insert("scale", frame=1)
    L.write_clip(arm, poses, faces, meshes, start=1, name=f"{label}_{tag}")
    L.show(meshes)
    cg = report["contact_gap"]; report["contact_gap"] = [min(cg), max(cg)] if cg else None
    report.update(measures); report["frames"] = n; report["hand"] = T
    print("[EV]", label, tag, json.dumps(report), flush=True)
    return report


bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.context.scene.render.fps = FPS
spec = POSTURES[LABEL]
for i, tag in enumerate(TAGS):
    build(tag, LABEL, spec, x=i * 1.0)
bpy.ops.wm.save_as_mainfile(filepath=OUT)
print("[EV] saved", OUT, flush=True)
