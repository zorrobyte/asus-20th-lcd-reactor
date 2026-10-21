extends Node3D
## "Silicon City": the CPU as a night city seen from a slow drone flyover.
## 32 towers, one per logical thread (s.coreLoads), in two districts: CCD1 (threads 0-15, left) and CCD2
## (16-31, right) either side of the central avenue. Each tower is lit from the street up to its thread's load
## with a glowing level ring at that height; its rooftop beacon blinks faster and a searchlight rises when the
## thread is busy. Light trails on the streets flow faster with total CPU load. Windows go from cool blue (idle)
## through gold to amber; the haze and the hot towers redden with the package temperature.
## Everything is unshaded/emissive and instanced (MultiMesh), so the iGPU only draws a few dozen batches.

const GOLD := Color("E5B544")
const TEXT := Color("F4F2EE")
const COOL := Color("3FC1FF")
const HOT := Color("FF3B30")
const AMBER := Color(1.0, 0.55, 0.18)
const PITCH := 3.2
const NT := 32

var size: Vector2i
var tall := false
var cam: Camera3D
var dome: MeshInstance3D
var env: Environment
var sky_mat: ShaderMaterial
var tower_mat: ShaderMaterial
var filler_mat: ShaderMaterial
var ground_mat: ShaderMaterial
var traffic_mat: ShaderMaterial
var towers_mm: MultiMesh
var beacons_mm: MultiMesh
var beams_mm: MultiMesh
var pulses_mm: MultiMesh
var arcs: Array = [] # [from, to, lift] per Infinity Fabric bridge
var fabric_phase := 0.0

var tower_pos: Array[Vector3] = []
var tower_dim: Array[Vector3] = []
var loads := PackedFloat32Array()
var beacon_phase := PackedFloat32Array()
var cpu_load := 0.0
var heat := 0.0
var flow := 0.0
var t := 0.0

var ui: CanvasLayer
var load_label: Label
var pct_label: Label
var cap_label: Label
var clock_label: Label
var temp_label: Label
var time_label: Label
var strip: Strip
var font_b: FontFile
var font_s: FontFile


class Strip extends Control:
	## 32 thin bars, a skyline of the threads: the overlay's precise twin of the towers.
	var vals := PackedFloat32Array()
	var cols: Array[Color] = []
	var font: Font
	var font_size := 22

	func _draw() -> void:
		var n := vals.size()
		if n == 0:
			return
		var gap := size.x * 0.05
		var bw := (size.x - gap) / float(n)
		var label_h := float(font_size) * 1.25
		var bh := size.y - label_h
		for i in n:
			var x := i * bw + (gap if i >= n / 2 else 0.0)
			draw_rect(Rect2(x + bw * 0.18, 0, bw * 0.64, bh), Color(1, 1, 1, 0.06))
			var h := maxf(2.0, bh * vals[i])
			draw_rect(Rect2(x + bw * 0.18, bh - h, bw * 0.64, h), cols[i])
		var half := (size.x - gap) * 0.5
		draw_line(Vector2(0, bh + 3), Vector2(half, bh + 3), Color("E5B544", 0.7), 2.0)
		draw_line(Vector2(half + gap, bh + 3), Vector2(size.x, bh + 3), Color("E5B544", 0.7), 2.0)
		draw_string(font, Vector2(0, size.y - 2), "CCD1", HORIZONTAL_ALIGNMENT_LEFT, half, font_size, Color("E5B544"))
		draw_string(font, Vector2(half + gap, size.y - 2), "CCD2", HORIZONTAL_ALIGNMENT_LEFT, half, font_size, Color("E5B544"))


func _rand(i: int, k: int) -> float:
	return fposmod(sin(float(i) * 12.9898 + float(k) * 78.233) * 43758.5453, 1.0)


func build(view_size: Vector2i) -> void:
	size = view_size
	tall = size.y > size.x * 0.75
	font_b = load("res://fonts/BarlowSemiCondensed-Bold.ttf")
	font_s = load("res://fonts/BarlowSemiCondensed-SemiBold.ttf")
	loads.resize(NT)
	beacon_phase.resize(NT)
	for i in NT:
		loads[i] = 0.2
		beacon_phase[i] = _rand(i, 9) * TAU

	_build_world()
	_build_city()
	_build_traffic()
	_build_fabric()
	_build_ui()


func _build_world() -> void:
	var we := WorldEnvironment.new()
	env = Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color(0.004, 0.005, 0.012)
	sky_mat = ShaderMaterial.new()
	sky_mat.shader = load("res://shaders/sky.gdshader")
	dome = MeshInstance3D.new()
	var sph := SphereMesh.new()
	sph.radius = 250.0
	sph.height = 500.0
	sph.radial_segments = 32
	sph.rings = 16
	dome.mesh = sph
	dome.material_override = sky_mat
	add_child(dome)
	env.ambient_light_source = Environment.AMBIENT_SOURCE_DISABLED
	env.reflected_light_source = Environment.REFLECTION_SOURCE_DISABLED
	env.tonemap_mode = Environment.TONE_MAPPER_LINEAR
	env.glow_enabled = true
	env.glow_intensity = 0.9
	env.glow_strength = 1.0
	env.glow_bloom = 0.0
	env.glow_hdr_threshold = 0.9
	env.glow_blend_mode = Environment.GLOW_BLEND_MODE_ADDITIVE
	env.set_glow_level(0, 0.0)
	env.set_glow_level(1, 1.0)
	env.set_glow_level(2, 0.8)
	env.set_glow_level(3, 0.6)
	env.set_glow_level(4, 0.4)
	env.set_glow_level(5, 0.0)
	env.fog_enabled = true
	env.fog_density = 0.007
	env.fog_sky_affect = 0.0
	env.fog_light_energy = 1.0
	env.fog_height = 1.5
	env.fog_height_density = 0.015
	we.environment = env
	add_child(we)

	cam = Camera3D.new()
	cam.fov = 58.0 if tall else 38.0
	cam.near = 0.3
	cam.far = 400.0
	add_child(cam)

	var ground := MeshInstance3D.new()
	var plane := PlaneMesh.new()
	plane.size = Vector2(600, 600)
	ground.mesh = plane
	ground_mat = ShaderMaterial.new()
	ground_mat.shader = load("res://shaders/ground.gdshader")
	ground_mat.set_shader_parameter("gold", GOLD)
	ground.material_override = ground_mat
	add_child(ground)

	# District names painted on the avenue side of each die outline.
	for d in 2:
		var l := Label3D.new()
		l.text = "CCD%d" % (d + 1)
		l.font = font_b
		l.font_size = 160
		l.pixel_size = 0.012
		l.modulate = Color(GOLD, 0.55)
		l.outline_size = 0
		l.shaded = false
		l.double_sided = true
		l.rotation_degrees = Vector3(-90, 0, 0)
		l.position = Vector3(-9.6 if d == 0 else 9.6, 0.03, 8.4)
		l.alpha_cut = Label3D.ALPHA_CUT_DISABLED
		add_child(l)


func _build_city() -> void:
	var box := BoxMesh.new()
	box.size = Vector3.ONE

	# --- the 32 thread towers ---
	tower_mat = ShaderMaterial.new()
	tower_mat.shader = load("res://shaders/tower.gdshader")
	tower_mat.set_shader_parameter("trim_col", GOLD)
	towers_mm = MultiMesh.new()
	towers_mm.transform_format = MultiMesh.TRANSFORM_3D
	towers_mm.use_colors = true
	towers_mm.use_custom_data = true
	towers_mm.mesh = box
	towers_mm.instance_count = NT
	for i in NT:
		var d := i / 16
		var j := i % 16
		var col := j % 4
		var row := j / 4
		var x := (-14.4 if d == 0 else 4.8) + col * PITCH
		var z := -4.8 + row * PITCH
		var h := 5.0 + 6.5 * _rand(i, 1)
		# taller toward the middle of each district: a skyline with a peak
		h += 2.5 * (1.0 - absf(col - 1.5) / 1.5) * (1.0 - absf(row - 1.5) / 1.5)
		var w := 1.9 + 0.35 * _rand(i, 2)
		var dd := 1.9 + 0.35 * _rand(i, 3)
		var p := Vector3(x, h * 0.5, z)
		tower_pos.append(p)
		tower_dim.append(Vector3(w, h, dd))
		towers_mm.set_instance_transform(i, Transform3D(Basis.from_scale(Vector3(w, h, dd)), p))
		towers_mm.set_instance_custom_data(i, Color(0.2, _rand(i, 4), 0.0, 0.0))
		towers_mm.set_instance_color(i, GOLD)
	var tmi := MultiMeshInstance3D.new()
	tmi.multimesh = towers_mm
	tmi.material_override = tower_mat
	add_child(tmi)

	# --- filler city all around: dim offices, a taller skyline far out ---
	filler_mat = ShaderMaterial.new()
	filler_mat.shader = tower_mat.shader
	filler_mat.set_shader_parameter("win_gain", 0.9)
	var xs: Array[Transform3D] = []
	var cs: Array[Color] = []
	var tints: Array[Color] = []
	var k := 0
	for gx in range(-24, 24):
		for gz in range(-24, 24):
			k += 1
			var x := 1.6 + gx * PITCH
			var z := 1.6 + gz * PITCH
			if absf(x) < 2.0:
				continue # the avenue
			if absf(x) > 4.0 and absf(x) < 15.0 and absf(z) < 6.5:
				continue # the districts
			if _rand(k, 5) > 0.8:
				continue
			var r := Vector2(x, z).length()
			var h: float
			if r < 26.0:
				h = 0.7 + 2.4 * _rand(k, 6)
			elif r < 52.0:
				h = 1.0 + 3.5 * _rand(k, 6)
			else:
				if _rand(k, 16) > 0.55:
					continue
				h = 2.0 + 6.0 * _rand(k, 6)
				if _rand(k, 7) > 0.9:
					h = 9.0 + 8.0 * _rand(k, 8)
			var w := 1.2 + 1.0 * _rand(k, 9)
			var dd := 1.2 + 1.0 * _rand(k, 10)
			var jx := (2.25 - w) * 0.5 * (_rand(k, 11) * 2.0 - 1.0)
			var jz := (2.25 - dd) * 0.5 * (_rand(k, 12) * 2.0 - 1.0)
			xs.append(Transform3D(Basis.from_scale(Vector3(w, h, dd)), Vector3(x + jx, h * 0.5, z + jz)))
			cs.append(Color(0.04 + 0.22 * _rand(k, 13), _rand(k, 14), 1.0, 0.0))
			var warm := _rand(k, 15)
			tints.append(Color(1.0, 0.72, 0.38).lerp(Color(0.55, 0.75, 1.0), 0.0 if warm < 0.7 else 1.0) * 0.55)
	var fmm := MultiMesh.new()
	fmm.transform_format = MultiMesh.TRANSFORM_3D
	fmm.use_colors = true
	fmm.use_custom_data = true
	fmm.mesh = box
	fmm.instance_count = xs.size()
	for i in xs.size():
		fmm.set_instance_transform(i, xs[i])
		fmm.set_instance_custom_data(i, cs[i])
		fmm.set_instance_color(i, tints[i])
	var fmi := MultiMeshInstance3D.new()
	fmi.multimesh = fmm
	fmi.material_override = filler_mat
	add_child(fmi)

	# --- rooftop beacons and searchlight beams (one each per tower) ---
	var quad := QuadMesh.new()
	quad.size = Vector2.ONE
	var bmat := ShaderMaterial.new()
	bmat.shader = load("res://shaders/glow_sprite.gdshader")
	bmat.set_shader_parameter("mode", 0)
	beacons_mm = MultiMesh.new()
	beacons_mm.transform_format = MultiMesh.TRANSFORM_3D
	beacons_mm.use_colors = true
	beacons_mm.mesh = quad
	beacons_mm.instance_count = NT
	var bmi := MultiMeshInstance3D.new()
	bmi.multimesh = beacons_mm
	bmi.material_override = bmat
	bmi.custom_aabb = AABB(Vector3(-40, -5, -40), Vector3(80, 60, 80))
	add_child(bmi)

	var smat := ShaderMaterial.new()
	smat.shader = bmat.shader
	smat.set_shader_parameter("mode", 1)
	beams_mm = MultiMesh.new()
	beams_mm.transform_format = MultiMesh.TRANSFORM_3D
	beams_mm.use_colors = true
	beams_mm.mesh = quad
	beams_mm.instance_count = NT
	for i in NT:
		var top := tower_pos[i] + Vector3(0, tower_dim[i].y * 0.5, 0)
		beams_mm.set_instance_transform(i, Transform3D(Basis.from_scale(Vector3(0.9, 30.0, 1.0)), top))
		beacons_mm.set_instance_transform(i, Transform3D(Basis.from_scale(Vector3.ONE * 1.4), top + Vector3(0, 0.25, 0)))
	var smi := MultiMeshInstance3D.new()
	smi.multimesh = beams_mm
	smi.material_override = smat
	smi.custom_aabb = AABB(Vector3(-40, -5, -40), Vector3(80, 80, 80))
	add_child(smi)


func _arc_point(a: Array, u: float) -> Vector3:
	var p: Vector3 = (a[0] as Vector3).lerp(a[1], u)
	return p + Vector3(0, 4.0 * u * (1.0 - u) * float(a[2]), 0)


## Infinity Fabric: gold light bridges between the facing towers of the two districts, with data pulses that
## travel faster and brighter as the CPU works harder.
func _build_fabric() -> void:
	for row in 4:
		var i1 := row * 4 + 3
		var i2 := 16 + row * 4
		var a := tower_pos[i1] + Vector3(0, tower_dim[i1].y * 0.5, 0)
		var b := tower_pos[i2] + Vector3(0, tower_dim[i2].y * 0.5, 0)
		arcs.append([a, b, 3.5 + 1.0 * row])
	var quad := QuadMesh.new()
	quad.size = Vector2.ONE
	var mat := ShaderMaterial.new()
	mat.shader = load("res://shaders/glow_sprite.gdshader")
	mat.set_shader_parameter("mode", 0)
	var strand := MultiMesh.new()
	strand.transform_format = MultiMesh.TRANSFORM_3D
	strand.use_colors = true
	strand.mesh = quad
	var per := 70
	strand.instance_count = per * arcs.size()
	for ai in arcs.size():
		for k in per:
			var u := (k + 0.5) / per
			strand.set_instance_transform(ai * per + k, Transform3D(Basis.from_scale(Vector3.ONE * 0.5), _arc_point(arcs[ai], u)))
			strand.set_instance_color(ai * per + k, Color(GOLD, 0.28))
	var smi := MultiMeshInstance3D.new()
	smi.multimesh = strand
	smi.material_override = mat
	smi.custom_aabb = AABB(Vector3(-40, -5, -40), Vector3(80, 60, 80))
	add_child(smi)
	pulses_mm = MultiMesh.new()
	pulses_mm.transform_format = MultiMesh.TRANSFORM_3D
	pulses_mm.use_colors = true
	pulses_mm.mesh = quad
	pulses_mm.instance_count = 5 * arcs.size()
	var pmi := MultiMeshInstance3D.new()
	pmi.multimesh = pulses_mm
	pmi.material_override = mat
	pmi.custom_aabb = smi.custom_aabb
	add_child(pmi)


func _build_traffic() -> void:
	var plane := PlaneMesh.new()
	plane.size = Vector2.ONE
	traffic_mat = ShaderMaterial.new()
	traffic_mat.shader = load("res://shaders/traffic.gdshader")
	var xs: Array[Transform3D] = []
	var cd: Array[Color] = []
	var cc: Array[Color] = []
	var head := Color(1.0, 0.86, 0.6)
	var tail := Color(1.0, 0.16, 0.08)
	var n := 0
	var length := 110.0
	for axis in 2:
		for kk in range(-14, 15):
			var off := kk * PITCH
			var is_avenue := axis == 0 and kk == 0
			var lanes: Array = [-1.6, -0.6, 0.6, 1.6] if is_avenue else [-0.22, 0.22]
			var per_lane := 12 if is_avenue else (4 if absi(kk) < 7 else 2)
			for li in lanes.size():
				var lane: float = lanes[li]
				var dir := 1.0 if lane > 0.0 else -1.0
				for c in per_lane:
					n += 1
					var basis := Basis.IDENTITY if axis == 1 else Basis(Vector3.UP, PI * 0.5)
					var origin := Vector3(off + lane, 0.04, 0.0) if axis == 0 else Vector3(0.0, 0.04, off + lane)
					xs.append(Transform3D(basis, origin))
					cd.append(Color(_rand(n, 20), 0.7 + 0.6 * _rand(n, 21), length, dir))
					var col := head if dir > 0.0 else tail
					cc.append(Color(col, 1.0 + 0.8 * _rand(n, 22)))
	var mm := MultiMesh.new()
	mm.transform_format = MultiMesh.TRANSFORM_3D
	mm.use_colors = true
	mm.use_custom_data = true
	mm.mesh = plane
	mm.instance_count = xs.size()
	for i in xs.size():
		mm.set_instance_transform(i, xs[i])
		mm.set_instance_custom_data(i, cd[i])
		mm.set_instance_color(i, cc[i])
	var mi := MultiMeshInstance3D.new()
	mi.multimesh = mm
	mi.material_override = traffic_mat
	mi.custom_aabb = AABB(Vector3(-60, -1, -60), Vector3(120, 2, 120))
	add_child(mi)


func _label(text: String, font: Font, px: int, color: Color, parent: Node) -> Label:
	var l := Label.new()
	l.text = text
	l.add_theme_font_override("font", font)
	l.add_theme_font_size_override("font_size", px)
	l.add_theme_color_override("font_color", color)
	l.add_theme_color_override("font_shadow_color", Color(0, 0, 0, 0.75))
	l.add_theme_constant_override("shadow_offset_x", 0)
	l.add_theme_constant_override("shadow_offset_y", 3)
	l.add_theme_constant_override("shadow_outline_size", 10)
	parent.add_child(l)
	return l


func _scrim(rect: Rect2, top_dark: bool, alpha: float) -> void:
	var g := Gradient.new()
	g.set_color(0, Color(0, 0, 0, alpha if top_dark else 0.0))
	g.set_color(1, Color(0, 0, 0, 0.0 if top_dark else alpha))
	var tex := GradientTexture2D.new()
	tex.gradient = g
	tex.fill_from = Vector2(0, 0)
	tex.fill_to = Vector2(0, 1)
	tex.width = 4
	tex.height = 64
	var tr := TextureRect.new()
	tr.texture = tex
	tr.expand_mode = TextureRect.EXPAND_IGNORE_SIZE
	tr.stretch_mode = TextureRect.STRETCH_SCALE
	tr.position = rect.position
	tr.size = rect.size
	ui.add_child(tr)


func _build_ui() -> void:
	ui = CanvasLayer.new()
	add_child(ui)
	var W := float(size.x)
	var H := float(size.y)
	strip = Strip.new()
	strip.font = font_b
	if tall:
		# Top screen (0-540): load and time over the sky. Bottom screen (540-1080): clock, temp, thread strip.
		_scrim(Rect2(0, 0, W, 300), true, 0.7)
		_scrim(Rect2(0, H - 330, W, 330), false, 0.8)
		cap_label = _label("CPU LOAD", font_b, 34, GOLD, ui)
		cap_label.position = Vector2(44, 26)
		load_label = _label("0", font_b, 210, TEXT, ui)
		load_label.position = Vector2(36, 34)
		pct_label = _label("%", font_b, 90, GOLD, ui)
		time_label = _label("00:00", font_b, 84, TEXT, ui)
		time_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		time_label.size = Vector2(400, 100)
		time_label.position = Vector2(W - 44 - 400, 30)
		clock_label = _label("0.00 GHz", font_b, 96, TEXT, ui)
		clock_label.position = Vector2(40, H - 140)
		temp_label = _label("0 °C", font_b, 96, TEXT, ui)
		temp_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		temp_label.size = Vector2(440, 120)
		temp_label.position = Vector2(W - 44 - 440, H - 140)
		strip.font_size = 24
		strip.position = Vector2(44, H - 270)
		strip.size = Vector2(W - 88, 120)
	else:
		_scrim(Rect2(0, 0, W, 210), true, 0.72)
		_scrim(Rect2(0, H - 150, W, 150), false, 0.8)
		cap_label = _label("CPU LOAD", font_b, 28, GOLD, ui)
		cap_label.position = Vector2(36, 18)
		load_label = _label("0", font_b, 150, TEXT, ui)
		load_label.position = Vector2(30, 22)
		pct_label = _label("%", font_b, 64, GOLD, ui)
		time_label = _label("00:00", font_b, 64, TEXT, ui)
		time_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		time_label.size = Vector2(300, 80)
		time_label.position = Vector2(W - 36 - 300, 18)
		clock_label = _label("0.00 GHz", font_b, 64, TEXT, ui)
		clock_label.position = Vector2(W - 36 - 300, 92)
		clock_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		clock_label.size = Vector2(300, 80)
		temp_label = _label("0 °C", font_b, 64, TEXT, ui)
		temp_label.position = Vector2(36, H - 92)
		strip.font_size = 20
		strip.position = Vector2(W - 36 - 460, H - 96)
		strip.size = Vector2(460, 80)
	ui.add_child(strip)


func _tint(l: float) -> Color:
	var c: Color
	if l < 0.45:
		c = COOL.lerp(GOLD, smoothstep(0.08, 0.45, l))
	else:
		c = GOLD.lerp(AMBER, smoothstep(0.45, 1.0, l))
	return c.lerp(HOT, heat * smoothstep(0.35, 1.0, l) * 0.75)


func update(delta: float, s: Dictionary) -> void:
	t += delta
	var k := 1.0 - exp(-delta * 3.0)
	cpu_load = lerpf(cpu_load, clampf(float(s.get("cpuLoad", 0.0)) / 100.0, 0.0, 1.0), k)
	var temp := float(s.get("cpuTemp", 50.0))
	heat = lerpf(heat, clampf((temp - 45.0) / 45.0, 0.0, 1.0), k)
	var cl: Array = s.get("coreLoads", [])
	var dl := [0.0, 0.0]
	for i in NT:
		var target := cpu_load
		if i < cl.size():
			target = clampf(float(cl[i]) / 100.0, 0.0, 1.0)
		loads[i] = lerpf(loads[i], target, k)
		dl[i / 16] += loads[i] / 16.0

	# --- towers, beacons, beams ---
	var cols: Array[Color] = []
	for i in NT:
		var l := loads[i]
		var c := _tint(l)
		cols.append(c)
		towers_mm.set_instance_custom_data(i, Color(l, _rand(i, 4), 0.0, 0.0))
		towers_mm.set_instance_color(i, c)
		beacon_phase[i] += delta * TAU * (0.35 + 2.2 * l)
		var pulse := pow(0.5 + 0.5 * sin(beacon_phase[i]), 6.0)
		var bc := c.lerp(Color(1, 0.25, 0.15), 0.35) if l < 0.15 else c
		beacons_mm.set_instance_color(i, Color(bc, 0.35 + 3.0 * pulse * (0.4 + l)))
		var beam := smoothstep(0.55, 0.95, l)
		beams_mm.set_instance_color(i, Color(c, beam * 0.55))
	tower_mat.set_shader_parameter("time_s", t)
	filler_mat.set_shader_parameter("time_s", t)

	# --- Infinity Fabric pulses: alternate directions, speed and brightness follow total load ---
	fabric_phase += delta * (0.04 + 0.5 * cpu_load)
	for ai in arcs.size():
		for pk in 5:
			var u := fposmod(fabric_phase * (1.0 + 0.15 * ai) + pk / 5.0 + ai * 0.13, 1.0)
			if ai % 2 == 1:
				u = 1.0 - u
			var fade := smoothstep(0.0, 0.08, u) * smoothstep(1.0, 0.92, u)
			pulses_mm.set_instance_transform(ai * 5 + pk, Transform3D(Basis.from_scale(Vector3.ONE * (0.9 + 0.8 * cpu_load)), _arc_point(arcs[ai], u)))
			pulses_mm.set_instance_color(ai * 5 + pk, Color(_tint(0.35 + 0.6 * cpu_load), (0.6 + 2.0 * cpu_load) * fade))

	# --- streets ---
	flow += delta * (1.5 + 20.0 * cpu_load)
	traffic_mat.set_shader_parameter("flow", flow)
	traffic_mat.set_shader_parameter("trail", 0.8 + 3.2 * cpu_load)

	var haze := Color(0.20, 0.12, 0.05).lerp(Color(0.32, 0.07, 0.04), heat)
	haze = haze.lerp(Color(0.06, 0.1, 0.16), (1.0 - smoothstep(0.1, 0.4, cpu_load)) * 0.6)
	sky_mat.set_shader_parameter("haze_col", haze)
	sky_mat.set_shader_parameter("time_s", t)
	env.fog_light_color = haze * 0.45
	ground_mat.set_shader_parameter("haze", haze)
	ground_mat.set_shader_parameter("d1_load", dl[0])
	ground_mat.set_shader_parameter("d2_load", dl[1])
	ground_mat.set_shader_parameter("d1_col", _tint(dl[0]))
	ground_mat.set_shader_parameter("d2_col", _tint(dl[1]))

	# --- drone: a slow orbit with breathing radius and altitude ---
	# AIO: the drone faces the city front-on (CCD1 left, CCD2 right, the Infinity Fabric bridges between them,
	# the skyline and sky in the top screen) and drifts in a slow arc, breathing in and out. The 5090-size layout
	# (testing only) orbits all the way round.
	var a := (sin(t * 0.021) * 0.5 + 0.2 * sin(t * 0.0073 + 2.0)) if tall else (t * 0.04 + 0.6)
	var radius := (33.0 if tall else 36.0) + 4.0 * sin(t * 0.06)
	var alt := (13.0 if tall else 9.0) + 2.5 * sin(t * 0.045 + 1.0)
	cam.position = Vector3(sin(a) * radius, alt, cos(a) * radius)
	var look := Vector3(sin(t * 0.03) * 1.5, 1.5 if tall else 3.2, -1.0 if tall else 0.0)
	cam.look_at(look, Vector3.UP)
	dome.position = cam.position

	# --- overlay ---
	load_label.text = "%d" % int(round(cpu_load * 100.0))
	var lw := font_b.get_string_size(load_label.text, HORIZONTAL_ALIGNMENT_LEFT, -1, load_label.get_theme_font_size("font_size")).x
	pct_label.position = load_label.position + Vector2(lw + 6, load_label.get_theme_font_size("font_size") * 0.45)
	var mhz := float(s.get("cpuClock", 0.0))
	clock_label.text = "%.2f GHz" % (mhz / 1000.0)
	temp_label.text = "%d °C" % int(round(temp))
	temp_label.add_theme_color_override("font_color", TEXT.lerp(HOT, smoothstep(80.0, 95.0, temp)))
	time_label.text = str(s.get("time", ""))
	strip.vals = loads
	strip.cols = cols
	strip.queue_redraw()
