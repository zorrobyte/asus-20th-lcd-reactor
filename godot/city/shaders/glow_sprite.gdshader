shader_type spatial;
// Soft additive light sprites: rooftop beacons (camera-facing billboards) and searchlight beams (mode 1:
// vertical quads that turn around the Y axis to face the camera). COLOR.rgb * COLOR.a is the light.
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, skip_vertex_transform;

uniform int mode = 0;

varying vec2 uv;

void vertex() {
	vec3 c = MODEL_MATRIX[3].xyz;
	float sx = length(MODEL_MATRIX[0].xyz);
	float sy = length(MODEL_MATRIX[1].xyz);
	vec3 camp = INV_VIEW_MATRIX[3].xyz;
	vec3 wp;
	if (mode == 0) {
		vec3 right = INV_VIEW_MATRIX[0].xyz;
		vec3 up = INV_VIEW_MATRIX[1].xyz;
		wp = c + right * VERTEX.x * sx + up * VERTEX.y * sy;
	} else {
		vec3 to = camp - c;
		vec3 right = normalize(cross(vec3(0.0, 1.0, 0.0), to));
		wp = c + right * VERTEX.x * sx + vec3(0.0, 1.0, 0.0) * (VERTEX.y + 0.5) * sy;
	}
	VERTEX = (VIEW_MATRIX * vec4(wp, 1.0)).xyz;
	NORMAL = (VIEW_MATRIX * vec4(0.0, 0.0, 1.0, 0.0)).xyz;
	uv = UV;
}

void fragment() {
	float a;
	if (mode == 0) {
		float d = length(uv - 0.5) * 2.0;
		a = exp(-d * d * 6.0) + 0.9 * exp(-d * d * 60.0);
	} else {
		float x = abs(uv.x - 0.5) * 2.0;
		float yy = clamp(1.0 - uv.y, 0.0, 1.0); // 0 at the roof, 1 at the top of the beam
		a = exp(-x * x * 5.0) * pow(1.0 - yy, 2.2) * smoothstep(0.0, 0.04, yy);
	}
	ALBEDO = COLOR.rgb * COLOR.a * a;
}
