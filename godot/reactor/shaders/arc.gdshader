shader_type spatial;
// Lightning ribbons (camera-facing strips built each frame): a hot thin filament inside a soft glow.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled, shadows_disabled;

uniform float energy = 5.0;

void fragment() {
	float d = abs(UV.y * 2.0 - 1.0);
	float filament = exp(-d * d * 60.0);
	float glow = exp(-d * d * 5.0) * 0.28;
	vec3 white = vec3(1.0, 0.97, 0.92);
	vec3 c = mix(COLOR.rgb, white, filament * 0.8);
	ALBEDO = c * (filament * 1.6 + glow) * energy * COLOR.a;
}
