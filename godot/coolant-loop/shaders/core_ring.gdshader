// Ring of per-core load bars around the pump (QuadMesh facing +z). One radial bar per CPU thread, length = load,
// colour from gold (light) to the coolant's heat colour (busy). Additive over the dark backdrop.
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled;

uniform float cores[32];
uniform int count = 32;
uniform vec3 base_color : source_color = vec3(0.90, 0.71, 0.27);
uniform vec3 heat_color : source_color = vec3(1.0, 0.3, 0.1);
uniform float r0 = 0.80;   // inner radius as a fraction of the quad half-size
uniform float r1 = 0.99;
uniform float spin = 0.0;

void fragment() {
	vec2 p = UV * 2.0 - 1.0;
	p.y = -p.y;
	float r = length(p);
	if (r < r0 - 0.02 || r > r1 + 0.02) discard;
	float a = fract(atan(p.x, p.y) / 6.2831853 + spin);
	float n = float(count);
	float fi = a * n;
	int i = int(floor(fi)) % count;
	float within = fract(fi);
	float aa = fwidth(fi) * 1.2;
	float bar = smoothstep(0.30 - aa, 0.30 + aa, within) * smoothstep(0.70 + aa, 0.70 - aa, within);
	float v = clamp(cores[i], 0.0, 1.0);
	float t = (r - r0) / (r1 - r0);
	float rw = fwidth(t) * 1.2;
	float lit = smoothstep(v + rw, v - rw, t) * smoothstep(-rw, rw, t);
	float track = smoothstep(-rw, rw, t) * smoothstep(1.0 + rw, 1.0 - rw, t);
	vec3 col = mix(base_color, heat_color, smoothstep(0.35, 0.95, v));
	vec3 c = col * lit * (0.45 + 1.1 * t * v) + base_color * 0.06 * track;
	ALBEDO = c * bar;
}
