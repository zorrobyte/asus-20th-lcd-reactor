// Warm air leaving a radiator fan: faint curved streaks wheeling round the hub (QuadMesh facing +z), additive.
// phase is integrated from the fan's RPM on the CPU; strength rises with RPM.
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled;

uniform vec3 tint : source_color = vec3(1.0, 0.7, 0.3);
uniform float phase = 0.0;
uniform float strength = 0.3;

void fragment() {
	vec2 p = UV * 2.0 - 1.0;
	float r = length(p);
	if (r > 1.0) discard;
	float a = atan(p.y, p.x);
	float sw = a * 3.0 + log(max(r, 0.05)) * 4.0 - phase;
	float streak = pow(0.5 + 0.5 * sin(sw), 14.0);
	float ring = smoothstep(0.30, 0.55, r) * smoothstep(1.0, 0.82, r);
	ALBEDO = tint * streak * ring * strength;
}
