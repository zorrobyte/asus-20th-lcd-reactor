shader_type spatial;
// Polar gold grid on the reactor floor, a light pool under the core and shock rings expanding at load-driven pace.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

uniform vec3 grid_col : source_color = vec3(0.9, 0.68, 0.27);
uniform vec3 core_col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 1.0;
uniform float wave = 0.0;
uniform float spin = 0.0;
uniform float radius = 9.0;

varying vec3 wpos;

void vertex() {
	wpos = VERTEX;
}

float line(float v, float w) {
	float d = abs(fract(v - 0.5) - 0.5);
	float fw = fwidth(v) * 1.2;
	return 1.0 - smoothstep(w * fw, (w + 1.0) * fw, d);
}

void fragment() {
	vec2 p = wpos.xz;
	float r = length(p);
	float a = atan(p.y, p.x) / TAU + spin;
	float rings = line(r * 1.25, 0.6);
	float spokes = line(a * 36.0, 0.5) * smoothstep(0.8, 1.6, r);
	float fine = line(a * 144.0, 0.3) * smoothstep(3.0, 3.5, r) * (1.0 - smoothstep(4.0, 4.1, r));
	float fade = 1.0 - smoothstep(radius * 0.25, radius, r);
	float grid = max(max(rings, spokes * 0.5), fine * 0.35) * fade;
	float pool = exp(-r * 0.9) * 0.9;
	float w = fract(wave);
	float shock = exp(-pow((r - w * radius) * 2.2, 2.0)) * (1.0 - w) * 0.9;
	vec3 c = grid_col * grid * 0.12 + core_col * (pool * 0.25 + shock * grid * 1.2 + shock * 0.04);
	ALBEDO = c * energy;
}
