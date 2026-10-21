// Thin arc gauge around the pump (TorusMesh, axis = local Y). Lit fraction = value.
shader_type spatial;
render_mode unshaded, cull_back;

uniform vec3 lit_color : source_color = vec3(1.0, 0.7, 0.25);
uniform vec3 dim_color : source_color = vec3(0.10, 0.08, 0.05);
uniform float value = 0.5;
uniform float sweep = 0.75; // fraction of full circle the gauge occupies
varying vec3 lp;

void vertex() { lp = VERTEX; }

void fragment() {
	// angle measured clockwise from bottom-left start
	float a = atan(lp.x, -lp.z) / 6.2831853 + 0.5; // 0..1, 0.5 at -z
	float start = 0.5 - sweep * 0.5;
	float t = (fract(a - start + 1.0)) / sweep; // 0..1 inside gauge
	if (t > 1.0) discard;
	float on = step(t, value);
	// segmented look
	float seg = step(0.18, fract(t * 40.0));
	vec3 c = mix(dim_color, lit_color * 2.2, on) * mix(0.35, 1.0, seg);
	ALBEDO = c;
}
