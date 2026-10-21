// Card shroud (mode 0) and backplate (mode 1): black brushed metal with Edition 20 gold accents.
// Everything is computed from the box's local position, so no UVs are needed. Fan holes are discarded.
shader_type spatial;
render_mode cull_back;

uniform int mode = 0;
uniform vec3 fan_x = vec3(-1.04, 0.0, 1.04);
uniform float hole_r = 0.47;
uniform vec2 half_size = vec2(1.7, 0.71);
uniform vec3 gold : source_color = vec3(1.0, 0.74, 0.30);
uniform float bar_glow = 1.0;   // top light bar
uniform float heat = 0.0;
uniform float bar_z = 0.0;      // z of the top light bar's centre line

varying vec3 lp;
varying vec3 ln;

void vertex() {
	lp = VERTEX;
	ln = NORMAL;
}

float h1(float n) { return fract(sin(n * 12.9898) * 43758.5453); }
float n1(float x) {
	float i = floor(x);
	float f = fract(x);
	f = f * f * (3.0 - 2.0 * f);
	return mix(h1(i), h1(i + 1.0), f);
}
float line(float d, float w) { return 1.0 - smoothstep(w * 0.5, w * 0.5 + 0.003, abs(d)); }
float sdbox(vec2 p, vec2 b, float r) {
	vec2 q = abs(p) - b + r;
	return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

void fragment() {
	vec2 p = lp.xy;
	bool face = abs(ln.z) > 0.5;
	bool top = ln.y > 0.5;
	float g = 0.0;      // gold mask
	float em = 0.0;     // emissive gold
	float dark = 0.0;   // recessed darker panel
	vec3 extra = vec3(0.0);

	// brushed streaks run along the card
	float n = n1(p.y * 900.0 + (face ? 0.0 : lp.z * 900.0)) * 0.55 + n1(p.y * 3100.0 + 7.0) * 0.45;

	if (mode == 0 && abs(ln.z) > 0.25 && abs(ln.z) < 0.92) {
		// chamfers: polished gold edges that catch the light as the card drifts
		g = 1.0;
	} else if (face && mode == 0) {
		float dmin = 10.0;
		for (int i = 0; i < 3; i++) dmin = min(dmin, length(p - vec2(fan_x[i], 0.0)));
		if (dmin < hole_r) discard;
		// fine gold hairline just outside the raised fan collars
		g = max(g, line(dmin - hole_r - 0.135, 0.004));
		// diagonal accent strokes on the end plates
		if (abs(p.x) > 1.6 && lp.z > 0.43) {
			float s = fract((abs(p.x) + p.y * 0.55) * 11.0);
			g = max(g, step(0.84, s) * 0.9);
		}
		// angular two-tone facets: the panel is split along a diagonal into lighter / darker brushed areas
		dark = step(0.0, p.y * 1.0 - p.x * 0.35 + 0.1 * sign(p.x)) * 0.6;
	} else if (face && mode == 1) {
		// backplate: flow-through cutout near the far end
		float cut = sdbox(p - vec2(1.12, 0.0), vec2(0.42, 0.52), 0.12);
		if (cut < 0.0) discard;
		g = max(g, line(cut - 0.03, 0.012));
		float e = sdbox(p, half_size - vec2(0.04), 0.06);
		g = max(g, line(e, 0.007));
		// long diagonal gold sweep lines
		float d1 = p.x * 0.42 + p.y;
		float inside = step(p.x, 0.55) * step(e, -0.02);
		g = max(g, line(d1 + 0.35, 0.010) * inside);
		g = max(g, line(d1 + 0.42, 0.004) * inside);
		g = max(g, line(d1 - 0.45, 0.004) * inside);
	} else if (mode == 2 && abs(ln.x) > 0.5) {
		// end cap: gold frame and horizontal exhaust slits that glow with heat
		vec2 q = vec2(lp.z, lp.y);
		float e = sdbox(q, half_size - vec2(0.03), 0.04);
		g = max(g, line(e, 0.008));
		float rows = fract(q.y * 7.0);
		float slit = step(abs(q.x), half_size.x - 0.09) * step(abs(q.y), half_size.y - 0.12)
			* smoothstep(0.30, 0.36, rows) * smoothstep(0.70, 0.64, rows);
		dark = slit;
		em = 0.0;
		extra = vec3(1.0, 0.32, 0.06) * slit * heat * heat * 0.9;
	} else if (top && mode == 0) {
		// light bar along the top edge
		em = line(lp.z - bar_z, 0.026) * step(abs(p.x), 1.5);
		g = max(g, line(abs(lp.z - bar_z) - 0.045, 0.005));
	}

	vec3 black = vec3(0.028, 0.027, 0.03) * (0.85 + 0.3 * n) * (1.0 - 0.4 * dark);
	vec3 gcol = gold * (0.9 + 0.2 * n);
	ALBEDO = mix(black, gcol, g);
	METALLIC = mix(0.75, 1.0, g);
	ROUGHNESS = clamp(mix(0.38 + 0.16 * (n - 0.5) + 0.1 * dark, 0.22 + 0.1 * (n - 0.5), g), 0.05, 1.0);
	EMISSION = gold * em * bar_glow * 1.3 + vec3(1.0, 0.45, 0.12) * em * heat * 1.5 + extra;
}
