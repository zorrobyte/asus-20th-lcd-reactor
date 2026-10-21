shader_type spatial;
// The galactic core: a camera-facing glow whose brightness follows GPU power, flattened along the disk.
render_mode unshaded, blend_add, depth_draw_never, depth_test_disabled, cull_disabled, shadows_disabled, fog_disabled;

uniform vec3 tint = vec3(1.0, 0.75, 0.35);
uniform float power = 1.0;
uniform float flatten = 0.5;   // 0 = round, 1 = very flat (from camera elevation)
uniform float roll = 0.0;      // screen angle of the disk's major axis
uniform float pulse = 0.0;

void vertex() {
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
}

void fragment() {
	vec2 q = UV * 2.0 - 1.0;
	float c = cos(roll), s = sin(roll);
	q = vec2(c * q.x + s * q.y, -s * q.x + c * q.y);
	vec2 qe = vec2(q.x, q.y / max(1.0 - 0.6 * flatten, 0.25));
	float d2 = dot(qe, qe);
	float r2 = dot(q, q);
	float halo = exp(-d2 * 3.5) * 0.30 + exp(-d2 * 12.0) * 0.6 + exp(-d2 * 40.0) * 0.9;
	float nucleus = exp(-r2 * 260.0) * 3.5;
	float a = (halo + nucleus) * (1.0 - smoothstep(0.75, 1.0, r2));
	vec3 col = mix(tint, vec3(1.0, 0.97, 0.9), clamp(nucleus * 0.4, 0.0, 1.0));
	ALBEDO = col * a * power * (1.0 + 0.06 * pulse);
}
