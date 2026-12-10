import bpy,sys,math,re,bisect,json
from pathlib import Path
from mathutils import Vector,Matrix,Quaternion
root=Path.cwd()
clips=root/"Assets/06_Animation/Clips"
lfs=root/".git/lfs/objects"
source=root/"_Blender/ReHear_EM01_Review.blend"
output=root/"_Blender/ReHear_CT01_AL01_EM01_Review.blend"
files={"M":"640191c6cf8576e117c6fed2bc9e17082327b78c7a567f4697b25311c0f82be5",
       "F":"fa9ae64551c4360ae037bd4d7957a981b34278bd4ef849f45952f584d7389a71"}
variants=(
 ("CT_01_comprehension_nod","CT01  Understanding nod"),("CT_01_slide_speaker_tracking","CT01  Slide and speaker"),("CT_01_stable_comprehension","CT01  Stable comprehension"),
 ("AL_01_agreement_nod","AL01  Agreement nod [V4]"),("AL_01_active_following","AL01  Active following"),("AL_01_stable_attention","AL01  Stable attention"),
 ("EM_01_soft_approval_nod","EM01  Soft approval nod"),("EM_01_approving_smile","EM01  Approving smile"),("EM_01_positive_monitoring","EM01  Positive monitoring"))
bpy.ops.wm.read_factory_settings(use_empty=True)
scene=bpy.context.scene
scene.name="ReHear | CT_01 AL_01 EM_01"
scene.render.fps=30
scene.frame_start=1
col_by_clip={}
max_frame=1
def action_curves(data):
    action=data.action
    return action.layers[0].strips[0].channelbag(data.action_slot).fcurves
def key_data(curves,path,index,samples):
    curve=curves.find(path,index=index) or curves.new(path,index=index)
    points=curve.keyframe_points
    points.clear()
    points.add(len(samples))
    points.foreach_set("co",[v for xy in samples for v in xy])
    for p in points:p.interpolation="LINEAR"
    curve.update()
def trim_shift(data,start,end):
    if not data or not data.action:
        return
    for curve in action_curves(data):
        values=[(1,curve.evaluate(start)),(end-start+1,curve.evaluate(end))]
        values+= [(p.co.x-start+1,p.co.y) for p in curve.keyframe_points if start<p.co.x<end]
        values.sort()
        key_data(action_curves(data),curve.data_path,curve.array_index,values)

# Stream Unity's serialized per-transform channels and use the original FBX bind hierarchy.
def parse_unity(blob):
    sections={"m_RotationCurves:":"q","m_PositionCurves:":"p","m_ScaleCurves:":"s","m_FloatCurves:":"f"}
    tracks={}
    faces={}
    mode=None
    time=0
    keys=[]
    attr=""
    with blob.open() as stream:
        for line in stream:
            if line.startswith("  m_"):
                if line.startswith("  m_EditorCurves:"):break
                mode=sections.get(line.strip())
            if mode is None:continue
            if line.startswith("  - curve:"):
                keys=[]
                attr=""
            elif line.startswith("        time:"):
                time=float(line.split(":",1)[1])*30
            elif line.startswith("        value:"):
                value=line.split(":",1)[1].strip()
                if value.startswith("{"):
                    value={k:float(v) for k,v in re.findall(r"([xyzw]):\s*([-+.\deE]+)",value)}
                else:value=float(value)
                keys.append((round(time,5),value))
            elif line.startswith("    attribute:"):
                attr=line.strip().split(": ",1)[1]
            elif line.startswith("    path:"):
                path=line.strip()[5:].strip()
                if not keys:continue
                if mode=="f":
                    if attr.startswith("blendShape.") and "Skin_Head" in path:
                        faces.setdefault(attr[11:],keys)
                elif path.startswith("root/"):
                    name=path.rsplit("/",1)[-1]
                    required="xyzw" if mode=="q" else "xyz"
                    vector_keys=[(t,v) for t,v in keys if isinstance(v,dict) and all(k in v for k in required)]
                    if vector_keys:tracks.setdefault(name,{})[mode]=vector_keys
    return tracks,faces
def interpolator(keys):
    times=[x[0] for x in keys]
    data=[x[1] for x in keys]
    def get(frame):
        j=bisect.bisect_right(times,frame)
        if not j:return data[0]
        if j==len(times):return data[-1]
        factor=(frame-times[j-1])/(times[j]-times[j-1])
        a,b=data[j-1:j+1]
        if isinstance(a,Quaternion):return a.slerp(b,factor)
        if isinstance(a,Vector):return a.lerp(b,factor)
        return a+(b-a)*factor
    return get
def apply_unity(rig,sex):
    sha=files[sex]
    tracks,faces=parse_unity(lfs/sha[:2]/sha[2:4]/sha)
    assert len(tracks)>260 and "head" in tracks,(rig.name,len(tracks))
    length=round(max(k[-1][0] for channels in tracks.values() for k in channels.values()))
    first=0 if sex=="M" else 2
    data=rig.animation_data
    data.action=None
    action=bpy.data.actions.new("AL_01 agreement nod "+sex+" | Unity V4")
    data.action=action
    slot=action.slots.new("OBJECT",rig.name)
    data.action_slot=slot
    layer=action.layers.new("Unity V4")
    bag=layer.strips.new(type="KEYFRAME").channelbag(slot,ensure=True)
    for bone in rig.pose.bones:
        channels=tracks.get(bone.name)
        local_rest=bone.parent.bone.matrix_local.inverted()@bone.bone.matrix_local if bone.parent else bone.bone.matrix_local
        if not channels or not all(key in channels for key in ("p","q")):continue
        p=interpolator([(t,Vector((-v["x"]*100,v["y"]*100,v["z"]*100))) for t,v in channels["p"]])
        q=interpolator([(t,Quaternion((v["w"],v["x"],-v["y"],-v["z"])).normalized()) for t,v in channels["q"]])
        s=interpolator([(t,Vector((v["x"],v["y"],v["z"]))) for t,v in channels.get("s",[(0,{"x":1,"y":1,"z":1})])])
        inv=local_rest.inverted()
        loc,rot,scale=[],[],[]
        bone.rotation_mode="QUATERNION"
        for f in range(first,length+1):
            l,r,w=(inv@Matrix.LocRotScale(p(f),q(f),s(f))).decompose()
            if rot and r.dot(rot[-1][1])<0:r.negate()
            frame=f-first+1
            loc.append((frame,l))
            rot.append((frame,r))
            scale.append((frame,w))
        for prop,values in (("location",loc),("rotation_quaternion",rot),("scale",scale)):
            for i in range(len(values[0][1])):
                key_data(bag.fcurves,bone.path_from_id(prop),i,[(f,v[i]) for f,v in values])
    meshes=[mesh for mesh in rig.children_recursive if mesh.type=="MESH" and mesh.data.shape_keys and "Skin_Head" in mesh.name]
    for mesh in meshes:
        keys=mesh.data.shape_keys
        data=keys.animation_data_create()
        new=bpy.data.actions.new("AL_01 agreement nod "+sex+" | Unity V4 expression")
        data.action=new
        slot=new.slots.new("KEY",keys.name)
        data.action_slot=slot
        curves=new.layers.new("Unity V4").strips.new(type="KEYFRAME").channelbag(slot,ensure=True).fcurves
        for name,track in faces.items():
            if name in keys.key_blocks:
                curve=interpolator(track)
                key_data(curves,keys.key_blocks[name].path_from_id("value"),0,[(f-first+1,curve(f)/100) for f in range(first,length+1)])
    print("V4",sex,len(tracks),len(faces),length-first+1,flush=True)
    return length-first+1
def make_label(text,location,group):
    data=bpy.data.curves.new(text,"FONT")
    obj=bpy.data.objects.new(text,data)
    group.objects.link(obj)
    obj.location=location
    obj.rotation_euler=(math.pi/2,0,0)
    data.body=text
    data.align_x="CENTER"
    data.size=.091
def arrange(rig,collection,index,sex,caption,length):
    placement=bpy.data.objects.new(rig.name+" | Placement",None)
    collection.objects.link(placement)
    rig.parent = placement
    rig.matrix_parent_inverse.identity()
    placement.location=((index%3-1)*1.54,0,(5-(index//3)*2-(sex=="F"))*1.46)
    placement.empty_display_size=.07
    rig.hide_set(True)
    make_label(f"{caption}  /  {sex}  /  {length/30:.1f}s",placement.location+Vector((0,-.71,-.095)),collection)
for sex,folder in (("M","Male"),("F","Female")):
    for index,(clip,caption) in enumerate(variants[:6]):
        fn=clips/folder/f"{clip}_{sex}.fbx"
        before=set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=str(fn),use_anim=True,automatic_bone_orientation=False,use_prepost_rot=True)
        imported=set(bpy.data.objects)-before
        rig=next(o for o in imported if o.type=="ARMATURE")
        assert len(rig.data.bones)==285
        rig.name=fn.stem
        collection=bpy.data.collections.new(fn.stem)
        scene.collection.children.link(collection)
        for obj in imported:
            for group in list(obj.users_collection):group.objects.unlink(obj)
            collection.objects.link(obj)
        if clip=="AL_01_agreement_nod":
            length=apply_unity(rig,sex)
        else:
            data=rig.animation_data
            start,end=map(round,data.action.frame_range)
            settings=fn.with_suffix(".fbx.meta").read_text(encoding="utf-8")
            first=re.search(r"firstFrame: ([\d.]+)",settings)
            last=re.search(r"lastFrame: ([\d.]+)",settings)
            if first and last:
                start=max(start,round(float(first[1]))+1)
                end=min(end,round(float(last[1]))+1)
            trim_shift(data,start,end)
            for obj in imported:
                if obj.type=="MESH" and obj.data.shape_keys:trim_shift(obj.data.shape_keys.animation_data,start,end)
            length=end-start+1
        arrange(rig,collection,index,sex,caption,length)
        max_frame=max(max_frame,length)
        print("OPENED",fn.stem,length,flush=True)
with bpy.data.libraries.load(str(source),link=False) as (src,dst):
    dst.collections=[name for name in src.collections if name.startswith("EM_01_")]
em_groups=[g for g in dst.collections if g]
assert len(em_groups)==6,[g.name for g in em_groups]
for group in em_groups:
    scene.collection.children.link(group)
    rig=next(o for o in group.objects if o.type=="ARMATURE")
    index=next(i for i,(label,cap) in enumerate(variants) if rig.name.startswith(label))
    sex="M" if "_M" in rig.name.rsplit(variants[index][0],1)[1] else "F"
    for obj in list(group.objects):
        if obj.type=="FONT":bpy.data.objects.remove(obj,do_unlink=True)
    start,end=map(round,rig.animation_data.action.frame_range)
    trim_shift(rig.animation_data,start,end)
    for obj in group.objects:
        if obj.type=="MESH" and obj.data.shape_keys:trim_shift(obj.data.shape_keys.animation_data,start,end)
    length=end-start+1
    arrange(rig,group,index,sex,variants[index][1],length)
    max_frame=max(max_frame,length)
    print("OPENED",rig.name,length,flush=True)
scene.frame_end=max_frame
scene.sync_mode="FRAME_DROP"
scene.frame_set(32)
for screen in bpy.data.screens:
    for area in screen.areas:
        if area.type!="VIEW_3D":continue
        view=area.spaces.active
        view.overlay.show_overlays=False
        view.shading.type="SOLID"
        view.shading.light="STUDIO"
        view.shading.show_cavity=True
        rv=view.region_3d
        rv.view_rotation=Vector((.085,-1,.055)).to_track_quat("Z","Y")
        rv.view_perspective="ORTHO"
        rv.view_location=(0,-.12,4.26)
        rv.view_distance=13.7
assert sum(o.type=="ARMATURE" and o.animation_data and bool(o.animation_data.action) for o in scene.objects)==18
bpy.context.preferences.filepaths.save_version=0
bpy.ops.wm.save_as_mainfile(filepath=str(output),compress=True)
