// Heat shimmer above the card: refracts what is behind it and adds faint rising warm wisps.
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

uniform sampler2D screen_tex : hint_screen_texture, filter_linear;
uniform float heat = 0.0;
uniform float flow = 0.0;

float h2(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float n2(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(h2(i), h2(i + vec2(1, 0)), f.x), mix(h2(i + vec2(0, 1)), h2(i + vec2(1, 1)), f.x), f.y);
}

void fragment() {
	vec2 uv = UV;                       // y = 0 at the top
	float fx = smoothstep(0.0, 0.18, uv.x) * smoothstep(1.0, 0.82, uv.x);
	float fy = smoothstep(0.0, 0.55, uv.y) * smoothstep(1.0, 0.86, uv.y);
	float m = fx * fy * heat;
	float a = n2(vec2(uv.x * 9.0, uv.y * 5.0 + flow));
	float b = n2(vec2(uv.x * 23.0 + 3.0, uv.y * 11.0 + flow * 1.6));
	vec2 off = vec2(a - 0.5, b - 0.5) * 0.010 * m;
	vec3 bg = texture(screen_tex, SCREEN_UV + off).rgb;
	// thin rising threads of warm air
	float wx = uv.x * 14.0 + 1.5 * sin(uv.y * 5.0 + flow * 0.8) + 0.8 * (a - 0.5);
	float thread = pow(1.0 - abs(fract(wx) - 0.5) * 2.0, 10.0);
	float gate = smoothstep(0.45, 0.85, n2(vec2(floor(wx) * 3.1, uv.y * 1.6 + flow * 0.6)));
	float wisp = thread * gate * fx * smoothstep(0.1, 0.75, uv.y) * smoothstep(1.0, 0.8, uv.y);
	ALBEDO = bg + vec3(1.0, 0.55, 0.18) * wisp * heat * heat * 0.05;
}
