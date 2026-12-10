"""ACT_01 typing: hands pause -> look up at the slide -> back to the keyboard -> typing again (one-shot, M and F).

Built on the shipped ACT_01_LaptopTyping clip (one female-rig file shared by both genders; the male version is the same
skeleton motion carried by the male character). Order of events, so the head never bobs on its own:
  - the hands finish a keystroke and come to rest on the keys (wrists settle a few millimetres, fingers stay curled)
  - a small inhale: the chest lifts and the shoulders ease back, the eyes go up first and blink
  - neck and head rise together to the slide and hold there, with a little drift
  - the head comes down with the eyes, the shoulders settle, the fingers lift a touch and typing picks up again
The slide-look hold is 1.9 s; the runtime can trim or stretch the hold frames (reported) for 1.7-2.1 s.

blender -b --python claude_review_typing.py -- <out.blend>
"""
import bpy, sys, os, json, math
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import claude_review_lib as L
from mathutils import Vector, Matrix, Quaternion

OUT_BLEND = sys.argv[sys.argv.index("--") + 1]
LABEL = "ACT_01_TypingPauseLook"
SRC = os.path.join(L.CLIPS, "ACT_01_LaptopTyping.fbx")
# seconds: base start (time into ACT_01), stop (hands start to rest), rise (head starts up), up (head reaches the slide),
# hold, down (seconds for the head to come back), resume (typing picks up), end | degrees: head/neck pitch, yaw, roll
TUNE = {"F": dict(base=1.0, stop=.85, rise=1.20, up=.45, hold=1.90, down=.45, resume_gap=.20, end_pad=1.4,
                  head=17.0, neck=9.0, chest=2.5, yaw=5.0, roll=2.0, eyes=.50, settle=.5, shrug=1.2),
        "M": dict(base=2.4, stop=.95, rise=1.35, up=.55, hold=1.90, down=.55, resume_gap=.25, end_pad=1.5,
                  head=15.0, neck=10.0, chest=3.0, yaw=-4.0, roll=-1.0, eyes=.42, settle=.6, shrug=1.6)}

bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene; sc.render.fps = L.FPS
report = {}
base = L.Clip(SRC)
HEAD_MESH = next((k.split("|")[0] for k in base.face_at(0) if k.startswith("FT2_Skin_Head")), None)


def face_values(k):
    f = base.face_at(k); out = {}
    for key, v in f.items():
        mb, shape = key.split("|", 1)
        if mb == HEAD_MESH: out[shape] = v
    for key, v in f.items():
        out.setdefault(key.split("|", 1)[1], v)
    return out


for gi, tag in enumerate(("F", "M")):
    T = TUNE[tag]
    label = f"{LABEL}_{tag}"
    arm, meshes, col = L.container(tag, label, x=gi * 0.9, src=SRC if tag == "F" else L.gpath("M", "BL_01_neutral_listening"))
    mesh_shapes = {L.base_name(m.name): {kb.name for kb in m.data.shape_keys.key_blocks} for m in meshes if m.data.shape_keys}
    work = L.Work(arm)
    b0 = int(round(T["base"] * L.FPS))
    t_stop = T["stop"]; t_rise = T["rise"]; t_up = t_rise + T["up"]; t_hold = t_up + T["hold"]; t_down = t_hold + T["down"]
    t_resume = t_down + T["resume_gap"]; t_end = t_resume + T["end_pad"]
    n = int(round(t_end * L.FPS)) + 1
    snap_k = b0 + int(round((t_stop + .30) * L.FPS))          # the hands rest in the pose they reach after the last keystroke
    snap = base.at(snap_k)
    work.set(snap); ms = work.measure(snap)
    # which way a clavicle turns to lower its shoulder
    drop = {}
    for s in ("l", "r"):
        z0 = work.head(f"upperarm_{s}").z
        work.rotate_about_head(f"clavicle_{s}", Matrix.Rotation(math.radians(1.0), 3, L.FWD))
        drop[s] = 1.0 if work.head(f"upperarm_{s}").z < z0 else -1.0
        work.set(snap)

    def hands(t):     # 0 typing .. 1 resting on the keys
        return L.sms((t - t_stop) / .35) * (1 - L.sms((t - t_resume) / .35))

    def look(t):      # 0 at the screen .. 1 at the slide
        return L.sms((t - t_rise) / T["up"]) * (1 - L.sms((t - t_hold) / T["down"]))

    def chest(t):     # breath in just before the look, let go after it
        return L.sms((t - (t_rise - .25)) / .55) * (1 - L.sms((t - (t_hold + .1)) / .7))

    def prep(t):      # fingers lift a touch before typing again
        return math.sin(math.pi * L.clamp01((t - (t_resume - .25)) / .45))

    def blink(t, centres): return max(0.0, *(1 - abs(t - c) / .075 for c in centres))

    poses, faces = [], []
    for k in range(n):
        t = k / L.FPS
        live = base.at(b0 + k)
        h = hands(t)
        pose = L.blend_pose(live, snap, lambda b: h if (L.arm_side(b) and not b.startswith("clavicle")) else 0.0)
        work.set(pose)
        g = look(t); c = chest(t)
        drift = math.sin(2 * math.pi * (t - t_up) / 2.6) * g
        work.rotate_about_head("spine_03", Matrix.Rotation(math.radians(-T["chest"] * .4 * c), 3, L.LEFT))
        work.rotate_about_head("spine_05", Matrix.Rotation(math.radians(-T["chest"] * .6 * c - 1.5 * g), 3, L.LEFT))
        for s in ("l", "r"):
            # shoulders: ease back and down when the hands rest, a small lift with the breath
            work.rotate_about_head(f"clavicle_{s}", Matrix.Rotation(math.radians(drop[s] * (T["settle"] * h - T["shrug"] * .5 * c)), 3, L.FWD))
        work.rotate_about_head("neck_01", Matrix.Rotation(math.radians(-T["neck"] * g), 3, L.LEFT) @ Matrix.Rotation(math.radians(T["yaw"] * .4 * g), 3, L.UP))
        work.rotate_about_head("head", Matrix.Rotation(math.radians(-T["head"] * g - .8 * drift), 3, L.LEFT)
                               @ Matrix.Rotation(math.radians(T["yaw"] * .6 * g + .6 * drift), 3, L.UP)
                               @ Matrix.Rotation(math.radians(T["roll"] * g), 3, L.FWD))
        # resting hands stay on the keys while the chest moves; a slight settle of the wrists and the lift before typing
        if h > 0:
            pr = prep(t)
            for s in ("l", "r"):
                target = ms[f"wrist_{s}"] + L.UP * (-.4 * h + .6 * pr)
                live_w = work.head(f"hand_{s}")
                work.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", live_w.lerp(target, h), ms[f"abend_{s}"])
                q = work.rot(f"hand_{s}"); qs = ms[f"hq_{s}"]
                if q.dot(qs) < 0: qs = -qs
                work.set_world_rot(f"hand_{s}", q.slerp(qs, h))
        poses.append(work.get())
        fv = face_values(b0 + k)
        eye_up = L.sms((t - (t_rise - .10)) / (T["up"] * .8)) * (1 - L.sms((t - (t_hold - .08)) / (T["down"] * .8)))
        bl = blink(t, [t_rise + .02, t_hold + .10])
        for shape in ("eyeLookUpLeft", "eyeLookUpRight"): fv[shape] = fv.get(shape, 0.0) + T["eyes"] * eye_up
        for shape in ("eyeLookDownLeft", "eyeLookDownRight"): fv[shape] = fv.get(shape, 0.0) * (1 - eye_up)
        for shape in ("eyeBlinkLeft", "eyeBlinkRight"): fv[shape] = max(fv.get(shape, 0.0), bl)
        faces.append({f"{mb}|{shape}": v for mb, shapes in mesh_shapes.items() for shape, v in fv.items() if shape in shapes})
    L.write_clip(arm, poses, faces, meshes, start=1, name=label)
    F = lambda s: 1 + int(round(s * L.FPS))
    report[label] = dict(frames=[1, n], seconds=round((n - 1) / L.FPS, 2), base_clip_start_s=T["base"],
                         typing=[1, F(t_stop)], hands_rest=[F(t_stop), F(t_stop + .35)],
                         look_up=[F(t_rise), F(t_up)], hold=[F(t_up), F(t_hold)], look_down=[F(t_hold), F(t_down)],
                         resume=[F(t_resume), F(t_resume + .35)], typing_again=[F(t_resume + .35), n],
                         entry=[1, F(t_up)], exit=[F(t_hold), n], armature=arm.name)
    print("[TYPE]", label, json.dumps(report[label]), flush=True)
    L.show(meshes)

sc.frame_set(1)
os.makedirs(os.path.dirname(OUT_BLEND), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
json.dump(report, open(OUT_BLEND.replace(".blend", ".json"), "w"), indent=1)
print("[TYPE] saved", OUT_BLEND, flush=True)
