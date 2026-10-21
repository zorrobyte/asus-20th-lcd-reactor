extends Node3D
## Galaxy: a spiral galaxy of GPU particles at a slow-orbiting cinematic angle.
##   GPU load        -> rotation speed and spiral-arm brightness
##   GPU power       -> brightness of the core glow
##   GPU temperature -> star colours: blue-white (cool) -> gold -> red (hot)
##   network traffic -> new stars igniting along the arms
##   game FPS        -> twin jets from the core (and FPS replaces the clock in the overlay)
## Layout: 1120x540 (RTX 5090 panel) or 1120x1080 (AIO pair: two screens with a gap at y=540, no text crosses it).

const GOLD := Color("E5B544")
const TEXT := Color("F4F2EE")
const DIM := Color(0.62, 0.58, 0.50)
const BG := Color(0.0, 0.0, 0.0)

const STARS := 52000
const DUST := 420
const SKY := 2200

var size: Vector2i
var tall := false
var cam: Camera3D
var galaxy_mats: Array[ShaderMaterial] = []
var births: GPUParticles3D
var births_mat: ShaderMaterial
var jet: GPUParticles3D
var jet_mat: ShaderMaterial
var core_mat: ShaderMaterial
var star_draw: ShaderMaterial

var font_bold: FontFile
var font_semi: FontFile
var load_lbl: RichTextLabel
var temp_lbl: RichTextLabel
var power_lbl: RichTextLabel
var right_lbl: RichTextLabel
var caps: Array[Label] = []
var lines: Array[ColorRect] = []
var load_track: ColorRect
var load_bar: ColorRect

# Smoothed readings.
var gload := 0.3
var temp := 50.0
var power := 150.0
var fps_s := 0.0
var net := 0.0
var phase := 0.0
var orbit := 0.0
var clock := 0.0


func build(view_size: Vector2i) -> void:
	size = view_size
	tall = size.y > size.x * 0.75
	font_bold = load("res://fonts/BarlowSemiCondensed-Bold.ttf")
	font_semi = load("res://fonts/BarlowSemiCondensed-SemiBold.ttf")

	var we := WorldEnvironment.new()
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = BG
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_white = 5.0
	env.glow_enabled = true
	env.glow_intensity = 0.6
	env.glow_strength = 1.0
	env.glow_bloom = 0.0
	env.glow_hdr_threshold = 1.0
	env.glow_blend_mode = Environment.GLOW_BLEND_MODE_SCREEN
	env.set_glow_level(0, 0.0)
	env.set_glow_level(1, 0.5)
	env.set_glow_level(2, 0.6)
	env.set_glow_level(3, 0.8)
	env.set_glow_level(4, 0.6)
	env.set_glow_level(5, 0.3)
	we.environment = env
	add_child(we)

	cam = Camera3D.new()
	cam.fov = 38.0 if not tall else 46.0
	cam.near = 0.05
	cam.far = 200.0
	add_child(cam)

	star_draw = _sprite_mat(0, 1.0)
	var quad := QuadMesh.new()
	quad.size = Vector2(2, 2)
	quad.material = star_draw

	add_child(_field(2, SKY, quad))
	var dust_quad := QuadMesh.new()
	dust_quad.size = Vector2(2, 2)
	var dust_mat := _sprite_mat(1, 1.0)
	dust_mat.set_shader_parameter("puff", _puff_texture())
	dust_quad.material = dust_mat
	add_child(_field(1, DUST, dust_quad))
	add_child(_field(0, STARS, quad))

	# Core glow.
	var core := MeshInstance3D.new()
	var cq := QuadMesh.new()
	cq.size = Vector2(3.2, 3.2)
	core_mat = ShaderMaterial.new()
	core_mat.shader = preload("res://shaders/core.gdshader")
	cq.material = core_mat
	core.mesh = cq
	core.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	core.extra_cull_margin = 10.0
	add_child(core)

	# Star births (network).
	births = GPUParticles3D.new()
	births.amount = 260
	births.lifetime = 2.6
	births.fixed_fps = 0
	births.interpolate = false
	births.local_coords = true
	births.visibility_aabb = AABB(Vector3(-5, -2, -5), Vector3(10, 4, 10))
	births_mat = ShaderMaterial.new()
	births_mat.shader = preload("res://shaders/births.gdshader")
	births.process_material = births_mat
	births.draw_pass_1 = quad
	births.amount_ratio = 0.0
	add_child(births)

	# Core jets (game running).
	jet = GPUParticles3D.new()
	jet.amount = 2400
	jet.lifetime = 1.1
	jet.fixed_fps = 0
	jet.interpolate = false
	jet.local_coords = true
	jet.visibility_aabb = AABB(Vector3(-4, -6, -4), Vector3(8, 12, 8))
	jet_mat = ShaderMaterial.new()
	jet_mat.shader = preload("res://shaders/jet.gdshader")
	jet.process_material = jet_mat
	jet.draw_pass_1 = quad
	jet.amount_ratio = 0.0
	jet.emitting = false
	add_child(jet)

	_build_ui()


func _sprite_mat(style: int, intensity: float) -> ShaderMaterial:
	var m := ShaderMaterial.new()
	m.shader = preload("res://shaders/sprite.gdshader")
	m.set_shader_parameter("style", style)
	m.set_shader_parameter("intensity", intensity)
	return m


## A soft cloudy puff for the nebula dust, made once: fractal noise faded to zero at the rim.
func _puff_texture() -> ImageTexture:
	var n := 96
	var noise := FastNoiseLite.new()
	noise.noise_type = FastNoiseLite.TYPE_SIMPLEX
	noise.fractal_octaves = 4
	noise.frequency = 0.035
	noise.seed = 20
	var img := Image.create(n, n, false, Image.FORMAT_L8)
	for y in n:
		for x in n:
			var q := Vector2(x + 0.5, y + 0.5) / n * 2.0 - Vector2.ONE
			var d2 := q.length_squared()
			var v := noise.get_noise_2d(x, y) * 0.5 + 0.5
			var a := exp(-d2 * 2.6) * smoothstep(0.30, 0.80, v) * (1.0 - smoothstep(0.55, 1.0, d2))
			img.set_pixel(x, y, Color(a, a, a))
	return ImageTexture.create_from_image(img)


func _field(mode: int, count: int, mesh: Mesh) -> GPUParticles3D:
	var p := GPUParticles3D.new()
	p.amount = count
	p.lifetime = 3600.0
	p.explosiveness = 1.0
	p.fixed_fps = 0
	p.interpolate = false
	p.local_coords = true
	p.visibility_aabb = AABB(Vector3(-70, -70, -70), Vector3(140, 140, 140))
	var m := ShaderMaterial.new()
	m.shader = preload("res://shaders/galaxy.gdshader")
	m.set_shader_parameter("mode", mode)
	p.process_material = m
	p.draw_pass_1 = mesh
	galaxy_mats.append(m)
	return p


# ---------------------------------------------------------------- overlay

func _rich(px: int) -> RichTextLabel:
	var r := RichTextLabel.new()
	r.bbcode_enabled = true
	r.fit_content = true
	r.autowrap_mode = TextServer.AUTOWRAP_OFF
	r.scroll_active = false
	r.clip_contents = false
	r.add_theme_font_override("normal_font", font_bold)
	r.add_theme_font_override("bold_font", font_semi)
	r.add_theme_font_size_override("normal_font_size", px)
	r.add_theme_font_size_override("bold_font_size", px)
	r.add_theme_color_override("default_color", TEXT)
	r.add_theme_constant_override("outline_size", max(4, px / 26))
	r.add_theme_color_override("font_outline_color", Color(0, 0, 0, 0.85))
	r.add_theme_constant_override("line_separation", 0)
	r.mouse_filter = Control.MOUSE_FILTER_IGNORE
	return r


func _cap(ui: CanvasLayer, text: String, pos: Vector2, px: int, w := 0.0, align := HORIZONTAL_ALIGNMENT_LEFT) -> Label:
	var l := Label.new()
	l.text = text
	l.add_theme_font_override("font", font_semi)
	l.add_theme_font_size_override("font_size", px)
	l.add_theme_color_override("font_color", GOLD)
	l.add_theme_constant_override("outline_size", 6)
	l.add_theme_color_override("font_outline_color", Color(0, 0, 0, 0.85))
	l.position = pos
	if w > 0.0:
		l.size = Vector2(w, px * 1.3)
		l.horizontal_alignment = align
	ui.add_child(l)
	caps.append(l)
	return l


func _line(ui: CanvasLayer, rect: Rect2, alpha := 0.7) -> void:
	var c := ColorRect.new()
	c.color = Color(GOLD, alpha)
	c.position = rect.position
	c.size = rect.size
	ui.add_child(c)
	lines.append(c)


func _bar(ui: CanvasLayer, rect: Rect2, col: Color) -> ColorRect:
	var c := ColorRect.new()
	c.color = col
	c.position = rect.position
	c.size = rect.size
	ui.add_child(c)
	return c


func _build_ui() -> void:
	var ui := CanvasLayer.new()
	add_child(ui)
	if not tall:
		# 1120x540: numbers in a left column, clock top right, galaxy centre-right.
		var x := 52.0
		_cap(ui, "G P U   L O A D", Vector2(x, 34), 26)
		load_lbl = _rich(150)
		load_lbl.position = Vector2(x - 6, 52)
		ui.add_child(load_lbl)
		load_track = _bar(ui, Rect2(x, 236, 300, 4), Color(GOLD, 0.22))
		load_bar = _bar(ui, Rect2(x, 236, 300, 4), GOLD)
		_line(ui, Rect2(x, 372, 56, 3), 0.9)
		_cap(ui, "T E M P", Vector2(x, 388), 24)
		temp_lbl = _rich(84)
		temp_lbl.position = Vector2(x - 3, 410)
		ui.add_child(temp_lbl)
		_line(ui, Rect2(x + 200, 372, 56, 3), 0.9)
		_cap(ui, "P O W E R", Vector2(x + 200, 388), 24)
		power_lbl = _rich(84)
		power_lbl.position = Vector2(x + 197, 410)
		ui.add_child(power_lbl)
		right_lbl = _rich(64)
		right_lbl.position = Vector2(size.x - 52 - 300, 34)
		right_lbl.size = Vector2(300, 80)
		right_lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		ui.add_child(right_lbl)
	else:
		# 1120x1080: galaxy on the top screen, numbers on the bottom screen (nothing crosses y=540).
		right_lbl = _rich(64)
		right_lbl.position = Vector2(size.x - 52 - 300, 30)
		right_lbl.size = Vector2(300, 80)
		right_lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
		ui.add_child(right_lbl)
		_cap(ui, "G P U   L O A D", Vector2(0, 600), 28, size.x, HORIZONTAL_ALIGNMENT_CENTER)
		load_lbl = _rich(210)
		load_lbl.position = Vector2(0, 622)
		load_lbl.size = Vector2(size.x, 240)
		load_lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
		ui.add_child(load_lbl)
		var col_w := 360.0
		_cap(ui, "T E M P", Vector2(size.x * 0.5 - col_w - 20, 890), 26, col_w, HORIZONTAL_ALIGNMENT_CENTER)
		temp_lbl = _rich(100)
		temp_lbl.position = Vector2(size.x * 0.5 - col_w - 20, 912)
		temp_lbl.size = Vector2(col_w, 120)
		temp_lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
		ui.add_child(temp_lbl)
		_cap(ui, "P O W E R", Vector2(size.x * 0.5 + 20, 890), 26, col_w, HORIZONTAL_ALIGNMENT_CENTER)
		power_lbl = _rich(100)
		power_lbl.position = Vector2(size.x * 0.5 + 20, 912)
		power_lbl.size = Vector2(col_w, 120)
		power_lbl.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
		ui.add_child(power_lbl)
		_line(ui, Rect2(size.x * 0.5 - 1, 900, 2, 120))


func _val(v: String, unit: String, unit_px: int) -> String:
	return "%s[color=#E5B544][font_size=%d]%s[/font_size][/color]" % [v, unit_px, unit]


# ---------------------------------------------------------------- frame

func update(delta: float, s: Dictionary) -> void:
	var k := 1.0 - exp(-delta * 2.5)
	gload = lerpf(gload, clampf(float(s.get("gpuLoad", 0.0)) / 100.0, 0.0, 1.0), k)
	temp = lerpf(temp, float(s.get("gpuTemp", 45.0)), k)
	power = lerpf(power, float(s.get("gpuPower", 60.0)), k)
	var fps := float(s.get("fps", 0.0))
	var gaming := fps > 0.5
	fps_s = lerpf(fps_s, fps, k) if gaming else lerpf(fps_s, 0.0, k)
	var bps := float(s.get("netDown", 0.0)) + float(s.get("netUp", 0.0))
	net = lerpf(net, clampf((log(maxf(bps, 1.0)) / log(10.0) - 4.0) / 3.5, 0.0, 1.0), k)

	clock += delta
	phase = fmod(phase + delta * (0.03 + 0.32 * gload), TAU)
	orbit += delta * 0.035

	var heat := clampf((temp - 35.0) / 45.0, 0.0, 1.0)
	var arm_gain := 0.45 + 0.85 * gload
	for m in galaxy_mats:
		m.set_shader_parameter("phase", phase)
		m.set_shader_parameter("arm_gain", arm_gain)
		m.set_shader_parameter("heat", heat)
		m.set_shader_parameter("twinkle", fmod(clock, 1000.0))
	births_mat.set_shader_parameter("phase", phase)
	births_mat.set_shader_parameter("heat", heat)
	births.amount_ratio = 0.08 + 0.92 * net
	jet_mat.set_shader_parameter("heat", heat)
	jet_mat.set_shader_parameter("speed", 1.2 + 1.0 * clampf(fps_s / 165.0, 0.0, 1.0))
	jet.emitting = fps_s > 3.0
	jet.amount_ratio = clampf(fps_s / 60.0, 0.15, 1.0)

	# Camera: slow orbit, breathing elevation.
	var elev := deg_to_rad(40.0 + 9.0 * sin(clock * 0.021))
	var dist := (9.0 if not tall else 9.6) + 0.35 * sin(clock * 0.017 + 1.0)
	var az := orbit
	cam.position = Vector3(cos(az) * cos(elev), sin(elev), sin(az) * cos(elev)) * dist
	cam.look_at(Vector3.ZERO, Vector3.UP)
	if not tall:
		cam.h_offset = -1.5
		cam.v_offset = -0.1
	else:
		cam.h_offset = 0.0
		cam.v_offset = -2.0

	var p_t := clampf((power - 30.0) / 570.0, 0.0, 1.0)
	core_mat.set_shader_parameter("power", 0.3 + 2.2 * p_t)
	core_mat.set_shader_parameter("tint", _heat_color(heat + 0.1))
	core_mat.set_shader_parameter("flatten", 1.0 - sin(elev))
	core_mat.set_shader_parameter("pulse", sin(clock * 2.0))

	# Overlay.
	if load_bar != null:
		load_bar.size.x = maxf(4.0, load_track.size.x * gload)
	var big := 150 if not tall else 210
	load_lbl.text = _val("%d" % int(round(gload * 100.0)), "%", int(big * 0.5))
	var tcol := _temp_hex(temp)
	temp_lbl.text = "[color=%s]%d[/color]%s" % [tcol, int(round(temp)), "[color=#E5B544][font_size=%d]°C[/font_size][/color]" % int(temp_lbl.get_theme_font_size("normal_font_size") * 0.55)]
	power_lbl.text = _val("%d" % int(round(power)), " W", int(power_lbl.get_theme_font_size("normal_font_size") * 0.55))
	var rpx := right_lbl.get_theme_font_size("normal_font_size")
	if gaming:
		right_lbl.text = "[right]%s[/right]" % _val("%d" % int(round(fps)), " FPS", int(rpx * 0.5))
	else:
		right_lbl.text = "[right]%s[/right]" % String(s.get("time", ""))


func _heat_color(t: float) -> Vector3:
	var c0 := Vector3(0.50, 0.70, 1.00)
	var c1 := Vector3(0.95, 0.94, 1.00)
	var c2 := Vector3(1.00, 0.70, 0.25)
	var c3 := Vector3(1.00, 0.22, 0.12)
	t = clampf(t, 0.0, 1.0)
	if t < 0.38:
		return c0.lerp(c1, t / 0.38)
	if t < 0.62:
		return c1.lerp(c2, (t - 0.38) / 0.24)
	return c2.lerp(c3, (t - 0.62) / 0.38)


func _temp_hex(c: float) -> String:
	if c >= 80.0:
		return "#FF3B30"
	if c <= 45.0:
		return "#3FC1FF"
	return "#F4F2EE"
