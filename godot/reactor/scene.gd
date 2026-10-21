extends Node3D
## REACTOR: a 3D energy core inside spinning gold containment rings and a geodesic lattice.
## Data mapping (all smoothed):
##   total power (cpuPower + gpuPower) -> core brightness, halo, beam, particle rate, floor shock-wave pace
##   load (max of cpuLoad, gpuLoad)    -> ring/plasma speed, arc count and crackle, white-hot core
##   heat (cpuTemp / gpuTemp vs limits) -> red tint of everything that glows
## Layout: 1120x540 (5090 panel) puts the core in the middle with power left, temperatures right;
## 1120x1080 (AIO pair) puts the core on the top screen and the numbers on the bottom one (nothing on row 540).

const GOLD := Color("E5B544")
const TEXT := Color("F4F2EE")
const COOL := Color("3FC1FF")
const HOT := Color("FF3B30")
const DIM := Color(0.62, 0.58, 0.52)

const C_IDLE := Color(1.0, 0.66, 0.22)      # calm gold plasma
const C_LOAD := Color(1.0, 0.88, 0.68)      # white-hot
const C_HEAT := Color(1.0, 0.20, 0.12)      # overheating red
const POWER_MAX := 800.0

var size: Vector2i
var tall := false
var rng := RandomNumberGenerator.new()

var env: Environment
var cam: Camera3D
var cam_dist := 10.0
var cam_voff := 0.0
var core_light: OmniLight3D
var core: MeshInstance3D
var plasma: MeshInstance3D
var plasma2: MeshInstance3D
var halo: MeshInstance3D
var beam: MeshInstance3D
var floor_mi: MeshInstance3D
var rings: Array[Node3D] = []
var ring_axes: Array[Vector3] = []
var ring_speeds: Array[float] = []
var tracks: Array[ShaderMaterial] = []
var lattice: Node3D
var nodes_mm: MultiMesh
var node_pos: Array[Vector3] = []
var node_flash: PackedFloat32Array
var arc_mesh: ImmediateMesh
var arc_mat: ShaderMaterial
var arcs: Array = []
var sparks: GPUParticles3D
var spark_mat: ShaderMaterial
var hud: Hud

var mat_core: ShaderMaterial
var mat_plasma: ShaderMaterial
var mat_plasma2: ShaderMaterial
var mat_halo: ShaderMaterial
var mat_beam: ShaderMaterial
var mat_floor: ShaderMaterial
var mat_node: ShaderMaterial
var emitter_mat: ShaderMaterial

# smoothed drivers
var p_frac := 0.2
var ld := 0.2
var heat := 0.0
var t := 0.0
var t_fast := 0.0
var arc_timer := 0.0
var ring_phase := 0.0
var wave := 0.0
var flash := 0.0


func build(view_size: Vector2i) -> void:
	size = view_size
	tall = size.y > size.x * 0.75
	rng.seed = 2020

	var we := WorldEnvironment.new()
	env = Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color(0.0, 0.0, 0.0)
	var sky := Sky.new()
	var sky_mat := ShaderMaterial.new()
	sky_mat.shader = load("res://shaders/studio_sky.gdshader")
	sky.sky_material = sky_mat
	sky.radiance_size = Sky.RADIANCE_SIZE_128
	env.sky = sky
	env.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	env.ambient_light_color = Color(0.10, 0.08, 0.06)
	env.ambient_light_energy = 0.4
	env.reflected_light_source = Environment.REFLECTION_SOURCE_SKY
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_exposure = 1.0
	env.glow_enabled = true
	env.glow_normalized = false
	env.glow_intensity = 0.45
	env.glow_strength = 1.0
	env.glow_bloom = 0.0
	env.glow_blend_mode = Environment.GLOW_BLEND_MODE_SCREEN
	env.glow_hdr_threshold = 1.3
	env.glow_hdr_scale = 1.5
	env.set_glow_level(0, 0.0)
	env.set_glow_level(1, 1.0)
	env.set_glow_level(2, 1.0)
	env.set_glow_level(3, 0.8)
	env.set_glow_level(4, 0.6)
	env.set_glow_level(5, 0.4)
	env.set_glow_level(6, 0.0)
	env.fog_enabled = true
	env.fog_light_color = Color(0.06, 0.04, 0.025)
	env.fog_density = 0.012
	env.adjustment_enabled = true
	env.adjustment_contrast = 1.08
	env.adjustment_saturation = 1.1
	we.environment = env
	add_child(we)

	cam = Camera3D.new()
	cam.fov = 34.0
	cam.keep_aspect = Camera3D.KEEP_HEIGHT
	var half_tan := tan(deg_to_rad(cam.fov * 0.5))
	if tall:
		var vis_h := 12.4                     # world units across 1080 px at the core
		cam_dist = vis_h * 0.5 / half_tan
		cam_voff = -vis_h * 0.25              # core centred on the top screen (y = 270)
	else:
		var vis_h2 := 6.5
		cam_dist = vis_h2 * 0.5 / half_tan
		cam_voff = 0.0
	cam.near = 0.5
	cam.far = 120.0
	add_child(cam)

	var key := DirectionalLight3D.new()
	key.rotation_degrees = Vector3(-35, 40, 0)
	key.light_color = Color(1.0, 0.92, 0.8)
	key.light_energy = 0.7
	add_child(key)
	var rim := DirectionalLight3D.new()
	rim.rotation_degrees = Vector3(-10, 200, 0)
	rim.light_color = COOL
	rim.light_energy = 0.35
	add_child(rim)
	core_light = OmniLight3D.new()
	core_light.omni_range = 7.0
	core_light.omni_attenuation = 1.4
	core_light.light_energy = 4.0
	add_child(core_light)

	_build_core()
	_build_lattice()
	_build_rings()
	_build_floor_and_beam()
	_build_arcs()
	_build_sparks()

	var ui := CanvasLayer.new()
	add_child(ui)
	hud = Hud.new()
	hud.setup(size, tall)
	ui.add_child(hud)


func _shader(path: String) -> ShaderMaterial:
	var m := ShaderMaterial.new()
	m.shader = load(path)
	return m


func _gold(rough := 0.28) -> StandardMaterial3D:
	var m := StandardMaterial3D.new()
	m.albedo_color = Color(0.93, 0.72, 0.32)
	m.metallic = 1.0
	m.roughness = rough
	m.metallic_specular = 0.6
	return m


func _build_core() -> void:
	core = MeshInstance3D.new()
	var sm := SphereMesh.new()
	sm.radius = 0.58
	sm.height = 1.16
	sm.radial_segments = 48
	sm.rings = 24
	core.mesh = sm
	mat_core = _shader("res://shaders/core.gdshader")
	core.material_override = mat_core
	core.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(core)

	plasma = MeshInstance3D.new()
	var pm := SphereMesh.new()
	pm.radius = 0.8
	pm.height = 1.6
	pm.radial_segments = 48
	pm.rings = 24
	plasma.mesh = pm
	mat_plasma = _shader("res://shaders/plasma.gdshader")
	plasma.material_override = mat_plasma
	plasma.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(plasma)

	plasma2 = MeshInstance3D.new()
	var pm2 := SphereMesh.new()
	pm2.radius = 1.05
	pm2.height = 2.1
	pm2.radial_segments = 48
	pm2.rings = 24
	plasma2.mesh = pm2
	mat_plasma2 = _shader("res://shaders/plasma.gdshader")
	mat_plasma2.set_shader_parameter("scale", 1.3)
	plasma2.material_override = mat_plasma2
	plasma2.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(plasma2)

	halo = MeshInstance3D.new()
	var q := QuadMesh.new()
	q.size = Vector2(9.0, 9.0)
	halo.mesh = q
	mat_halo = _shader("res://shaders/halo.gdshader")
	halo.material_override = mat_halo
	halo.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(halo)


func _build_lattice() -> void:
	# Geodesic cage: icosahedron subdivided once, projected to a sphere.
	var g := (1.0 + sqrt(5.0)) * 0.5
	var v: Array[Vector3] = [
		Vector3(-1, g, 0), Vector3(1, g, 0), Vector3(-1, -g, 0), Vector3(1, -g, 0),
		Vector3(0, -1, g), Vector3(0, 1, g), Vector3(0, -1, -g), Vector3(0, 1, -g),
		Vector3(g, 0, -1), Vector3(g, 0, 1), Vector3(-g, 0, -1), Vector3(-g, 0, 1)]
	var f := [[0, 11, 5], [0, 5, 1], [0, 1, 7], [0, 7, 10], [0, 10, 11], [1, 5, 9], [5, 11, 4], [11, 10, 2],
		[10, 7, 6], [7, 1, 8], [3, 9, 4], [3, 4, 2], [3, 2, 6], [3, 6, 8], [3, 8, 9], [4, 9, 5], [2, 4, 11],
		[6, 2, 10], [8, 6, 7], [9, 8, 1]]
	for i in v.size():
		v[i] = v[i].normalized()
	var mid := {}
	var faces2 := []
	var midpoint := func(a: int, b: int) -> int:
		var k := "%d_%d" % [mini(a, b), maxi(a, b)]
		if mid.has(k):
			return mid[k]
		v.append(((v[a] + v[b]) * 0.5).normalized())
		mid[k] = v.size() - 1
		return v.size() - 1
	for tri in f:
		var a: int = midpoint.call(tri[0], tri[1])
		var b: int = midpoint.call(tri[1], tri[2])
		var c: int = midpoint.call(tri[2], tri[0])
		faces2.append_array([[tri[0], a, c], [tri[1], b, a], [tri[2], c, b], [a, b, c]])
	var edges := {}
	for tri in faces2:
		for e in 3:
			var i0: int = tri[e]
			var i1: int = tri[(e + 1) % 3]
			edges["%d_%d" % [mini(i0, i1), maxi(i0, i1)]] = Vector2i(mini(i0, i1), maxi(i0, i1))

	var radius := 1.32
	lattice = Node3D.new()
	add_child(lattice)
	var strut := CylinderMesh.new()
	strut.top_radius = 0.011
	strut.bottom_radius = 0.011
	strut.height = 1.0
	strut.radial_segments = 6
	strut.rings = 1
	strut.cap_top = false
	strut.cap_bottom = false
	var smm := MultiMesh.new()
	smm.transform_format = MultiMesh.TRANSFORM_3D
	smm.mesh = strut
	smm.instance_count = edges.size()
	var idx := 0
	for k in edges:
		var e: Vector2i = edges[k]
		var a: Vector3 = v[e.x] * radius
		var b: Vector3 = v[e.y] * radius
		var dir := b - a
		var y := dir.normalized()
		var x := y.cross(Vector3.UP if absf(y.y) < 0.9 else Vector3.RIGHT).normalized()
		var z := x.cross(y)
		smm.set_instance_transform(idx, Transform3D(Basis(x, y * dir.length(), z), (a + b) * 0.5))
		idx += 1
	var struts := MultiMeshInstance3D.new()
	struts.multimesh = smm
	struts.material_override = _gold(0.35)
	struts.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	lattice.add_child(struts)

	var nm := SphereMesh.new()
	nm.radius = 0.032
	nm.height = 0.064
	nm.radial_segments = 10
	nm.rings = 5
	nodes_mm = MultiMesh.new()
	nodes_mm.transform_format = MultiMesh.TRANSFORM_3D
	nodes_mm.use_colors = true
	nodes_mm.mesh = nm
	nodes_mm.instance_count = v.size()
	node_flash.resize(v.size())
	for i in v.size():
		node_pos.append(v[i] * radius)
		nodes_mm.set_instance_transform(i, Transform3D(Basis(), v[i] * radius))
		nodes_mm.set_instance_color(i, GOLD)
	var nodes := MultiMeshInstance3D.new()
	nodes.multimesh = nodes_mm
	mat_node = ShaderMaterial.new()
	var sh := Shader.new()
	sh.code = "shader_type spatial;\nrender_mode unshaded, fog_disabled;\nvoid fragment() { ALBEDO = COLOR.rgb; }\n"
	mat_node.shader = sh
	nodes.material_override = mat_node
	nodes.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	lattice.add_child(nodes)


func _build_rings() -> void:
	var radii := [1.78, 2.12, 2.46]
	var tubes := [0.055, 0.065, 0.075]
	var axes := [Vector3(1, 0, 0), Vector3(0, 0, 1), Vector3(0, 1, 0)]
	var speeds := [0.55, -0.38, 0.22]
	var tilts := [Vector3(0, 0, 0.3), Vector3(0.5, 0, 0), Vector3(0.25, 0, -0.2)]
	var clamp_mesh := BoxMesh.new()
	var clamp_mat := _gold(0.18)
	var strip_mesh := BoxMesh.new()
	emitter_mat = ShaderMaterial.new()
	var esh := Shader.new()
	esh.code = "shader_type spatial;\nrender_mode unshaded, fog_disabled;\nuniform vec3 col = vec3(1.0, 0.7, 0.25);\nuniform float energy = 2.0;\nvoid fragment() { ALBEDO = col * energy; }\n"
	emitter_mat.shader = esh
	for i in 3:
		var pivot := Node3D.new()
		pivot.rotation = tilts[i]
		add_child(pivot)
		var ring := Node3D.new()
		pivot.add_child(ring)
		var r: float = radii[i]
		var tube: float = tubes[i]
		var mi := MeshInstance3D.new()
		var tm := TorusMesh.new()
		tm.inner_radius = r - tube
		tm.outer_radius = r + tube
		tm.rings = 96
		tm.ring_segments = 12
		mi.mesh = tm
		mi.material_override = _gold(0.24)
		ring.add_child(mi)
		# emissive track just inside the ring
		var tr := MeshInstance3D.new()
		var tt := TorusMesh.new()
		tt.inner_radius = r - tube * 1.55
		tt.outer_radius = r - tube * 1.05
		tt.rings = 96
		tt.ring_segments = 6
		tr.mesh = tt
		var tmat := _shader("res://shaders/track.gdshader")
		tmat.set_shader_parameter("dashes", [36.0, 48.0, 60.0][i])
		tr.material_override = tmat
		tr.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		ring.add_child(tr)
		tracks.append(tmat)
		# clamps
		var n := 4 if i < 2 else 6
		for c in n:
			var a := TAU * c / n + i * 0.4
			var bx := MeshInstance3D.new()
			bx.mesh = clamp_mesh
			bx.material_override = clamp_mat
			bx.scale = Vector3(tube * 3.2, tube * 3.4, 0.22 + 0.04 * i)
			bx.position = Vector3(cos(a) * r, 0, sin(a) * r)
			bx.rotation = Vector3(0, -a, 0)
			ring.add_child(bx)
			var st := MeshInstance3D.new()
			st.mesh = strip_mesh
			st.material_override = emitter_mat
			st.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
			st.scale = Vector3(1.04, 0.22, 0.7)
			bx.add_child(st)
		rings.append(ring)
		ring_axes.append(axes[i])
		ring_speeds.append(speeds[i])


func _build_floor_and_beam() -> void:
	floor_mi = MeshInstance3D.new()
	var pm := PlaneMesh.new()
	pm.size = Vector2(24, 24)
	floor_mi.mesh = pm
	floor_mi.position = Vector3(0, -3.1, 0)
	mat_floor = _shader("res://shaders/floor.gdshader")
	mat_floor.set_shader_parameter("radius", 11.0)
	floor_mi.material_override = mat_floor
	floor_mi.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(floor_mi)

	# pedestal: two gold rings on the floor under the core
	for i in 2:
		var pr := MeshInstance3D.new()
		var tm := TorusMesh.new()
		tm.inner_radius = 0.75 + i * 0.45
		tm.outer_radius = 0.86 + i * 0.47
		tm.rings = 64
		tm.ring_segments = 8
		pr.mesh = tm
		pr.material_override = _gold(0.3)
		pr.position = Vector3(0, -3.08, 0)
		pr.scale = Vector3(1, 0.5, 1)
		add_child(pr)

	beam = MeshInstance3D.new()
	var cm := CylinderMesh.new()
	cm.top_radius = 0.11
	cm.bottom_radius = 0.11
	cm.height = 7.2
	cm.radial_segments = 16
	cm.rings = 1
	cm.cap_top = false
	cm.cap_bottom = false
	beam.mesh = cm
	beam.position = Vector3(0, -0.6, 0)
	mat_beam = _shader("res://shaders/beam.gdshader")
	mat_beam.set_shader_parameter("half_len", 3.6)
	beam.material_override = mat_beam
	beam.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(beam)


func _build_arcs() -> void:
	arc_mesh = ImmediateMesh.new()
	var mi := MeshInstance3D.new()
	mi.mesh = arc_mesh
	arc_mat = _shader("res://shaders/arc.gdshader")
	mi.material_override = arc_mat
	mi.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	mi.extra_cull_margin = 16384.0
	add_child(mi)


func _build_sparks() -> void:
	sparks = GPUParticles3D.new()
	sparks.amount = 220
	sparks.lifetime = 2.6
	sparks.preprocess = 3.0
	sparks.local_coords = false
	sparks.visibility_aabb = AABB(Vector3(-6, -6, -6), Vector3(12, 12, 12))
	var pm := ParticleProcessMaterial.new()
	pm.emission_shape = ParticleProcessMaterial.EMISSION_SHAPE_SPHERE_SURFACE
	pm.emission_sphere_radius = 0.75
	pm.direction = Vector3(0, 1, 0)
	pm.spread = 180.0
	pm.initial_velocity_min = 0.0
	pm.initial_velocity_max = 0.0
	pm.radial_velocity_min = 0.5
	pm.radial_velocity_max = 1.4
	pm.gravity = Vector3.ZERO
	pm.damping_min = 0.1
	pm.damping_max = 0.4
	pm.tangential_accel_min = 0.0
	pm.tangential_accel_max = 0.0
	pm.scale_min = 0.5
	pm.scale_max = 1.4
	var grad := Gradient.new()
	grad.set_color(0, Color(1, 1, 1, 1))
	grad.set_color(1, Color(1, 1, 1, 0))
	grad.add_point(0.15, Color(1, 1, 1, 1))
	var gt := GradientTexture1D.new()
	gt.gradient = grad
	pm.color_ramp = gt
	sparks.process_material = pm
	var q := QuadMesh.new()
	q.size = Vector2(0.06, 0.06)
	spark_mat = ShaderMaterial.new()
	var sh := Shader.new()
	sh.code = """shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled, shadows_disabled;
uniform vec3 col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 3.0;
void vertex() {
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
	MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0), vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0), vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0), vec4(0.0, 0.0, 0.0, 1.0));
}
void fragment() {
	float d = length(UV * 2.0 - 1.0);
	float a = exp(-d * d * 7.0);
	ALBEDO = col * energy * a * COLOR.a;
}
"""
	spark_mat.shader = sh
	q.material = spark_mat
	sparks.draw_pass_1 = q
	add_child(sparks)


# ------------------------------------------------------------------ per frame

func update(delta: float, s: Dictionary) -> void:
	delta = minf(delta, 0.1)
	t += delta
	var cpu_p := float(s.get("cpuPower", 0.0))
	var gpu_p := float(s.get("gpuPower", 0.0))
	var cpu_l := float(s.get("cpuLoad", 0.0)) / 100.0
	var gpu_l := float(s.get("gpuLoad", 0.0)) / 100.0
	var cpu_t := float(s.get("cpuTemp", 0.0))
	var gpu_t := float(s.get("gpuTemp", 0.0))
	var forced := OS.get_environment("REACTOR_PREVIEW")  # preview aid: idle | load | hot
	if forced == "idle":
		cpu_p = 38.0; gpu_p = 32.0; cpu_l = 0.04; gpu_l = 0.02; cpu_t = 41.0; gpu_t = 36.0
	elif forced == "load":
		cpu_p = 165.0; gpu_p = 540.0; cpu_l = 0.85; gpu_l = 0.99; cpu_t = 74.0; gpu_t = 66.0
	elif forced == "hot":
		cpu_p = 190.0; gpu_p = 560.0; cpu_l = 0.95; gpu_l = 1.0; cpu_t = 94.0; gpu_t = 86.0
	var power := cpu_p + gpu_p
	var heat_now := maxf(clampf((cpu_t - 75.0) / 20.0, 0.0, 1.0), clampf((gpu_t - 70.0) / 16.0, 0.0, 1.0))
	var k := 1.0 - exp(-delta * 2.5)
	if t < 0.05 or forced != "":
		k = 1.0 if t < 0.05 else k
	p_frac = lerpf(p_frac, clampf(power / POWER_MAX, 0.0, 1.0), k)
	ld = lerpf(ld, clampf(maxf(cpu_l, gpu_l), 0.0, 1.0), k)
	heat = lerpf(heat, heat_now, k)

	var e := p_frac * 0.5 + ld * 0.5            # overall excitement 0..1
	t_fast += delta * (0.35 + 1.6 * e)
	flash = maxf(flash - delta * 6.0, 0.0)

	# colour: gold -> white-hot with energy, -> red with heat
	var col := C_IDLE.lerp(C_LOAD, smoothstep(0.35, 0.95, e))
	col = col.lerp(C_HEAT, heat * 0.85)
	var rim_col := C_IDLE.lerp(Color(1.0, 0.8, 0.45), e * 0.6).lerp(C_HEAT, heat)
	var hot_col := Color(1.0, 0.86, 0.6).lerp(Color(1.0, 0.98, 0.95), e).lerp(Color(1.0, 0.55, 0.4), heat * 0.7)
	var pulse := 0.5 + 0.5 * sin(t * (1.6 + 5.0 * e))

	var cv := Vector3(col.r, col.g, col.b)
	mat_core.set_shader_parameter("t", t_fast)
	mat_core.set_shader_parameter("hot_col", Vector3(hot_col.r, hot_col.g, hot_col.b))
	mat_core.set_shader_parameter("rim_col", Vector3(rim_col.r, rim_col.g, rim_col.b))
	mat_core.set_shader_parameter("energy", 0.62 + 0.75 * e + 0.12 * pulse + flash * 0.6)
	mat_plasma.set_shader_parameter("t", t_fast * 1.2)
	mat_plasma.set_shader_parameter("col", Vector3(rim_col.r, rim_col.g, rim_col.b))
	mat_plasma.set_shader_parameter("energy", 0.7 + 0.8 * e + flash * 0.5)
	mat_plasma2.set_shader_parameter("t", -t_fast * 0.8)
	mat_plasma2.set_shader_parameter("col", Vector3(rim_col.r, rim_col.g, rim_col.b))
	mat_plasma2.set_shader_parameter("energy", 0.3 + 0.35 * e)
	mat_halo.set_shader_parameter("t", t)
	mat_halo.set_shader_parameter("col", cv)
	mat_halo.set_shader_parameter("energy", 0.08 + 0.18 * p_frac + 0.04 * pulse + flash * 0.15)
	mat_halo.set_shader_parameter("rays", 0.4 + 0.8 * e)
	core.scale = Vector3.ONE * (1.0 + 0.035 * pulse * (0.3 + e))
	plasma.rotation = Vector3(t * 0.11, t_fast * 0.3, 0)
	plasma2.rotation = Vector3(0, -t_fast * 0.2, t * 0.07)
	core_light.light_color = col
	core_light.light_energy = 2.5 + 4.0 * e + flash * 3.0

	# rings and lattice
	emitter_mat.set_shader_parameter("col", Vector3(rim_col.r, rim_col.g, rim_col.b))
	emitter_mat.set_shader_parameter("energy", 1.4 + 2.0 * e + flash * 2.0)
	ring_phase += delta * (0.6 + 5.0 * ld)
	for i in rings.size():
		rings[i].rotate(ring_axes[i], ring_speeds[i] * delta * (0.35 + 1.8 * ld))
		tracks[i].set_shader_parameter("phase", ring_phase * (1.0 + 0.3 * i))
		tracks[i].set_shader_parameter("col", Vector3(rim_col.r, rim_col.g, rim_col.b))
		tracks[i].set_shader_parameter("energy", 1.2 + 2.2 * p_frac)
	lattice.rotation = Vector3(sin(t * 0.05) * 0.4, t * (0.05 + 0.25 * ld), 0)

	_update_arcs(delta, e, col)

	var gold_node := GOLD.lerp(rim_col, 0.5)
	for i in node_pos.size():
		node_flash[i] = maxf(node_flash[i] - delta * 4.0, 0.0)
		var nc := gold_node * (0.9 + 0.6 * e) + col * node_flash[i] * 6.0
		nodes_mm.set_instance_color(i, nc)

	# floor + beam + sparks
	wave += delta * (0.05 + 0.3 * p_frac)
	mat_floor.set_shader_parameter("wave", wave)
	mat_floor.set_shader_parameter("spin", t * 0.01)
	mat_floor.set_shader_parameter("core_col", cv)
	mat_floor.set_shader_parameter("energy", 0.45 + 0.45 * p_frac)
	mat_beam.set_shader_parameter("flow", t_fast)
	mat_beam.set_shader_parameter("col", cv)
	mat_beam.set_shader_parameter("energy", 0.15 + 0.7 * p_frac + flash * 0.4)
	sparks.speed_scale = 0.5 + 1.6 * e
	spark_mat.set_shader_parameter("col", Vector3(rim_col.r, rim_col.g, rim_col.b))
	spark_mat.set_shader_parameter("energy", 2.0 + 4.0 * e)

	# camera drift: slow orbit with breathing elevation
	var yaw := t * 0.045 + 0.6
	var pitch := deg_to_rad(13.0 + 6.0 * sin(t * 0.031))
	var d := cam_dist * (1.0 + 0.03 * sin(t * 0.023))
	cam.position = Vector3(sin(yaw) * cos(pitch), sin(pitch), cos(yaw) * cos(pitch)) * d
	cam.look_at(Vector3.ZERO, Vector3.UP)
	cam.v_offset = cam_voff * (d / cam_dist)
	cam.rotate_object_local(Vector3.FORWARD, 0.03 * sin(t * 0.04))

	hud.set_values(s, cpu_p, gpu_p, cpu_l, gpu_l, cpu_t, gpu_t, p_frac, heat, t)


func _update_arcs(delta: float, e: float, col: Color) -> void:
	# spawn: a calm trickle at idle, a storm under load
	arc_timer -= delta
	var rate := 3.0 + 55.0 * ld * ld + 8.0 * p_frac
	while arc_timer <= 0.0:
		arc_timer += 1.0 / rate
		_spawn_arc(e)
	var cam_pos := cam.global_position
	arc_mesh.clear_surfaces()
	var alive := []
	for a in arcs:
		a.life -= delta
		if a.life > 0.0:
			alive.append(a)
	arcs = alive
	if arcs.is_empty():
		return
	arc_mesh.surface_begin(Mesh.PRIMITIVE_TRIANGLES)
	for a in arcs:
		if rng.randf() < 0.45:
			a.pts = _bolt(a.a, a.b, a.amp)
		var f: float = a.life / a.max_life
		var flick := 0.6 + 0.4 * rng.randf()
		var c: Color = col.lerp(Color(1, 1, 1), 0.25)
		c.a = clampf(f * 1.6, 0.0, 1.0) * flick * a.gain
		_ribbon(a.pts, a.w, c, cam_pos)
	arc_mesh.surface_end()
	arc_mat.set_shader_parameter("energy", 3.5 + 4.0 * e)


func _spawn_arc(e: float) -> void:
	var lt := lattice.global_transform
	var ni := rng.randi_range(0, node_pos.size() - 1)
	var end := lt * node_pos[ni]
	var dir := end.normalized()
	var jitter := Vector3(rng.randf_range(-1, 1), rng.randf_range(-1, 1), rng.randf_range(-1, 1)) * 0.25
	var start := (dir + jitter).normalized() * 0.6
	var big := rng.randf() < 0.15 + 0.35 * ld
	var a := {"a": start, "b": end, "amp": 0.22, "w": 0.05 + 0.03 * e, "gain": 1.0}
	if big:
		# long discharge out to a containment ring
		var ri := rng.randi_range(0, rings.size() - 1)
		var rr: float = [1.78, 2.12, 2.46][ri]
		var ang := rng.randf() * TAU
		var rp: Vector3 = rings[ri].global_transform * Vector3(cos(ang) * rr, 0, sin(ang) * rr)
		# choose the ring point on the same side as the node
		if rp.dot(end) < 0.0:
			rp = rings[ri].global_transform * Vector3(-cos(ang) * rr, 0, -sin(ang) * rr)
		a.b = rp
		a.amp = 0.35
		a.w = 0.07 + 0.04 * e
		a.gain = 1.2
	var life := rng.randf_range(0.1, 0.3) * (1.3 - 0.5 * e)
	a.life = life
	a.max_life = life
	a.pts = _bolt(a.a, a.b, a.amp)
	arcs.append(a)
	node_flash[ni] = 1.0
	if big:
		flash = minf(flash + 0.35, 1.0)
	if arcs.size() > 40:
		arcs.pop_front()


func _bolt(a: Vector3, b: Vector3, amp: float) -> PackedVector3Array:
	var pts := PackedVector3Array([a, b])
	var disp := amp * a.distance_to(b)
	for level in 4:
		var np := PackedVector3Array()
		for i in pts.size() - 1:
			var p0 := pts[i]
			var p1 := pts[i + 1]
			np.append(p0)
			var m := (p0 + p1) * 0.5
			m += Vector3(rng.randf_range(-1, 1), rng.randf_range(-1, 1), rng.randf_range(-1, 1)) * disp
			np.append(m)
		np.append(pts[pts.size() - 1])
		pts = np
		disp *= 0.5
	return pts


func _ribbon(pts: PackedVector3Array, w: float, c: Color, cam_pos: Vector3) -> void:
	var n := pts.size()
	var prev_l := Vector3.ZERO
	var prev_r := Vector3.ZERO
	for i in n:
		var p := pts[i]
		var tan := (pts[mini(i + 1, n - 1)] - pts[maxi(i - 1, 0)]).normalized()
		var side := tan.cross(cam_pos - p).normalized()
		var taper := sin(PI * (0.08 + 0.84 * float(i) / float(n - 1)))
		var hw := w * (0.45 + 0.55 * taper)
		var l := p - side * hw
		var r := p + side * hw
		if i > 0:
			var u0 := float(i - 1) / float(n - 1)
			var u1 := float(i) / float(n - 1)
			arc_mesh.surface_set_color(c)
			arc_mesh.surface_set_uv(Vector2(u0, 0)); arc_mesh.surface_add_vertex(prev_l)
			arc_mesh.surface_set_uv(Vector2(u0, 1)); arc_mesh.surface_add_vertex(prev_r)
			arc_mesh.surface_set_uv(Vector2(u1, 1)); arc_mesh.surface_add_vertex(r)
			arc_mesh.surface_set_uv(Vector2(u0, 0)); arc_mesh.surface_add_vertex(prev_l)
			arc_mesh.surface_set_uv(Vector2(u1, 1)); arc_mesh.surface_add_vertex(r)
			arc_mesh.surface_set_uv(Vector2(u1, 0)); arc_mesh.surface_add_vertex(l)
		prev_l = l
		prev_r = r


# ------------------------------------------------------------------ 2D overlay

class Hud extends Control:
	const GOLD := Color("E5B544")
	const TEXT := Color("F4F2EE")
	const HOT := Color("FF3B30")
	const DIM := Color(0.66, 0.62, 0.56)

	var sz: Vector2i
	var tall := false
	var bold: FontFile
	var semi: FontFile
	var spaced: FontVariation
	var v := {}
	var drift := Vector2.ZERO

	func setup(view_size: Vector2i, is_tall: bool) -> void:
		sz = view_size
		tall = is_tall
		size = Vector2(view_size)
		mouse_filter = Control.MOUSE_FILTER_IGNORE
		bold = load("res://fonts/BarlowSemiCondensed-Bold.ttf")
		semi = load("res://fonts/BarlowSemiCondensed-SemiBold.ttf")
		spaced = FontVariation.new()
		spaced.base_font = semi
		spaced.set_spacing(TextServer.SPACING_GLYPH, 4)

	func set_values(s: Dictionary, cpu_p: float, gpu_p: float, cpu_l: float, gpu_l: float, cpu_t: float,
			gpu_t: float, p_frac: float, heat: float, t: float) -> void:
		v = {"cpu_p": cpu_p, "gpu_p": gpu_p, "cpu_l": cpu_l, "gpu_l": gpu_l, "cpu_t": cpu_t, "gpu_t": gpu_t,
			"p_frac": p_frac, "heat": heat, "time": str(s.get("time", "")), "t": t}
		# slow sub-10px drift so nothing sits still on the OLEDs
		drift = Vector2(sin(t * 0.021) * 6.0, sin(t * 0.017 + 1.0) * 4.0)
		queue_redraw()

	func _w(font: Font, text: String, fs: int) -> float:
		return font.get_string_size(text, HORIZONTAL_ALIGNMENT_LEFT, -1, fs).x

	func _txt(font: Font, pos: Vector2, text: String, fs: int, col: Color, align := 0) -> void:
		# align: 0 left, 1 centre, 2 right (pos.x is the anchor)
		var x := pos.x
		if align == 1:
			x -= _w(font, text, fs) * 0.5
		elif align == 2:
			x -= _w(font, text, fs)
		var p := Vector2(x, pos.y) + drift
		draw_string_outline(font, p, text, HORIZONTAL_ALIGNMENT_LEFT, -1, fs, maxi(4, fs / 14), Color(0, 0, 0, 0.75))
		draw_string(font, p, text, HORIZONTAL_ALIGNMENT_LEFT, -1, fs, col)

	func _temp_col(temp: float, warm: float, hot: float) -> Color:
		if temp >= hot:
			return HOT
		if temp >= warm:
			return TEXT.lerp(HOT, (temp - warm) / (hot - warm) * 0.7)
		return TEXT

	## Big number with a smaller unit after it; anchor is the baseline, align as in _txt.
	func _num(pos: Vector2, num: String, unit: String, fs: int, ufs: int, col: Color, ucol: Color, align := 0) -> void:
		var gap := fs * 0.04
		var wn := _w(bold, num, fs)
		var wu := _w(semi, unit, ufs)
		var total := wn + gap + wu
		var x := pos.x
		if align == 1:
			x -= total * 0.5
		elif align == 2:
			x -= total
		_txt(bold, Vector2(x, pos.y), num, fs, col)
		_txt(semi, Vector2(x + wn + gap, pos.y), unit, ufs, ucol)

	func _bar(pos: Vector2, w: float, h: float, frac: float, col: Color) -> void:
		var p := pos + drift
		draw_rect(Rect2(p, Vector2(w, h)), Color(1, 1, 1, 0.10))
		draw_rect(Rect2(p, Vector2(w * clampf(frac, 0.0, 1.0), h)), col)
		for i in 9:
			var x := p.x + w * (i + 1) / 10.0
			draw_line(Vector2(x, p.y - 4), Vector2(x, p.y), Color(1, 1, 1, 0.25), 1.0)

	func _draw() -> void:
		if v.is_empty():
			return
		var power := int(round(float(v.cpu_p) + float(v.gpu_p)))
		var cpu_t := float(v.cpu_t)
		var gpu_t := float(v.gpu_t)
		var pcol := GOLD.lerp(TEXT, 0.0)
		var bar_col := GOLD.lerp(HOT, float(v.heat))
		if tall:
			_draw_tall(power, cpu_t, gpu_t, bar_col)
		else:
			_draw_wide(power, cpu_t, gpu_t, bar_col)

	func _draw_wide(power: int, cpu_t: float, gpu_t: float, bar_col: Color) -> void:
		var L := 46.0
		_txt(spaced, Vector2(L, 92), "SYSTEM POWER", 26, GOLD)
		_num(Vector2(L - 4, 236), str(power), "W", 150, 64, TEXT, GOLD)
		_bar(Vector2(L, 268), 300, 8, float(v.p_frac), bar_col)
		_txt(semi, Vector2(L, 326), "CPU  %d W" % int(round(float(v.cpu_p))), 34, DIM)
		_txt(semi, Vector2(L, 368), "GPU  %d W" % int(round(float(v.gpu_p))), 34, DIM)
		_txt(bold, Vector2(L, 490), str(v.time), 64, TEXT.darkened(0.15))

		var R := float(sz.x) - 46.0
		_txt(spaced, Vector2(R, 92), "CPU  %d%%" % int(round(float(v.cpu_l) * 100.0)), 26, GOLD, 2)
		_num(Vector2(R, 210), "%d" % int(round(cpu_t)), "°C", 120, 52, _temp_col(cpu_t, 75, 90), GOLD, 2)
		_txt(spaced, Vector2(R, 318), "GPU  %d%%" % int(round(float(v.gpu_l) * 100.0)), 26, GOLD, 2)
		_num(Vector2(R, 436), "%d" % int(round(gpu_t)), "°C", 120, 52, _temp_col(gpu_t, 70, 84), GOLD, 2)

	func _draw_tall(power: int, cpu_t: float, gpu_t: float, bar_col: Color) -> void:
		# top screen (0..540): the reactor, the time in the corner
		_txt(bold, Vector2(46, 92), str(v.time), 64, TEXT.darkened(0.15))
		_txt(spaced, Vector2(float(sz.x) - 46, 70), "EDITION 20", 22, GOLD.darkened(0.2), 2)
		_txt(spaced, Vector2(float(sz.x) - 46, 100), "REACTOR", 22, DIM, 2)
		# bottom screen (540..1080): the numbers
		var cx := float(sz.x) * 0.5
		_txt(spaced, Vector2(cx, 636), "SYSTEM POWER", 28, GOLD, 1)
		_num(Vector2(cx, 806), str(power), "W", 190, 80, TEXT, GOLD, 1)
		_bar(Vector2(cx - 240, 842), 480, 9, float(v.p_frac), bar_col)
		var lx := 150.0
		var rx := float(sz.x) - 150.0
		_txt(spaced, Vector2(lx, 912), "CPU  %d%%" % int(round(float(v.cpu_l) * 100.0)), 26, GOLD, 1)
		_num(Vector2(lx, 1030), "%d" % int(round(cpu_t)), "°C", 120, 52, _temp_col(cpu_t, 75, 90), GOLD, 1)
		_txt(spaced, Vector2(rx, 912), "GPU  %d%%" % int(round(float(v.gpu_l) * 100.0)), 26, GOLD, 1)
		_num(Vector2(rx, 1030), "%d" % int(round(gpu_t)), "°C", 120, 52, _temp_col(gpu_t, 70, 84), GOLD, 1)
		_txt(semi, Vector2(cx, 1010), "%d W  ·  %d W" % [int(round(float(v.cpu_p))), int(round(float(v.gpu_p)))], 34, DIM, 1)
