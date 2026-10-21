// Not shown as background (background is a flat colour); used only for reflections so
// the gold and glass pick up "studio softbox" highlights.
shader_type sky;

void sky() {
	vec3 d = EYEDIR;
	vec3 c = vec3(0.003, 0.0025, 0.002);
	// big warm softbox overhead
	c += vec3(1.0, 0.86, 0.62) * 2.4 * smoothstep(0.70, 0.86, d.y);
	// horizontal strip light behind the camera (front faces reflect this)
	c += vec3(1.0, 0.92, 0.80) * 1.6 * smoothstep(0.55, 0.85, d.z) * smoothstep(0.16, 0.06, abs(d.y - 0.28));
	// two vertical strips left / right
	c += vec3(1.0, 0.82, 0.55) * 1.4 * smoothstep(0.90, 0.97, abs(d.x)) * smoothstep(0.6, 0.2, abs(d.y));
	// faint warm floor bounce
	c += vec3(0.20, 0.10, 0.03) * 0.25 * smoothstep(0.0, -0.7, d.y);
	COLOR = c;
}
