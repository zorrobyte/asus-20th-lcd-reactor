shader_type spatial;
// Camera-facing glow and soft light shafts around the core: fakes a volumetric haze cheaply.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled, shadows_disabled;
#include "res://shaders/noise.gdshaderinc"

uniform vec3 col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 1.0;
uniform float t = 0.0;
uniform float rays = 0.5;

void vertex() {
	// billboard
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
}

void fragment() {
	vec2 q = UV * 2.0 - 1.0;
	float r = length(q);
	float a = atan(q.y, q.x);
	float glow = exp(-r * 5.0) * 1.2 + exp(-r * 2.2) * 0.35;
	float shafts = rh_noise(vec3(cos(a) * 3.0, sin(a) * 3.0, t * 0.15)) * rh_noise(vec3(cos(a) * 7.0, sin(a) * 7.0, t * 0.2 + 5.0));
	shafts = pow(shafts, 1.5) * exp(-r * 2.8) * rays;
	float edge = smoothstep(1.0, 0.7, r);
	ALBEDO = col * energy * (glow + shafts * 1.6) * edge;
}
