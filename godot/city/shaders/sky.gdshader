shader_type spatial;
// Night sky on a dome mesh around the camera (cheaper than a Sky resource, which would recompute radiance
// every frame): near black overhead, a warm city haze on the horizon (it reddens with CPU temperature) and
// sparse twinkling stars.
render_mode unshaded, cull_front, depth_draw_never, fog_disabled;

uniform vec3 top_col : source_color = vec3(0.004, 0.005, 0.012);
uniform vec3 haze_col : source_color = vec3(0.22, 0.12, 0.04);
uniform float time_s = 0.0;

varying vec3 dir;

float h31(vec3 p) {
	p = fract(p * 0.3183099 + 0.1);
	p *= 17.0;
	return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

void vertex() {
	dir = VERTEX;
}

void fragment() {
	vec3 d0 = normalize(dir);
	float y = d0.y;
	vec3 c = mix(haze_col * 0.8, top_col, smoothstep(-0.02, 0.38, y));
	c += haze_col * 0.8 * exp(-abs(y - 0.005) * 16.0);
	if (y > 0.06) {
		vec3 d = d0 * 160.0;
		vec3 id = floor(d);
		float h = h31(id);
		float s = step(0.996, h) * (1.0 - smoothstep(0.0, 0.4, length(fract(d) - 0.5)));
		float tw = 0.6 + 0.4 * sin(time_s * (1.0 + h * 3.0) + h * 40.0);
		c += vec3(0.75, 0.8, 0.95) * s * tw * smoothstep(0.06, 0.3, y) * 0.9;
	}
	ALBEDO = c;
}
