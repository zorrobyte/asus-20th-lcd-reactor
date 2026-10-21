// Aluminium fin stack. Glows from inside with heat: an orange-to-gold glow rising up the fins, strongest at
// the GPU die, with slow upward flowing streaks.
shader_type spatial;
render_mode cull_disabled;

uniform float heat = 0.0;
uniform float flow = 0.0;      // advanced from GDScript so the speed can follow power
uniform float die_x = -0.15;

varying vec3 lp;
void vertex() { lp = VERTEX; }

float h2(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float n2(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(h2(i), h2(i + vec2(1, 0)), f.x), mix(h2(i + vec2(0, 1)), h2(i + vec2(1, 1)), f.x), f.y);
}

void fragment() {
	float hx = exp(-pow((lp.x - die_x) / 1.1, 2.0));
	float vy = smoothstep(-0.75, 0.75, lp.y);
	float streak = n2(vec2(lp.x * 7.0, lp.y * 2.5 - flow)) * 0.6 + n2(vec2(lp.x * 19.0, lp.y * 5.0 - flow * 1.7)) * 0.4;
	float h = clamp(heat, 0.0, 1.0);
	float glow = pow(h, 2.0) * 1.4 * (0.35 + 0.65 * hx) * (0.45 + 0.55 * vy) * (0.35 + 1.0 * streak);
	vec3 hot = mix(vec3(1.0, 0.16, 0.02), vec3(1.0, 0.42, 0.09), h);
	float depth = smoothstep(-0.3, 0.17, abs(lp.z + 0.075) * 2.0 - 0.27); // the edges catch the light
	// fake occlusion: deep inside the stack (between plates) is dark, the outer edges are lit
	float ao = max(smoothstep(0.54, 0.695, abs(lp.y)), smoothstep(0.17, 0.25, abs(lp.z + 0.075)));
	ALBEDO = vec3(0.06, 0.062, 0.068) * (0.3 + 0.7 * depth) * (0.15 + 0.85 * ao);
	METALLIC = 0.5;
	ROUGHNESS = 0.5;
	SPECULAR = 0.5 * (0.2 + 0.8 * ao);
	// fin edges glow brighter than the faces between them, so the stack reads as fins, not a slab
	float edge = max(smoothstep(0.64, 0.695, abs(lp.y)), smoothstep(0.2, 0.25, abs(lp.z + 0.075)));
	glow *= 0.35 + 0.65 * edge;
	float ends = smoothstep(1.74, 1.58, abs(lp.x));
	EMISSION = (hot * glow * 1.5 * (0.3 + 0.7 * depth) + hot * 0.04 * h) * ends;
}
