"""Give a clip the listening loop's face-bone pose.

Some clips hold the bones under `head` (chin, lips, forehead, lids ...) away from the pose the character has in every
other clip; the face then looks different (ACT_09_NoteTaking_M: a pinched chin with a crease on either side). This
rewrites every bone under `head` on every frame with frame 0 of the gender's BL_01 listening loop and leaves the rest
of the clip - body, head, blendshape curves, length - as it is.

blender -b --python fix_face_bones.py -- <clip.fbx> <out.blend> <label> <F|M>
then: blender -b --python claude_review_export.py -- <out.blend> root_<label> <clip.fbx>
"""
import bpy, sys, json

sys.path.insert(0, r"D:\Github\ReHear\_Blender")
import claude_review_lib as L

src, out, label, tag = sys.argv[sys.argv.index("--") + 1:][:4]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.context.scene.render.fps = 30
arm, meshes, col = L.container(tag, label, src=src)
clip = L.Clip(src)
listen = L.Clip(L.gpath(tag, "BL_01_neutral_listening")).at(0)
face_bones = {b.name: listen[b.name] for b in arm.pose.bones["head"].children_recursive if b.name in listen}
changed = set()
for frame in clip.frames:
    for b, (l, q, s) in face_bones.items():
        if b not in frame: continue
        l0, q0, s0 = frame[b]
        if (l0 - l).length > 1e-4 or q0.rotation_difference(q).angle > 1e-4: changed.add(b)
        frame[b] = (l, q, s)
# Blender's FBX import shows a take one frame later than the file has it (Unity's 2-122 reads as 3-123): write the
# frames one earlier, so the exported take keeps the range the clip's .meta names.
L.write_clip(arm, clip.frames, clip.face, meshes, start=clip.f0 - 1)
L.show(meshes)
bpy.ops.wm.save_as_mainfile(filepath=out)
print("[FACEFIX]", json.dumps({"clip": src, "frames": clip.n, "face_bones": len(face_bones), "bones_changed": len(changed)}), flush=True)
