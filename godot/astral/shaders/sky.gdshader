// Studio sky. Reflection passes see warm softboxes and a cool rim strip (for the metal); the visible
// background is a near-black stage with a faint warm haze behind the card and a soft vignette.
shader_type sky;

uniform vec3 card_dir = vec3(0.17, -0.2, -1.0);

void sky() {
	vec3 d = EYEDIR;
	if (AT_CUBEMAP_PASS) {
		vec3 c = vec3(0.004, 0.0035, 0.003);
		c += vec3(1.0, 0.88, 0.70) * 2.2 * smoothstep(0.72, 0.88, d.y);
		// warm strip box front-left (behind the camera)
		c += vec3(1.0, 0.86, 0.62) * 2.6 * smoothstep(0.10, 0.03, abs(d.x + 0.45)) * smoothstep(0.75, 0.25, abs(d.y - 0.15)) * step(0.0, d.z);
		// wide horizontal strip in front
		c += vec3(1.0, 0.93, 0.82) * 1.3 * smoothstep(0.4, 0.8, d.z) * smoothstep(0.12, 0.05, abs(d.y - 0.32));
		// cool rim strip back-right
		c += vec3(0.25, 0.65, 1.0) * 1.6 * smoothstep(0.08, 0.02, abs(d.x - 0.7)) * smoothstep(0.7, 0.2, abs(d.y)) * step(d.z, 0.0);
		// gold floor bounce
		c += vec3(0.35, 0.22, 0.06) * 0.25 * smoothstep(0.0, -0.6, d.y);
		COLOR = c;
	} else {
		vec3 c = vec3(0.010, 0.010, 0.014);
		float k = max(dot(d, normalize(card_dir)), 0.0);
		c += vec3(0.20, 0.13, 0.05) * 0.12 * pow(k, 40.0);
		c += vec3(0.05, 0.035, 0.015) * 0.22 * pow(k, 6.0);
		c *= 0.75 + 0.25 * smoothstep(-0.6, 0.2, d.y);
		COLOR = c;
	}
}
