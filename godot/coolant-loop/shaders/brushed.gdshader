// Procedural brushed metal (gold or black anodised).
shader_type spatial;
render_mode cull_back;

uniform vec3 albedo : source_color = vec3(1.0, 0.77, 0.36);
uniform float metal = 1.0;
uniform float rough = 0.32;
uniform float streak = 0.18;
uniform float density = 60.0;
uniform bool brush_u = false;
uniform float aniso = 0.55;

float h1(float n) { return fract(sin(n * 12.9898) * 43758.5453); }
float n1(float x) {
	float i = floor(x);
	float f = fract(x);
	f = f * f * (3.0 - 2.0 * f);
	return mix(h1(i), h1(i + 1.0), f);
}

void fragment() {
	float t = brush_u ? UV.y : UV.x;
	float n = n1(t * density * 7.0) * 0.55 + n1(t * density * 31.0 + 7.0) * 0.45;
	ALBEDO = albedo * (0.88 + 0.24 * n);
	METALLIC = metal;
	ROUGHNESS = clamp(rough + (n - 0.5) * streak, 0.03, 1.0);
	ANISOTROPY = aniso;
}
