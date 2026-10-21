// Flat additive glows: a soft pool of gold light under the card (mode 0) and the fans' motion blur (mode 1).
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

uniform int mode = 0;
uniform vec3 tint : source_color = vec3(1.0, 0.72, 0.28);
uniform float strength = 0.2;
uniform vec2 stretch = vec2(1.0, 1.0);

void fragment() {
	vec2 p = (UV - 0.5) * 2.0 * stretch;
	float r = length(p);
	if (mode == 0) {
		ALBEDO = tint * strength * exp(-r * r * 3.0);
	} else {
		float band = smoothstep(0.30, 0.36, r) * smoothstep(1.0, 0.9, r);
		float rings = 0.6 + 0.4 * sin(r * 90.0);
		ALBEDO = tint * strength * band * rings;
	}
}
