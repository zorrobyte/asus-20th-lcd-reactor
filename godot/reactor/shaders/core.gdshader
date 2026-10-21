shader_type spatial;
// The reactor's inner core: a churning emissive sphere, white-hot in the middle, coloured at the limb.
render_mode unshaded, cull_back, fog_disabled;
#include "res://shaders/noise.gdshaderinc"

uniform vec3 hot_col : source_color = vec3(1.0, 0.95, 0.85);
uniform vec3 rim_col : source_color = vec3(1.0, 0.62, 0.18);
uniform float energy = 3.0;
uniform float t = 0.0;

varying vec3 obj;

void vertex() {
	obj = VERTEX;
}

void fragment() {
	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	vec3 p = normalize(obj) * 2.2;
	float n = rh_fbm(p + vec3(0.0, t * 0.7, t * 0.35));
	float m = rh_fbm(p * 2.3 - vec3(t * 0.5, t * 0.2, 0.0));
	// granulation cells, like a stellar surface
	float cells = smoothstep(0.35, 0.8, n) * (0.6 + 0.8 * m);
	vec3 c = mix(rim_col, hot_col, pow(facing, 1.5));
	c *= 0.55 + 1.1 * cells;
	ALBEDO = c * energy * (0.8 + 0.4 * facing);
}
