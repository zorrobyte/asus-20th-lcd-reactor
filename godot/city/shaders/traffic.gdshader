shader_type spatial;
// Light trails on the streets. One flat quad per car; the instance transform puts it on its lane (local X along
// the street) and the vertex shader slides it along by the shared `flow` distance, so speed changes never jump.
// INSTANCE_CUSTOM = (phase seed, speed multiplier, street length, direction +-1), COLOR = light colour.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled;

uniform float flow = 0.0;
uniform float trail = 1.2;

varying float fade;
varying float head;
varying vec2 uv;

void vertex() {
	float L = INSTANCE_CUSTOM.z;
	float dir = INSTANCE_CUSTOM.w;
	float len = trail * (0.7 + 0.6 * INSTANCE_CUSTOM.y);
	float p = fract(INSTANCE_CUSTOM.x + dir * flow * INSTANCE_CUSTOM.y / L);
	float along = (p - 0.5) * L;
	VERTEX.x = VERTEX.x * len + along;
	VERTEX.z *= 0.16;
	fade = smoothstep(0.0, 0.06, p) * smoothstep(1.0, 0.94, p);
	head = dir;
	uv = UV;
}

void fragment() {
	float g = clamp(head > 0.0 ? uv.x : 1.0 - uv.x, 0.0, 1.0); // 1 at the car, 0 at the end of its trail
	float across = clamp(1.0 - abs(uv.y - 0.5) * 2.0, 0.0, 1.0);
	float a = pow(g, 2.5) * smoothstep(0.0, 0.7, across) + 2.5 * smoothstep(0.93, 1.0, g) * across;
	ALBEDO = COLOR.rgb * COLOR.a * a * fade;
}
