// Radiator core: dark aluminium fins (vertical) with a faint coolant glow behind them.
shader_type spatial;

uniform vec3 coolant_color : source_color = vec3(1.0, 0.7, 0.25);
uniform float glow = 0.12;
varying vec3 lp;
void vertex() { lp = VERTEX; }

void fragment() {
	float fin = smoothstep(0.35, 0.5, abs(fract(lp.x * 38.0) - 0.5) * 2.0);
	float tube = smoothstep(0.42, 0.5, abs(fract(lp.y * 7.0) - 0.5) * 2.0);
	ALBEDO = vec3(0.025, 0.024, 0.023) * (1.0 + fin);
	METALLIC = 0.9;
	ROUGHNESS = 0.45 - 0.2 * fin;
	EMISSION = coolant_color * glow * (1.0 - fin) * (0.4 + 0.6 * tube);
}
