shader_type spatial;
// The city floor: dark blocks, streets on a 3.2 grid, the central "Infinity Fabric" avenue between the two
// districts, a gold die outline around each CCD district and a pool of light under each that follows its load.
render_mode unshaded, cull_back;

uniform float pitch = 3.2;
uniform vec4 d1 = vec4(-9.6, 0.0, 6.4, 6.4); // centre xz, half extents
uniform vec4 d2 = vec4(9.6, 0.0, 6.4, 6.4);
uniform vec3 d1_col : source_color = vec3(0.9, 0.7, 0.3);
uniform vec3 d2_col : source_color = vec3(0.9, 0.7, 0.3);
uniform float d1_load = 0.3;
uniform float d2_load = 0.3;
uniform vec3 gold : source_color = vec3(0.9, 0.71, 0.27);
uniform vec3 haze : source_color = vec3(0.2, 0.12, 0.05);
uniform float flow = 0.0;

varying vec3 wpos;

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

float box_line(vec2 p, vec4 d, float w) {
	vec2 q = abs(p - d.xy) - d.zw;
	float dist = abs(max(q.x, q.y));
	return 1.0 - smoothstep(w * 0.5, w * 0.5 + max(fwidth(p.x), 0.02) * 1.5, dist);
}

float in_box(vec2 p, vec4 d) {
	vec2 q = abs(p - d.xy) - d.zw;
	return length(max(q, 0.0));
}

void fragment() {
	vec2 p = wpos.xz;
	float fw = max(fwidth(p.x), fwidth(p.y));
	// streets: the gaps between blocks
	vec2 g = abs(fract(p / pitch + 0.5) - 0.5) * pitch; // distance to the nearest street centre line
	float street = 1.0 - smoothstep(0.42, 0.42 + fw * 1.5, min(g.x, g.y));
	float avenue = 1.0 - smoothstep(2.6, 2.6 + fw * 1.5, abs(p.x));
	float r = length(p);
	vec3 col = vec3(0.002, 0.0024, 0.0035);
	col += vec3(0.004, 0.0045, 0.007) * max(street, avenue);
	// faint lane dashes (fade out where they would shimmer)
	float aa = 1.0 - smoothstep(0.05, 0.25, fw);
	float dash = step(0.5, fract(p.y * 0.7)) * (1.0 - smoothstep(0.03, 0.03 + fw, abs(p.x))) * avenue;
	col += gold * 0.25 * dash * aa;
	float edge = (1.0 - smoothstep(0.05, 0.05 + fw * 1.5, abs(abs(p.x) - 2.6)));
	col += gold * 0.35 * edge * (1.0 - smoothstep(30.0, 60.0, r));

	// pools of light under the districts (the city glow reflecting off wet streets)
	float k1 = in_box(p, d1);
	float k2 = in_box(p, d2);
	col += d1_col * (0.03 + 0.15 * d1_load) * exp(-k1 * 0.35) * (0.5 + street);
	col += d2_col * (0.03 + 0.15 * d2_load) * exp(-k2 * 0.35) * (0.5 + street);
	// gold die outlines
	col += gold * 0.9 * (box_line(p, d1 + vec4(0, 0, 0.6, 0.6), 0.08) + box_line(p, d2 + vec4(0, 0, 0.6, 0.6), 0.08));
	// city haze glow toward the centre
	col += haze * 0.25 * exp(-r * 0.05);
	ALBEDO = col;
}
