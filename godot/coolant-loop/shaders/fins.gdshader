// Radiator core: dark aluminium fins (vertical) with the coolant glowing through them. Coolant enters hot on the
// +x tank and leaves cooler on the -x tank, so the glow fades from hot_color to cold_color across the core, with
// heat pulses travelling along the flat tubes at the pump's pace.
shader_type spatial;

uniform vec3 hot_color : source_color = vec3(1.0, 0.6, 0.2);
uniform vec3 cold_color : source_color = vec3(0.3, 0.7, 1.0);
uniform float glow = 0.35;
uniform float flow_offset = 0.0;
uniform float width = 3.62;
varying vec3 lp;
void vertex() { lp = VERTEX; }

void fragment() {
	float fx = lp.x * 38.0;
	float fw = fwidth(fx);
	float fin = smoothstep(0.55 - fw, 0.55 + fw, abs(fract(fx) - 0.5) * 2.0);
	fin = mix(fin, 0.45, clamp(fw * 2.0 - 0.4, 0.0, 1.0));
	float row = fract(lp.y * 7.0);
	float tube = smoothstep(0.40, 0.5, abs(row - 0.5) * 2.0);
	float u = clamp(lp.x / width + 0.5, 0.0, 1.0);  // 1 = hot inlet side
	vec3 c = mix(cold_color, hot_color, smoothstep(0.0, 1.0, u));
	// pulses travelling from the hot tank to the cold one, each row slightly out of phase
	float rid = floor(lp.y * 7.0);
	float pulse = pow(0.5 + 0.5 * sin((lp.x + flow_offset * 0.8 + rid * 0.37) * 5.0), 6.0);
	float edge = smoothstep(0.0, 0.08, u) * smoothstep(1.0, 0.92, u);
	ALBEDO = vec3(0.022, 0.021, 0.020) * (1.0 + fin);
	METALLIC = 0.9;
	ROUGHNESS = 0.45 - 0.2 * fin;
	EMISSION = c * glow * (1.0 - 0.85 * fin) * (0.35 + 0.65 * tube + 1.4 * pulse * tube) * (0.4 + 0.6 * edge);
}
