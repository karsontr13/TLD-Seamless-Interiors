# Blender (headless): builds the window glass taken out of a window. Its texture is the mod's own clean window glass,
# worked out as PrepareCoverGlass does in WindowCoverLayers.cs, so the pane looks as it did in the window.
#   blender.exe -b -P make_glass.py
import bpy, math, os
import numpy as np
from mathutils import Vector, Matrix

OUT = os.path.dirname(os.path.abspath(__file__))
bpy.ops.wm.read_factory_settings(use_empty=True)

# Must match WINDOW_GLASS_ITEM_* in SeamlessInteriorsMod.WindowGlassItem.cs.
PANE_WIDTH, PANE_HEIGHT, PANE_THICKNESS = 0.56, 0.74, 0.005
TEXTURE_SIZE, GLASS_SEED = 512, 1

# ---- the mod's clean glass (WindowCoverLayers.cs: CoverHash, CoverNoise, CoverFbm, PrepareCoverGlass) ----
def wrap32(value):
    return ((value + 2 ** 31) % 2 ** 32) - 2 ** 31

def cover_hash(grid_x, grid_y):
    hashed = wrap32(grid_x.astype(np.int64) * 374761393 + grid_y.astype(np.int64) * 668265263)
    hashed = wrap32((hashed ^ (hashed >> 13)) * 1274126177)
    return ((hashed ^ (hashed >> 16)) & 0xFFFF) / 65535.0

def cover_noise(x, y):
    cell_x, cell_y = np.floor(x).astype(np.int64), np.floor(y).astype(np.int64)
    fraction_x, fraction_y = x - cell_x, y - cell_y
    fraction_x = fraction_x * fraction_x * (3 - 2 * fraction_x); fraction_y = fraction_y * fraction_y * (3 - 2 * fraction_y)
    lower = cover_hash(cell_x, cell_y) + (cover_hash(cell_x + 1, cell_y) - cover_hash(cell_x, cell_y)) * fraction_x
    upper = cover_hash(cell_x, cell_y + 1) + (cover_hash(cell_x + 1, cell_y + 1) - cover_hash(cell_x, cell_y + 1)) * fraction_x
    return lower + (upper - lower) * fraction_y

def cover_fbm(x, y, octaves):
    total, amplitude, norm = 0.0, 0.5, 0.0
    for _ in range(octaves):
        total = total + cover_noise(x, y) * amplitude; norm += amplitude
        x = x * 2.03 + 17.1; y = y * 2.03 + 9.7; amplitude *= 0.5
    return total / norm

def clamp01(value): return np.clip(value, 0.0, 1.0)

GLASS_DARK, GLASS_LIGHT = np.array((0.19, 0.24, 0.28)), np.array((0.34, 0.43, 0.50))
GLASS_SPECK, GLASS_MIST, GLASS_CHIP = np.array((0.59, 0.66, 0.72)), np.array((0.62, 0.70, 0.75)), np.array((0.49, 0.57, 0.63))
GLASS_DOT_CELL = 0.035

class DotNetRandom:
    """System.Random(seed) as .NET Framework and Mono give it, for the chips' places."""
    def __init__(self, seed):
        seed_array = [0] * 56
        subtraction = 161803398 - (abs(seed) if seed != -2 ** 31 else 2 ** 31 - 1)
        seed_array[55] = subtraction; next_value = 1
        for index in range(1, 55):
            position = (21 * index) % 55
            seed_array[position] = next_value
            next_value = subtraction - next_value
            if next_value < 0: next_value += 2 ** 31 - 1
            subtraction = seed_array[position]
        for _ in range(4):
            for index in range(1, 56):
                seed_array[index] -= seed_array[1 + (index + 30) % 55]
                if seed_array[index] < 0: seed_array[index] += 2 ** 31 - 1
        self.array, self.first, self.second = seed_array, 0, 21
    def sample(self):
        self.first = 1 if self.first + 1 >= 56 else self.first + 1
        self.second = 1 if self.second + 1 >= 56 else self.second + 1
        value = self.array[self.first] - self.array[self.second]
        if value == 2 ** 31 - 1: value -= 1
        if value < 0: value += 2 ** 31 - 1
        self.array[self.first] = value
        return value * (1.0 / (2 ** 31 - 1))
    def next_double(self): return self.sample()
    def next(self, maximum): return int(self.sample() * maximum)

def clean_glass(size, aspect, seed):
    random = DotNetRandom(seed * 31 + 7)
    seed_offset = (seed % 1000) * 13.7
    chips = 1 + random.next(2)
    chip_list = []
    for _ in range(chips):
        centre_x = (0.1 + random.next_double() * 0.8) * aspect; centre_y = 0.1 + random.next_double() * 0.8
        chip_size = 0.012 + random.next_double() * 0.012; turn = random.next_double() * 6.28
        chip_list.append((centre_x, centre_y, chip_size, math.cos(turn), math.sin(turn)))
    rows, columns = np.mgrid[0:size, 0:size].astype(np.float64)
    nx, ny = (columns + 0.5) / size, (rows + 0.5) / size
    ax = nx * aspect
    blot = cover_fbm(ax * 1.8 + seed_offset, ny * 1.8, 5)
    warp = cover_fbm(ax * 1.5 + seed_offset + 40, ny * 1.5, 2)
    stroke = cover_fbm(ax * 1.2 + warp * 1.2 + seed_offset, ny * 6, 4)
    shade = clamp01((blot - 0.40) * 2.6) * 0.55 + clamp01((stroke - 0.48) * 3) * 0.45
    shade = shade + (np.floor(shade * 4) / 4 - shade) * 0.5
    wisp = clamp01((cover_fbm(ax * 3.5 + seed_offset + 90, ny * 3.5, 5) - 0.58) * 5)
    tone = clamp01(shade * 0.8 + wisp * 0.5)
    colour = GLASS_DARK + (GLASS_LIGHT - GLASS_DARK) * tone[..., None]
    alpha = 0.12 + shade * 0.09 + wisp * 0.10
    side_distance = np.minimum(nx, 1 - nx) * aspect; edge_y = np.minimum(ny, 1 - ny)
    rag = (cover_fbm(ax * 7 + seed_offset + 200, ny * 7, 4) - 0.5) * 0.05
    side = clamp01(1 - (np.minimum(side_distance, edge_y) + rag) / 0.035) * 0.75
    nook = clamp01(1 - (np.sqrt(side_distance * edge_y) + rag * 1.5) / 0.075)
    fog = np.maximum(side, nook)
    fog = clamp01(fog * fog * (3 - 2 * fog) * (0.75 + cover_fbm(ax * 12 + seed_offset, ny * 12, 3) * 0.5))
    colour = colour + (GLASS_MIST - colour) * fog[..., None]
    alpha = alpha + (0.78 - alpha) * fog
    cell_x, cell_y = np.floor(ax / GLASS_DOT_CELL).astype(np.int64), np.floor(ny / GLASS_DOT_CELL).astype(np.int64)
    dotted = cover_hash(cell_x + seed * 101, cell_y) > 0.975
    dot_x = (cell_x + 0.2 + cover_hash(cell_x, cell_y + 7) * 0.6) * GLASS_DOT_CELL
    dot_y = (cell_y + 0.2 + cover_hash(cell_x + 3, cell_y) * 0.6) * GLASS_DOT_CELL
    dot_radius = 0.0025 + cover_hash(cell_x + 9, cell_y + 9) * 0.003
    speck = dotted & ((ax - dot_x) ** 2 + (ny - dot_y) ** 2 < dot_radius ** 2)
    colour[speck] = GLASS_SPECK; alpha[speck] = np.maximum(alpha[speck], 0.6)
    for centre_x, centre_y, chip_size, cosine, sine in chip_list:
        delta_x, delta_y = ax - centre_x, ny - centre_y
        local_x, local_y = delta_x * cosine - delta_y * sine, delta_x * sine + delta_y * cosine
        chipped = np.maximum(np.abs(local_x) * 1.3, np.abs(local_y)) + np.abs(local_x + local_y) * 0.35 < chip_size
        colour[chipped] = GLASS_CHIP; alpha[chipped] = np.maximum(alpha[chipped], 0.5)
    rgba = np.ones((size, size, 4)); rgba[..., :3] = clamp01(colour); rgba[..., 3] = clamp01(alpha)
    return np.round(rgba * 255) / 255

pixels = clean_glass(TEXTURE_SIZE, PANE_WIDTH / PANE_HEIGHT, GLASS_SEED)
image = bpy.data.images.new("glass", TEXTURE_SIZE, TEXTURE_SIZE, alpha=True)
image.pixels.foreach_set(pixels.astype(np.float32).ravel())   # row 0 is the glass's bottom, as in the mod's texture
image.filepath_raw = os.path.join(OUT, "glass.png"); image.file_format = "PNG"; image.save()

GLASS = bpy.data.materials.new("glass"); GLASS.use_nodes = True
nodes = GLASS.node_tree; bsdf = nodes.nodes["Principled BSDF"]
texture = nodes.nodes.new("ShaderNodeTexImage"); texture.image = image
nodes.links.new(texture.outputs["Color"], bsdf.inputs["Base Color"])
nodes.links.new(texture.outputs["Alpha"], bsdf.inputs["Alpha"])
bsdf.inputs["Roughness"].default_value = 0.15

# ---- the pane: a thin slab, the texture across its faces ----
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, PANE_THICKNESS / 2))
pane = bpy.context.object; pane.name = "WindowGlass"; pane.scale = (PANE_WIDTH, PANE_HEIGHT, PANE_THICKNESS)
bpy.ops.object.transform_apply(scale=True)
layer = pane.data.uv_layers.active
for polygon in pane.data.polygons:
    for loop_index in polygon.loop_indices:
        point = pane.data.vertices[pane.data.loops[loop_index].vertex_index].co
        layer.data[loop_index].uv = (point.x / PANE_WIDTH + 0.5, point.y / PANE_HEIGHT + 0.5)
pane.data.materials.append(GLASS)

# ---- preview on snow, beside a dark plank so the see-through glass reads ----
scene = bpy.context.scene
scene.render.engine = "CYCLES"; scene.cycles.samples = 64
scene.view_settings.view_transform = "Standard"
world = bpy.data.worlds.new("world"); scene.world = world; world.use_nodes = True
background = world.node_tree.nodes["Background"]
background.inputs["Color"].default_value = (0.22, 0.3, 0.4, 1); background.inputs["Strength"].default_value = 0.9
sun = bpy.data.lights.new("sun", "SUN"); sun.energy = 2.6; sun.color = (1.0, 0.9, 0.78); sun.angle = 0.2
sun_object = bpy.data.objects.new("sun", sun); scene.collection.objects.link(sun_object); sun_object.rotation_euler = (math.radians(40), math.radians(-30), 0)

def flat_material(name, colour):
    mat = bpy.data.materials.new(name); mat.use_nodes = True
    mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = colour
    mat.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.9
    return mat

bpy.ops.mesh.primitive_plane_add(size=6, location=(0, 0, 0)); ground = bpy.context.object; ground.data.materials.append(flat_material("snow", (0.70, 0.75, 0.80, 1)))
bpy.ops.mesh.primitive_cube_add(size=1, location=(0.12, 0.05, 0.012)); board = bpy.context.object; board.scale = (0.16, 0.9, 0.024)
board.data.materials.append(flat_material("wood", (0.30, 0.22, 0.15, 1)))
camera_data = bpy.data.cameras.new("camera"); camera = bpy.data.objects.new("camera", camera_data); scene.collection.objects.link(camera); scene.camera = camera

def shot(path, target, offset, lens, size):
    camera.location = Vector(target) + Vector(offset)
    camera.rotation_euler = (Vector(target) - camera.location).to_track_quat("-Z", "Y").to_euler()
    camera_data.lens = lens
    scene.render.resolution_x, scene.render.resolution_y = size
    scene.render.filepath = os.path.join(OUT, path)
    bpy.ops.render.render(write_still=True)

pane.location = (0, 0, 0.024); pane.rotation_euler = (0, math.radians(4), math.radians(-18))
shot("preview_glass.png", (0, 0, 0.02), (0.35, -0.95, 0.85), 50, (1200, 800))
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "glass.blend"))

# ---- export for Unity (lying on the ground) and the inventory icon ----
pane.location = (0, 0, 0); pane.rotation_euler = (0, 0, 0)
bpy.context.view_layer.update()
EXPORT = os.path.join(OUT, "export"); os.makedirs(EXPORT, exist_ok=True)
bpy.ops.object.select_all(action="DESELECT"); pane.select_set(True); bpy.context.view_layer.objects.active = pane
bpy.ops.export_scene.fbx(filepath=os.path.join(EXPORT, "WindowGlass.fbx"), use_selection=True, apply_scale_options="FBX_SCALE_ALL",
                         bake_space_transform=True, axis_forward="-Z", axis_up="Y", path_mode="STRIP", object_types={"MESH"})
print("EXPORTED WindowGlass", [round(value, 3) for value in pane.dimensions])

# The icon over a dark card, as the inventory shows it, so the faint glass and its misty edge read.
ground.hide_render = True; board.hide_render = False
board.location = (0, 0, -0.03); board.scale = (2, 2, 0.02); board.data.materials[0] = flat_material("card", (0.05, 0.06, 0.07, 1))
scene.render.film_transparent = True; scene.cycles.samples = 48; camera_data.type = "ORTHO"
pane.rotation_euler = (0, 0, math.radians(-30))
board.hide_render = True
camera_data.ortho_scale = max(PANE_WIDTH, PANE_HEIGHT) * 1.15
camera.location = (0, -1.0, 3); camera.rotation_euler = (-camera.location).to_track_quat("-Z", "Y").to_euler()
scene.render.resolution_x = scene.render.resolution_y = 512
scene.render.filepath = os.path.join(EXPORT, "icon_WindowGlass.png")
bpy.ops.render.render(write_still=True)
import shutil; shutil.copy(os.path.join(OUT, "glass.png"), EXPORT)
