// Shared helpers for the galaxy particle shaders.

uint gx_hash(uint x) {
	x ^= x >> 16u;
	x *= 2146121005u;
	x ^= x >> 15u;
	x *= 2221713035u;
	x ^= x >> 16u;
	return x;
}

// Uniform [0,1) per (particle, stream).
float gx_rand(uint i, uint k) {
	return float(gx_hash(i * 2654435769u + k * 2246822507u + 1663821227u) >> 8u) / 16777216.0;
}

float gx_gauss(uint i, uint k) {
	float u1 = max(gx_rand(i, k), 1e-6);
	float u2 = gx_rand(i, k + 101u);
	return sqrt(-2.0 * log(u1)) * cos(6.2831853 * u2);
}

// Star colour by "heat" t: 0 blue-white, 0.38 white, 0.62 Edition-20 gold, 1 red.
vec3 gx_palette(float t) {
	t = clamp(t, 0.0, 1.0);
	vec3 c0 = vec3(0.40, 0.62, 1.00);
	vec3 c1 = vec3(0.95, 0.94, 1.00);
	vec3 c2 = vec3(1.00, 0.70, 0.25);
	vec3 c3 = vec3(1.00, 0.22, 0.12);
	if (t < 0.38) return mix(c0, c1, t / 0.38);
	if (t < 0.62) return mix(c1, c2, (t - 0.38) / 0.24);
	return mix(c2, c3, (t - 0.62) / 0.38);
}

// Logarithmic spiral arm: angle at radius r for arm `arm` of `arms`.
const float GX_R0 = 0.30;
const float GX_PITCH_COT = 4.0; // cot(~14 deg)
float gx_arm_angle(float r, float arm, float arms) {
	return arm * 6.2831853 / arms + log(max(r, GX_R0) / GX_R0) * GX_PITCH_COT;
}

mat4 gx_place(vec3 p, float s) {
	return mat4(vec4(s, 0.0, 0.0, 0.0), vec4(0.0, s, 0.0, 0.0), vec4(0.0, 0.0, s, 0.0), vec4(p, 1.0));
}
