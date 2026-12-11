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
PIT = 1.5  # halbe Seitenlänge der Grube (wie PIT_HALF in sim.js)
PIT_DEPTH = 3.0


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def material(name, tex=None, color=(0.5, 0.5, 0.5, 1), metal=0.0, rough=0.6, emit=None, emit_strength=3.0, normal_only=False):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = color
    bsdf.inputs["Metallic"].default_value = metal
    bsdf.inputs["Roughness"].default_value = rough
    if tex:
        if not normal_only:
            diff = nodes.new("ShaderNodeTexImage")
            diff.image = bpy.data.images.load(os.path.join(TEX, f"{tex}_Diffuse.jpg"))
            links.new(diff.outputs["Color"], bsdf.inputs["Base Color"])
        rough_path = os.path.join(TEX, f"{tex}_Rough.jpg")
        if os.path.exists(rough_path) and not normal_only:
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
    hole = box("Loch", (2 * PIT, 2 * PIT, 1.0), (0, 0, 0))
    cut = floor.modifiers.new("Grube", "BOOLEAN")
    cut.operation = "DIFFERENCE"
    cut.object = hole
    bpy.context.view_layer.objects.active = floor
    bpy.ops.object.modifier_apply(modifier=cut.name)
    bpy.data.objects.remove(hole)
    finish(floor, m_floor, uv_scale=0.35)
    finish(ring("Mittelkreis", 2.4, 2.5, 0.002, 0.004), m_line)
    # Grube: Wände, Boden, Leuchtrand und der Deckel (öffnet sich nach einer Minute, die Seite bewegt ihn)
    m_pit = material("Grube", color=(0.05, 0.05, 0.06, 1), rough=0.9)
    for i, (sx, sy, x, y) in enumerate(((0.1, 2 * PIT, -PIT - 0.05, 0), (0.1, 2 * PIT, PIT + 0.05, 0), (2 * PIT, 0.1, 0, -PIT - 0.05), (2 * PIT, 0.1, 0, PIT + 0.05))):
        finish(box(f"Grubenwand_{i}", (sx, sy, PIT_DEPTH), (x, y, -PIT_DEPTH / 2)), m_pit)
        finish(box(f"Grubenrand_{i}", (sx + (0.02 if sx < 1 else 0.2), sy + (0.02 if sy < 1 else 0.2), 0.02), (x, y, 0.001)), m_glow)
    finish(box("Grubenboden", (2 * PIT, 2 * PIT, 0.1), (0, 0, -PIT_DEPTH)), m_pit)
    deckel = box("grube_deckel", (2 * PIT - 0.02, 2 * PIT - 0.02, 0.3), (0, 0, -0.15))
    finish(deckel, m_danger, bevel=0.01)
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
def _mesh_obj(name, bm):
    mesh = bpy.data.meshes.new(name)
    bm.normal_update()
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def _join(name, parts, origin=(0, 0, 0)):
    """Mehrere Objekte zu einem (Materialien bleiben pro Fläche). Ursprung danach auf 'origin' (Standard: Weltmitte)."""
    bpy.ops.object.select_all(action="DESELECT")
    for o in parts:
        o.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    bpy.ops.object.join()
    obj = bpy.context.active_object
    obj.name = name
    obj.data.name = name
    # Drehung und Grösse fest in die Punkte übernehmen: Die Seite setzt die Drehung der Teile zurück.
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    bpy.ops.object.select_all(action="DESELECT")
    _origin(obj, origin)
    return obj


def _origin(obj, point):
    """Ursprung eines Objekts auf einen Punkt (Weltkoordinaten) setzen, ohne es zu verschieben."""
    import mathutils
    offset = mathutils.Vector(point) - obj.location
    for v in obj.data.vertices:
        v.co -= offset
    obj.location = mathutils.Vector(point)


def _panel_box(name, size, loc, mat, bevel=0.02, inset=0.0, uv=0.8):
    """Quader mit Fase. Mit inset: oben eine eingelassene Platte (Fuge rundherum)."""
    o = box(name, size, loc)
    if inset > 0:
        bm = bmesh.new()
        bm.from_mesh(o.data)
        top = [f for f in bm.faces if f.normal.z > 0.9]
        res = bmesh.ops.inset_individual(bm, faces=top, thickness=inset, depth=-0.006)
        bm.to_mesh(o.data)
        bm.free()
    return finish(o, mat, uv_scale=uv, bevel=bevel)


def _bolts(prefix, points, mat, r=0.018, h=0.012, axis="z"):
    rot = {"z": (0, 0, 0), "y": (math.pi / 2, 0, 0), "x": (0, math.pi / 2, 0)}[axis]
    out = []
    for i, p in enumerate(points):
        c = cylinder(f"{prefix}_{i}", r, h, p, rot=rot, vertices=8)
        out.append(finish(c, mat, bevel=0.004))
    return out


def _teeth_disc(name, r, thickness, teeth, depth, mat, hook=0.35):
    """Sägeblatt / Scheibe mit Zähnen, Achse Y (in three: Z). Zähne als Sägezahn-Profil."""
    bm = bmesh.new()
    top, bottom = [], []
    n = teeth * 2
    for i in range(n):
        a = 2 * math.pi * i / n + (hook * math.pi / teeth if i % 2 else 0)
        rr = r if i % 2 == 0 else r - depth
        x, z = rr * math.cos(a), rr * math.sin(a)
        top.append(bm.verts.new((x, thickness / 2, z)))
        bottom.append(bm.verts.new((x, -thickness / 2, z)))
    bm.faces.new(top)
    bm.faces.new(list(reversed(bottom)))
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((top[j], top[i], bottom[i], bottom[j]))
    o = _mesh_obj(name, bm)
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.normals_make_consistent(inside=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    o.select_set(False)
    return finish(o, mat)


def _wheel(name, r, width, m_tire, m_rim, m_bolt):
    """Rad mit Profil, Felge und Radschrauben. Achse Y, Mitte im Ursprung."""
    parts = [finish(cylinder(f"{name}_reifen", r, width, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=32), m_tire, bevel=0.025, smooth=True)]
    for k in range(18):  # Profilstollen
        a = 2 * math.pi * k / 18
        lug = box(f"{name}_stollen_{k}", (0.035, width * 0.9, 0.022), (r * math.cos(a), 0, r * math.sin(a)))
        lug.rotation_euler = (0, -a + math.pi / 2, 0)
        bpy.context.view_layer.objects.active = lug
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        parts.append(finish(lug, m_tire, bevel=0.005))
    for side in (1, -1):
        rim = cylinder(f"{name}_felge_{side}", r * 0.62, 0.012, (0, side * (width / 2 + 0.002), 0), rot=(math.pi / 2, 0, 0), vertices=24)
        parts.append(finish(rim, m_rim, bevel=0.004, smooth=True))
        hub = cylinder(f"{name}_nabe_{side}", r * 0.22, 0.03, (0, side * (width / 2 + 0.012), 0), rot=(math.pi / 2, 0, 0), vertices=16)
        parts.append(finish(hub, m_bolt, bevel=0.004, smooth=True))
        parts += _bolts(f"{name}_schraube_{side}", [(r * 0.38 * math.cos(2 * math.pi * k / 5), side * (width / 2 + 0.01), r * 0.38 * math.sin(2 * math.pi * k / 5)) for k in range(5)],
                        m_bolt, r=0.009, h=0.012, axis="y")
    return _join(name, parts)


def _track(name, m_tire, m_rim, m_bolt):
    """Kette für Länge 1 m (wird skaliert), Höhe 0.3 m, Breite 0.11 m. Mitte im Ursprung."""
    parts = []
    for x in (-0.38, 0.38):
        parts.append(finish(cylinder(f"{name}_rolle_{x}", 0.12, 0.1, (x, 0, 0), rot=(math.pi / 2, 0, 0), vertices=24), m_rim, bevel=0.01, smooth=True))
    for x in (-0.13, 0.13):
        parts.append(finish(cylinder(f"{name}_laufrad_{x}", 0.09, 0.1, (x, 0, -0.03), rot=(math.pi / 2, 0, 0), vertices=20), m_rim, bevel=0.01, smooth=True))
    # Kettenglieder rundherum: oben und unten gerade, an den Enden im Halbkreis
    links_ = []
    for k in range(16):
        links_.append((-0.38 + 0.76 * k / 15, 0.135, 0))
        links_.append((-0.38 + 0.76 * k / 15, -0.135, math.pi))
    for end, sign in ((0.38, 1), (-0.38, -1)):
        for k in range(1, 6):
            a = math.pi / 2 - sign * math.pi * k / 6 if sign > 0 else math.pi / 2 + math.pi * k / 6
            links_.append((end + 0.135 * math.cos(a), 0.135 * math.sin(a), math.pi / 2 - a))
    for i, (x, z, rot) in enumerate(links_):
        g = box(f"{name}_glied_{i}", (0.045, 0.12, 0.022), (x, 0, z))
        g.rotation_euler = (0, rot, 0)
        bpy.context.view_layer.objects.active = g
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        parts.append(finish(g, m_tire, bevel=0.004))
    return _join(name, parts)


def _wedge_mesh(name, L, W, H, front):
    """Keil: hinten H hoch, vorne 'front' hoch, Unterkante z=0, vorne +X."""
    bm = bmesh.new()
    v = [bm.verts.new(p) for p in (
        (-L / 2, -W / 2, 0), (L / 2, -W / 2, 0), (L / 2, W / 2, 0), (-L / 2, W / 2, 0),
        (-L / 2, -W / 2, H), (L / 2 - 0.04, -W / 2, front), (L / 2 - 0.04, W / 2, front), (-L / 2, W / 2, H))]
    for f in ((0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)):
        bm.faces.new([v[i] for i in f])
    return _mesh_obj(name, bm)


def build_parts():
    """Alle Bot-Teile in einer Datei (teile.glb). Die Seite setzt daraus jeden Bot zusammen.
    Rümpfe in der Standardgrösse aus katalog.json, Ursprung an der Unterkante (die Seite hebt um die Bodenfreiheit).
    Materialien, deren Name mit "Lack" beginnt, färbt die Seite in der Bot-Farbe. Vorne ist +X (in three ebenfalls +X)."""
    reset()
    m_lack = material("Lack", "boden", color=(1, 1, 1, 1), metal=0.35, rough=0.35, normal_only=True)
    m_lack2 = material("Lack Akzent", color=(0.85, 0.85, 0.85, 1), metal=0.3, rough=0.4)
    m_frame = material("Rahmen", "wand", color=(0.35, 0.35, 0.37, 1), metal=0.8, rough=0.5)
    m_dark = material("Stahl dunkel", color=(0.12, 0.12, 0.13, 1), metal=0.9, rough=0.35)
    m_steel = material("Stahl blank", color=(0.78, 0.78, 0.82, 1), metal=1.0, rough=0.18)
    m_tire = material("Gummi", color=(0.025, 0.025, 0.028, 1), rough=0.85)
    m_rim = material("Felge", color=(0.55, 0.56, 0.6, 1), metal=0.9, rough=0.3)
    m_bolt = material("Schraube", color=(0.7, 0.7, 0.72, 1), metal=1.0, rough=0.25)
    m_yellow = material("Warngelb", color=(0.95, 0.72, 0.08, 1), metal=0.4, rough=0.35)
    m_light = material("Licht weiss", color=(0.9, 0.95, 1, 1), emit=(0.85, 0.92, 1, 1), emit_strength=6)
    m_red = material("Licht rot", color=(1, 0.08, 0.05, 1), emit=(1, 0.06, 0.03, 1), emit_strength=5)
    m_flame = material("Zuendflamme", color=(1, 0.45, 0.1, 1), emit=(1, 0.4, 0.05, 1), emit_strength=8)

    def hull_box(rid, L, W, H, top_deck, skirts, extra):
        parts = []
        # Unterbau (Rahmen) und lackierter Aufbau
        parts.append(_panel_box(f"{rid}_rahmen", (L, W * 0.92, H * 0.35), (0, 0, H * 0.175), m_frame, bevel=0.015))
        parts.append(_panel_box(f"{rid}_aufbau", (L * 0.96, W, H * 0.68), (0, 0, H * 0.35 + H * 0.33), m_lack, bevel=0.035, inset=0.045))
        if top_deck:
            parts.append(_panel_box(f"{rid}_deck", (L * 0.5, W * 0.62, 0.035), (-L * 0.08, 0, H + 0.012), m_lack2, bevel=0.01, inset=0.02))
            parts += _bolts(f"{rid}_deckschraube", [(-L * 0.08 + sx * L * 0.22, sy * W * 0.27, H + 0.03) for sx in (-1, 1) for sy in (-1, 1)], m_bolt)
        if skirts:
            for sy in (-1, 1):
                parts.append(_panel_box(f"{rid}_schuerze_{sy}", (L * 0.8, 0.025, H * 0.42), (0, sy * (W / 2 + 0.005), H * 0.5), m_dark, bevel=0.008))
        # Ecken-Schrauben, Lichter vorne, Rücklicht, Lüftungsschlitze
        parts += _bolts(f"{rid}_eckschraube", [(sx * L * 0.43, sy * W * 0.43, H + 0.002) for sx in (-1, 1) for sy in (-1, 1)], m_bolt)
        for sy in (-1, 1):
            parts.append(finish(box(f"{rid}_scheinwerfer_{sy}", (0.02, 0.09, 0.035), (L * 0.48 + 0.006, sy * W * 0.3, H * 0.72)), m_light, bevel=0.005))
        parts.append(finish(box(f"{rid}_ruecklicht", (0.02, W * 0.5, 0.025), (-L * 0.48 - 0.006, 0, H * 0.75)), m_red, bevel=0.004))
        for k in range(4):
            parts.append(finish(box(f"{rid}_schlitz_{k}", (0.11, 0.012, 0.008), (-L * 0.25 + k * 0.035 - 0.05, W * 0.18, H + 0.002)), m_dark))
        parts += extra
        return _join(f"rumpf_{rid}", parts)

    # leicht: flink, vorne abgeschrägte Nase
    L, W, H = 0.9, 0.7, 0.28
    nose = _wedge_mesh("leicht_nase_m", 0.22, W * 0.98, H * 0.66, 0.04)
    nose.location = (L / 2 - 0.08, 0, H * 0.34)
    finish(nose, m_lack2, bevel=0.01)
    hull_box("leicht", L, W, H, top_deck=False, skirts=False, extra=[nose])
    # mittel: Deck oben, Seitenschürzen
    hull_box("mittel", 1.0, 0.8, 0.3, top_deck=True, skirts=True, extra=[])
    # schwer: dicke Frontplatte, Auspuffrohre hinten, Nietenreihe
    L, W, H = 1.1, 0.9, 0.34
    front = _panel_box("schwer_front", (0.06, W * 1.02, H * 0.9), (L / 2 - 0.01, 0, H * 0.48), m_dark, bevel=0.012)
    pipes = [finish(cylinder(f"schwer_auspuff_{sy}", 0.03, 0.14, (-L / 2 + 0.06, sy * W * 0.3, H + 0.06), vertices=16), m_steel, bevel=0.004, smooth=True) for sy in (-1, 1)]
    rivets = _bolts("schwer_niete", [(L / 2 + 0.025, y, z) for y in (-0.33, -0.11, 0.11, 0.33) for z in (0.1, 0.24)], m_bolt, r=0.014, axis="x")
    hull_box("schwer", L, W, H, top_deck=True, skirts=True, extra=[front, *pipes, *rivets])
    # keil: Keilform, Stahllippe vorne, Seitenplatten, Luke
    L, W, H = 1.1, 0.85, 0.35
    parts = [finish(_wedge_mesh("keil_koerper", L, W, H, 0.04), m_lack, uv_scale=0.8, bevel=0.012)]
    lip = _wedge_mesh("keil_lippe", 0.18, W * 1.01, 0.045, 0.004)
    lip.location = (L / 2 - 0.05, 0, 0)
    parts.append(finish(lip, m_steel, bevel=0.003))
    for sy in (-1, 1):
        side = _wedge_mesh(f"keil_seite_{sy}", L * 0.9, 0.02, H * 0.92, 0.03)
        side.location = (-L * 0.04, sy * (W / 2 + 0.008), 0)
        parts.append(finish(side, m_dark, bevel=0.004))
    parts.append(_panel_box("keil_luke", (0.2, 0.3, 0.02), (-L * 0.32, 0, H * 0.86), m_lack2, bevel=0.006, inset=0.015))
    parts += _bolts("keil_schraube", [(-L * 0.45, sy * W * 0.4, H + 0.004) for sy in (-1, 1)], m_bolt)
    parts.append(finish(box("keil_ruecklicht", (0.02, W * 0.5, 0.03), (-L / 2 - 0.006, 0, H * 0.8)), m_red, bevel=0.004))
    _join("rumpf_keil", parts)

    # Antrieb
    _wheel("rad", 0.15, 0.12, m_tire, m_rim, m_bolt)
    _track("kette", m_tire, m_rim, m_bolt)

    # ---------------- Waffen (Ursprung = Dreh- oder Befestigungspunkt)
    # Drehbalken: Balken mit verjüngten Enden, Schlagzähne, Nabe mit Schrauben
    bar = box("waffe_drehbalken", (1.3, 0.16, 0.06), (0, 0, 0))
    for v in bar.data.vertices:
        if abs(v.co.x) > 0.5:
            v.co.y *= 0.55
    parts = [finish(bar, m_steel, bevel=0.012)]
    for sx in (-1, 1):
        parts.append(finish(box(f"balken_zahn_{sx}", (0.08, 0.06, 0.09), (sx * 0.62, sx * 0.03, 0)), m_dark, bevel=0.01))
    parts.append(finish(cylinder("balken_nabe", 0.12, 0.1, (0, 0, -0.03), vertices=24), m_dark, bevel=0.01, smooth=True))
    parts += _bolts("balken_schraube", [(0.07 * math.cos(2 * math.pi * k / 6), 0.07 * math.sin(2 * math.pi * k / 6), 0.035) for k in range(6)], m_bolt, r=0.01)
    _join("waffe_drehbalken", parts)

    # Trommel: Walze mit drei Zahnreihen (Achse Y)
    parts = [finish(cylinder("trommel_walze", 0.13, 0.6, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=24), m_dark, bevel=0.015, smooth=True)]
    for row in range(3):
        a = 2 * math.pi * row / 3
        for y in (-0.2, 0.0, 0.2):
            t = box(f"trommel_zahn_{row}_{y}", (0.07, 0.08, 0.05), (0.15 * math.cos(a), y + (0.1 if row == 1 else 0), 0.15 * math.sin(a)))
            t.rotation_euler = (0, -a, 0)
            bpy.context.view_layer.objects.active = t
            bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
            parts.append(finish(t, m_steel, bevel=0.008))
    for sy in (-1, 1):
        parts.append(finish(cylinder(f"trommel_deckel_{sy}", 0.135, 0.02, (0, sy * 0.3, 0), rot=(math.pi / 2, 0, 0), vertices=24), m_lack2, bevel=0.005, smooth=True))
    _join("waffe_trommel", parts)

    # Vertikalscheibe: dicke Scheibe mit zwei Schlagzähnen
    parts = [finish(cylinder("vertikal_scheibe", 0.3, 0.06, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=40), m_steel, bevel=0.012, smooth=True)]
    for sx in (-1, 1):
        parts.append(finish(box(f"vertikal_zahn_{sx}", (0.09, 0.07, 0.07), (sx * 0.31, 0, 0.02 * sx)), m_dark, bevel=0.01))
    parts.append(finish(cylinder("vertikal_nabe", 0.08, 0.1, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=20), m_dark, bevel=0.01, smooth=True))
    _join("waffe_vertikal", parts)

    # Kreissäge: Blatt mit 24 Zähnen und Nabe
    blade = _teeth_disc("saege_blatt", 0.26, 0.02, 24, 0.035, m_steel)
    hub = finish(cylinder("saege_nabe", 0.06, 0.04, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=16), m_dark, bevel=0.006, smooth=True)
    _join("waffe_saege", [blade, hub])

    # Halter für Waffen vorne (steht still, die Waffe dreht darin): zwei Arme
    parts = []
    for sy in (-1, 1):
        parts.append(_panel_box(f"halter_arm_{sy}", (0.3, 0.035, 0.07), (-0.12, sy * 0.34, 0), m_frame, bevel=0.008))
        parts.append(finish(cylinder(f"halter_lager_{sy}", 0.045, 0.05, (0, sy * 0.34, 0), rot=(math.pi / 2, 0, 0), vertices=16), m_dark, bevel=0.005, smooth=True))
    _join("halter_front", parts)

    # Flipper: Platte mit Rippen und Scharnier (Drehpunkt hinten)
    plate = box("flipper_platte", (0.7, 0.7, 0.03), (0.35, 0, 0))
    parts = [finish(plate, m_yellow, bevel=0.01)]
    for y in (-0.25, 0, 0.25):
        parts.append(finish(box(f"flipper_rippe_{y}", (0.6, 0.025, 0.03), (0.35, y, -0.025)), m_dark, bevel=0.005))
    parts.append(finish(cylinder("flipper_scharnier", 0.03, 0.66, (0, 0, -0.01), rot=(math.pi / 2, 0, 0), vertices=16), m_steel, smooth=True))
    for k in range(3):
        parts.append(finish(box(f"flipper_streifen_{k}", (0.06, 0.66, 0.004), (0.12 + k * 0.2, 0, 0.016)), m_dark))
    _join("waffe_flipper", parts)

    # Hammer: Arm mit Kopf und Dorn (Drehpunkt hinten)
    parts = [finish(box("hammer_arm", (0.75, 0.07, 0.07), (0.375, 0, 0)), m_steel, bevel=0.01)]
    parts.append(_panel_box("hammer_kopf", (0.16, 0.3, 0.2), (0.72, 0, -0.05), m_dark, bevel=0.02))
    parts.append(finish(cylinder("hammer_dorn", 0.035, 0.1, (0.72, 0, -0.19), vertices=12), m_steel, smooth=True))
    parts.append(finish(cylinder("hammer_lager", 0.05, 0.12, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=16), m_dark, smooth=True))
    _join("waffe_hammer", parts)

    # Axt: langer Stiel, breite gebogene Klinge
    parts = [finish(box("axt_stiel", (0.85, 0.06, 0.06), (0.425, 0, 0)), m_frame, bevel=0.01)]
    bm = bmesh.new()
    prof = [(0.72, 0.0), (0.98, 0.02), (1.02, -0.12), (0.98, -0.26), (0.72, -0.24), (0.8, -0.12)]
    top = [bm.verts.new((x, 0.018, z)) for x, z in prof]
    bot = [bm.verts.new((x, -0.018, z)) for x, z in prof]
    bm.faces.new(top)
    bm.faces.new(list(reversed(bot)))
    for i in range(len(prof)):
        j = (i + 1) % len(prof)
        bm.faces.new((top[j], top[i], bot[i], bot[j]))
    blade = _mesh_obj("axt_klinge", bm)
    bpy.context.view_layer.objects.active = blade
    blade.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.normals_make_consistent(inside=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    blade.select_set(False)
    parts.append(finish(blade, m_steel, bevel=0.004))
    parts.append(finish(cylinder("axt_lager", 0.05, 0.12, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=16), m_dark, smooth=True))
    _join("waffe_axt", parts)

    # Flammenwerfer: Tank, Rohr, Düse mit Zündflamme (Düse bei x = 0.42)
    parts = [finish(cylinder("flamme_tank", 0.07, 0.22, (-0.08, 0, 0.11), vertices=20), m_red if False else m_lack2, bevel=0.015, smooth=True)]
    parts.append(finish(cylinder("flamme_tankband", 0.073, 0.03, (-0.08, 0, 0.16), vertices=20), m_dark, smooth=True))
    parts.append(finish(cylinder("flamme_rohr", 0.025, 0.44, (0.18, 0, 0.12), rot=(0, math.pi / 2, 0), vertices=12), m_steel, smooth=True))
    nozzle = cylinder("flamme_duese", 0.045, 0.08, (0.42, 0, 0.12), rot=(0, math.pi / 2, 0), vertices=16)
    for v in nozzle.data.vertices:
        if v.co.z > 0:  # vor der Drehung: z = Achse -> vorne aufweiten
            v.co.x *= 1.3
            v.co.y *= 1.3
    parts.append(finish(nozzle, m_dark, bevel=0.005, smooth=True))
    parts.append(finish(box("flamme_zuender", (0.02, 0.02, 0.02), (0.47, 0, 0.165)), m_flame))
    _join("waffe_flammenwerfer", parts)

    # Quetschzange: Sockel und zwei Backen (eigene Teile zum Bewegen)
    _panel_box("waffe_zange", (0.16, 0.32, 0.12), (0, 0, 0), m_frame, bevel=0.015)
    for sy, name in ((1, "zange_links"), (-1, "zange_rechts")):
        jaw_parts = [finish(box(f"{name}_arm", (0.36, 0.05, 0.08), (0.18, sy * 0.03, 0)), m_dark, bevel=0.012)]
        tip = box(f"{name}_spitze", (0.1, 0.05, 0.08), (0.39, -sy * 0.03, 0))
        tip.rotation_euler = (0, 0, -sy * 0.6)
        bpy.context.view_layer.objects.active = tip
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        jaw_parts.append(finish(tip, m_steel, bevel=0.01))
        for k in range(3):
            jaw_parts.append(finish(box(f"{name}_zahn_{k}", (0.03, 0.025, 0.05), (0.1 + k * 0.08, -sy * 0.005, 0)), m_steel))
        jaw = _join(name, jaw_parts)
        _origin(jaw, (0.05, sy * 0.12, 0))
    # Hebegabel: zwei Zinken und Querträger (Drehpunkt hinten)
    parts = [finish(box("heber_traeger", (0.06, 0.6, 0.06), (0, 0, 0)), m_frame, bevel=0.01)]
    for sy in (-1, 1):
        prong = box(f"heber_zinke_{sy}", (0.55, 0.07, 0.035), (0.3, sy * 0.2, -0.02))
        for v in prong.data.vertices:
            if v.co.x > 0.2:
                v.co.z *= 0.35
        parts.append(finish(prong, m_yellow, bevel=0.006))
    _join("waffe_heber", parts)

    # Rammsporne: Platte mit vier Stahlspitzen nach vorne (Breite 0.85, wird skaliert)
    parts = [_panel_box("sporne_platte", (0.04, 0.85, 0.16), (0, 0, 0), m_dark, bevel=0.008)]
    for k, y in enumerate((-0.3, -0.1, 0.1, 0.3)):
        spike = bpy.ops.mesh.primitive_cone_add(radius1=0.035, depth=0.13, vertices=12, location=(0.085, y, 0), rotation=(0, math.pi / 2, 0))
        parts.append(finish(bpy.context.active_object, m_steel, smooth=True))
    _join("zusatz_sporne", parts)

    # Panzerplatte (Einheit, wird an die Seiten skaliert) und Aufrichter-Arm
    parts = [_panel_box("panzer_platte_k", (1, 1, 1), (0, 0, 0), m_dark, bevel=0.01)]
    _join("panzer_platte", parts)
    parts = [finish(box("aufrichter_stange", (0.3, 0.04, 0.04), (0.15, 0, 0)), m_steel, bevel=0.006),
             finish(box("aufrichter_kissen", (0.06, 0.22, 0.03), (0.3, 0, 0)), m_yellow, bevel=0.008)]
    _join("aufrichter_arm", parts)
    export(os.path.join(OUT, "teile.glb"))


def build_hazards():
    """Gefahren der Arena (A6): Bodensäge mit Schlitz und Arena-Hammer mit Feld. Positionen setzt die Seite (wie in sim.js)."""
    reset()
    m_steel = material("Stahl blank", color=(0.8, 0.8, 0.84, 1), metal=1.0, rough=0.2)
    m_dark = material("Stahl dunkel", color=(0.1, 0.1, 0.11, 1), metal=0.9, rough=0.4)
    m_frame = material("Rahmen", "wand", color=(0.4, 0.4, 0.42, 1), metal=0.8, rough=0.5)
    m_warn = material("Warngelb", color=(0.95, 0.7, 0.05, 1), metal=0.3, rough=0.45)
    m_black = material("Warnschwarz", color=(0.03, 0.03, 0.03, 1), rough=0.6)
    m_red = material("Warnlicht", color=(1, 0.1, 0.05, 1), emit=(1, 0.08, 0.02, 1), emit_strength=6)
    # Schlitz im Boden mit Warnstreifen
    parts = [_panel_box("schlitz_rahmen", (1.7, 0.5, 0.02), (0, 0, 0.005), m_dark, bevel=0.01)]
    for k in range(8):
        stripe = box(f"schlitz_streifen_{k}", (0.12, 0.08, 0.004), (-0.75 + k * 0.215, 0.21 * (1 if k % 2 else -1), 0.017))
        stripe.rotation_euler = (0, 0, 0.6)
        bpy.context.view_layer.objects.active = stripe
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        parts.append(finish(stripe, m_warn if k % 2 else m_black))
    parts.append(finish(box("schlitz_loch", (1.45, 0.1, 0.004), (0, 0, 0.018)), m_black))
    _join("saege_schlitz", parts)
    # Bodensäge: grosses Blatt mit Zähnen (Achse Y), Nabe
    blade = _teeth_disc("bodensaege_blatt", 0.65, 0.03, 36, 0.06, m_steel)
    hub = finish(cylinder("bodensaege_nabe", 0.14, 0.06, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=24), m_dark, bevel=0.01, smooth=True)
    _join("boden_saege", [blade, hub])
    # Arena-Hammer: Sockel mit Gelenk, langer Arm (zeigt nach +X), schwerer Kopf. Ursprung = Gelenk.
    parts = [_panel_box("hammer_sockel", (0.6, 0.6, 1.0), (-0.1, 0, -0.5), m_frame, bevel=0.03)]
    parts.append(finish(cylinder("hammer_gelenk", 0.16, 0.5, (0, 0, 0), rot=(math.pi / 2, 0, 0), vertices=24), m_dark, bevel=0.015, smooth=True))
    parts.append(finish(box("hammer_arm", (1.7, 0.16, 0.16), (0.85, 0, 0)), m_warn, bevel=0.02))
    for k in range(5):
        parts.append(finish(box(f"hammer_armstreifen_{k}", (0.12, 0.17, 0.165), (0.25 + k * 0.32, 0, 0)), m_black))
    parts.append(_panel_box("hammer_kopf", (0.5, 0.7, 0.4), (1.75, 0, -0.12), m_dark, bevel=0.05))
    parts.append(finish(box("hammer_licht", (0.06, 0.25, 0.06), (-0.1, 0, 0.03)), m_red, bevel=0.01))
    _join("arena_hammer", parts)
    # Feld des Hammers: Ring mit Warnstreifen auf dem Boden (Radius 1.3)
    ringo = ring("hammer_feld", 1.18, 1.3, 0.004, 0.008, segments=64)
    finish(ringo, m_warn)
    export(os.path.join(OUT, "gefahren.glb"))


import sys
# Mit "-- teile" nur die Bot-Teile bauen (schneller), mit "-- gefahren" nur die Gefahren.
if "teile" not in sys.argv and "gefahren" not in sys.argv:
    build_colosseum()
    build_rome()
if "gefahren" not in sys.argv:
    build_parts()
build_hazards()
print("Fertig.")
