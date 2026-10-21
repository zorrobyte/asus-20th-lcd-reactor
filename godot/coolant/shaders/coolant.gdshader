// Glowing coolant core inside the clear tubes. UV.x = distance along tube (metres),
// UV.y = angle around tube (0..1). flow_offset is integrated on the CPU from pump RPM
// so changing speed never makes the pattern jump.
shader_type spatial;
render_mode unshaded, cull_back;

uniform vec3 coolant_color : source_color = vec3(1.0, 0.7, 0.25);
uniform float flow_offset = 0.0;
uniform float dir = 1.0;
uniform float intensity = 1.0;

float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }

void fragment() {
	float x = UV.x;
	float f = flow_offset * dir;
	// soft travelling pulses
	float s = x * 2.2 - f * 0.55;
	float band = pow(0.5 + 0.5 * sin(s * 6.2831), 5.0);
	// small bright "particles" riding the flow
	vec2 g = vec2(x * 9.0 - f * 1.9, UV.y * 5.0);
	vec2 cell = floor(g);
	vec2 fr = fract(g);
	float h = hash(cell);
	vec2 c = vec2(0.5 + 0.35 * (hash(cell + 3.1) - 0.5), 0.5);
	float d = length((fr - c) * vec2(1.0, 0.7));
	float pts = step(0.6, h) * smoothstep(0.22, 0.0, d);
	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	vec3 col = coolant_color * (0.55 + 0.75 * band + 1.8 * pts);
	col *= 0.30 + 0.70 * facing;
	// hot white-ish core where facing the camera
	col += coolant_color * coolant_color * pow(facing, 6.0) * 0.6;
	ALBEDO = col * intensity;
}
