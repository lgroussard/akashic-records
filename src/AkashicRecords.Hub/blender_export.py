import bpy, sys

args = sys.argv[sys.argv.index('--') + 1:]
if len(args) != 2:
    raise RuntimeError('Expected source and target paths')
source, target = args

TEX_SIZE = 1024   # résolution des textures bakées
SAMPLES = 16      # suffisant pour color / roughness / normal
SUPPORTED = {'OUTPUT_MATERIAL', 'BSDF_PRINCIPLED', 'TEX_IMAGE', 'NORMAL_MAP',
             'UVMAP', 'SEPARATE_COLOR', 'SEPARATE_RGB', 'FRAME', 'REROUTE'}


def log(msg):
    print('[convert]', msg, flush=True)


bpy.ops.preferences.addon_enable(module='io_scene_gltf2')
bpy.ops.wm.open_mainfile(filepath=source, load_ui=False, use_scripts=False)
scene = bpy.context.scene


# ---------- 1. Modificateurs + Geometry Nodes -> vrai mesh ----------
def apply_modifiers():
    dg = bpy.context.evaluated_depsgraph_get()
    todo = []
    for obj in scene.objects:
        if obj.type != 'MESH' or not obj.modifiers:
            continue
        if obj.data.shape_keys or any(m.type == 'ARMATURE' for m in obj.modifiers):
            continue  # on ne peut pas "appliquer" sans casser l'animation
        todo.append((obj, bpy.data.meshes.new_from_object(obj.evaluated_get(dg))))
    for obj, mesh in todo:  # on assigne après avoir tout évalué (booleans, etc.)
        obj.modifiers.clear()
        obj.data = mesh


# ---------- 2. Bake des matériaux non supportés ----------
def needs_bake(mat):
    return bool(mat and mat.use_nodes and mat.node_tree and
                any(n.type not in SUPPORTED for n in mat.node_tree.nodes))


def select_only(obj):
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj


def make_bakeable(obj):
    """Rend l'objet sélectionnable pour le bake. Retourne l'état à restaurer, ou None si impossible."""
    if obj.name not in bpy.context.view_layer.objects:
        return None  # dans une collection exclue : Blender ne peut pas le baker
    state = (obj.hide_viewport, obj.hide_select, obj.hide_render, obj.hide_get())
    obj.hide_viewport = False
    obj.hide_select = False
    obj.hide_render = False
    obj.hide_set(False)
    return state


def restore_visibility(obj, state):
    try:
        obj.hide_viewport, obj.hide_select, obj.hide_render = state[0], state[1], state[2]
        obj.hide_set(state[3])
    except Exception:
        pass


def ensure_uv(obj):
    if obj.data.uv_layers:
        return
    select_only(obj)
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(island_margin=0.02)
    bpy.ops.object.mode_set(mode='OBJECT')


def bake_object(obj):
    slots = [s for s in obj.material_slots if needs_bake(s.material)]
    if not slots:
        return
    ensure_uv(obj)
    select_only(obj)

    plans = []
    for slot in slots:
        mat = slot.material.copy()      # copie par objet (évite les conflits d'UV)
        slot.material = mat
        nt = mat.node_tree
        principled = next((n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED'), None)
        metallic = 0.0
        if principled and not principled.inputs['Metallic'].is_linked:
            metallic = principled.inputs['Metallic'].default_value
        images, nodes = {}, {}
        for key, cs in (('color', 'sRGB'), ('rough', 'Non-Color'), ('normal', 'Non-Color')):
            img = bpy.data.images.new(f'{obj.name}_{mat.name}_{key}', TEX_SIZE, TEX_SIZE)
            img.colorspace_settings.name = cs
            node = nt.nodes.new('ShaderNodeTexImage')
            node.image = img
            images[key], nodes[key] = img, node
        plans.append((mat, images, nodes, metallic))

    def run(key, **kwargs):
        for mat, _, nodes, _ in plans:
            for n in mat.node_tree.nodes:
                n.select = False
            nodes[key].select = True
            mat.node_tree.nodes.active = nodes[key]
        bpy.ops.object.bake(**kwargs)

    run('color', type='DIFFUSE', pass_filter={'COLOR'})
    run('rough', type='ROUGHNESS')
    run('normal', type='NORMAL', normal_space='TANGENT')

    # On remplace l'arbre de nodes par un Principled simple branché sur les images
    for mat, images, _, metallic in plans:
        nt = mat.node_tree
        nt.nodes.clear()
        out = nt.nodes.new('ShaderNodeOutputMaterial')
        bsdf = nt.nodes.new('ShaderNodeBsdfPrincipled')
        nt.links.new(bsdf.outputs['BSDF'], out.inputs['Surface'])
        bsdf.inputs['Metallic'].default_value = metallic

        def tex(key):
            n = nt.nodes.new('ShaderNodeTexImage')
            n.image = images[key]
            return n
        nt.links.new(tex('color').outputs['Color'], bsdf.inputs['Base Color'])
        nt.links.new(tex('rough').outputs['Color'], bsdf.inputs['Roughness'])
        nmap = nt.nodes.new('ShaderNodeNormalMap')
        nt.links.new(tex('normal').outputs['Color'], nmap.inputs['Color'])
        nt.links.new(nmap.outputs['Normal'], bsdf.inputs['Normal'])


apply_modifiers()

scene.render.engine = 'CYCLES'
scene.cycles.device = 'CPU'
scene.cycles.samples = SAMPLES
scene.render.bake.margin = 8

for obj in [o for o in scene.objects if o.type == 'MESH']:
    if not any(needs_bake(s.material) for s in obj.material_slots):
        continue
    if not obj.data.polygons:
        log(f'skip {obj.name}: no faces')
        continue
    state = make_bakeable(obj)
    if state is None:
        log(f'skip {obj.name}: not in the active view layer (excluded collection)')
        continue
    try:
        bake_object(obj)
    except Exception as e:   # un bake raté ne doit pas bloquer l'export
        log(f'bake failed for {obj.name}: {e}')
        try:
            bpy.ops.object.mode_set(mode='OBJECT')
        except Exception:
            pass
    finally:
        restore_visibility(obj, state)

result = bpy.ops.export_scene.gltf(filepath=target, export_format='GLB', export_apply=True)
if 'FINISHED' not in result:
    raise RuntimeError('GLB export did not finish')
