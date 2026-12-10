import bpy
from pathlib import Path
from mathutils import Matrix
from io_scene_fbx import parse_fbx
for sex,folder in (("M","Male"),("F","Female")):
    path=Path("Assets/06_Animation/Clips")/folder/f"AL_01_agreement_nod_{sex}.fbx"
    root,_=parse_fbx.parse(str(path))
    objs=next(o for o in root.elems if o.id==b"Objects").elems
    for o in objs:
        if o.id!=b"Model" or o.props[1].split(b"\0\1")[0] not in (b"root",b"head",b"neck_02",b"pelvis"):
            continue
        p=next(p for p in o.elems if p.id==b"Properties70")
        print(sex, o.props[1], [(k.props[0],k.props[4:]) for k in p.elems if k.props[0] in (b"Lcl Rotation",b"Lcl Translation",b"PreRotation",b"PostRotation")])
    objs=set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=str(path),use_anim=True,automatic_bone_orientation=False,use_prepost_rot=True)
    r=next(o for o in bpy.data.objects if o not in objs and o.type=="ARMATURE")
    print(sex,"rig",r.name,tuple(r.rotation_euler),tuple(r.scale),tuple(r.animation_data.action.frame_range),len(r.data.bones))
    for f in (2,22,61,110):
        bpy.context.scene.frame_set(f)
        for n in ("pelvis","head"):
            b=r.pose.bones[n]
            m=b.parent.matrix.inverted()@b.matrix if b.parent else b.matrix
            print(sex,f,n,tuple(round(v,5) for v in m.translation),tuple(round(v,5) for v in m.to_quaternion()))
