# Baut das Kolosseum und die zwei A0-Bots für den Arena-Tab und exportiert sie als GLB.
# Aufruf (aus dem Projektordner):
#   "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" -b --factory-startup -P scripts\blender\arena_build.py
# Texturen: src/KiNexus.App/Arena/source/textures (CC0, Poly Haven). Ausgabe: src/KiNexus.App/Arena/web/assets
# Masse in Metern, Blender Z oben (glTF dreht auf Y oben). Die Masse der Bots müssen zu web/bots.json passen.
import math
import os

import bmesh
import bpy

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TEX = os.path.join(ROOT, "src", "KiNexus.App", "Arena", "source", "textures")
OUT = os.path.join(ROOT, "src", "KiNexus.App", "Arena", "web", "assets")
os.makedirs(OUT, exist_ok=True)

ARENA_R = 9.0  # Innenradius der Kampffläche


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def material(name, tex=None, color=(0.5, 0.5, 0.5, 1), metal=0.0, rough=0.6, emit=None, emit_strength=3.0):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = color
    bsdf.inputs["Metallic"].default_value = metal
    bsdf.inputs["Roughness"].default_value = rough
    if tex:
        diff = nodes.new("ShaderNodeTexImage")
        diff.image = bpy.data.images.load(os.path.join(TEX, f"{tex}_Diffuse.jpg"))
        links.new(diff.outputs["Color"], bsdf.inputs["Base Color"])
        rough_path = os.path.join(TEX, f"{tex}_Rough.jpg")
        if os.path.exists(rough_path):
            r = nodes.new("ShaderNodeTexImage")
            r.image = bpy.data.images.load(rough_path)
            r.image.colorspace_settings.name = "Non-Color"
            links.new(r.outputs["Color"], bsdf.inputs["Roughness"])
        nor_path = os.path.join(TEX, f"{tex}_nor_gl.jpg")
        if os.path.exists(nor_path):
            n = nodes.new("ShaderNodeTexImage")
            n.image = bpy.data.images.load(nor_path)
            n.image.colorspace_settings.name = "Non-Color"
            nm = nodes.new("ShaderNodeNormalMap")
            links.new(n.outputs["Color"], nm.inputs["Color"])
            links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    if emit:
        bsdf.inputs["Emission Color"].default_value = emit
        bsdf.inputs["Emission Strength"].default_value = emit_strength
    return mat


def finish(obj, mat, uv_scale=1.0, bevel=0.0, smooth=False):
    """UVs (Würfelprojektion, skaliert), Material, optional Fase."""
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    if bevel > 0:
        mod = obj.modifiers.new("Fase", "BEVEL")
        mod.width = bevel
        mod.segments = 2
        mod.limit_method = "ANGLE"
        bpy.ops.object.modifier_apply(modifier=mod.name)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.cube_project(cube_size=1.0)
    bpy.ops.object.mode_set(mode="OBJECT")
    if uv_scale != 1.0:
        for loop in obj.data.uv_layers.active.data:
            loop.uv *= uv_scale
    if smooth:
        bpy.ops.object.shade_smooth()
    obj.data.materials.clear()
    obj.data.materials.append(mat)
    obj.select_set(False)
    return obj


def ring(name, r_in, r_out, z0, z1, segments=96):
    """Ring (Rohrstück) zwischen r_in und r_out, von z0 bis z1."""
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    rings = []
    for r, z in ((r_in, z0), (r_out, z0), (r_out, z1), (r_in, z1)):
        rings.append([bm.verts.new((r * math.cos(2 * math.pi * i / segments), r * math.sin(2 * math.pi * i / segments), z)) for i in range(segments)])
    for k in range(4):
        a, b = rings[k], rings[(k + 1) % 4]
        for i in range(segments):
            j = (i + 1) % segments
            bm.faces.new((a[i], a[j], b[j], b[i]))
    bm.normal_update()
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.normals_make_consistent(inside=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    obj.select_set(False)
    return obj


def box(name, size, loc, rot_z=0.0):
    bpy.ops.mesh.primitive_cube_add(size=1, location=loc, rotation=(0, 0, rot_z))
    obj = bpy.context.active_object
    obj.name = name
    obj.scale = size
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    return obj


def cylinder(name, r, depth, loc, rot=(0, 0, 0), vertices=32):
    bpy.ops.mesh.primitive_cylinder_add(radius=r, depth=depth, location=loc, rotation=rot, vertices=vertices)
    obj = bpy.context.active_object
    obj.name = name
    return obj


def export(path, objects=None):
    bpy.ops.object.select_all(action="DESELECT")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", export_apply=True, export_yup=True,
                              export_image_format="JPEG", export_jpeg_quality=85)
    print("Exportiert:", path)


# ------------------------------------------------------------------ Kolosseum
def build_floor(m_floor, m_wall, m_glow, m_line, m_danger):
    """Kampffläche mit Bande: in allen Arenen gleich (die Physik in sim.js rechnet genau damit)."""
    floor = cylinder("Boden", ARENA_R + 0.4, 0.3, (0, 0, -0.15), vertices=96)
    finish(floor, m_floor, uv_scale=0.35)
    finish(ring("Mittelkreis", 1.9, 2.0, 0.002, 0.004), m_line)
    finish(ring("Gefahrenzone", ARENA_R - 0.9, ARENA_R, 0.002, 0.004), m_danger)
    for side in (-1, 1):
        finish(box(f"Startfeld_{side}", (1.6, 1.6, 0.004), (side * 5.5, 0, 0.003)), m_line)
    finish(ring("Bande", ARENA_R, ARENA_R + 0.4, 0, 1.2), m_wall, uv_scale=0.5, bevel=0.03)
    finish(ring("Leuchtstreifen", ARENA_R - 0.02, ARENA_R + 0.42, 1.2, 1.26), m_glow)


def build_colosseum():
    reset()
    m_floor = material("Boden", "boden", metal=0.8, rough=0.5)
    m_wall = material("Bande", "wand", metal=0.6)
    m_stone = material("Stein", "stein", rough=0.9)
    m_glow = material("Leuchtstreifen", color=(1, 0.4, 0.02, 1), emit=(1, 0.35, 0.02, 1), emit_strength=1.2)
    m_line = material("Linie", color=(0.9, 0.9, 0.9, 1), emit=(0.9, 0.9, 0.95, 1), emit_strength=0.6)
    m_danger = material("Gefahr", color=(0.8, 0.05, 0.03, 1), rough=0.4)
    m_red = material("Banner rot", color=(0.6, 0.04, 0.04, 1), rough=0.8)
    m_blue = material("Banner blau", color=(0.04, 0.12, 0.6, 1), rough=0.8)

    build_floor(m_floor, m_wall, m_glow, m_line, m_danger)

    # Tribünen: vier Stufen, dahinter die Aussenmauer mit Säulen
    for i in range(4):
        r0 = ARENA_R + 0.4 + i * 1.4
        finish(ring(f"Stufe_{i}", r0, 16.5, 0, 1.2 + (i + 1) * 0.75), m_stone, uv_scale=0.6, bevel=0.02)
    finish(ring("Aussenmauer", 16.5, 17.2, 0, 7.0), m_stone, uv_scale=0.6, bevel=0.03)
    for k in range(16):
        a = 2 * math.pi * k / 16
        p = cylinder(f"Saeule_{k}", 0.45, 7.6, (16.85 * math.cos(a), 16.85 * math.sin(a), 3.8), vertices=24)
        finish(p, m_stone, uv_scale=0.6, smooth=True)
        cap = box(f"Kapitell_{k}", (1.2, 1.2, 0.3), (16.85 * math.cos(a), 16.85 * math.sin(a), 7.65), rot_z=a)
        finish(cap, m_stone, uv_scale=0.6)
        if k % 2 == 0:
            b = box(f"Banner_{k}", (0.05, 1.3, 3.0), (16.35 * math.cos(a + math.pi / 16), 16.35 * math.sin(a + math.pi / 16), 4.2), rot_z=a + math.pi / 16)
            finish(b, m_red if k % 4 == 0 else m_blue)
    export(os.path.join(OUT, "kolosseum.glb"))


# ------------------------------------------------------------------ Kolosseum Rom (CC0-Modell von CreativeTrio, Poly Pizza)
def build_rome():
    """Das echte Kolosseum als Kulisse. Innen dieselbe Kampffläche wie in der Stahl-Arena."""
    import mathutils
    from mathutils.bvhtree import BVHTree
    reset()
    bpy.ops.import_scene.gltf(filepath=os.path.join(ROOT, "src", "KiNexus.App", "Arena", "source", "modelle", "colosseum_cc0.glb"))
    meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    bpy.ops.object.select_all(action="DESELECT")
    for o in meshes:
        o.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    if len(meshes) > 1:
        bpy.ops.object.join()
    rome = bpy.context.active_object
    rome.name = "Kolosseum_Rom"
    bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    for o in [o for o in bpy.context.scene.objects if o.type != "MESH"]:
        bpy.data.objects.remove(o)

    # Mitte und Boden der inneren Arena suchen (Strahl von oben), dann den Abstand zur inneren Mauer messen.
    depsgraph = bpy.context.evaluated_depsgraph_get()
    tree = BVHTree.FromObject(rome, depsgraph)
    xs = [v.co.x for v in rome.data.vertices]
    ys = [v.co.y for v in rome.data.vertices]
    cx, cy = (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2
    hit = tree.ray_cast(mathutils.Vector((cx, cy, 100)), mathutils.Vector((0, 0, -1)))
    floor_z = hit[0].z
    dists = []
    for k in range(36):
        a = 2 * math.pi * k / 36
        h = tree.ray_cast(mathutils.Vector((cx, cy, floor_z + 0.02)), mathutils.Vector((math.cos(a), math.sin(a), 0)))
        if h[0] is not None:
            dists.append((h[0] - mathutils.Vector((cx, cy, floor_z + 0.02))).length)
    inner = min(dists)
    scale = (ARENA_R + 0.6) / inner
    print(f"Rom: Boden z={floor_z:.3f}, innere Mauer {inner:.3f}..{max(dists):.3f}, Massstab {scale:.2f}")
    for v in rome.data.vertices:
        v.co.x = (v.co.x - cx) * scale
        v.co.y = (v.co.y - cy) * scale
        v.co.z = (v.co.z - floor_z) * scale - 0.02

    # Stein-Textur statt der flachen Farbe
    m_stone = material("Travertin", "stein", color=(0.85, 0.78, 0.65, 1), rough=0.9)
    finish(rome, m_stone, uv_scale=0.25)
    m_floor = material("Boden", "boden", metal=0.8, rough=0.5)
    m_wall = material("Bande", "wand", metal=0.6)
    m_glow = material("Leuchtstreifen", color=(1, 0.4, 0.02, 1), emit=(1, 0.35, 0.02, 1), emit_strength=1.2)
    m_line = material("Linie", color=(0.9, 0.9, 0.9, 1), emit=(0.9, 0.9, 0.95, 1), emit_strength=0.6)
    m_danger = material("Gefahr", color=(0.8, 0.05, 0.03, 1), rough=0.4)
    build_floor(m_floor, m_wall, m_glow, m_line, m_danger)
    export(os.path.join(OUT, "kolosseum_rom.glb"))


# ------------------------------------------------------------------ Bots
def wheels(prefix, length, width, r, mat):
    for i, (x, y) in enumerate(((length * 0.3, width / 2), (-length * 0.3, width / 2), (length * 0.3, -width / 2), (-length * 0.3, -width / 2))):
        w = cylinder(f"{prefix}_rad_{i}", r, 0.12, (x, y, r), rot=(math.pi / 2, 0, 0), vertices=24)
        finish(w, mat, smooth=True)


def build_kreisel():
    """Blauer Bot mit waagrechtem Drehbalken (Spinner). Masse: L 1.0, B 0.8, H 0.3."""
    reset()
    m_body = material("Kreisel Rumpf", "bot_blau", metal=0.7, rough=0.4)
    m_tire = material("Reifen", color=(0.03, 0.03, 0.03, 1), rough=0.9)
    m_blade = material("Klinge", color=(0.75, 0.75, 0.8, 1), metal=1.0, rough=0.2)
    m_light = material("Kreisel Licht", color=(0.1, 0.5, 1, 1), emit=(0.1, 0.5, 1, 1), emit_strength=5)
    body = box("chassis", (1.0, 0.8, 0.3), (0, 0, 0.3))
    finish(body, m_body, uv_scale=0.8, bevel=0.04)
    finish(box("chassis_licht", (0.04, 0.5, 0.05), (0.5, 0, 0.36)), m_light)
    wheels("kreisel", 1.0, 0.92, 0.17, m_tire)
    hub = cylinder("weapon_nabe", 0.12, 0.12, (0, 0, 0.5), vertices=24)
    finish(hub, m_blade, smooth=True)
    blade = box("weapon", (1.3, 0.14, 0.06), (0, 0, 0.55))
    finish(blade, m_blade, bevel=0.015)
    hub.parent = blade
    hub.matrix_parent_inverse = blade.matrix_world.inverted()
    export(os.path.join(OUT, "bot_kreisel.glb"))


def build_keil():
    """Roter Keil mit Flipper. Masse: L 1.1, B 0.85, H 0.35 hinten, vorne flach."""
    reset()
    m_body = material("Keil Rumpf", "bot_rot", metal=0.6, rough=0.5)
    m_tire = material("Reifen", color=(0.03, 0.03, 0.03, 1), rough=0.9)
    m_plate = material("Flipper", color=(0.85, 0.75, 0.1, 1), metal=0.9, rough=0.3)
    m_light = material("Keil Licht", color=(1, 0.15, 0.05, 1), emit=(1, 0.15, 0.05, 1), emit_strength=5)
    mesh = bpy.data.meshes.new("chassis")
    bm = bmesh.new()
    L, W, H, z0 = 1.1, 0.85, 0.35, 0.12
    v = [bm.verts.new(p) for p in (
        (-L / 2, -W / 2, z0), (L / 2, -W / 2, z0), (L / 2, W / 2, z0), (-L / 2, W / 2, z0),
        (-L / 2, -W / 2, z0 + H), (L / 2 - 0.05, -W / 2, z0 + 0.04), (L / 2 - 0.05, W / 2, z0 + 0.04), (-L / 2, W / 2, z0 + H))]
    for f in ((0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)):
        bm.faces.new([v[i] for i in f])
    bm.normal_update()
    bm.to_mesh(mesh)
    bm.free()
    body = bpy.data.objects.new("chassis", mesh)
    bpy.context.collection.objects.link(body)
    finish(body, m_body, uv_scale=0.8, bevel=0.02)
    finish(box("chassis_licht", (0.04, 0.4, 0.06), (-0.55, 0, 0.4)), m_light)
    wheels("keil", 0.9, 0.97, 0.15, m_tire)
    # Flipper: Platte auf der Schräge, Drehpunkt (Ursprung) an der hinteren Kante
    plate = box("weapon", (0.7, 0.7, 0.03), (0, 0, 0))
    for vert in plate.data.vertices:
        vert.co.x += 0.35  # Platte reicht vom Drehpunkt 0.7 m nach vorne
    finish(plate, m_plate, bevel=0.01)
    slope = math.atan2(H - 0.04, L - 0.05)
    hinge_x = -0.2
    plate.location = (hinge_x, 0, z0 + H - (hinge_x + L / 2) * math.tan(slope) + 0.025)
    plate.rotation_euler = (0, slope, 0)
    export(os.path.join(OUT, "bot_keil.glb"))


build_colosseum()
build_rome()
build_kreisel()
build_keil()
print("Fertig.")
