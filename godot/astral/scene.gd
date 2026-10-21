extends Node3D
## "Astral": a slowly orbiting, studio-lit procedural model of the black-and-gold triple-fan card itself.
## Its three fans spin from the real gpuFanRpm[] (scaled down so the blades never strobe at ~24 fps; all zero =
## zero-fan mode, fans stopped), and the fin stack glows and the air above it shimmers as gpuTemp and gpuPower
## rise. A Barlow overlay on the left shows GPU temperature, load, power, fan RPM and the time.
## main.gd hosts it: build(size) once, update(delta, s) every frame.

const GOLD := Color("E5B544")
const TEXT := Color("F4F2EE")
const COOL := Color("3FC1FF")
const HOT := Color("FF3B30")
const DIM := Color(0.62, 0.60, 0.56)

const FAN_X := [-1.04, 0.0, 1.04]
const HOLE_R := 0.47
const HL := 1.8          # card half length / half height
const HH := 0.75
const SHROUD_Z0 := 0.14  # shroud back and front planes (fans face +z)
const ZF := 0.42
const HERO_YAW := -0.5   # 3/4 view of the fan side; the far end turns toward the camera, the bracket away
const YAW_SWING := 0.21
const BLADES := 11
const MAX_VIS_RPS := 0.55   # rev/s at full speed: 11 blades -> ~8 deg/frame at 24 fps, well clear of strobing

var size: Vector2i
var t := 0.0
var card: Node3D
var rotors: Array[Node3D] = []
var blur_mats: Array[ShaderMaterial] = []
var fan_speed := [0.0, 0.0, 0.0]   # smoothed visual rev/s
var fan_angle := [0.0, 0.0, 0.0]
var shroud_mat: ShaderMaterial
var endcap_mat: ShaderMaterial
var dust_mat: ParticleProcessMaterial
var fin_mat: ShaderMaterial
var haze_mat: ShaderMaterial
var pool_mat: ShaderMaterial
var haze: MeshInstance3D
var heat := -1.0   # < 0 until the first reading (then it snaps instead of easing in)
var flow := 0.0
var fan_light: OmniLight3D

# overlay
var ui_root: Control
var font_bold: FontFile
var font_semi: FontFile
var temp_val: Label
var temp_unit: Label
var temp_bar: ColorRect
var temp_fill: ColorRect
var stat_vals: Array[Label] = []
var stat_units: Array[Label] = []
var stat_caps: Array[Label] = []
var sub_line: Label
var time_label: Label
var shown_temp := 0.0

# development aids (environment variables, unused in normal runs):
#   ASTRAL_T0=seconds   start the orbit at a later time      ASTRAL_DEMO=hot|zerofan|idle   override readings
#   ASTRAL_PROFILE=1    print the measured render time of the SubViewport every 48 frames
var dbg_demo := OS.get_environment("ASTRAL_DEMO")
var dbg_profile := OS.get_environment("ASTRAL_PROFILE") != ""
var prof_n := 0
var prof_gpu := 0.0
var prof_cpu := 0.0


func build(view_size: Vector2i) -> void:
	size = view_size
	t = float(OS.get_environment("ASTRAL_T0")) if OS.get_environment("ASTRAL_T0") != "" else 0.0
	if dbg_profile:
		RenderingServer.viewport_set_measure_render_time(get_viewport().get_viewport_rid(), true)
	font_bold = load("res://fonts/BarlowSemiCondensed-Bold.ttf")
	font_semi = load("res://fonts/BarlowSemiCondensed-SemiBold.ttf")
	_build_world()
	_build_card()
	_build_ui()


# ------------------------------------------------------------------------------------------------ world

func _build_world() -> void:
	var cam_pos := Vector3(-1.2, 1.35, 5.3)
	var look := Vector3(-1.2, 0.02, 0.0)

	var env := Environment.new()
	var sky := Sky.new()
	var sky_mat := ShaderMaterial.new()
	sky_mat.shader = load("res://shaders/sky.gdshader")
	sky_mat.set_shader_parameter("card_dir", (Vector3(0, 0.1, 0) - cam_pos).normalized())
	sky.sky_material = sky_mat
	sky.radiance_size = Sky.RADIANCE_SIZE_128
	sky.process_mode = Sky.PROCESS_MODE_QUALITY
	env.sky = sky
	env.background_mode = Environment.BG_SKY
	env.ambient_light_source = Environment.AMBIENT_SOURCE_SKY
	env.ambient_light_energy = 0.6
	env.reflected_light_source = Environment.REFLECTION_SOURCE_SKY
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_exposure = 1.0
	env.tonemap_white = 6.0
	env.glow_enabled = true
	env.glow_intensity = 0.7
	env.glow_strength = 1.0
	env.glow_bloom = 0.02
	env.glow_hdr_threshold = 1.1
	env.glow_blend_mode = Environment.GLOW_BLEND_MODE_SCREEN
	env.set_glow_level(0, 0.0)
	env.set_glow_level(1, 0.0)
	env.set_glow_level(2, 1.0)
	env.set_glow_level(3, 0.6)
	env.set_glow_level(4, 0.4)
	var we := WorldEnvironment.new()
	we.environment = env
	add_child(we)

	var cam := Camera3D.new()
	cam.fov = 36.0
	add_child(cam)
	cam.look_at_from_position(cam_pos, look, Vector3.UP)

	var key := DirectionalLight3D.new()
	key.light_color = Color(1.0, 0.94, 0.86)
	key.light_energy = 1.5
	key.shadow_enabled = true
	key.directional_shadow_mode = DirectionalLight3D.SHADOW_ORTHOGONAL
	key.directional_shadow_max_distance = 9.0
	key.shadow_blur = 1.5
	add_child(key)
	key.rotation_degrees = Vector3(-38, -28, 0)

	var rim := OmniLight3D.new()
	rim.light_color = Color(0.35, 0.7, 1.0)
	rim.light_energy = 0.8
	rim.omni_range = 7.0
	rim.position = Vector3(3.2, 0.3, -2.6)
	add_child(rim)

	# back light: a warm rim along the top edge and silhouette so the card separates from the stage
	var back := DirectionalLight3D.new()
	back.light_color = Color(1.0, 0.86, 0.62)
	back.light_energy = 1.4
	back.shadow_enabled = false
	add_child(back)
	back.rotation_degrees = Vector3(-52, 165, 0)
	# cool kicker from low right-behind for the bottom/right silhouette
	var kick := DirectionalLight3D.new()
	kick.light_color = Color(0.45, 0.72, 1.0)
	kick.light_energy = 0.4
	kick.shadow_enabled = false
	add_child(kick)
	kick.rotation_degrees = Vector3(12, 135, 0)

	var fill := OmniLight3D.new()
	fill.light_color = Color(1.0, 0.78, 0.45)
	fill.light_energy = 0.7
	fill.omni_range = 6.0
	fill.position = Vector3(0.8, -1.9, 2.6)
	add_child(fill)

	# soft gold pool of light under the card
	var pool := MeshInstance3D.new()
	var pm := PlaneMesh.new()
	pm.size = Vector2(6.5, 3.0)
	pool.mesh = pm
	pool_mat = ShaderMaterial.new()
	pool_mat.shader = load("res://shaders/glow_disc.gdshader")
	pool_mat.set_shader_parameter("mode", 0)
	pool_mat.set_shader_parameter("strength", 0.10)
	pool.material_override = pool_mat
	pool.position = Vector3(0, -1.05, 0)
	pool.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(pool)

	# fine gold dust drifting up through the light (rises faster with heat)
	var dust := GPUParticles3D.new()
	dust.amount = 90
	dust.lifetime = 14.0
	dust.preprocess = 14.0
	dust.visibility_aabb = AABB(Vector3(-4, -2, -2), Vector3(8, 5, 4))
	dust_mat = ParticleProcessMaterial.new()
	dust_mat.emission_shape = ParticleProcessMaterial.EMISSION_SHAPE_BOX
	dust_mat.emission_box_extents = Vector3(3.2, 1.4, 1.4)
	dust_mat.direction = Vector3(0, 1, 0)
	dust_mat.spread = 25.0
	dust_mat.gravity = Vector3.ZERO
	dust_mat.initial_velocity_min = 0.03
	dust_mat.initial_velocity_max = 0.08
	dust_mat.turbulence_enabled = false
	dust_mat.scale_min = 0.5
	dust_mat.scale_max = 1.4
	var fade := Gradient.new()
	fade.set_color(0, Color(1, 1, 1, 0))
	fade.set_color(1, Color(1, 1, 1, 0))
	fade.add_point(0.2, Color(1, 1, 1, 1))
	fade.add_point(0.8, Color(1, 1, 1, 1))
	var ft := GradientTexture1D.new()
	ft.gradient = fade
	dust_mat.color_ramp = ft
	dust.process_material = dust_mat
	var dq := QuadMesh.new()
	dq.size = Vector2(0.022, 0.022)
	var dm := StandardMaterial3D.new()
	dm.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	dm.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	dm.blend_mode = BaseMaterial3D.BLEND_MODE_ADD
	dm.billboard_mode = BaseMaterial3D.BILLBOARD_PARTICLES
	dm.vertex_color_use_as_albedo = true
	dm.albedo_color = Color(1.0, 0.78, 0.4, 0.55)
	var dot_grad := Gradient.new()
	dot_grad.set_color(0, Color(1, 1, 1, 1))
	dot_grad.set_color(1, Color(1, 1, 1, 0))
	var dot_tex := GradientTexture2D.new()
	dot_tex.gradient = dot_grad
	dot_tex.fill = GradientTexture2D.FILL_RADIAL
	dot_tex.fill_from = Vector2(0.5, 0.5)
	dot_tex.fill_to = Vector2(0.5, 0.0)
	dot_tex.width = 32
	dot_tex.height = 32
	dm.albedo_texture = dot_tex
	dq.material = dm
	dust.draw_pass_1 = dq
	dust.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	dust.position = Vector3(0, 0.2, 0)
	add_child(dust)

	# heat shimmer: a camera-facing quad over the card's top edge
	haze = MeshInstance3D.new()
	var qm := QuadMesh.new()
	qm.size = Vector2(1.0, 1.7)
	haze.mesh = qm
	haze_mat = ShaderMaterial.new()
	haze_mat.shader = load("res://shaders/haze.gdshader")
	haze.material_override = haze_mat
	haze.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(haze)
	haze.position = Vector3(0, 1.2, 0.0)
	haze.look_at(cam_pos, Vector3.UP, true)


# ------------------------------------------------------------------------------------------------ card

func _metal(c: Color, metal: float, rough: float) -> StandardMaterial3D:
	var m := StandardMaterial3D.new()
	m.albedo_color = c
	m.metallic = metal
	m.roughness = rough
	return m


func _box(parent: Node3D, sz: Vector3, pos: Vector3, mat: Material) -> MeshInstance3D:
	var mi := MeshInstance3D.new()
	var bm := BoxMesh.new()
	bm.size = sz
	mi.mesh = bm
	mi.material_override = mat
	mi.position = pos
	parent.add_child(mi)
	return mi


func _mesh(parent: Node3D, m: Mesh, mat: Material) -> MeshInstance3D:
	var mi := MeshInstance3D.new()
	mi.mesh = m
	mi.material_override = mat
	parent.add_child(mi)
	return mi


## Extrudes a simple polygon (card-space XY) from z0 to z1 with a 45-degree chamfer of width `bevel` around the
## front face. Flat-shaded, so every face and chamfer reads as a crisp facet.
func _prism(poly: PackedVector2Array, z0: float, z1: float, bevel: float) -> ArrayMesh:
	var n := poly.size()
	var inset := PackedVector2Array()
	for i in n:
		var p := poly[i]
		var e1 := (p - poly[(i - 1 + n) % n]).normalized()
		var e2 := (poly[(i + 1) % n] - p).normalized()
		var n1 := Vector2(-e1.y, e1.x)
		var m := (n1 + Vector2(-e2.y, e2.x)).normalized()
		var off := m * bevel / maxf(m.dot(n1), 0.3)
		if not Geometry2D.is_point_in_polygon(p + off * 0.05, poly):
			off = -off
		inset.append(p + off)
	var ccw := _area(poly) > 0.0
	var zb := z1 - bevel
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	st.set_smooth_group(-1)
	var tri := Geometry2D.triangulate_polygon(inset)
	for k in range(0, tri.size(), 3):
		_tri(st, _v(inset[tri[k]], z1), _v(inset[tri[k + 1]], z1), _v(inset[tri[k + 2]], z1), not ccw)
	tri = Geometry2D.triangulate_polygon(poly)
	for k in range(0, tri.size(), 3):
		_tri(st, _v(poly[tri[k]], z0), _v(poly[tri[k + 1]], z0), _v(poly[tri[k + 2]], z0), ccw)
	for i in n:
		var j := (i + 1) % n
		_tri(st, _v(poly[i], z0), _v(poly[j], z0), _v(poly[j], zb), ccw)
		_tri(st, _v(poly[i], z0), _v(poly[j], zb), _v(poly[i], zb), ccw)
		_tri(st, _v(poly[i], zb), _v(poly[j], zb), _v(inset[j], z1), ccw)
		_tri(st, _v(poly[i], zb), _v(inset[j], z1), _v(inset[i], z1), ccw)
	st.generate_normals()
	return st.commit()


func _v(p: Vector2, z: float) -> Vector3:
	return Vector3(p.x, p.y, z)


func _area(poly: PackedVector2Array) -> float:
	var a := 0.0
	for i in poly.size():
		var p := poly[i]
		var q := poly[(i + 1) % poly.size()]
		a += p.x * q.y - q.x * p.y
	return a * 0.5


func _tri(st: SurfaceTool, a: Vector3, b: Vector3, c: Vector3, flip: bool) -> void:
	if flip:
		st.add_vertex(a); st.add_vertex(c); st.add_vertex(b)
	else:
		st.add_vertex(a); st.add_vertex(b); st.add_vertex(c)


func _build_card() -> void:
	card = Node3D.new()
	add_child(card)

	var gold_mat := _metal(Color(1.0, 0.76, 0.33), 1.0, 0.22)
	var dark_mat := _metal(Color(0.03, 0.03, 0.032), 0.6, 0.35)

	# shroud: a bevelled prism with chamfered corners (the chamfers render as gold edges), fan holes cut in the shader
	shroud_mat = ShaderMaterial.new()
	shroud_mat.shader = load("res://shaders/shroud.gdshader")
	shroud_mat.set_shader_parameter("mode", 0)
	shroud_mat.set_shader_parameter("half_size", Vector2(HL, HH))
	shroud_mat.set_shader_parameter("bar_z", 0.5 * (SHROUD_Z0 + ZF))
	var outline := PackedVector2Array([Vector2(-HL, HH), Vector2(HL - 0.13, HH), Vector2(HL, HH - 0.13),
		Vector2(HL, -HH + 0.13), Vector2(HL - 0.13, -HH), Vector2(-HL, -HH)])
	_mesh(card, _prism(outline, SHROUD_Z0, ZF, 0.045), shroud_mat)
	# angular raised facets: wedges in the cusps between the fans and tall plates at both ends
	for cx in [-0.52, 0.52]:
		for sy in [1.0, -1.0]:
			var tri := PackedVector2Array([Vector2(cx - 0.24, sy * 0.72), Vector2(cx + 0.24, sy * 0.72), Vector2(cx, sy * 0.40)])
			_mesh(card, _prism(tri, ZF - 0.01, ZF + 0.035, 0.016), shroud_mat)
	for sx in [-1.0, 1.0]:
		var plate := PackedVector2Array([Vector2(sx * 1.61, 0.70), Vector2(sx * 1.75, 0.57), Vector2(sx * 1.75, -0.57),
			Vector2(sx * 1.61, -0.70), Vector2(sx * 1.59, 0.0)])
		_mesh(card, _prism(plate, ZF - 0.01, ZF + 0.03, 0.014), shroud_mat)

	# backplate with flow-through cutout
	var bp_mat := ShaderMaterial.new()
	bp_mat.shader = load("res://shaders/shroud.gdshader")
	bp_mat.set_shader_parameter("mode", 1)
	bp_mat.set_shader_parameter("half_size", Vector2(HL, HH))
	bp_mat.set_shader_parameter("bar_glow", 0.0)
	_box(card, Vector3(2.0 * HL, 2.0 * HH, 0.025), Vector3(0, 0, -0.36), bp_mat)

	# PCB (shorter than the cooler: flow-through end)
	_box(card, Vector3(2.45, 1.4, 0.03), Vector3(-0.58, -0.02, -0.33), _metal(Color(0.02, 0.025, 0.022), 0.2, 0.6))
	# PCIe fingers
	_box(card, Vector3(1.05, 0.07, 0.026), Vector3(-0.6, -0.765, -0.33), gold_mat)
	# power connector on the top edge
	_box(card, Vector3(0.24, 0.07, 0.11), Vector3(0.45, 0.785, -0.2), _metal(Color(0.015, 0.015, 0.015), 0.0, 0.5))
	# I/O bracket: small, dark and low-contrast (it faces away at every allowed camera angle)
	_box(card, Vector3(0.02, 1.12, 0.8), Vector3(-HL - 0.03, -0.2, 0.02), _metal(Color(0.05, 0.05, 0.055), 0.8, 0.6))
	# end cap at the far end: gold frame, exhaust slits glowing with heat
	endcap_mat = ShaderMaterial.new()
	endcap_mat.shader = load("res://shaders/shroud.gdshader")
	endcap_mat.set_shader_parameter("mode", 2)
	endcap_mat.set_shader_parameter("half_size", Vector2(0.25, 0.62))
	_box(card, Vector3(0.02, 1.24, 0.5), Vector3(HL - 0.01, 0, -0.11), endcap_mat)

	# fin stack
	fin_mat = ShaderMaterial.new()
	fin_mat.shader = load("res://shaders/fins.gdshader")
	var fins := MeshInstance3D.new()
	fins.mesh = _fin_mesh()
	fins.material_override = fin_mat
	card.add_child(fins)

	# heat pipes running through the fins (visible between the fins at the edges)
	var pipe_mat := _metal(Color(0.85, 0.55, 0.38), 1.0, 0.28)
	for i in 4:
		var p := MeshInstance3D.new()
		var cm := CylinderMesh.new()
		cm.top_radius = 0.035
		cm.bottom_radius = 0.035
		cm.height = 3.5
		cm.radial_segments = 12
		p.mesh = cm
		p.material_override = pipe_mat
		p.rotation_degrees = Vector3(0, 0, 90)
		p.position = Vector3(0.0, -0.45 + i * 0.3, -0.12 + (i % 2) * 0.12)
		card.add_child(p)

	# fans
	var blade_mesh := _blade_mesh()
	var blade_mat := _metal(Color(0.018, 0.018, 0.02), 0.0, 0.42)
	blade_mat.metallic_specular = 0.35
	blade_mat.cull_mode = BaseMaterial3D.CULL_DISABLED
	var collar_mat := _metal(Color(0.035, 0.034, 0.036), 0.85, 0.3)
	collar_mat.anisotropy_enabled = true
	collar_mat.anisotropy = 0.5
	var duct_mat := _metal(Color(0.018, 0.018, 0.02), 0.2, 0.7)
	duct_mat.cull_mode = BaseMaterial3D.CULL_DISABLED
	for i in 3:
		var fx: float = FAN_X[i]
		var duct := MeshInstance3D.new()
		var dm := CylinderMesh.new()
		dm.top_radius = HOLE_R
		dm.bottom_radius = HOLE_R
		dm.height = ZF - SHROUD_Z0
		dm.cap_top = false
		dm.cap_bottom = false
		dm.radial_segments = 48
		duct.mesh = dm
		duct.material_override = duct_mat
		duct.rotation_degrees = Vector3(90, 0, 0)
		duct.position = Vector3(fx, 0, 0.5 * (SHROUD_Z0 + ZF))
		card.add_child(duct)

		# raised fan surround: a black brushed collar standing proud of the shroud, gold lip and outer gold ring
		var collar := MeshInstance3D.new()
		var cm2 := TorusMesh.new()
		cm2.inner_radius = HOLE_R - 0.005
		cm2.outer_radius = HOLE_R + 0.1
		cm2.rings = 64
		cm2.ring_segments = 10
		collar.mesh = cm2
		collar.material_override = collar_mat
		collar.rotation_degrees = Vector3(90, 0, 0)
		collar.scale = Vector3(1, 0.32, 1)
		collar.position = Vector3(fx, 0, ZF + 0.004)
		card.add_child(collar)
		var lip := MeshInstance3D.new()
		var tm := TorusMesh.new()
		tm.inner_radius = HOLE_R - 0.012
		tm.outer_radius = HOLE_R + 0.016
		tm.rings = 64
		tm.ring_segments = 8
		lip.mesh = tm
		lip.material_override = gold_mat
		lip.rotation_degrees = Vector3(90, 0, 0)
		lip.position = Vector3(fx, 0, ZF + 0.03)
		card.add_child(lip)
		var outer := MeshInstance3D.new()
		var om := TorusMesh.new()
		om.inner_radius = HOLE_R + 0.093
		om.outer_radius = HOLE_R + 0.108
		om.rings = 64
		om.ring_segments = 6
		outer.mesh = om
		outer.material_override = gold_mat
		outer.rotation_degrees = Vector3(90, 0, 0)
		outer.position = Vector3(fx, 0, ZF + 0.006)
		card.add_child(outer)

		var rotor := Node3D.new()
		rotor.position = Vector3(fx, 0, ZF - 0.1)
		if i == 1:
			rotor.scale = Vector3(-1, 1, 1)   # middle fan is mirrored and counter-rotates
		card.add_child(rotor)
		rotors.append(rotor)

		var blades := MeshInstance3D.new()
		blades.mesh = blade_mesh
		blades.material_override = blade_mat
		rotor.add_child(blades)

		var ring := MeshInstance3D.new()
		var rm := TorusMesh.new()
		rm.inner_radius = 0.418
		rm.outer_radius = 0.438
		rm.rings = 40
		rm.ring_segments = 6
		ring.mesh = rm
		ring.material_override = blade_mat
		ring.rotation_degrees = Vector3(90, 0, 0)
		ring.position = Vector3(0, 0, 0.0)
		rotor.add_child(ring)

		var hub := MeshInstance3D.new()
		var hm := CylinderMesh.new()
		hm.top_radius = 0.13
		hm.bottom_radius = 0.14
		hm.height = 0.08
		hm.radial_segments = 32
		hub.mesh = hm
		hub.material_override = dark_mat
		hub.rotation_degrees = Vector3(90, 0, 0)
		hub.position = Vector3(0, 0, 0.0)
		rotor.add_child(hub)

		var cap := MeshInstance3D.new()
		var ctm := TorusMesh.new()
		ctm.inner_radius = 0.085
		ctm.outer_radius = 0.105
		ctm.rings = 32
		ctm.ring_segments = 6
		cap.mesh = ctm
		cap.material_override = gold_mat
		cap.rotation_degrees = Vector3(90, 0, 0)
		cap.position = Vector3(0, 0, 0.042)
		rotor.add_child(cap)

		var dot := MeshInstance3D.new()
		var sm := SphereMesh.new()
		sm.radius = 0.03
		sm.height = 0.02
		sm.radial_segments = 16
		sm.rings = 6
		dot.mesh = sm
		dot.material_override = gold_mat
		dot.position = Vector3(0, 0, 0.042)
		rotor.add_child(dot)

		# motion blur disc, in front of the blades
		var blur := MeshInstance3D.new()
		var bq := QuadMesh.new()
		bq.size = Vector2(0.88, 0.88)
		blur.mesh = bq
		var bm := ShaderMaterial.new()
		bm.shader = load("res://shaders/glow_disc.gdshader")
		bm.set_shader_parameter("mode", 1)
		bm.set_shader_parameter("tint", Color(0.55, 0.42, 0.22))
		bm.set_shader_parameter("strength", 0.0)
		blur.material_override = bm
		blur.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
		blur.position = Vector3(fx, 0, ZF - 0.045)
		card.add_child(blur)
		blur_mats.append(bm)

	# warm light inside the cooler that brightens with heat (lights the blades from behind)
	fan_light = OmniLight3D.new()
	fan_light.light_color = Color(1.0, 0.36, 0.08)
	fan_light.light_energy = 0.0
	fan_light.omni_range = 2.2
	fan_light.position = Vector3(-0.15, 0.0, 0.05)
	fan_light.shadow_enabled = false
	card.add_child(fan_light)

	# plain model name, gold, on the shroud between the fans and big on the backplate
	var lab := Label3D.new()
	lab.text = "RTX 5090"
	lab.font = font_bold
	lab.font_size = 64
	lab.pixel_size = 0.0008
	lab.modulate = Color(1.0, 0.8, 0.4)
	lab.outline_size = 0
	lab.shaded = true
	lab.position = Vector3(0.52, -0.655, ZF + 0.037)
	card.add_child(lab)

	var back := Label3D.new()
	back.text = "RTX 5090"
	back.font = font_bold
	back.font_size = 128
	back.pixel_size = 0.0018
	back.modulate = Color(1.0, 0.8, 0.4)
	back.outline_size = 0
	back.shaded = true
	back.rotation_degrees = Vector3(0, 180, 0)
	back.position = Vector3(-0.35, 0.36, -0.375)
	card.add_child(back)


func _fin_mesh() -> ArrayMesh:
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	var y0 := -0.7
	var y1 := 0.7
	var z0 := -0.345
	var z1 := 0.14
	var n := 118
	var x0 := -1.74
	var x1 := 1.74
	var w := 0.006
	for i in n:
		var x := lerpf(x0, x1, float(i) / float(n - 1))
		# two big faces
		_quad(st, Vector3(x - w, y0, z0), Vector3(x - w, y0, z1), Vector3(x - w, y1, z1), Vector3(x - w, y1, z0), Vector3(-1, 0, 0))
		_quad(st, Vector3(x + w, y0, z1), Vector3(x + w, y0, z0), Vector3(x + w, y1, z0), Vector3(x + w, y1, z1), Vector3(1, 0, 0))
		# front edge (towards the fans), back edge, top and bottom edges
		_quad(st, Vector3(x + w, y0, z0), Vector3(x - w, y0, z0), Vector3(x - w, y1, z0), Vector3(x + w, y1, z0), Vector3(0, 0, -1))
		_quad(st, Vector3(x - w, y0, z1), Vector3(x + w, y0, z1), Vector3(x + w, y1, z1), Vector3(x - w, y1, z1), Vector3(0, 0, 1))
		_quad(st, Vector3(x - w, y1, z1), Vector3(x + w, y1, z1), Vector3(x + w, y1, z0), Vector3(x - w, y1, z0), Vector3(0, 1, 0))
		_quad(st, Vector3(x - w, y0, z0), Vector3(x + w, y0, z0), Vector3(x + w, y0, z1), Vector3(x - w, y0, z1), Vector3(0, -1, 0))
	return st.commit()


func _quad(st: SurfaceTool, a: Vector3, b: Vector3, c: Vector3, d: Vector3, nrm: Vector3) -> void:
	for v in [a, b, c, a, c, d]:
		st.set_normal(nrm)
		st.add_vertex(v)


func _blade_pt(a0: float, u: float, v: float) -> Vector3:
	var r := lerpf(0.13, 0.425, v)
	var span := lerpf(0.44, 0.6, v)
	var th := a0 + (u - 0.5) * span + 0.42 * v * v
	var z := (u - 0.5) * 0.085 * (1.0 - 0.35 * v) + 0.012 * sin(u * PI)
	return Vector3(r * cos(th), r * sin(th), z)


func _blade_mesh() -> ArrayMesh:
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	var nu := 6
	var nv := 7
	for b in BLADES:
		var a0 := TAU * b / BLADES
		for iu in nu:
			for iv in nv:
				var u0 := float(iu) / nu
				var u1 := float(iu + 1) / nu
				var v0 := float(iv) / nv
				var v1 := float(iv + 1) / nv
				var p00 := _blade_pt(a0, u0, v0)
				var p10 := _blade_pt(a0, u1, v0)
				var p11 := _blade_pt(a0, u1, v1)
				var p01 := _blade_pt(a0, u0, v1)
				for p in [p00, p11, p10, p00, p01, p11]:
					st.add_vertex(p)
	st.index()
	st.generate_normals()
	return st.commit()


# ------------------------------------------------------------------------------------------------ overlay

func _label(parent: Control, font: Font, px: int, col: Color, spacing := 0) -> Label:
	var l := Label.new()
	var f: Font = font
	if spacing != 0:
		var fv := FontVariation.new()
		fv.base_font = font
		fv.spacing_glyph = spacing
		f = fv
	l.add_theme_font_override("font", f)
	l.add_theme_font_size_override("font_size", px)
	l.add_theme_color_override("font_color", col)
	parent.add_child(l)
	return l


func _build_ui() -> void:
	var ui := CanvasLayer.new()
	add_child(ui)
	ui_root = Control.new()
	ui_root.size = Vector2(size)
	ui.add_child(ui_root)

	# soft dark scrim behind the text column so the card's glow never fights the numbers
	var scrim := TextureRect.new()
	var grad := Gradient.new()
	grad.set_color(0, Color(0, 0, 0, 0.55))
	grad.set_color(1, Color(0, 0, 0, 0.0))
	var gt := GradientTexture2D.new()
	gt.gradient = grad
	gt.fill_from = Vector2(0, 0)
	gt.fill_to = Vector2(1, 0)
	gt.width = 256
	gt.height = 4
	scrim.texture = gt
	scrim.stretch_mode = TextureRect.STRETCH_SCALE
	scrim.position = Vector2(0, 0)
	scrim.size = Vector2(560, size.y)
	ui_root.add_child(scrim)

	var head := _label(ui_root, font_bold, 26, GOLD, 4)
	head.text = "RTX 5090"
	head.position = Vector2(54, 34)
	var rule := ColorRect.new()
	rule.color = Color(GOLD, 0.55)
	rule.position = Vector2(196, 52)
	rule.size = Vector2(224, 2)
	ui_root.add_child(rule)

	temp_val = _label(ui_root, font_bold, 190, TEXT)
	temp_val.position = Vector2(46, 44)
	temp_unit = _label(ui_root, font_semi, 64, GOLD)

	temp_bar = ColorRect.new()
	temp_bar.color = Color(1, 1, 1, 0.12)
	temp_bar.position = Vector2(56, 286)
	temp_bar.size = Vector2(364, 4)
	ui_root.add_child(temp_bar)
	temp_fill = ColorRect.new()
	temp_fill.position = temp_bar.position
	temp_fill.size = Vector2(0, 4)
	ui_root.add_child(temp_fill)

	var cols := [56, 182, 318]
	var caps := ["LOAD", "POWER", "FAN"]
	for i in 3:
		var c := _label(ui_root, font_bold, 22, GOLD, 3)
		c.text = caps[i]
		c.position = Vector2(cols[i], 316)
		stat_caps.append(c)
		var v := _label(ui_root, font_bold, 60, TEXT)
		v.position = Vector2(cols[i] - 3, 336)
		stat_vals.append(v)
		var u := _label(ui_root, font_semi, 24, DIM)
		stat_units.append(u)

	sub_line = _label(ui_root, font_semi, 24, DIM)
	sub_line.position = Vector2(56, 432)

	time_label = _label(ui_root, font_semi, 36, TEXT)
	time_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
	time_label.size = Vector2(200, 50)
	time_label.position = Vector2(size.x - 54 - 200, 26)


func _text_w(font: Font, txt: String, px: int) -> float:
	return font.get_string_size(txt, HORIZONTAL_ALIGNMENT_LEFT, -1, px).x


# ------------------------------------------------------------------------------------------------ frame

func _num(v) -> float:
	return float(v) if v != null else 0.0


func update(delta: float, s: Dictionary) -> void:
	t += delta
	if dbg_demo != "":
		s = s.duplicate()
		match dbg_demo:
			"hot":
				s["gpuTemp"] = 84.0; s["gpuPower"] = 575.0; s["gpuLoad"] = 99.0; s["gpuFanRpm"] = [2950.0, 2980.0, 2940.0]
			"zerofan":
				s["gpuTemp"] = 38.0; s["gpuPower"] = 32.0; s["gpuLoad"] = 2.0; s["gpuFanRpm"] = [0.0, 0.0, 0.0]
			"idle":
				s["gpuTemp"] = 41.0; s["gpuPower"] = 60.0; s["gpuLoad"] = 6.0; s["gpuFanRpm"] = [1100.0, 1100.0, 1100.0]
	if dbg_profile:
		var rid := get_viewport().get_viewport_rid()
		prof_gpu += RenderingServer.viewport_get_measured_render_time_gpu(rid)
		prof_cpu += RenderingServer.viewport_get_measured_render_time_cpu(rid)
		prof_n += 1
		if prof_n == 48:
			print("[astral] render ms/frame: gpu %.2f  cpu %.2f" % [prof_gpu / prof_n, prof_cpu / prof_n])
			prof_n = 0; prof_gpu = 0.0; prof_cpu = 0.0
	var gpu_temp := _num(s.get("gpuTemp", 0.0))
	var gpu_load := _num(s.get("gpuLoad", 0.0))
	var gpu_power := _num(s.get("gpuPower", 0.0))

	# --- fans: per-fan RPM (any count), smoothed so zero-fan mode visibly spins down
	var rpms: Array = s.get("gpuFanRpm", []) if typeof(s.get("gpuFanRpm", [])) == TYPE_ARRAY else []
	var have_rpm := rpms.size() > 0
	var sum := 0.0
	var spinning := 0
	for r in rpms:
		var rv := _num(r)
		sum += rv
		if rv > 1.0:
			spinning += 1
	var k := 1.0 - exp(-delta / 1.4)
	for i in 3:
		var rpm := 0.0
		if have_rpm:
			rpm = _num(rpms[mini(i, rpms.size() - 1)])
		else:
			rpm = 800.0 + 20.0 * gpu_load   # no tach reading at all: idle-looking spin
		var target := 0.0
		if rpm > 1.0:
			target = MAX_VIS_RPS * clampf(pow(rpm / 3600.0, 0.75), 0.06, 1.0)
		fan_speed[i] = target if heat < 0.0 else lerpf(fan_speed[i], target, k)
		var dir := -1.0 if i == 1 else 1.0
		fan_angle[i] = fmod(fan_angle[i] + fan_speed[i] * TAU * delta, TAU)
		rotors[i].rotation.z = -fan_angle[i] * dir
		blur_mats[i].set_shader_parameter("strength", 0.10 * fan_speed[i] / MAX_VIS_RPS)

	# --- heat
	var temp01 := clampf((gpu_temp - 35.0) / 50.0, 0.0, 1.0)
	var pow01 := clampf(gpu_power / 600.0, 0.0, 1.0)
	var target_heat := clampf(0.6 * temp01 + 0.4 * pow01, 0.0, 1.0)
	heat = target_heat if heat < 0.0 else lerpf(heat, target_heat, 1.0 - exp(-delta / 2.0))
	flow += delta * (0.25 + 1.1 * pow01)
	fin_mat.set_shader_parameter("heat", heat)
	fin_mat.set_shader_parameter("flow", flow)
	shroud_mat.set_shader_parameter("heat", heat)
	endcap_mat.set_shader_parameter("heat", heat)
	dust_mat.initial_velocity_min = 0.03 + 0.10 * heat
	dust_mat.initial_velocity_max = 0.06 + 0.22 * heat
	shroud_mat.set_shader_parameter("bar_glow", 0.75 + 0.25 * sin(t * 0.9))
	haze_mat.set_shader_parameter("heat", smoothstep(0.15, 0.9, heat))
	haze_mat.set_shader_parameter("flow", flow * 1.6)
	pool_mat.set_shader_parameter("strength", 0.03 + 0.07 * heat)
	fan_light.light_energy = 0.05 + 0.9 * heat * heat

	# --- slow drift around the 3/4 hero view of the fan side (two incommensurate periods, never edge-on)
	var yaw := HERO_YAW + YAW_SWING * (0.75 * sin(t * TAU / 47.0) + 0.25 * sin(t * TAU / 19.0 + 1.3))
	card.rotation = Vector3(0.10 + 0.05 * sin(t * TAU / 37.0), yaw, 0.02 * sin(t * TAU / 29.0))
	card.position = Vector3(0, 0.03 * sin(t * 0.31), 0)
	haze.scale = Vector3(cos(yaw) * 3.6, 1, 1)

	# --- overlay
	shown_temp = lerpf(shown_temp, gpu_temp, 1.0 - exp(-delta / 0.6)) if shown_temp > 0.0 else gpu_temp
	var tv := "%d" % int(round(shown_temp))
	temp_val.text = tv
	var tw := _text_w(font_bold, tv, 190)
	temp_unit.text = char(0xB0) + "C"
	temp_unit.position = Vector2(temp_val.position.x + tw + 6, 84)
	var tcol: Color = GOLD.lerp(HOT, clampf((shown_temp - 80.0) / 8.0, 0.0, 1.0))
	temp_fill.color = tcol
	temp_fill.size = Vector2(temp_bar.size.x * clampf((shown_temp - 25.0) / 70.0, 0.02, 1.0), 4)
	temp_unit.add_theme_color_override("font_color", tcol)

	var fan_avg := sum / maxf(1.0, float(spinning)) if spinning > 0 else 0.0
	var vals := ["%d" % int(round(gpu_load)), "%d" % int(round(gpu_power)), ("%d" % int(round(fan_avg))) if have_rpm else "--"]
	var units := ["%", "W", "RPM"]
	for i in 3:
		stat_vals[i].text = vals[i]
		var w := _text_w(font_bold, vals[i], 60)
		stat_units[i].text = units[i]
		stat_units[i].position = stat_vals[i].position + Vector2(w + 5, 31)
	if have_rpm and spinning == 0:
		stat_caps[2].text = "FAN STOP"
		stat_caps[2].add_theme_color_override("font_color", COOL)
	else:
		stat_caps[2].text = "FAN"
		stat_caps[2].add_theme_color_override("font_color", GOLD)

	var parts := []
	if s.has("gpuClock"):
		parts.append("%d MHz" % int(round(_num(s.get("gpuClock")))))
	if s.has("vramUsedGb"):
		parts.append("VRAM %.1f GB" % _num(s.get("vramUsedGb")))
	if s.has("gpuPowerLimitPct"):
		parts.append("%d%% PL" % int(round(_num(s.get("gpuPowerLimitPct")))))
	sub_line.text = ("   " + char(0xB7) + "   ").join(parts)

	time_label.text = str(s.get("time", ""))

	# slow drift of the whole overlay so nothing sits on the same OLED pixels for long
	ui_root.position = Vector2(4.0 * sin(t * TAU / 307.0), 3.0 * sin(t * TAU / 211.0 + 1.0))
