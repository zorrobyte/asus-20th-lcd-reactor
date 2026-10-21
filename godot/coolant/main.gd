extends Node
## Coolant-loop prototype: renders a procedural AIO cutaway offscreen (SubViewport) on the
## AMD iGPU, driven by sensor JSON on TCP 127.0.0.1:47031 (or a built-in demo), reads each
## frame back, splits it into the two Ryujin screen halves and JPEG-encodes them.
## Optional: streams frames to a client listening on 127.0.0.1:47030, saves frames to disk.
##
## User args (after "--"):  --size=WxH --out=WxH --fps=N --quality=0.85 --bench=SECONDS
##   --save-frames=DIR --save-every=N --demo-period=60 --demo-at=T --no-stream --no-encode
##   --preview --msaa=0|2|4 --allow-any-gpu --quit-after-frames=N

const DESIGN_W := 2240.0
const DESIGN_H := 2160.0
const IN_PORT := 47031
const OUT_PORT := 47030

# ---------------------------------------------------------------- options
var opt := {
	"size": Vector2i(1120, 1080),
	"out": Vector2i(1120, 1080),
	"fps": 23,
	"quality": 0.85,
	"bench": 0.0,
	"save_frames": "",
	"save_every": 1,
	"demo_period": 60.0,
	"demo_at": 0.0,
	"stream": true,
	"encode": true,
	"preview": false,
	"msaa": 2,
	"allow_any_gpu": false,
	"quit_after_frames": 0,
	"minimize": false,
	"sync_readback": false,
	"offscreen": true,     # park the tiny window off-desktop (default)
	"no_root_draw": true,  # root viewport never renders/presents (default)
}

# ---------------------------------------------------------------- sensor state
var target := {"cpuTemp": 40.0, "pumpRpm": 2000.0, "fanRpm": [900.0, 900.0, 900.0], "cpuLoad": 0.05}
var cpu_temp := 40.0
var pump_rpm := 2000.0
var fan_rpm := [900.0, 900.0, 900.0]
var cpu_load := 0.05
var last_input_ms := -100000
var demo_t := 0.0

# ---------------------------------------------------------------- scene refs
var vp: SubViewport
var cam_pivot: Node3D
var camera: Camera3D
var coolant_mats: Array[ShaderMaterial] = []
var swirl_mat: ShaderMaterial
var gauge_mat: ShaderMaterial
var fin_mat: ShaderMaterial
var fan_rotors: Array[Node3D] = []
var fan_blur_mats: Array[StandardMaterial3D] = []
var impeller: Node3D
var pump_light: OmniLight3D
var lbl := {}
var flow_offset := 0.0
var pump_spin := 0.0
var t := 0.0
var quitting := false

# ---------------------------------------------------------------- io
var server := TCPServer.new()
var in_clients: Array = []   # [StreamPeerTCP, String buffer]
var out_peer: StreamPeerTCP = null
var out_retry_ms := 0

# ---------------------------------------------------------------- stats
var frame_no := 0
var st_frames := 0
var st_readback := 0.0
var st_scale := 0.0
var st_encode := 0.0
var st_bytes := 0
var st_t0 := 0
var all_frames := 0
var all_readback := 0.0
var all_scale := 0.0
var all_encode := 0.0
var all_bytes := 0
var bench_t0 := 0
var warm_frames := 30


func _ready() -> void:
	_parse_args()
	var adapter := RenderingServer.get_video_adapter_name()
	var vendor := RenderingServer.get_video_adapter_vendor()
	print("[coolant] Godot ", Engine.get_version_info().string)
	print("[coolant] adapter: '%s' vendor: '%s' api: %s" % [adapter, vendor, RenderingServer.get_video_adapter_api_version()])
	var lower := (adapter + " " + vendor).to_lower()
	if not opt.allow_any_gpu and (lower.find("nvidia") >= 0 or lower.find("geforce") >= 0 or not (lower.find("amd") >= 0 or lower.find("radeon") >= 0 or lower.find("ati") >= 0)):
		printerr("[coolant] REFUSING to render on '%s' - expected the AMD Radeon iGPU. Pass --gpu-index N (see run.ps1)." % adapter)
		get_tree().quit(2)
		return

	Engine.max_fps = int(opt.fps)
	if opt.minimize:
		# NOTE: Godot stops drawing entirely while every window is minimized - don't use for output.
		DisplayServer.window_set_mode(DisplayServer.WINDOW_MODE_MINIMIZED)
	if opt.offscreen:
		# keep the (tiny) window "visible" to Godot but park it outside the desktop
		DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_BORDERLESS, true)
		DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_NO_FOCUS, true)
		DisplayServer.window_set_size(Vector2i(64, 64))
		DisplayServer.window_set_position(Vector2i(-20000, -20000))
	if opt.no_root_draw:
		# don't render/blit the root viewport; only the offscreen SubViewport renders
		RenderingServer.viewport_set_update_mode(get_tree().root.get_viewport_rid(), RenderingServer.VIEWPORT_UPDATE_DISABLED)
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	demo_t = float(opt.demo_at)

	_build_viewport()
	_build_scene()
	_build_overlay()

	var err := server.listen(IN_PORT, "127.0.0.1")
	print("[coolant] input  tcp://127.0.0.1:%d  %s" % [IN_PORT, "listening" if err == OK else "listen failed: %d" % err])
	print("[coolant] output tcp://127.0.0.1:%d  %s" % [OUT_PORT, "client mode (connects when a listener exists)" if opt.stream else "disabled"])
	print("[coolant] render %dx%d -> out %dx%d (2 x %dx%d JPEG q%.2f) fps cap %d" % [
		opt.size.x, opt.size.y, opt.out.x, opt.out.y, opt.out.x, opt.out.y / 2, opt.quality, opt.fps])
	if opt.save_frames != "":
		DirAccess.make_dir_recursive_absolute(opt.save_frames)
	RenderingServer.frame_post_draw.connect(_on_frame_post_draw)
	st_t0 = Time.get_ticks_msec()
	bench_t0 = Time.get_ticks_msec()


func _parse_args() -> void:
	for a in OS.get_cmdline_user_args():
		var kv: PackedStringArray = a.trim_prefix("--").split("=", true, 1)
		var k := kv[0].replace("-", "_")
		var v := kv[1] if kv.size() > 1 else ""
		match k:
			"size", "out":
				var p := v.split("x")
				opt[k] = Vector2i(int(p[0]), int(p[1]))
			"fps", "save_every", "msaa", "quit_after_frames":
				opt[k] = int(v)
			"quality", "bench", "demo_period", "demo_at":
				opt[k] = float(v)
			"save_frames":
				opt[k] = v
			"no_stream":
				opt.stream = false
			"no_encode":
				opt.encode = false
			"preview":
				opt.preview = true
				opt.offscreen = false
				opt.no_root_draw = false
			"allow_any_gpu":
				opt.allow_any_gpu = true
			"minimize":
				opt.minimize = true
			"sync_readback":
				opt.sync_readback = true
			"offscreen":
				opt.offscreen = true
			"no_root_draw":
				opt.no_root_draw = true


# ================================================================= scene construction
func _build_viewport() -> void:
	vp = SubViewport.new()
	vp.size = opt.size
	vp.own_world_3d = true
	vp.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	vp.transparent_bg = false
	vp.msaa_3d = {0: Viewport.MSAA_DISABLED, 2: Viewport.MSAA_2X, 4: Viewport.MSAA_4X}.get(int(opt.msaa), Viewport.MSAA_2X)
	vp.use_debanding = true
	add_child(vp)
	if opt.preview:
		var tr := TextureRect.new()
		tr.texture = vp.get_texture()
		tr.expand_mode = TextureRect.EXPAND_IGNORE_SIZE
		tr.stretch_mode = TextureRect.STRETCH_KEEP_ASPECT_CENTERED
		tr.set_anchors_preset(Control.PRESET_FULL_RECT)
		add_child(tr)
	else:
		var l := Label.new()
		l.text = "coolant renderer\n(offscreen)"
		add_child(l)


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


func _coolant_mat(dir := 1.0, intensity := 1.0) -> ShaderMaterial:
	var m := ShaderMaterial.new()
	m.shader = preload("res://shaders/coolant.gdshader")
	m.set_shader_parameter("dir", dir)
	m.set_shader_parameter("intensity", intensity)
	coolant_mats.append(m)
	return m


func _mi(parent: Node, mesh: Mesh, mat: Material, pos := Vector3.ZERO, rot_deg := Vector3.ZERO) -> MeshInstance3D:
	var n := MeshInstance3D.new()
	n.mesh = mesh
	n.material_override = mat
	n.position = pos
	n.rotation_degrees = rot_deg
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


func _build_scene() -> void:
	var root := Node3D.new()
	vp.add_child(root)

	# --- environment
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color(0.0, 0.0, 0.0)
	var sky := Sky.new()
	var skym := ShaderMaterial.new()
	skym.shader = preload("res://shaders/studio_sky.gdshader")
	sky.sky_material = skym
	sky.radiance_size = Sky.RADIANCE_SIZE_128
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
	root.add_child(we)

	# --- camera (slow orbit around the scene centre)
	cam_pivot = Node3D.new()
	root.add_child(cam_pivot)
	camera = Camera3D.new()
	camera.fov = 40.0
	camera.keep_aspect = Camera3D.KEEP_HEIGHT
	camera.position = Vector3(0, 0.0, 7.6)
	camera.near = 0.5
	camera.far = 40.0
	cam_pivot.add_child(camera)
	camera.current = true

	# --- lights
	var key := DirectionalLight3D.new()
	key.rotation_degrees = Vector3(-42, -28, 0)
	key.light_color = Color(1.0, 0.93, 0.82)
	key.light_energy = 1.1
	key.shadow_enabled = false
	root.add_child(key)
	var fill := DirectionalLight3D.new()
	fill.rotation_degrees = Vector3(-10, 140, 0)
	fill.light_color = Color(1.0, 0.75, 0.4)
	fill.light_energy = 0.9
	root.add_child(fill)
	for sx in [-1.0, 1.0]:
		var rim := OmniLight3D.new()
		rim.position = Vector3(3.2 * sx, 2.6, -1.2)
		rim.light_color = Color(1.0, 0.78, 0.42)
		rim.light_energy = 4.0
		rim.omni_range = 6.0
		root.add_child(rim)
	pump_light = OmniLight3D.new()
	pump_light.position = Vector3(0, -1.2, 1.1)
	pump_light.light_energy = 1.6
	pump_light.omni_range = 2.6
	root.add_child(pump_light)

	# --- backdrop
	var bd := ShaderMaterial.new()
	bd.shader = preload("res://shaders/backdrop.gdshader")
	var plane := PlaneMesh.new()
	plane.size = Vector2(16, 12)
	plane.orientation = PlaneMesh.FACE_Z
	_mi(root, plane, bd, Vector3(0, 0, -2.2))

	_build_radiator(root)
	_build_pump(root)
	_build_tubes(root)


func _build_radiator(root: Node3D) -> void:
	var rad := Node3D.new()
	rad.position = Vector3(0, 1.08, 0)
	root.add_child(rad)
	var black := _brushed(Color(0.035, 0.034, 0.033), 0.38, 0.85, 40.0, 0.4)
	var gold := _brushed(Color(1.0, 0.76, 0.36), 0.30, 1.0, 60.0, 0.6)
	fin_mat = ShaderMaterial.new()
	fin_mat.shader = preload("res://shaders/fins.gdshader")
	_mi(rad, _box(Vector3(3.62, 1.12, 0.22)), fin_mat)
	# end tanks
	for sx in [-1.0, 1.0]:
		_mi(rad, _box(Vector3(0.26, 1.28, 0.30)), black, Vector3(1.94 * sx, 0, 0))
		_mi(rad, _box(Vector3(0.022, 1.12, 0.01)), gold, Vector3(1.94 * sx - 0.07 * sx, 0, 0.152))
		_mi(rad, _box(Vector3(0.05, 0.62, 0.012)), _coolant_mat(1.0, 1.4), Vector3(1.94 * sx + 0.03 * sx, 0, 0.152))
		# port on the bottom of each tank
		_mi(rad, _cyl(0.11, 0.16), gold, Vector3(1.94 * sx, -0.70, 0.0))
		_mi(rad, _cyl(0.125, 0.04), black, Vector3(1.94 * sx, -0.78, 0.0))
	# rails + gold pinlines
	for sy in [-1.0, 1.0]:
		_mi(rad, _box(Vector3(3.62, 0.06, 0.30)), black, Vector3(0, 0.59 * sy, 0))
		_mi(rad, _box(Vector3(3.62, 0.012, 0.006)), gold, Vector3(0, 0.575 * sy, 0.153))
	# fans
	var frame_mat := _brushed(Color(0.02, 0.02, 0.02), 0.45, 0.6, 30.0, 0.2)
	var blade_mat := _std(Color(0.07, 0.062, 0.05), 0.55, 0.28)
	blade_mat.rim_enabled = true
	blade_mat.rim = 0.4
	var ring_mat := _brushed(Color(1.0, 0.76, 0.36), 0.25, 1.0, 60.0, 0.6)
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
		_mi(fan, _torus(0.535, 0.56), ring_mat, Vector3(0, 0, 0.07), Vector3(90, 0, 0))
		var rotor := Node3D.new()
		rotor.position = Vector3(0, 0, 0.02)
		fan.add_child(rotor)
		fan_rotors.append(rotor)
		_mi(rotor, _cyl(0.17, 0.12), frame_mat, Vector3.ZERO, Vector3(90, 0, 0))
		_mi(rotor, _cyl(0.11, 0.012), ring_mat, Vector3(0, 0, 0.062), Vector3(90, 0, 0))
		for b in 9:
			var piv := Node3D.new()
			piv.rotation_degrees = Vector3(0, 0, b * 40.0)
			rotor.add_child(piv)
			_mi(piv, _box(Vector3(0.36, 0.19, 0.012)), blade_mat, Vector3(0.345, 0, 0), Vector3(32, 0, -8))
		# motion-blur disc: fades in with RPM
		var bm := StandardMaterial3D.new()
		bm.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		bm.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
		bm.albedo_color = Color(0.06, 0.055, 0.05, 0.0)
		fan_blur_mats.append(bm)
		_mi(rotor, _cyl(0.53, 0.004), bm, Vector3(0, 0, 0.03), Vector3(90, 0, 0))


func _build_pump(root: Node3D) -> void:
	var pump := Node3D.new()
	pump.position = Vector3(0, -1.30, 0.15)
	root.add_child(pump)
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
	# load gauge ring
	gauge_mat = ShaderMaterial.new()
	gauge_mat.shader = preload("res://shaders/gauge.gdshader")
	_mi(pump, _torus(0.78, 0.81, 128), gauge_mat, Vector3(0, 0, 0.08), face)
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
			# parallel transport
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


func _build_tubes(root: Node3D) -> void:
	var glass := _glass(0.09)
	for sx in [-1.0, 1.0]:
		var c := Curve3D.new()
		# from pump fitting (top of pump) up to radiator end-tank port
		c.add_point(Vector3(0.30 * sx, -0.46, 0.15), Vector3.ZERO, Vector3(0, 0.55, 0.30))
		c.add_point(Vector3(1.94 * sx, 0.30, 0.0), Vector3(0, -0.75, 0.25), Vector3.ZERO)
		# one tube flows up (pump -> rad), the other flows down (rad -> pump)
		var dir := 1.0 if sx > 0 else -1.0
		_mi(root, _tube_mesh(c, 0.052, 16), _coolant_mat(dir, 1.35))
		_mi(root, _tube_mesh(c, 0.085, 28), glass)


# ================================================================= overlay
func _font(weight: int, width: float, spacing := 0) -> FontVariation:
	var sf := SystemFont.new()
	sf.font_names = PackedStringArray(["Bahnschrift", "Arial Narrow", "Segoe UI"])
	sf.antialiasing = TextServer.FONT_ANTIALIASING_GRAY
	sf.hinting = TextServer.HINTING_LIGHT
	sf.subpixel_positioning = TextServer.SUBPIXEL_POSITIONING_DISABLED
	var fv := FontVariation.new()
	fv.base_font = sf
	fv.variation_opentype = {TextServerManager.get_primary_interface().name_to_tag("wdth"): width, TextServerManager.get_primary_interface().name_to_tag("wght"): weight}
	fv.spacing_glyph = int(round(spacing * vp.size.x / DESIGN_W))
	return fv


func _label(parent: Control, font: Font, size_px: float, col: Color, pos: Vector2, align := HORIZONTAL_ALIGNMENT_LEFT, w := 900.0) -> Label:
	var s := vp.size.x / DESIGN_W
	var l := Label.new()
	var ls := LabelSettings.new()
	ls.font = font
	ls.font_size = int(round(size_px * s))
	ls.font_color = col
	ls.line_spacing = 0
	l.label_settings = ls
	l.horizontal_alignment = align
	l.position = pos * s
	l.size = Vector2(w * s, size_px * 1.3 * s)
	parent.add_child(l)
	return l


func _rect(parent: Control, col: Color, pos: Vector2, sz: Vector2) -> ColorRect:
	var s := vp.size.x / DESIGN_W
	var r := ColorRect.new()
	r.color = col
	r.position = pos * s
	r.size = Vector2(maxf(1.0, sz.x * s), maxf(1.0, sz.y * s))
	parent.add_child(r)
	return r


func _build_overlay() -> void:
	var layer := CanvasLayer.new()
	vp.add_child(layer)
	var ui := Control.new()
	ui.set_anchors_preset(Control.PRESET_FULL_RECT)
	ui.mouse_filter = Control.MOUSE_FILTER_IGNORE
	layer.add_child(ui)
	var f_val := _font(600, 75.0)
	var f_cap := _font(500, 80.0, 6)
	var gold := Color(0.86, 0.67, 0.34)
	var white := Color(1.0, 0.95, 0.87)
	var dim := Color(0.55, 0.43, 0.24)
	# ---- top screen: header strip
	lbl.title = _label(ui, f_cap, 50, gold, Vector2(120, 70), HORIZONTAL_ALIGNMENT_LEFT, 900)
	lbl.title.text = "COOLANT LOOP"
	lbl.fan_cap = _label(ui, f_cap, 50, gold, Vector2(1220, 70), HORIZONTAL_ALIGNMENT_RIGHT, 900)
	lbl.fan_cap.text = "FANS  RPM"
	lbl.fan_val = _label(ui, f_val, 120, white, Vector2(1220, 118), HORIZONTAL_ALIGNMENT_RIGHT, 900)
	# ---- bottom screen: CPU temp (left), pump rpm (right)
	lbl.cpu_cap = _label(ui, f_cap, 56, gold, Vector2(120, 1430), HORIZONTAL_ALIGNMENT_LEFT, 700)
	lbl.cpu_cap.text = "CPU"
	lbl.cpu_val = _label(ui, f_val, 300, white, Vector2(108, 1480), HORIZONTAL_ALIGNMENT_LEFT, 700)
	_rect(ui, dim, Vector2(120, 1880), Vector2(560, 3))
	lbl.cpu_sub = _label(ui, f_cap, 50, gold, Vector2(120, 1905), HORIZONTAL_ALIGNMENT_LEFT, 700)
	lbl.pump_cap = _label(ui, f_cap, 56, gold, Vector2(1420, 1430), HORIZONTAL_ALIGNMENT_RIGHT, 700)
	lbl.pump_cap.text = "PUMP"
	lbl.pump_val = _label(ui, f_val, 300, white, Vector2(1432, 1480), HORIZONTAL_ALIGNMENT_RIGHT, 700)
	_rect(ui, dim, Vector2(1560, 1880), Vector2(560, 3))
	lbl.pump_sub = _label(ui, f_cap, 50, gold, Vector2(1420, 1905), HORIZONTAL_ALIGNMENT_RIGHT, 700)
	lbl.pump_sub.text = "RPM"


# ================================================================= per-frame update
func _process(delta: float) -> void:
	t += delta
	_poll_input()
	_update_values(delta)
	_apply_values(delta)


func _poll_input() -> void:
	while server.is_connection_available():
		var p := server.take_connection()
		in_clients.append([p, ""])
		print("[coolant] input client connected")
	for c in in_clients.duplicate():
		var p: StreamPeerTCP = c[0]
		p.poll()
		if p.get_status() != StreamPeerTCP.STATUS_CONNECTED:
			in_clients.erase(c)
			print("[coolant] input client disconnected")
			continue
		var n := p.get_available_bytes()
		if n <= 0:
			continue
		var res: Array = p.get_data(n)
		if res[0] != OK:
			continue
		c[1] += (res[1] as PackedByteArray).get_string_from_utf8()
		var lines: PackedStringArray = (c[1] as String).split("\n")
		c[1] = lines[lines.size() - 1]
		for i in lines.size() - 1:
			var line := lines[i].strip_edges()
			if line == "":
				continue
			var d = JSON.parse_string(line)
			if typeof(d) != TYPE_DICTIONARY:
				continue
			for k in ["cpuTemp", "pumpRpm", "cpuLoad"]:
				if d.has(k):
					target[k] = float(d[k])
			if d.has("fanRpm") and typeof(d.fanRpm) == TYPE_ARRAY and d.fanRpm.size() > 0:
				target.fanRpm = d.fanRpm.map(func(x): return float(x))
			last_input_ms = Time.get_ticks_msec()


func _demo() -> void:
	var p := float(opt.demo_period)
	var u := 0.5 - 0.5 * cos(TAU * demo_t / p)   # idle -> load -> idle
	u = u * u * (3.0 - 2.0 * u)
	var wob := sin(demo_t * 1.7) * 0.5 + sin(demo_t * 4.1) * 0.3
	target.cpuTemp = 36.0 + u * 52.0 + wob
	target.cpuLoad = clampf(0.04 + u * 0.92 + wob * 0.01, 0.0, 1.0)
	target.pumpRpm = 1700.0 + u * 1300.0
	target.fanRpm = [650.0 + u * 1350.0, 660.0 + u * 1330.0, 640.0 + u * 1370.0]


func _update_values(delta: float) -> void:
	var live := Time.get_ticks_msec() - last_input_ms < 3000
	if not live:
		demo_t += delta
		_demo()
	var k := 1.0 - exp(-delta * 4.0)
	cpu_temp = lerpf(cpu_temp, target.cpuTemp, k)
	cpu_load = lerpf(cpu_load, clampf(target.cpuLoad if target.cpuLoad <= 1.0 else target.cpuLoad / 100.0, 0.0, 1.0), k)
	pump_rpm = lerpf(pump_rpm, target.pumpRpm, k)
	var tf: Array = target.fanRpm
	for i in 3:
		fan_rpm[i] = lerpf(fan_rpm[i], float(tf[i % tf.size()]), k)


func _coolant_color(temp: float) -> Color:
	# gold (cool) -> amber -> red (hot)
	var x := clampf((temp - 40.0) / 45.0, 0.0, 1.0)
	var cold := Color(1.0, 0.60, 0.17)
	var mid := Color(1.0, 0.36, 0.07)
	var hot := Color(1.0, 0.10, 0.05)
	return cold.lerp(mid, x * 2.0) if x < 0.5 else mid.lerp(hot, (x - 0.5) * 2.0)


func _apply_values(delta: float) -> void:
	var col := _coolant_color(cpu_temp)
	flow_offset += delta * pump_rpm / 1000.0
	pump_spin += delta * pump_rpm / 3000.0 * TAU * 0.35
	for m in coolant_mats:
		m.set_shader_parameter("coolant_color", col)
		m.set_shader_parameter("flow_offset", flow_offset)
	swirl_mat.set_shader_parameter("coolant_color", col)
	swirl_mat.set_shader_parameter("spin", pump_spin)
	fin_mat.set_shader_parameter("coolant_color", col)
	gauge_mat.set_shader_parameter("lit_color", col)
	gauge_mat.set_shader_parameter("value", cpu_load)
	pump_light.light_color = col
	impeller.rotation.z = -pump_spin
	# Visual fan speed is scaled down so 9 blades never strobe at ~23 fps output:
	# 2000 rpm -> ~1.1 rev/s (< half a blade pitch per frame).
	for i in 3:
		fan_rotors[i].rotation.z -= delta * fan_rpm[i] / 2000.0 * 1.1 * TAU
		var a := clampf((fan_rpm[i] - 600.0) / 1800.0, 0.0, 1.0)
		fan_blur_mats[i].albedo_color.a = 0.10 + 0.35 * a
	# gentle camera orbit
	cam_pivot.rotation.y = deg_to_rad(11.0) * sin(t * TAU / 40.0)
	cam_pivot.rotation.x = deg_to_rad(-3.0) + deg_to_rad(2.0) * sin(t * TAU / 29.0)
	# overlay text
	var fan_avg: float = (fan_rpm[0] + fan_rpm[1] + fan_rpm[2]) / 3.0
	lbl.cpu_val.text = "%d°" %int(round(cpu_temp))
	lbl.cpu_sub.text = "LOAD  %d%%" % int(round(cpu_load * 100.0))
	lbl.pump_val.text = "%d" % int(round(pump_rpm))
	lbl.fan_val.text = "%d" % int(round(fan_avg))
	lbl.cpu_val.label_settings.font_color = Color(1.0, 0.95, 0.87).lerp(col.lightened(0.15), 0.35)


# ================================================================= readback / encode / output
func _on_frame_post_draw() -> void:
	if opt.sync_readback:
		var t0 := Time.get_ticks_usec()
		var img := vp.get_texture().get_image()   # stalls until the GPU has finished the frame
		_process_frame(img, (Time.get_ticks_usec() - t0) / 1000.0)
	else:
		# async readback (Godot >= 4.4): GPU->CPU copy completes a frame or two later, no stall
		var rd := RenderingServer.get_rendering_device()
		var tex := RenderingServer.texture_get_rd_texture(vp.get_texture().get_rid())
		var t0 := Time.get_ticks_usec()
		var sz: Vector2i = vp.size
		rd.texture_get_data_async(tex, 0, func(data: PackedByteArray):
			var img := Image.create_from_data(sz.x, sz.y, false, Image.FORMAT_RGBA8, data)
			_process_frame(img, (Time.get_ticks_usec() - t0) / 1000.0))


func _process_frame(img: Image, readback_ms: float) -> void:
	frame_no += 1
	var t1 := Time.get_ticks_usec()
	if img.get_size() != opt.out:
		img.resize(opt.out.x, opt.out.y, Image.INTERPOLATE_BILINEAR)
	if img.get_format() != Image.FORMAT_RGB8:
		img.convert(Image.FORMAT_RGB8)
	var t2 := Time.get_ticks_usec()
	var halves: Array[PackedByteArray] = []
	if opt.encode:
		var hh: int = opt.out.y / 2
		for h in 2:
			var part := img.get_region(Rect2i(0, h * hh, opt.out.x, hh))
			halves.append(part.save_jpg_to_buffer(opt.quality))
	var t3 := Time.get_ticks_usec()
	var nbytes := 0
	for b in halves:
		nbytes += b.size()
	_record_stats(readback_ms, (t2 - t1) / 1000.0, (t3 - t2) / 1000.0, nbytes)
	if opt.stream and halves.size() == 2:
		_stream(halves)
	if opt.save_frames != "" and halves.size() == 2 and frame_no % int(opt.save_every) == 0:
		var base: String = opt.save_frames.path_join("%05d" % (frame_no / int(opt.save_every)))
		for h in 2:
			var f := FileAccess.open(base + ("_top.jpg" if h == 0 else "_bot.jpg"), FileAccess.WRITE)
			if f:
				f.store_buffer(halves[h])
				f.close()
	if int(opt.quit_after_frames) > 0 and frame_no == int(opt.quit_after_frames):
		_print_summary()
		_request_quit()


func _stream(halves: Array[PackedByteArray]) -> void:
	# Protocol (little-endian), per frame, per screen half:
	#   u32 magic 'RJF1' | u8 screen (0=top,1=bottom) | u32 frame number | u32 jpeg length | jpeg bytes
	var now := Time.get_ticks_msec()
	if out_peer == null:
		if now < out_retry_ms:
			return
		out_retry_ms = now + 2000
		out_peer = StreamPeerTCP.new()
		out_peer.set_no_delay(true)
		if out_peer.connect_to_host("127.0.0.1", OUT_PORT) != OK:
			out_peer = null
		return
	out_peer.poll()
	var st := out_peer.get_status()
	if st == StreamPeerTCP.STATUS_CONNECTING:
		return
	if st != StreamPeerTCP.STATUS_CONNECTED:
		out_peer = null
		return
	for h in 2:
		var hdr := StreamPeerBuffer.new()
		hdr.big_endian = false
		hdr.put_data("RJF1".to_ascii_buffer())
		hdr.put_u8(h)
		hdr.put_u32(frame_no)
		hdr.put_u32(halves[h].size())
		if out_peer.put_data(hdr.data_array) != OK or out_peer.put_data(halves[h]) != OK:
			out_peer = null
			return


func _record_stats(rb: float, sc: float, enc: float, nbytes: int) -> void:
	st_frames += 1
	st_readback += rb
	st_scale += sc
	st_encode += enc
	st_bytes += nbytes
	if frame_no > warm_frames:
		if all_frames == 0:
			bench_t0 = Time.get_ticks_msec()
		all_frames += 1
		all_readback += rb
		all_scale += sc
		all_encode += enc
		all_bytes += nbytes
	var now := Time.get_ticks_msec()
	if now - st_t0 >= 2000:
		var secs := (now - st_t0) / 1000.0
		print("[coolant] fps %.1f | readback %.2f ms | scale+cvt %.2f ms | jpeg x2 %.2f ms | %.0f KB/frame | temp %.1f load %.0f%% pump %.0f fan %.0f | %s" % [
			st_frames / secs, st_readback / st_frames, st_scale / st_frames, st_encode / st_frames,
			st_bytes / 1024.0 / st_frames, cpu_temp, cpu_load * 100.0, pump_rpm, fan_rpm[0],
			"LIVE" if Time.get_ticks_msec() - last_input_ms < 3000 else "DEMO"])
		st_t0 = now
		st_frames = 0
		st_readback = 0.0
		st_scale = 0.0
		st_encode = 0.0
		st_bytes = 0
	if float(opt.bench) > 0.0 and all_frames > 0 and (now - bench_t0) / 1000.0 >= float(opt.bench):
		_print_summary()
		opt.bench = 0.0
		_request_quit()


func _print_summary() -> void:
	var secs := maxf(0.001, (Time.get_ticks_msec() - bench_t0) / 1000.0)
	if all_frames == 0:
		return
	print("[coolant] SUMMARY render %dx%d: %d frames in %.1fs = %.2f fps | readback %.2f ms | scale+cvt %.2f ms | jpeg x2 %.2f ms | %.0f KB/frame" % [
		opt.size.x, opt.size.y, all_frames, secs, all_frames / secs, all_readback / all_frames,
		all_scale / all_frames, all_encode / all_frames, all_bytes / 1024.0 / all_frames])

func _request_quit() -> void:
	# Let in-flight async readbacks complete before shutting down (quitting with a pending
	# texture_get_data_async callback crashes on exit).
	if quitting:
		return
	quitting = true
	if RenderingServer.frame_post_draw.is_connected(_on_frame_post_draw):
		RenderingServer.frame_post_draw.disconnect(_on_frame_post_draw)
	for i in 6:
		await get_tree().process_frame
	vp.render_target_update_mode = SubViewport.UPDATE_DISABLED
	await get_tree().process_frame
	get_tree().quit()
