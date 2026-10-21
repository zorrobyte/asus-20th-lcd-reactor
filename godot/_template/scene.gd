extends Node3D
## The scene itself. main.gd adds this node to an offscreen SubViewport of the render size and calls:
##   build(size)          once: create the camera, lights, meshes, materials, UI ...
##   update(delta, s)     every frame: animate from the readings `s` (see main.gd; read them with s.get(key, default))
## Size is 1120x540 on the RTX 5090 panel and 1120x1080 on the AIO pair (top screen above bottom, with a
## physical gap at the middle row: keep text off it). Pick the layout from size.y > size.x * 0.75.
## Design for small, dense screens seen from a metre away: big readable numbers, the black-and-gold Edition 20
## palette (gold #E5B544, text #F4F2EE, cool #3FC1FF, hot #FF3B30, background near-black), dark backgrounds
## (OLED), motion everywhere so nothing burns in. Use the bundled fonts (the PC renderer's typeface):
## load("res://fonts/BarlowSemiCondensed-Bold.ttf") / -SemiBold.ttf as a FontFile.

var size: Vector2i
var ring: MeshInstance3D
var temp_label: Label
var spin := 0.0


func build(view_size: Vector2i) -> void:
	size = view_size
	var env := WorldEnvironment.new()
	env.environment = Environment.new()
	env.environment.background_mode = Environment.BG_COLOR
	env.environment.background_color = Color(0.024, 0.024, 0.035)
	env.environment.glow_enabled = true
	add_child(env)

	var cam := Camera3D.new()
	cam.position = Vector3(0, 0, 4)
	add_child(cam)
	var light := DirectionalLight3D.new()
	light.rotation_degrees = Vector3(-40, 30, 0)
	add_child(light)

	ring = MeshInstance3D.new()
	var torus := TorusMesh.new()
	torus.inner_radius = 0.8
	torus.outer_radius = 1.1
	ring.mesh = torus
	var mat := StandardMaterial3D.new()
	mat.albedo_color = Color("E5B544")
	mat.metallic = 1.0
	mat.roughness = 0.25
	ring.material_override = mat
	add_child(ring)

	# 2D overlay inside the same SubViewport.
	var ui := CanvasLayer.new()
	add_child(ui)
	temp_label = Label.new()
	temp_label.add_theme_font_size_override("font_size", int(size.y * 0.12))
	temp_label.add_theme_color_override("font_color", Color("F4F2EE"))
	temp_label.position = Vector2(size.x * 0.05, size.y * 0.05)
	ui.add_child(temp_label)


func update(delta: float, s: Dictionary) -> void:
	var load := float(s.get("cpuLoad", 0.0)) / 100.0
	spin += delta * (0.3 + 2.5 * load)
	ring.rotation = Vector3(spin * 0.7, spin, 0)
	temp_label.text = "CPU %d°" % int(round(float(s.get("cpuTemp", 0.0))))
