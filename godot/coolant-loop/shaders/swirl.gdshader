// Coolant pool seen through the pump's glass top (flat disc / cylinder cap, axis = local Y).
shader_type spatial;
render_mode unshaded, cull_back;

uniform vec3 coolant_color : source_color = vec3(1.0, 0.7, 0.25);
uniform float spin = 0.0; // radians, integrated from pump RPM

varying vec3 lp;
void vertex() { lp = VERTEX; }

void fragment() {
	vec2 p = lp.xz / 0.58;
	float r = length(p);
	float a = atan(p.y, p.x) + spin * 0.6;
	// smooth logarithmic spiral arms
	float arms = 0.5 + 0.5 * cos(a * 4.0 + log(max(r, 0.05)) * 5.0);
	arms = smoothstep(0.35, 1.0, arms);
	float rim = smoothstep(0.80, 1.0, r);
	float core = smoothstep(0.35, 0.0, r);
	vec3 c = coolant_color * (0.05 + 0.30 * arms * smoothstep(0.1, 0.9, r) + 0.8 * rim + 0.22 * core);
	ALBEDO = c;
}
