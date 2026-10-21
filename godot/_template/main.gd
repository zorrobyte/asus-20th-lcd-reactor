extends Node
## Rog20 Godot scene host: the plumbing every Godot scene shares. Don't edit this per scene; the scene itself is
## scene.gd (build() and update()). Copy the whole _template folder to start a new scene.
##
## Renders scene.gd offscreen in a SubViewport on the AMD Radeon iGPU (it refuses any other adapter, so the
## RTX 5090 is never used) and streams the frames to the Rog20Monitor engine, which shows them as a scene.
##
## User args (after "--"):
##   --port=N            engine link: connect to 127.0.0.1:N, read JSON readings lines, send frames
##                       ("RGF2" | u32 width | u32 height | u32 length | raw RGBA8 pixels, little-endian).
##                       Quits when the engine goes away.
##   --size=WxH          render size (the engine passes 1120x540 for the 5090 panel, 1120x1080 for the AIO pair)
##   --fps=N             frame rate cap (24)
##   --png=DIR --frames=N [--every=K]   offline preview: save N frames as PNG, one every K frames (6), then quit.
##                       Without --port it uses demo readings.
##   --allow-any-gpu     testing only

var opt := {"port": 0, "size": Vector2i(1120, 540), "fps": 24, "quality": 0.85, "png": "", "frames": 0,
	"every": 6, "allow_any_gpu": false}

## Latest readings (see Rog20Monitor GodotHost.ReadingsJson): cpuTemp, cpuLoad (0-100), cpuPower, cpuClock (MHz),
## ccd1, ccd2, gpuTemp, gpuLoad, gpuPower, gpuClock, gpuMemTemp, vramUsedGb, vramTotalGb, pumpRpm, fanRpm[3],
## gpuFanRpm[], coreLoads[32], ramUsedGb, ramTotalGb, netDown, netUp (bytes/s), fps (game), time ("HH:mm").
## Unavailable values are absent, so always read them with s.get(key, default).
var s := {}

var vp: SubViewport
var scene: Node
var peer: StreamPeerTCP = null
var was_connected := false
var started_ms := 0
var in_buf := ""
var last_input_ms := -100000
var frame_no := 0
var saved := 0
var t := 0.0
var quitting := false


func _ready() -> void:
	_parse_args()
	var adapter := RenderingServer.get_video_adapter_name()
	var lower := (adapter + " " + RenderingServer.get_video_adapter_vendor()).to_lower()
	print("[rog20] adapter: '%s'" % adapter)
	if not opt.allow_any_gpu and (lower.contains("nvidia") or lower.contains("geforce") or not (lower.contains("amd") or lower.contains("radeon"))):
		printerr("[rog20] REFUSING to render on '%s': expected the AMD Radeon iGPU (pass --gpu-index N)" % adapter)
		get_tree().quit(2)
		return

	Engine.max_fps = int(opt.fps)
	# A tiny borderless window parked off the desktop; only the SubViewport renders.
	DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_BORDERLESS, true)
	DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_NO_FOCUS, true)
	DisplayServer.window_set_size(Vector2i(64, 64))
	DisplayServer.window_set_position(Vector2i(-20000, -20000))
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	RenderingServer.viewport_set_update_mode(get_tree().root.get_viewport_rid(), RenderingServer.VIEWPORT_UPDATE_DISABLED)

	vp = SubViewport.new()
	vp.size = opt.size
	vp.own_world_3d = true
	vp.transparent_bg = false
	vp.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	vp.msaa_3d = Viewport.MSAA_2X
	vp.msaa_2d = Viewport.MSAA_2X
	vp.use_debanding = true
	add_child(vp)

	s = _demo(0.0)
	scene = load("res://scene.gd").new()
	vp.add_child(scene)
	scene.build(opt.size)

	if int(opt.port) > 0:
		peer = StreamPeerTCP.new()
		peer.connect_to_host("127.0.0.1", int(opt.port))
	if opt.png != "":
		DirAccess.make_dir_recursive_absolute(opt.png)
	started_ms = Time.get_ticks_msec()
	RenderingServer.frame_post_draw.connect(_on_frame_post_draw)


func _parse_args() -> void:
	for a in OS.get_cmdline_user_args():
		var kv: PackedStringArray = a.trim_prefix("--").split("=", true, 1)
		var k := kv[0].replace("-", "_")
		var v := kv[1] if kv.size() > 1 else ""
		match k:
			"size":
				var p := v.split("x")
				opt.size = Vector2i(int(p[0]), int(p[1]))
			"port", "fps", "frames", "every":
				opt[k] = int(v)
			"quality":
				opt.quality = float(v)
			"png":
				opt.png = v
			"allow_any_gpu":
				opt.allow_any_gpu = true


func _process(delta: float) -> void:
	t += delta
	_poll_link()
	if Time.get_ticks_msec() - last_input_ms > 3000:
		s = _demo(t)
	scene.update(delta, s)


func _poll_link() -> void:
	if peer == null:
		return
	peer.poll()
	var st := peer.get_status()
	if st == StreamPeerTCP.STATUS_CONNECTED:
		if not was_connected:
			peer.set_no_delay(true)
		was_connected = true
		var n := peer.get_available_bytes()
		if n > 0:
			var res: Array = peer.get_data(n)
			if res[0] == OK:
				in_buf += (res[1] as PackedByteArray).get_string_from_utf8()
				var lines := in_buf.split("\n")
				in_buf = lines[lines.size() - 1]
				for i in lines.size() - 1:
					var d = JSON.parse_string(lines[i])
					if typeof(d) == TYPE_DICTIONARY:
						var clean := {}
						for key in d:
							if d[key] != null:
								clean[key] = d[key]
						s = clean
						last_input_ms = Time.get_ticks_msec()
	elif (was_connected and st != StreamPeerTCP.STATUS_CONNECTING) or (not was_connected and Time.get_ticks_msec() - started_ms > 10000):
		_quit("engine link closed")


func _on_frame_post_draw() -> void:
	if quitting:
		return
	frame_no += 1
	if opt.png != "":
		if frame_no % int(opt.every) == 0 and saved < int(opt.frames):
			var img := vp.get_texture().get_image()
			img.save_png(opt.png.path_join("%04d.png" % saved))
			saved += 1
			if saved >= int(opt.frames):
				_quit("saved %d frames" % saved)
		return
	if peer == null or peer.get_status() != StreamPeerTCP.STATUS_CONNECTED:
		return
	# Async readback: the GPU->CPU copy completes a frame or two later without stalling rendering.
	var rd := RenderingServer.get_rendering_device()
	var tex := RenderingServer.texture_get_rd_texture(vp.get_texture().get_rid())
	var sz: Vector2i = vp.size
	rd.texture_get_data_async(tex, 0, func(data: PackedByteArray):
		if quitting or peer == null or peer.get_status() != StreamPeerTCP.STATUS_CONNECTED:
			return
		# Raw RGBA8 straight from the readback: no encode here, no decode in the engine (~100 MB/s on loopback).
		var hdr := StreamPeerBuffer.new()
		hdr.big_endian = false
		hdr.put_data("RGF2".to_ascii_buffer())
		hdr.put_u32(sz.x)
		hdr.put_u32(sz.y)
		hdr.put_u32(data.size())
		if peer.put_data(hdr.data_array) != OK or peer.put_data(data) != OK:
			_quit("engine link write failed"))


func _quit(why: String) -> void:
	if quitting:
		return
	quitting = true
	print("[rog20] quitting: ", why)
	get_tree().quit()


## Plausible moving readings for offline previews and before the engine's first line.
func _demo(time: float) -> Dictionary:
	var w := func(period: float, phase := 0.0) -> float: return 0.5 + 0.5 * sin(time * TAU / period + phase)
	var cpu_load: float = 12.0 + 40.0 * w.call(31.0, 1.0)
	var gpu_load: float = 25.0 + 60.0 * w.call(47.0)
	var cores := []
	for i in 32:
		cores.append(clampf(cpu_load * (0.3 + 1.4 * w.call(7.0 + i % 11, i)), 0.0, 100.0))
	return {
		"cpuTemp": 48.0 + 24.0 * w.call(37.0, 1.0), "cpuLoad": cpu_load, "cpuPower": 45.0 + 1.4 * cpu_load,
		"cpuClock": 4700.0 + 700.0 * w.call(19.0), "ccd1": 46.0 + 24.0 * w.call(37.0, 1.2), "ccd2": 42.0 + 20.0 * w.call(37.0, 1.5),
		"gpuTemp": 44.0 + 22.0 * w.call(53.0), "gpuLoad": gpu_load, "gpuPower": 90.0 + 3.8 * gpu_load,
		"gpuClock": 2310.0 + 400.0 * w.call(23.0), "gpuMemTemp": 56.0 + 20.0 * w.call(61.0),
		"vramUsedGb": 6.0 + 9.0 * w.call(97.0), "vramTotalGb": 31.8,
		"pumpRpm": 2780.0 + 60.0 * w.call(17.0), "fanRpm": [980.0 + 300.0 * w.call(41.0), 990.0 + 300.0 * w.call(41.0, 0.2), 975.0 + 300.0 * w.call(41.0, 0.4)],
		"gpuFanRpm": [1180.0 + 600.0 * w.call(29.0), 1190.0 + 600.0 * w.call(29.0)], "coreLoads": cores,
		"ramUsedGb": 27.0 + 9.0 * w.call(83.0), "ramTotalGb": 95.6,
		"netDown": 2.0e6 * w.call(13.0) * w.call(5.0, 2.0), "netUp": 2.0e5 * w.call(11.0, 1.0),
		"time": Time.get_time_string_from_system().substr(0, 5),
	}
