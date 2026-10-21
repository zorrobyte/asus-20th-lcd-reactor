shader_type sky;
// Reflection-only sky (the background stays black): warm softboxes and a cool side strip for the gold metal.

void sky() {
	vec3 d = EYEDIR;
	vec3 c = vec3(0.012, 0.009, 0.007);
	c += vec3(1.0, 0.8, 0.5) * smoothstep(0.7, 0.92, d.y) * 1.4;
	c += vec3(1.0, 0.7, 0.35) * exp(-abs(d.y - 0.12) * 22.0) * 0.5;
	float side = smoothstep(0.86, 0.97, dot(d, normalize(vec3(-1.0, 0.25, -0.4))));
	c += vec3(0.25, 0.75, 1.0) * side * 0.9;
	float key = smoothstep(0.9, 0.98, dot(d, normalize(vec3(0.8, 0.5, 0.6))));
	c += vec3(1.0, 0.9, 0.75) * key * 2.0;
	COLOR = c;
}
