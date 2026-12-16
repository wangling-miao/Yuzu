"""Export a tiny independent, skinned T-pose from a clean Blender scene.

Run only from the documented background command. This fixture tests the real
Blender exporter. It is never copied to the application or its examples.
"""
from pathlib import Path
import sys
import bpy

if not bpy.app.background or bpy.data.filepath or "--" not in sys.argv:
    raise RuntimeError("Use a new --background --factory-startup process")
destination = Path(sys.argv[sys.argv.index("--")+1]).resolve()
if destination.suffix != ".glb" or destination.exists():
    raise RuntimeError("Choose a new GLB output path")
destination.parent.mkdir(exist_ok=True, parents=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
arm = bpy.data.armatures.new("SimpleArmature")
rig = bpy.data.objects.new("TestArmature", arm)
scene.collection.objects.link(rig)
bpy.context.view_layer.objects.active = rig
rig.select_set(True)
bpy.ops.object.mode_set(mode='EDIT')


def bone(name, start, end, parent=None):
    b = arm.edit_bones.new(name)
    b.head, b.tail = start, end
    if parent:
        b.parent = arm.edit_bones[parent]


bone("chest", (0,0,.85), (0,0,1.34))
bone("neck", (0,0,1.34), (0,0,1.4), "chest")
bone("head", (0,0,1.4), (0,0,1.7), "neck")
sides = [("L",1), ("R",-1)]
for suffix, sign in sides:
    collar, upper, fore, hand = [prefix+"."+suffix for prefix in ("clavicle","upper_arm","forearm","hand")]
    a,b,c,d = [(sign*u,0,1.32) for u in (.21,.52,.78,.88)]
    bone(collar, (0,0,1.32), a, "chest")
    bone(upper, a, b, collar)
    bone(fore, b, c, upper)
    bone(hand, c, d, fore)
bpy.ops.object.mode_set(mode="OBJECT")
vertices, faces, influences, palette = [], [], [], []


def cube(center, half, joint, color, secondary=None):
    start = len(vertices)
    for i in range(8):
        vertices.append(tuple(x+(w if i & 1<<axis else -w) for axis,(x,w) in enumerate(zip(center,half))))
        influences.append((joint,secondary))
        palette.append((*color,1))
    for q in ((0,2,3,1),(4,5,7,6),(0,1,5,4),(2,6,7,3),(0,4,6,2),(1,3,7,5)):
        faces.append(tuple(start+i for i in q))
    return range(start,start+8)


cube((0,0,1.16),(.16,.11,.25),"chest",(.65,.39,.81))
cube((0,0,1.56),(.17,.13,.15),"head",(.8,.7,.4))
eyes = {}
for suffix, sign in sides:
    cube((sign*.36,0,1.32),(.145,.047,.047),"upper_arm."+suffix,(.45,.35,.62))
    cube((sign*.65,0,1.32),(.12,.041,.041),"forearm."+suffix,(.28,.23,.53))
    cube((sign*.82,0,1.32),(.044,.035,.048),"hand."+suffix,(.58,.34,.02),"forearm."+suffix)
    eyes[suffix] = cube((sign*.067,-.135,1.57),(.02,.012,.035),"head",(.04,.03,.06))
mouth = cube((0,-.135,1.485),(.054,.01,.005),"head",(.4,.02,.08))
mesh = bpy.data.meshes.new("Exported Geometry")
mesh.from_pydata(vertices,[],faces)
mesh.update()
obj = bpy.data.objects.new("Block Rig",mesh)
scene.collection.objects.link(obj)
obj.parent = rig
obj.modifiers.new("Deform","ARMATURE").object = rig
for b in arm.bones:
    obj.vertex_groups.new(name=b.name)
for i,(joint,secondary) in enumerate(influences):
    obj.vertex_groups[joint].add([i],.75 if secondary else 1,"REPLACE")
    if secondary:
        obj.vertex_groups[secondary].add([i],.25,"REPLACE")
colors = mesh.color_attributes.new(name="Color",type="FLOAT_COLOR",domain="POINT")
for i,rgba in enumerate(palette):
    colors.data[i].color = rgba
mesh.color_attributes.active_color = colors
mat = bpy.data.materials.new("VertexPaint")
mat.use_nodes = True
shader = mat.node_tree.nodes.get("Principled BSDF")
col = mat.node_tree.nodes.new("ShaderNodeVertexColor")
col.layer_name = colors.name
mat.node_tree.links.new(col.outputs["Color"],shader.inputs["Base Color"])
mesh.materials.append(mat)
obj.shape_key_add(name="Basis")
for suffix,subset in eyes.items():
    blink = obj.shape_key_add(name="eyeBlink_"+suffix,from_mix=False)
    for i in subset:
        blink.data[i].co.z = 1.57+.04*(vertices[i][2]-1.57)
jaw = obj.shape_key_add(name="mouthOpen",from_mix=False)
smile = obj.shape_key_add(name="smile",from_mix=False)
funnel = obj.shape_key_add(name="mouthFunnel",from_mix=False)
pucker = obj.shape_key_add(name="mouthPucker",from_mix=False)
stretch_l = obj.shape_key_add(name="mouthStretchLeft",from_mix=False)
stretch_r = obj.shape_key_add(name="mouthStretchRight",from_mix=False)
close = obj.shape_key_add(name="mouthClose",from_mix=False)
for i in mouth:
    x, y, z = vertices[i]
    funnel.data[i].co.x *= .60
    funnel.data[i].co.z += .01 if z>1.485 else -.01
    pucker.data[i].co.x *= .52
    pucker.data[i].co.y -= .018
    if x>0:
        stretch_l.data[i].co.x += .024
    else:
        stretch_r.data[i].co.x -= .024
    close.data[i].co.z = 1.485+.25*(z-1.485)
    jaw.data[i].co.z += -.04 if vertices[i][2]<1.485 else .01
    smile.data[i].co.x *= 1.4
    smile.data[i].co.z += .009
result=bpy.ops.export_scene.gltf(filepath=str(destination),export_format="GLB",export_skins=True,
    export_morph=True,export_yup=True,export_animations=False,export_cameras=False,export_lights=False)
if "FINISHED" not in result:
    raise RuntimeError("GLB export failed")
print("PASS Blender", bpy.app.version_string, destination.name, destination.stat().st_size)
