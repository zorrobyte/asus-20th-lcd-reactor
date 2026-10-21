shader_type spatial;
// The injector column through the core: a soft energy cylinder with packets flowing along it.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled, shadows_disabled;

uniform vec3 col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 1.0;
uniform float flow = 0.0;
uniform float half_len = 4.0;

varying vec3 obj;

void vertex() {
	obj = VERTEX;
}

void fragment() {
	float facing = clamp(abs(dot(NORMAL, VIEW)), 0.0, 1.0);
	float y = obj.y;
	float ends = smoothstep(half_len, half_len * 0.35, abs(y));
	float packets = pow(0.5 + 0.5 * sin(abs(y) * 6.0 - flow * 8.0), 8.0);
	float body = pow(facing, 2.0);
	ALBEDO = col * energy * ends * body * (0.25 + 1.4 * packets);
}
