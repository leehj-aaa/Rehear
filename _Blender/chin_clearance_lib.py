"""Arm-vs-clothing clearance for hand-to-face clips, measured on every audience character of a gender.

Unity plays a clip by copying each bone's transform onto every listener (shared Generic rig), so a pose authored on the
thin-blouse reference body can sink the arm into a thick jacket. This module poses the real audience characters with a
clip armature's current pose (armature-space copy, like Unity) and reports how deep each arm's vertices are inside the
torso surfaces of the clothing/skin meshes.
"""
import bpy, glob, os
import numpy as np
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

MODELS = r"D:\Github\ReHear\Assets\05_Models"
SKIP = ("hair", "eye", "lash", "teeth", "tongue", "scalp", "head", "beard", "glass", "shoe", "brow", "mustache")
TORSO = ("spine_01", "spine_02", "spine_03", "spine_04", "spine_05")


def characters(female):
    found = sorted(glob.glob(MODELS + r"\Aud_*.fbx") + glob.glob(MODELS + r"\Audience\Aud_*\Aud_*.fbx"))
    return [c for c in found if ("Aud_W_" in c) == female]


def arm_bones(side):
    # Sleeve and forearm only: hands rest on the lap and touch the face on purpose.
    return lambda n: n.endswith("_" + side) and ("upperarm" in n or "lowerarm" in n)


class Character:
    def __init__(self, path):
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=path)
        new = [o for o in bpy.data.objects if o not in before]
        self.name = os.path.basename(path)[:-4]
        self.arm = next(o for o in new if o.type == "ARMATURE")
        self.arm.animation_data_clear()
        self.objects = new
        self.meshes = []
        for o in new:
            if o.type != "MESH":
                continue
            if o.data.shape_keys:
                o.data.shape_keys.animation_data_clear()
            if any(k in o.name.lower() for k in SKIP):
                continue
            idx = {vg.index: vg.name for vg in o.vertex_groups}
            n = len(o.data.vertices)
            w = {"l": np.zeros(n), "r": np.zeros(n), "t": np.zeros(n)}
            isl, isr = arm_bones("l"), arm_bones("r")
            for v in o.data.vertices:
                for g in v.groups:
                    name = idx.get(g.group, "")
                    if isl(name): w["l"][v.index] += g.weight
                    elif isr(name): w["r"][v.index] += g.weight
                    elif name in TORSO: w["t"][v.index] += g.weight
            polys = [tuple(p.vertices) for p in o.data.polygons]
            tpolys = [p for p in polys if all(w["t"][i] > .6 for i in p)]
            self.meshes.append((o, w, tpolys))
        bones = self.arm.data.bones
        self.rest = {b.name: b.matrix_local.copy() for b in bones}
        self.order = sorted(self.arm.pose.bones, key=lambda b: len(b.parent_recursive))

    def pose_from(self, mats, world):
        """mats: bone name -> armature-space pose matrix of the clip armature."""
        self.arm.matrix_world = world
        for pb in self.order:
            m = mats.get(pb.name)
            if m is None:
                continue
            rest = self.rest[pb.name]
            if pb.parent is not None and pb.parent.name in mats:
                prest = self.rest[pb.parent.name]
                pb.matrix_basis = (prest.inverted() @ rest).inverted() @ mats[pb.parent.name].inverted() @ m
            else:
                pb.matrix_basis = rest.inverted() @ m

    def depths(self, shoulders):
        """Max / 95th-percentile depth (m) of each arm's vertices inside torso surfaces. shoulders: side -> world point
        (vertices of the upper arm within 13 cm of the shoulder are the armpit and are ignored)."""
        bpy.context.view_layer.update()
        dg = bpy.context.evaluated_depsgraph_get()
        evald = []
        for o, w, tpolys in self.meshes:
            oe = o.evaluated_get(dg)
            me = oe.to_mesh()
            co = np.empty(len(me.vertices) * 3)
            me.vertices.foreach_get("co", co)
            oe.to_mesh_clear()
            co = co.reshape(-1, 3)
            mw = np.array(o.matrix_world)
            co = co @ mw[:3, :3].T + mw[:3, 3]
            evald.append((co, w, tpolys))
        trees = [BVHTree.FromPolygons([Vector(c) for c in co], tp) for co, w, tp in evald if len(tp) > 20]
        # Winding is not reliable across these meshes: orient each nearest-face normal away from the spine line.
        mw = self.arm.matrix_world
        spine = [mw @ self.arm.pose.bones[n].head for n in TORSO if n in self.arm.pose.bones]
        def axis_point(p):
            best = None
            for a, b in zip(spine, spine[1:]):
                ab = b - a; t = max(0.0, min(1.0, (p - a).dot(ab) / ab.length_squared)); q = a + ab * t
                if best is None or (p - q).length < (p - best).length: best = q
            return best
        out = {}
        for side in ("l", "r"):
            sh = np.array(shoulders[side])
            ds = []
            for co, w, tp in evald:
                sel = np.where(w[side] > .6)[0]
                far = np.linalg.norm(co[sel] - sh, axis=1) > .13
                for i in sel[far]:
                    p = Vector(co[i]); best = 0.0
                    for t in trees:
                        loc, nor, _, dist = t.find_nearest(p, .08)
                        if loc is None:
                            continue
                        if nor.dot(loc - axis_point(loc)) < 0:
                            nor = -nor
                        # Only a point straight behind the face counts; near a hem or an open edge the nearest point
                        # lies on the boundary and the side test means nothing.
                        if dist > 1e-4 and (p - loc).normalized().dot(nor) < -.75:
                            best = max(best, dist)
                    if best > .002:
                        ds.append(best)
            ds = np.array(ds) if ds else np.zeros(1)
            out[side] = (float(ds.max()), float(np.percentile(ds, 95)), int((ds > .01).sum()))
        return out

    def remove(self):
        for o in self.objects:
            bpy.data.objects.remove(o, do_unlink=True)


def clip_mats(arm):
    return {pb.name: pb.matrix.copy() for pb in arm.pose.bones}


def shoulders_of(arm, mats):
    mw = arm.matrix_world
    return {s: mw @ mats["upperarm_" + s].translation for s in ("l", "r")}


# ---- capsule clearance (robust, no normals) ---------------------------------------------------------------------------
SEGMENTS = (("upperarm", "lowerarm"), ("lowerarm", "hand"))
CHEST = ("spine_01", "spine_02", "spine_03", "spine_04", "spine_05")


def _seg_dist(pts, a, b):
    ab = b - a
    t = np.clip(((pts - a) @ ab) / (ab @ ab), 0.0, 1.0)
    return np.linalg.norm(pts - (a + t[:, None] * ab), axis=1), t


def _evaluated(c):
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    out = []
    for o, w, tp in c.meshes:
        oe = o.evaluated_get(dg); me = oe.to_mesh()
        co = np.empty(len(me.vertices) * 3); me.vertices.foreach_get("co", co); oe.to_mesh_clear()
        mw = np.array(o.matrix_world); co = co.reshape(-1, 3) @ mw[:3, :3].T + mw[:3, 3]
        out.append((co, w))
    return out


def _joints(c):
    mw = c.arm.matrix_world
    return {n: np.array(mw @ c.arm.pose.bones[n].head) for s in "lr" for n in
            ("upperarm_" + s, "lowerarm_" + s, "hand_" + s)}


def calibrate(c):
    """Sleeve radius per arm segment, measured in the pose the character currently has (use the listening pose)."""
    ev = _evaluated(c); j = _joints(c); c.radius = {}
    for s in "lr":
        for a, b in SEGMENTS:
            pa, pb = j[a + "_" + s], j[b + "_" + s]
            ds = []
            for co, w in ev:
                sel = w[s] > .6
                d, t = _seg_dist(co[sel], pa, pb)
                ds.append(d[(t > .2) & (t < .8)])
            ds = np.concatenate(ds)
            c.radius[(s, a)] = float(np.percentile(ds, 90)) if len(ds) else .04


def clearance(c, skip_shoulder=.13):
    """Per arm: deepest overlap (m, >0 = sleeve inside the torso surface) between each arm segment's capsule and the
    chest/waist vertices, and the number of torso vertices inside the capsules."""
    ev = _evaluated(c); j = _joints(c); out = {}
    torso = np.concatenate([co[w["t"] > .6] for co, w in ev])
    for s in "lr":
        worst, inside = -1.0, 0
        sh = j["upperarm_" + s]
        for a, b in SEGMENTS:
            pa, pb = j[a + "_" + s], j[b + "_" + s]
            d, t = _seg_dist(torso, pa, pb)
            near = np.linalg.norm(torso - sh, axis=1) > skip_shoulder
            ov = c.radius[(s, a)] - d[near]
            if len(ov):
                worst = max(worst, float(ov.max())); inside += int((ov > .005).sum())
        out[s] = (worst, inside)
    return out


# ---- front-of-chest depth: the measure used for the fix ---------------------------------------------------------------
def front_depth(c, band=.11, cell=.02):
    """Per arm: how far sleeve/forearm vertices sit behind the front surface of the chest/belly (m). Characters face -Y.
    Only vertices within `band` of the body midline count (arms crossing the front of the body); the front surface at a
    vertex is the most forward torso vertex within `cell` of it in x and z. Returns {side: (p95, max, n>1cm)}."""
    ev = _evaluated(c)
    mid = float(np.array(c.arm.matrix_world @ c.arm.pose.bones["spine_03"].head)[0])
    torso = np.concatenate([co[w["t"] > .6] for co, w in ev])
    # grid of the most forward torso point per (x, z) cell
    key = lambda p: (np.floor(p[:, 0] / cell).astype(int), np.floor(p[:, 2] / cell).astype(int))
    tx, tz = key(torso); front = {}
    for i, k in enumerate(zip(tx, tz)):
        y = torso[i, 1]
        if y < front.get(k, 9): front[k] = y
    out = {}
    for s in "lr":
        pts = np.concatenate([co[w[s] > .6] for co, w in ev])
        pts = pts[np.abs(pts[:, 0] - mid) < band]
        ds = []
        if len(pts):
            px, pz = key(pts)
            for i in range(len(pts)):
                fy = min(front.get((px[i] + dx, pz[i] + dz), 9) for dx in (-1, 0, 1) for dz in (-1, 0, 1))
                if fy < 9: ds.append(pts[i, 1] - fy)
        ds = np.array(ds) if ds else np.array([-1.0])
        out[s] = (float(np.percentile(ds, 95)), float(ds.max()), int((ds > .01).sum()))
    return out
