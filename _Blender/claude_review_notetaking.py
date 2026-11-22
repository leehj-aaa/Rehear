"""ACT_09 note-taking for long notes (6-15 s): entry, a seamless writing loop, exit.

The shipped clip is a 4 s cycle: one 3 s line, then a quick 0.5 s carriage return (22 cm/s jump). Repeated for 15 s it
reads as a machine. This build keeps the shipped sitting and arm pose (the first frame of ACT_09) and writes on top:

  entry : from the gender's BL_01 listening pose; the notebook hand moves first, then the pen hand, the head goes
          down, the feet shuffle forward to the shipped writing stance.
  loop  : three lines of different length at an even handwriting speed. Letter strokes come from the fingers and the
          wrist (small, steady, ~4 Hz); the pen lifts between words and travels back to the next line in an arc.
          The head follows the pen a little. Each gender has its own rhythm and its own way of looking up:
          F looks up to the slide once per loop (about 1 s), M only glances up briefly and keeps writing.
          The last frame of the loop equals its first frame.
  exit  : the pen hand leaves first, the head comes up, back to the listening pose.

blender -b --python claude_review_notetaking.py -- <out.blend>
"""
import bpy, sys, os, json, math
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import claude_review_lib as L
from mathutils import Vector, Matrix, Quaternion

OUT_BLEND = sys.argv[sys.argv.index("--") + 1]
LABEL = "ACT_09_NoteTakingLoop"
# lines: (seconds, cm) | ret: seconds per carriage return | stroke: letter strokes per second
# glance: (after which line, rise, hold, fall in s, head pitch deg, eyes up 0..1) | words: seconds between word gaps
TUNE = {"F": dict(lines=[(2.4, 7.5), (3.0, 9.5), (1.8, 5.5)], ret=.50, stroke=4.6, amp=(.20, .28), words=.75,
                  glance=(1, .28, .50, .32, 15.0, .55), track=.35, spacing=.9, entry=1.30, exit=1.30, roll=1.0),
        "M": dict(lines=[(3.2, 9.0), (2.2, 6.0), (2.8, 8.0)], ret=.60, stroke=3.9, amp=(.24, .32), words=.90,
                  glance=(0, .20, .22, .25, 6.0, .45), track=.25, spacing=1.0, entry=1.50, exit=1.50, roll=-1.5)}

bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene; sc.render.fps = L.FPS
report = {}


def periodic(f, period):
    """Round a frequency so that it repeats a whole number of times over the loop."""
    return max(1, round(f * period)) / period


for gi, tag in enumerate(("F", "M")):
    T = TUNE[tag]
    listen = L.Clip(L.gpath(tag, "BL_01_neutral_listening"))
    A, faceA = listen.at(listen.n // 2), listen.face_at(listen.n // 2)
    src = os.path.join(L.CLIPS, f"ACT_09_NoteTaking_{tag}.fbx")
    base = L.Clip(src)
    P0, face0 = base.at(0), base.face_at(0)
    label = f"{LABEL}_{tag}"
    arm, meshes, col = L.container(tag, label, x=gi * 0.9, src=src)
    work = L.Work(arm)
    m0 = work.measure(P0)
    w0 = m0["wrist_r"]
    # line direction from the shipped writing stroke, flat on the table; the next line is towards the writer
    work.set(base.at(90)); w90 = work.head("hand_r").copy()
    along = Vector((w90.x - w0.x, w90.y - w0.y, 0)).normalized()
    down = L.UP.cross(along).normalized()
    if down.y < 0: down = -down
    work.set(P0)
    head0 = work.head("head").copy()
    across_r = (work.head("index_01_r") - work.head("pinky_01_r")).normalized()
    # loop timeline
    lines = T["lines"]; R = T["ret"]
    Lsec = sum(d for d, _ in lines) + R * len(lines)
    n_loop = int(round(Lsec * L.FPS))
    Lsec = n_loop / L.FPS
    fs = periodic(T["stroke"], Lsec); fm = periodic(1 / 1.3, Lsec); fb = periodic(1 / (Lsec / 3), Lsec)
    starts = []; t = 0.0
    for d, _ in lines:
        starts.append(t); t += d + R

    def pen(tt):
        """(position offset from w0 in cm, writing weight 0..1, line index, return progress or None)"""
        tt = tt % Lsec
        i = max(j for j, s in enumerate(starts) if tt >= s - 1e-6)     # robust against rounding at the boundaries
        (d, ln), s = lines[i], starts[i]
        if True:
            y_line = i * T["spacing"]
            if tt < s + d:
                u = max(0.0, (tt - s) / d)
                ease = .10
                # even speed, easing only at the very ends of the line
                if u < ease: g = (u * u) / (2 * ease)
                elif u > 1 - ease: g = 1 - ((1 - u) ** 2) / (2 * ease)
                else: g = u - ease / 2
                g /= (1 - ease)
                wt = L.ss(min(u, 1 - u) / .06)
                return along * (ln * g) + down * y_line, wt, i, None
            else:
                u = min(1.0, (tt - s - d) / R); e = L.sms(u)
                j = (i + 1) % len(lines)
                a = along * ln + down * y_line; b = down * (j * T["spacing"])
                return a.lerp(b, e) + L.UP * (1.1 * math.sin(math.pi * e)), 0.0, i, u
        return Vector(), 0.0, 0, None

    def word_lift(tt):
        ph = (tt % T["words"]) / T["words"]
        return .35 * max(0.0, math.sin(math.pi * (ph - .85) / .15)) if ph > .85 else 0.0

    g_line, g_rise, g_hold, g_fall, g_pitch, g_eyes = T["glance"]
    g_start = starts[g_line] + lines[g_line][0] + .05

    def glance(tt):
        tt = tt % Lsec; u = tt - g_start
        if u < 0 or u > g_rise + g_hold + g_fall: return 0.0
        if u < g_rise: return L.sms(u / g_rise)
        if u < g_rise + g_hold: return 1.0
        return 1.0 - L.sms((u - g_rise - g_hold) / g_fall)

    blink_at = [g_start + .02, g_start + g_rise + g_hold + .05, (g_start + Lsec * .55) % Lsec]

    def blink(tt):
        tt = tt % Lsec
        return max([max(0.0, 1 - abs(((tt - c + Lsec / 2) % Lsec) - Lsec / 2) / .07) for c in blink_at])

    loop, floop, speeds = [], [], []
    prev_w = None
    for k in range(n_loop + 1):
        tt = (k % n_loop) / L.FPS
        off, wt, li, ret = pen(tt)
        stroke_amp = (.8 + .2 * math.sin(2 * math.pi * fm * tt))
        sx = T["amp"][0] * math.sin(2 * math.pi * fs * tt + .7) * stroke_amp * wt
        sy = T["amp"][1] * math.sin(2 * math.pi * fs * tt) * stroke_amp * wt
        lift = word_lift(tt) * wt
        target = w0 + off + along * sx + down * sy + L.UP * lift
        work.set(P0)
        breath = math.sin(2 * math.pi * fb * tt)
        work.rotate_about_head("spine_03", Matrix.Rotation(math.radians(.5 * breath), 3, L.LEFT))
        # the head follows the pen, and looks up in the glance
        v0 = Vector((w0.x - head0.x, w0.y - head0.y, 0)); v = Vector((target.x - head0.x, target.y - head0.y, 0))
        yaw = math.atan2(v0.cross(v).z, v0.dot(v))
        gl = glance(tt)
        work.rotate_about_head("neck_01", Matrix.Rotation(yaw * T["track"] * .4, 3, L.UP) @ Matrix.Rotation(math.radians(-g_pitch * .3 * gl), 3, L.LEFT))
        work.rotate_about_head("head", Matrix.Rotation(yaw * T["track"] * .6, 3, L.UP) @ Matrix.Rotation(math.radians(-g_pitch * .7 * gl), 3, L.LEFT)
                               @ Matrix.Rotation(math.radians(T["roll"] * math.sin(2 * math.pi * tt / Lsec)), 3, L.FWD))
        # pen hand: wrist to the target, a little wrist and finger motion with every letter stroke
        work.two_bone_ik("upperarm_r", "lowerarm_r", "hand_r", target, m0["abend_r"])
        work.set_world_rot("hand_r", m0["hq_r"])
        flex = math.sin(2 * math.pi * fs * tt) * stroke_amp * wt
        work.rotate_about_head("hand_r", Matrix.Rotation(math.radians(2.0 * flex), 3, across_r))
        for fb_ in ("index_01_r", "thumb_02_r"):
            work.rotate_about_head(fb_, Matrix.Rotation(math.radians(4.0 * flex), 3, across_r))
        pose = work.get(); loop.append(pose)
        w = work.head("hand_r").copy()
        if prev_w is not None and wt > .5: speeds.append((w - prev_w).length * L.FPS)
        prev_w = w
        face = dict(face0)
        for key in list(face):
            shape = key.split("|", 1)[1]
            if shape in ("eyeBlinkLeft", "eyeBlinkRight"): face[key] = max(face[key], blink(tt))
            if shape in ("eyeLookUpLeft", "eyeLookUpRight"): face[key] = face[key] + g_eyes * gl
            if shape in ("eyeLookDownLeft", "eyeLookDownRight"): face[key] = face[key] * (1 - gl)
        floop.append(face)
    n_in, n_out = int(round(T["entry"] * L.FPS)) + 1, int(round(T["exit"] * L.FPS)) + 1
    plan_in = dict(spine=(0.0, .70), head=(.10, .85), fingers_late=.55,
                   legs={"l": (0.0, .55, 2.5, 1.0), "r": (.25, .80, 2.5, 1.0)},
                   arms={"l": (.05, .65, 2.0, 4.0, 0.0), "r": (.30, 1.0, 2.0, 5.0, 0.0)})
    plan_out = dict(spine=(.15, 1.0), head=(0.0, .70), fingers_early=.60,
                    legs={"r": (.30, .80, 2.5, 1.0), "l": (.50, 1.0, 2.5, 1.0)},
                    arms={"r": (0.0, .65, 2.0, 5.0, 0.0), "l": (.30, 1.0, 2.0, 4.0, 0.0)})
    entry, fin = L.transition(work, A, loop[0], n_in, plan_in, faceA, floop[0])
    leave, fout = L.transition(work, loop[-1], A, n_out, plan_out, floop[-1], faceA)
    poses = entry[:-1] + loop + leave[1:]
    faces = fin[:-1] + floop + fout[1:]
    L.write_clip(arm, poses, faces, meshes, start=1, name=label)
    e1 = n_in; l1 = e1 + n_loop
    report[label] = dict(frames=[1, len(poses)], seconds=round((len(poses) - 1) / L.FPS, 2),
                         entry=[1, e1], loop=[e1, l1], exit=[l1, len(poses)], loop_seconds=round(Lsec, 2),
                         loop_note="loop frames inclusive; the end frame repeats the start frame (loop over start..end-1)",
                         line_starts_s=[round(s, 2) for s in starts], glance_s=[round(g_start, 2), round(g_start + g_rise + g_hold + g_fall, 2)],
                         writing_wrist_speed_cm_s=[round(min(speeds), 1), round(sum(speeds) / len(speeds), 1), round(max(speeds), 1)],
                         armature=arm.name, strips_extra=["loop"])
    print("[NOTE]", label, json.dumps(report[label]), flush=True)
    L.show(meshes)

sc.frame_set(1)
os.makedirs(os.path.dirname(OUT_BLEND), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
json.dump(report, open(OUT_BLEND.replace(".blend", ".json"), "w"), indent=1)
print("[NOTE] saved", OUT_BLEND, flush=True)
