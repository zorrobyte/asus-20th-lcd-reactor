// Dark backdrop: very faint warm radial falloff + fine diagonal brushed lines.
shader_type spatial;
render_mode unshaded, cull_disabled;

uniform vec3 tint : source_color = vec3(0.055, 0.042, 0.026);
uniform vec2 centre = vec2(0.5, 0.5);

float h1(float n) { return fract(sin(n * 12.9898) * 43758.5453); }

void fragment() {
	vec2 uv = UV;
	float r = length((uv - centre) * vec2(1.0, 1.0));
	float glow = smoothstep(0.62, 0.0, r);
	float lines = h1(floor((uv.x + uv.y) * 900.0)) * 0.5 + 0.5;
	vec3 col = tint * glow * (0.85 + 0.15 * lines);
	ALBEDO = col;
}
