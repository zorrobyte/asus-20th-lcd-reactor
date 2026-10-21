shader_type spatial;
// Emissive dashed track on the inside of each containment ring; dashes chase around at a load-driven speed.
render_mode unshaded, cull_back, fog_disabled, shadows_disabled;

uniform vec3 col : source_color = vec3(1.0, 0.7, 0.25);
uniform float energy = 2.0;
uniform float phase = 0.0;
uniform float dashes = 48.0;
uniform float duty = 0.55;

varying float ang;

void vertex() {
	ang = atan(VERTEX.z, VERTEX.x) / TAU + 0.5;
}

void fragment() {
	float f = fract(ang * dashes + phase);
	float dash = smoothstep(0.0, 0.06, f) * smoothstep(duty, duty - 0.06, f);
	// a bright pulse that travels round the ring
	float pulse = pow(0.5 + 0.5 * cos((ang - fract(phase * 0.05)) * TAU), 24.0);
	ALBEDO = col * energy * (0.06 + dash * (0.35 + 2.5 * pulse));
}
