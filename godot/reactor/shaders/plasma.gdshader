shader_type spatial;
// Translucent plasma shell around the core: ridged, flowing filaments, brighter toward the silhouette.
render_mode unshaded, blend_add, depth_draw_never, cull_back, fog_disabled;
#include "res://shaders/noise.gdshaderinc"

uniform vec3 col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 1.5;
uniform float t = 0.0;
uniform float scale = 2.0;

varying vec3 obj;

void vertex() {
	obj = VERTEX;
}

void fragment() {
	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	vec3 p = normalize(obj) * scale;
	float n = rh_fbm(p + vec3(t * 0.4, -t * 0.6, t * 0.25));
	float ridge = 1.0 - abs(n * 2.0 - 1.0);
	ridge = pow(ridge, 6.0);
	float limb = pow(1.0 - facing, 1.6);
	float body = 0.25 + 0.75 * limb;
	ALBEDO = col * energy * (ridge * body * 1.6 + limb * 0.35);
}
