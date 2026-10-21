extends Node3D
## Coolant Loop: a procedural 3D cutaway of the ROG Ryujin AIO (radiator with three fans, pump with impeller, clear
## tubes) driven by the live readings. Coolant colour follows CPU temperature (cyan cool -> gold -> red hot); the
## hot leg leaves the pump, cools across the radiator core and returns cooler, the cooling gap widening with load.
## Pump impeller, swirl and flow speed follow pump RPM; each fan spins with its own RPM (scaled so 9 blades never
## strobe at 24 fps); a ring of 32 bars round the pump shows per-thread load; the arc gauge shows CPU temperature.
##
## Layouts: 1120x1080 (AIO pair; radiator on the top screen, pump on the bottom one, nothing but tubes across the
## y=540 seam) and 1120x540 (5090 panel; radiator above the pump, numbers in the four corners).

const GOLD := Color("E5B544")
const TEXT := Color("F4F2EE")
const COOL := Color("3FC1FF")
const HOT := Color("FF3B30")
const DIM := Color(0.56, 0.45, 0.25)

var size: Vector2i
var tall := false
var ppu := 200.0            # pixels per world unit on the z=0 plane

# smoothed readings
var cpu_temp := 45.0
var cpu_load := 0.1
var cpu_power := 0.0
var pump_rpm := 2000.0
var fan_rpm := [900.0, 900.0, 900.0]
var cores := PackedFloat32Array()
var have_pump := false
var have_fans := false
var fan_count := 0             # fan headers reported (the Ryujin reports 2 for its 3 fans)
var fan_hdr := []              # smoothed RPM per reported header
var first := true

# scene refs
var cam_pivot: Node3D
var camera: Camera3D
var hot_mats: Array[ShaderMaterial] = []
var cold_mats: Array[ShaderMaterial] = []
var flow_mats: Array[ShaderMaterial] = []
var swirl_mat: ShaderMaterial
var gauge_mat: ShaderMaterial
var fin_mat: ShaderMaterial
var ring_mat: ShaderMaterial
var fan_rotors: Array[Node3D] = []
var fan_blur_mats: Array[StandardMaterial3D] = []
var air_mats: Array[ShaderMaterial] = []
var air_phase := [0.0, 0.0, 0.0]
var impeller: Node3D
var pump_light: OmniLight3D
var flow_offset := 0.0
var pump_spin := 0.0
var t := 0.0

# overlay
var ui: Control
var f_bold: FontFile
var f_semi: FontFile
var lbl := {}


# ================================================================= helpers
func _world(px: float, py: float, z := 0.0) -> Vector3:
	return Vector3((px - size.x * 0.5) / ppu, -(py - size.y * 0.5) / ppu, z)


func _brushed(col: Color, rough := 0.32, metal := 1.0, density := 60.0, aniso := 0.55) -> ShaderMaterial:
	var m := ShaderMaterial.new()
	m.shader = preload("res://shaders/brushed.gdshader")
	m.set_shader_parameter("albedo", col)
	m.set_shader_parameter("rough", rough)
	m.set_shader_parameter("metal", metal)
	m.set_shader_parameter("density", density)
	m.set_shader_parameter("aniso", aniso)
	return m


func _std(col: Color, metal := 0.0, rough := 0.5) -> StandardMaterial3D:
	var m := StandardMaterial3D.new()
	m.albedo_color = col
	m.metallic = metal
	m.roughness = rough
	return m


func _glass(alpha := 0.12) -> StandardMaterial3D:
	var m := StandardMaterial3D.new()
	m.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	m.albedo_color = Color(0.85, 0.88, 0.92, alpha)
	m.metallic = 0.0
	m.metallic_specular = 0.9
	m.roughness = 0.04
	m.rim_enabled = true
	m.rim = 0.6
	m.rim_tint = 0.2
	m.cull_mode = BaseMaterial3D.CULL_BACK
	return m


func _coolant_mat(hot: bool, dir := 1.0, intensity := 1.0) -> ShaderMaterial:
	var m := ShaderMaterial.new()
	m.shader = preload("res://shaders/coolant.gdshader")
	m.set_shader_parameter("dir", dir)
	m.set_shader_parameter("intensity", intensity)
	(hot_mats if hot else cold_mats).append(m)
	flow_mats.append(m)
	return m


func _mi(parent: Node, mesh: Mesh, mat: Material, pos := Vector3.ZERO, rot_deg := Vector3.ZERO) -> MeshInstance3D:
	var n := MeshInstance3D.new()
	n.mesh = mesh
	n.material_override = mat
	n.position = pos
	n.rotation_degrees = rot_deg
	n.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	parent.add_child(n)
	return n


func _box(sz: Vector3) -> BoxMesh:
	var b := BoxMesh.new()
	b.size = sz
	return b


func _cyl(r: float, h: float, segs := 48) -> CylinderMesh:
	var c := CylinderMesh.new()
	c.top_radius = r
	c.bottom_radius = r
	c.height = h
	c.radial_segments = segs
	c.rings = 1
	return c


func _torus(inner: float, outer: float, segs := 64) -> TorusMesh:
	var t2 := TorusMesh.new()
	t2.inner_radius = inner
	t2.outer_radius = outer
	t2.rings = segs
	t2.ring_segments = 12
	return t2


func _quad(w: float, h: float) -> QuadMesh:
	var q := QuadMesh.new()
	q.size = Vector2(w, h)
	return q


## Coolant colour for a temperature: cyan when cool, gold in the comfortable middle, red when hot.
func _heat(temp: float) -> Color:
	var stops := [[35.0, Color(0.12, 0.55, 1.0)], [46.0, Color(0.25, 0.78, 1.0)], [54.0, Color(0.82, 0.92, 1.0)],
		[62.0, Color(1.0, 0.76, 0.30)], [74.0, Color(1.0, 0.45, 0.10)], [90.0, Color(1.0, 0.16, 0.10)]]
	if temp <= stops[0][0]:
		return stops[0][1]
	for i in range(1, stops.size()):
		if temp <= stops[i][0]:
			var k: float = (temp - stops[i - 1][0]) / (stops[i][0] - stops[i - 1][0])
			return (stops[i - 1][1] as Color).lerp(stops[i][1], k)
	return stops[stops.size() - 1][1]


# ================================================================= build
func build(view_size: Vector2i) -> void:
	size = view_size
	tall = size.y > size.x * 0.75
	ppu = 212.0 if tall else 128.0
	cores.resize(32)
	for i in 32:
		cores[i] = 0.1

	# --- environment
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color(0.0, 0.0, 0.0)
	var sky := Sky.new()
	var skym := ShaderMaterial.new()
	skym.shader = preload("res://shaders/studio_sky.gdshader")
	sky.sky_material = skym
	sky.radiance_size = Sky.RADIANCE_SIZE_64
	sky.process_mode = Sky.PROCESS_MODE_QUALITY
	env.sky = sky
	env.ambient_light_source = Environment.AMBIENT_SOURCE_SKY
	env.ambient_light_energy = 0.35
	env.reflected_light_source = Environment.REFLECTION_SOURCE_SKY
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_exposure = 1.0
	env.tonemap_white = 6.0
	env.glow_enabled = true
	env.glow_intensity = 0.9
	env.glow_strength = 1.0
	env.glow_bloom = 0.0
	env.glow_hdr_threshold = 1.0
	env.glow_blend_mode = Environment.GLOW_BLEND_MODE_SCREEN
	env.set_glow_level(0, 0.0)
	env.set_glow_level(1, 0.6)
	env.set_glow_level(2, 0.8)
	env.set_glow_level(3, 1.0)
	env.set_glow_level(4, 0.6)
	env.set_glow_level(5, 0.3)
	env.adjustment_enabled = true
	env.adjustment_contrast = 1.06
	env.adjustment_saturation = 1.05
	var we := WorldEnvironment.new()
	we.environment = env
	add_child(we)

	# --- camera: perspective, framed so the z=0 plane maps to `ppu` pixels per unit
	cam_pivot = Node3D.new()
	add_child(cam_pivot)
	camera = Camera3D.new()
	camera.fov = 30.0
	camera.keep_aspect = Camera3D.KEEP_HEIGHT
	var vis_h := size.y / ppu
	camera.position = Vector3(0, 0, vis_h * 0.5 / tan(deg_to_rad(15.0)))
	camera.near = 0.5
	camera.far = 60.0
	cam_pivot.add_child(camera)
	camera.current = true

	# --- lights
	var key := DirectionalLight3D.new()
	key.rotation_degrees = Vector3(-42, -28, 0)
	key.light_color = Color(1.0, 0.93, 0.82)
	key.light_energy = 1.1
	add_child(key)
	var fill := DirectionalLight3D.new()
	fill.rotation_degrees = Vector3(-10, 140, 0)
	fill.light_color = Color(1.0, 0.75, 0.4)
	fill.light_energy = 0.9
	add_child(fill)

	# --- layout anchors (pixels) -> world
	var rad_pos: Vector3
	var pump_pos: Vector3
	var pump_scale: float
	if tall:
		rad_pos = _world(560, 292)
		pump_pos = _world(560, 812, 0.15)
		pump_scale = 0.86
	else:
		rad_pos = _world(560, 150)
		pump_pos = _world(560, 398, 0.15)
		pump_scale = 0.84

	for sx in [-1.0, 1.0]:
		var rim := OmniLight3D.new()
		rim.position = rad_pos + Vector3(3.2 * sx, 1.6, -1.2)
		rim.light_color = Color(1.0, 0.78, 0.42)
		rim.light_energy = 4.0
		rim.omni_range = 6.0
		add_child(rim)

	# --- backdrop
	var bd := ShaderMaterial.new()
	bd.shader = preload("res://shaders/backdrop.gdshader")
	var plane := PlaneMesh.new()
	plane.size = Vector2(40, 30)
	plane.orientation = PlaneMesh.FACE_Z
	_mi(self, plane, bd, Vector3(0, 0, -2.2))

	_build_radiator(rad_pos)
	_build_pump(pump_pos, pump_scale)
	_build_tubes(rad_pos, pump_pos, pump_scale)

	pump_light = OmniLight3D.new()
	pump_light.position = pump_pos + Vector3(0, 0.1, 0.9)
	pump_light.light_energy = 0.45
	pump_light.omni_range = 2.6
	add_child(pump_light)

	_build_overlay()


func _build_radiator(at: Vector3) -> void:
	var rad := Node3D.new()
	rad.position = at
	add_child(rad)
	var black := _brushed(Color(0.035, 0.034, 0.033), 0.38, 0.85, 40.0, 0.4)
	var gold := _brushed(Color(1.0, 0.76, 0.36), 0.30, 1.0, 60.0, 0.6)
	fin_mat = ShaderMaterial.new()
	fin_mat.shader = preload("res://shaders/fins.gdshader")
	_mi(rad, _box(Vector3(3.62, 1.12, 0.22)), fin_mat)
	# end tanks with a coolant sight window each: +x receives the hot leg, -x sends the cooled coolant back
	for sx in [-1.0, 1.0]:
		_mi(rad, _box(Vector3(0.26, 1.28, 0.30)), black, Vector3(1.94 * sx, 0, 0))
		_mi(rad, _box(Vector3(0.022, 1.12, 0.01)), gold, Vector3(1.94 * sx - 0.07 * sx, 0, 0.152))
		_mi(rad, _box(Vector3(0.05, 0.62, 0.012)), _coolant_mat(sx > 0, 1.0, 1.4), Vector3(1.94 * sx + 0.03 * sx, 0, 0.152))
		_mi(rad, _cyl(0.11, 0.16), gold, Vector3(1.94 * sx, -0.70, 0.0))
		_mi(rad, _cyl(0.125, 0.04), black, Vector3(1.94 * sx, -0.78, 0.0))
	for sy in [-1.0, 1.0]:
		_mi(rad, _box(Vector3(3.62, 0.06, 0.30)), black, Vector3(0, 0.59 * sy, 0))
		_mi(rad, _box(Vector3(3.62, 0.012, 0.006)), gold, Vector3(0, 0.575 * sy, 0.153))
	# fans
	var frame_mat := _brushed(Color(0.02, 0.02, 0.02), 0.45, 0.6, 30.0, 0.2)
	var blade_mat := _std(Color(0.07, 0.062, 0.05), 0.55, 0.28)
	blade_mat.rim_enabled = true
	blade_mat.rim = 0.4
	var gring := _brushed(Color(1.0, 0.76, 0.36), 0.25, 1.0, 60.0, 0.6)
	for i in 3:
		var fx := (i - 1) * 1.2
		var fan := Node3D.new()
		fan.position = Vector3(fx, 0, 0.19)
		rad.add_child(fan)
		var csg := CSGCombiner3D.new()
		var cb := CSGBox3D.new()
		cb.size = Vector3(1.18, 1.10, 0.14)
		csg.add_child(cb)
		var cc := CSGCylinder3D.new()
		cc.radius = 0.535
		cc.height = 0.3
		cc.sides = 64
		cc.rotation_degrees = Vector3(90, 0, 0)
		cc.operation = CSGShape3D.OPERATION_SUBTRACTION
		csg.add_child(cc)
		csg.material_override = frame_mat
		fan.add_child(csg)
		_mi(fan, _torus(0.535, 0.56), gring, Vector3(0, 0, 0.07), Vector3(90, 0, 0))
		var rotor := Node3D.new()
		rotor.position = Vector3(0, 0, 0.02)
		fan.add_child(rotor)
		fan_rotors.append(rotor)
		_mi(rotor, _cyl(0.17, 0.12), frame_mat, Vector3.ZERO, Vector3(90, 0, 0))
		_mi(rotor, _cyl(0.11, 0.012), gring, Vector3(0, 0, 0.062), Vector3(90, 0, 0))
		for b in 9:
			var piv := Node3D.new()
			piv.rotation_degrees = Vector3(0, 0, b * 40.0)
			rotor.add_child(piv)
			_mi(piv, _box(Vector3(0.36, 0.19, 0.012)), blade_mat, Vector3(0.345, 0, 0), Vector3(32, 0, -8))
		var bm := StandardMaterial3D.new()
		bm.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		bm.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
		bm.albedo_color = Color(0.06, 0.055, 0.05, 0.0)
		fan_blur_mats.append(bm)
		_mi(rotor, _cyl(0.53, 0.004), bm, Vector3(0, 0, 0.03), Vector3(90, 0, 0))
		# warm air streaks in front of the fan
		var am := ShaderMaterial.new()
		am.shader = preload("res://shaders/airflow.gdshader")
		air_mats.append(am)
		_mi(fan, _quad(1.08, 1.08), am, Vector3(0, 0, 0.10))


func _build_pump(at: Vector3, sc: float) -> void:
	var pump := Node3D.new()
	pump.position = at
	pump.scale = Vector3.ONE * sc
	add_child(pump)
	var black := _brushed(Color(0.03, 0.029, 0.028), 0.34, 0.85, 50.0, 0.3)
	var gold := _brushed(Color(1.0, 0.76, 0.36), 0.26, 1.0, 60.0, 0.6)
	var face := Vector3(90, 0, 0)
	_mi(pump, _cyl(0.70, 0.30, 64), black, Vector3(0, 0, 0), face)
	_mi(pump, _torus(0.60, 0.68, 96), gold, Vector3(0, 0, 0.15), face)
	swirl_mat = ShaderMaterial.new()
	swirl_mat.shader = preload("res://shaders/swirl.gdshader")
	_mi(pump, _cyl(0.58, 0.02, 64), swirl_mat, Vector3(0, 0, 0.14), face)
	impeller = Node3D.new()
	impeller.position = Vector3(0, 0, 0.175)
	pump.add_child(impeller)
	var vane_mat := _std(Color(0.03, 0.03, 0.03), 0.7, 0.25)
	for v in 7:
		var piv := Node3D.new()
		piv.rotation_degrees = Vector3(0, 0, v * 360.0 / 7.0)
		impeller.add_child(piv)
		_mi(piv, _box(Vector3(0.34, 0.035, 0.035)), vane_mat, Vector3(0.28, 0.03, 0), Vector3(0, 0, 22))
	_mi(impeller, _cyl(0.13, 0.05, 48), gold, Vector3(0, 0, 0.01), face)
	var dome := SphereMesh.new()
	dome.radius = 0.6
	dome.height = 0.6
	dome.is_hemisphere = true
	dome.radial_segments = 64
	dome.rings = 16
	var dn := _mi(pump, dome, _glass(0.035), Vector3(0, 0, 0.15), face)
	dn.scale = Vector3(1, 0.32, 1)
	# CPU temperature arc
	gauge_mat = ShaderMaterial.new()
	gauge_mat.shader = preload("res://shaders/gauge.gdshader")
	_mi(pump, _torus(0.78, 0.81, 128), gauge_mat, Vector3(0, 0, 0.08), face)
	# per-thread load ring, behind the fittings
	ring_mat = ShaderMaterial.new()
	ring_mat.shader = preload("res://shaders/core_ring.gdshader")
	ring_mat.set_shader_parameter("r0", 0.86 / 1.12)
	ring_mat.set_shader_parameter("r1", 1.10 / 1.12)
	_mi(pump, _quad(2.24, 2.24), ring_mat, Vector3(0, 0, -0.12))
	# fittings on top
	for sx in [-1.0, 1.0]:
		_mi(pump, _cyl(0.11, 0.20), gold, Vector3(0.30 * sx, 0.74, 0.0))
		_mi(pump, _cyl(0.125, 0.05), black, Vector3(0.30 * sx, 0.66, 0.0))


func _tube_mesh(curve: Curve3D, radius: float, sides := 20) -> ArrayMesh:
	curve.bake_interval = 0.03
	var pts := curve.get_baked_points()
	var n := pts.size()
	var verts := PackedVector3Array()
	var norms := PackedVector3Array()
	var uvs := PackedVector2Array()
	var idx := PackedInt32Array()
	var tprev := (pts[1] - pts[0]).normalized()
	var nrm := tprev.cross(Vector3(0, 0, 1)).normalized()
	if nrm.length() < 0.1:
		nrm = tprev.cross(Vector3(1, 0, 0)).normalized()
	var dist := 0.0
	for i in n:
		var tg: Vector3
		if i == 0:
			tg = (pts[1] - pts[0]).normalized()
		elif i == n - 1:
			tg = (pts[n - 1] - pts[n - 2]).normalized()
		else:
			tg = (pts[i + 1] - pts[i - 1]).normalized()
		if i > 0:
			dist += pts[i].distance_to(pts[i - 1])
			var axis := tprev.cross(tg)
			if axis.length() > 1e-6:
				nrm = nrm.rotated(axis.normalized(), tprev.angle_to(tg))
		tprev = tg
		var bnm := tg.cross(nrm).normalized()
		for j in sides + 1:
			var th := TAU * j / sides
			var dirv := nrm * cos(th) + bnm * sin(th)
			verts.append(pts[i] + dirv * radius)
			norms.append(dirv)
			uvs.append(Vector2(dist, float(j) / sides))
	var ring := sides + 1
	for i in n - 1:
		for j in sides:
			var a := i * ring + j
			var b := (i + 1) * ring + j
			var c := i * ring + j + 1
			var d := (i + 1) * ring + j + 1
			idx.append_array([a, b, c, b, d, c])
	var arr := []
	arr.resize(Mesh.ARRAY_MAX)
	arr[Mesh.ARRAY_VERTEX] = verts
	arr[Mesh.ARRAY_NORMAL] = norms
	arr[Mesh.ARRAY_TEX_UV] = uvs
	arr[Mesh.ARRAY_INDEX] = idx
	var m := ArrayMesh.new()
	m.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arr)
	return m


func _build_tubes(rad_at: Vector3, pump_at: Vector3, psc: float) -> void:
	var glass := _glass(0.09)
	for sx in [-1.0, 1.0]:
		var a := pump_at + Vector3(0.30 * sx, 0.84, -0.15) * psc
		var b := rad_at + Vector3(1.94 * sx, -0.78, 0.0)
		var h := b.y - a.y
		var c := Curve3D.new()
		c.add_point(a, Vector3.ZERO, Vector3(0.0, h * 0.55, 0.30))
		c.add_point(b, Vector3(0, -h * 0.6, 0.25), Vector3.ZERO)
		# +x leg: pump -> radiator (hot, flows away from the pump); -x leg: radiator -> pump (cooled, flows back)
		var hot: bool = sx > 0
		_mi(self, _tube_mesh(c, 0.052, 16), _coolant_mat(hot, 1.0 if hot else -1.0, 1.35))
		_mi(self, _tube_mesh(c, 0.085, 24), glass)


# ================================================================= overlay
func _label(font: Font, px: int, col: Color, pos: Vector2, w: float, align := HORIZONTAL_ALIGNMENT_LEFT, spacing := 0) -> Label:
	var l := Label.new()
	var ls := LabelSettings.new()
	if spacing != 0:
		var fv := FontVariation.new()
		fv.base_font = font
		fv.spacing_glyph = spacing
		ls.font = fv
	else:
		ls.font = font
	ls.font_size = px
	ls.font_color = col
	ls.line_spacing = 0
	ls.shadow_color = Color(0, 0, 0, 0.85)
	ls.shadow_size = maxi(4, px / 12)
	ls.shadow_offset = Vector2.ZERO
	l.label_settings = ls
	l.horizontal_alignment = align
	l.position = pos
	l.size = Vector2(w, px * 1.25)
	ui.add_child(l)
	return l


func _rule(pos: Vector2, w: float, col: Color) -> ColorRect:
	var r := ColorRect.new()
	r.color = col
	r.position = pos
	r.size = Vector2(w, 2)
	ui.add_child(r)
	return r


func _build_overlay() -> void:
	f_bold = load("res://fonts/BarlowSemiCondensed-Bold.ttf")
	f_semi = load("res://fonts/BarlowSemiCondensed-SemiBold.ttf")
	var layer := CanvasLayer.new()
	add_child(layer)
	ui = Control.new()
	ui.size = Vector2(size)
	ui.mouse_filter = Control.MOUSE_FILTER_IGNORE
	layer.add_child(ui)
	var R := HORIZONTAL_ALIGNMENT_RIGHT
	if tall:
		# top screen header (y 0..540): title + time left, fan average right, per-fan RPM under the fans
		lbl.title = _label(f_semi, 30, GOLD, Vector2(48, 30), 500, HORIZONTAL_ALIGNMENT_LEFT, 4)
		lbl.time = _label(f_bold, 64, TEXT, Vector2(46, 58), 400)
		lbl.fan_cap = _label(f_semi, 30, GOLD, Vector2(572, 30), 500, R, 4)
		lbl.fan_val = _label(f_bold, 64, TEXT, Vector2(472, 58), 600, R)
		lbl.fans = []
		for i in 3:
			var cx := 560.0 + (i - 1) * 1.2 * ppu
			lbl.fans.append(_label(f_semi, 34, DIM.lerp(TEXT, 0.35), Vector2(cx - 260, 438), 520, HORIZONTAL_ALIGNMENT_CENTER, 2))
		# bottom screen (y 540..1080): CPU left of the pump, pump RPM right of it
		lbl.cpu_cap = _label(f_semi, 34, GOLD, Vector2(52, 650), 360, HORIZONTAL_ALIGNMENT_LEFT, 4)
		lbl.cpu_val = _label(f_bold, 180, TEXT, Vector2(40, 676), 420)
		_rule(Vector2(54, 900), 250, Color(GOLD, 0.45))
		lbl.cpu_sub = _label(f_semi, 32, DIM.lerp(TEXT, 0.25), Vector2(54, 914), 420, HORIZONTAL_ALIGNMENT_LEFT, 2)
		lbl.pump_cap = _label(f_semi, 34, GOLD, Vector2(708, 650), 360, R, 4)
		lbl.pump_val = _label(f_bold, 132, TEXT, Vector2(608, 700), 460, R)
		_rule(Vector2(816, 900), 250, Color(GOLD, 0.45))
		lbl.pump_sub = _label(f_semi, 32, DIM.lerp(TEXT, 0.25), Vector2(608, 914), 460, R, 2)
	else:
		lbl.title = _label(f_semi, 24, GOLD, Vector2(30, 22), 300, HORIZONTAL_ALIGNMENT_LEFT, 3)
		lbl.time = _label(f_bold, 52, TEXT, Vector2(28, 46), 300)
		lbl.fan_cap = _label(f_semi, 24, GOLD, Vector2(790, 22), 300, R, 3)
		lbl.fan_val = _label(f_bold, 52, TEXT, Vector2(690, 46), 400, R)
		lbl.fans = []
		lbl.fan_each = _label(f_semi, 24, DIM.lerp(TEXT, 0.3), Vector2(690, 112), 400, R, 1)
		lbl.cpu_cap = _label(f_semi, 26, GOLD, Vector2(32, 300), 300, HORIZONTAL_ALIGNMENT_LEFT, 3)
		lbl.cpu_val = _label(f_bold, 140, TEXT, Vector2(24, 318), 380)
		lbl.cpu_sub = _label(f_semi, 26, DIM.lerp(TEXT, 0.25), Vector2(32, 488), 380, HORIZONTAL_ALIGNMENT_LEFT, 2)
		lbl.pump_cap = _label(f_semi, 26, GOLD, Vector2(788, 300), 300, R, 3)
		lbl.pump_val = _label(f_bold, 112, TEXT, Vector2(588, 344), 500, R)
		lbl.pump_sub = _label(f_semi, 26, DIM.lerp(TEXT, 0.25), Vector2(688, 488), 400, R, 2)
	lbl.title.text = "COOLANT LOOP"
	lbl.fan_cap.text = "RADIATOR FANS"
	lbl.cpu_cap.text = "CPU"
	lbl.pump_cap.text = "PUMP"


# ================================================================= per frame
func _f(s: Dictionary, k: String, d: float) -> float:
	var v = s.get(k, d)
	return float(v) if (typeof(v) == TYPE_FLOAT or typeof(v) == TYPE_INT) else d


func update(delta: float, s: Dictionary) -> void:
	t += delta
	var k := 1.0 if first else 1.0 - exp(-delta * 4.0)
	first = false
	cpu_temp = lerpf(cpu_temp, _f(s, "cpuTemp", cpu_temp), k)
	cpu_load = lerpf(cpu_load, clampf(_f(s, "cpuLoad", cpu_load * 100.0) / 100.0, 0.0, 1.0), k)
	cpu_power = lerpf(cpu_power, _f(s, "cpuPower", 0.0), k)
	have_pump = s.has("pumpRpm")
	pump_rpm = lerpf(pump_rpm, _f(s, "pumpRpm", 2400.0), k)
	var fr = s.get("fanRpm", [])
	have_fans = typeof(fr) == TYPE_ARRAY and fr.size() > 0
	fan_count = fr.size() if have_fans else 0
	if fan_hdr.size() != fan_count:
		fan_hdr = []
		for i in fan_count:
			fan_hdr.append(float(fr[i]))
	for i in fan_count:
		fan_hdr[i] = lerpf(fan_hdr[i], float(fr[i]), k)
	for i in 3:
		# spread the reported headers over the three fans (2 headers -> fans 0,0,1)
		var target: float = float(fr[mini(fan_count - 1, i * fan_count / 3)]) if have_fans else 900.0
		fan_rpm[i] = lerpf(fan_rpm[i], target, k)
	var cl = s.get("coreLoads", [])
	if typeof(cl) == TYPE_ARRAY and cl.size() > 0:
		for i in 32:
			cores[i] = lerpf(cores[i], clampf(float(cl[i % cl.size()]) / 100.0, 0.0, 1.0), 1.0 - exp(-delta * 8.0))

	# --- coolant colours: hot leg at the CPU temperature, return leg cooled by the radiator (more under load)
	var hot := _heat(cpu_temp)
	var drop := 12.0 + 18.0 * cpu_load
	var cold := _heat(cpu_temp - drop)
	flow_offset += delta * pump_rpm / 1000.0
	pump_spin += delta * pump_rpm / 3000.0 * TAU * 0.35
	for m in hot_mats:
		m.set_shader_parameter("coolant_color", hot)
	for m in cold_mats:
		m.set_shader_parameter("coolant_color", cold)
	for m in flow_mats:
		m.set_shader_parameter("flow_offset", flow_offset)
	swirl_mat.set_shader_parameter("coolant_color", hot)
	swirl_mat.set_shader_parameter("spin", pump_spin)
	fin_mat.set_shader_parameter("hot_color", hot)
	fin_mat.set_shader_parameter("cold_color", cold)
	fin_mat.set_shader_parameter("flow_offset", flow_offset)
	fin_mat.set_shader_parameter("glow", 0.45 + 0.5 * cpu_load)
	gauge_mat.set_shader_parameter("lit_color", hot)
	gauge_mat.set_shader_parameter("value", clampf((cpu_temp - 25.0) / 70.0, 0.0, 1.0))
	ring_mat.set_shader_parameter("cores", cores)
	ring_mat.set_shader_parameter("heat_color", hot)
	ring_mat.set_shader_parameter("spin", t * 0.004)
	pump_light.light_color = hot
	impeller.rotation.z = -pump_spin

	# Visual fan speed scaled down so 9 blades never strobe at 24 fps: 2000 rpm -> ~1.1 rev/s.
	for i in 3:
		fan_rotors[i].rotation.z -= delta * fan_rpm[i] / 2000.0 * 1.1 * TAU
		var a := clampf((fan_rpm[i] - 600.0) / 1800.0, 0.0, 1.0)
		fan_blur_mats[i].albedo_color.a = 0.06 + 0.22 * a
		air_phase[i] += delta * fan_rpm[i] / 1000.0 * 2.2
		air_mats[i].set_shader_parameter("phase", air_phase[i])
		air_mats[i].set_shader_parameter("strength", 0.10 + 0.35 * a)
		air_mats[i].set_shader_parameter("tint", hot.lerp(cold, 0.6))

	# --- gentle camera drift
	cam_pivot.rotation.y = deg_to_rad(7.0) * sin(t * TAU / 40.0)
	cam_pivot.rotation.x = deg_to_rad(-2.0) + deg_to_rad(2.0) * sin(t * TAU / 29.0)

	# --- overlay (drifts a few pixels over minutes so nothing sits still on the OLEDs)
	ui.position = Vector2(4.0 * sin(t * TAU / 173.0), 3.0 * sin(t * TAU / 211.0))
	lbl.time.text = str(s.get("time", Time.get_time_string_from_system().substr(0, 5)))
	var fan_avg := 0.0
	var each := PackedStringArray()
	for v in fan_hdr:
		fan_avg += v / float(fan_count)
		each.append("%d" % int(round(v)))
	lbl.fan_val.text = ("%d RPM" % int(round(fan_avg))) if have_fans else "--"
	if tall:
		# three headers: one value under each fan; otherwise every header's value under the middle fan
		for i in 3:
			if fan_count == 3:
				lbl.fans[i].text = each[i]
			elif i == 1 and fan_count > 1:
				var parts := PackedStringArray()
				for j in fan_count:
					parts.append("FAN %d  %s" % [j + 1, each[j]])
				lbl.fans[i].text = "      ".join(parts)
			else:
				lbl.fans[i].text = ""
	else:
		lbl.fan_each.text = " · ".join(each) if fan_count > 1 else ""
	lbl.cpu_val.text = "%d°" % int(round(cpu_temp))
	lbl.cpu_val.label_settings.font_color = TEXT.lerp(hot.lightened(0.1), 0.12)
	var sub := "LOAD  %d%%" % int(round(cpu_load * 100.0))
	if cpu_power > 0.5:
		sub += "   %d W" % int(round(cpu_power))
	lbl.cpu_sub.text = sub
	lbl.pump_val.text = ("%d" % int(round(pump_rpm))) if have_pump else "--"
	lbl.pump_sub.text = "RPM"
