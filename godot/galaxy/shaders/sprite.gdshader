shader_type spatial;
// Camera-facing additive particle sprite. style 0 = star (sharp core + halo), 1 = soft cloudy nebula puff.
render_mode unshaded, blend_add, depth_draw_never, depth_test_disabled, cull_disabled, shadows_disabled, fog_disabled;

uniform int style = 0;
uniform float intensity = 1.0;

varying float seed;

void vertex() {
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
	float s = length(MODEL_MATRIX[0].xyz);
	MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(vec4(s, 0.0, 0.0, 0.0), vec4(0.0, s, 0.0, 0.0), vec4(0.0, 0.0, s, 0.0), vec4(0.0, 0.0, 0.0, 1.0));
	MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
	seed = fract(dot(MODEL_MATRIX[3].xyz, vec3(12.9898, 78.233, 37.719)));
}

uniform sampler2D puff : filter_linear, repeat_disable; // cloudy puff (alpha already radially faded)

void fragment() {
	vec2 q = UV * 2.0 - 1.0;
	float a;
	if (style == 0) {
		float d2 = dot(q, q);
		a = exp(-d2 * 14.0) + 0.12 * exp(-d2 * 3.5);
		a *= 1.0 - smoothstep(0.7, 1.0, d2);
	} else {
		float ang = seed * 6.2831853;
		vec2 r = vec2(cos(ang) * q.x - sin(ang) * q.y, sin(ang) * q.x + cos(ang) * q.y);
		a = texture(puff, r * 0.5 + 0.5).r;
	}
	ALBEDO = COLOR.rgb * a * intensity;
}
