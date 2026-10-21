shader_type particles;
// New stars igniting along the arms (network traffic sets the emission ratio). CUSTOM = (r, angle, y, age).
#include "res://shaders/common.gdshaderinc"

uniform float phase = 0.0;
uniform float heat = 0.5;

void start() {
	uint n = NUMBER * 7919u + INDEX;
	float r = 0.5 + 2.6 * pow(gx_rand(n, 2u), 0.9);
	float arm = floor(gx_rand(n, 3u) * 2.0);
	float th = gx_arm_angle(r, arm, 2.0) + gx_gauss(n, 4u) * 0.10;
	CUSTOM = vec4(r, th, gx_gauss(n, 6u) * 0.02, 0.0);
	TRANSFORM = gx_place(vec3(0.0), 0.0);
	VELOCITY = vec3(0.0);
}

void process() {
	CUSTOM.w += DELTA;
	float f = clamp(CUSTOM.w / LIFETIME, 0.0, 1.0);
	float th = CUSTOM.y + phase;
	vec3 p = vec3(CUSTOM.x * cos(th), CUSTOM.z, CUSTOM.x * sin(th));
	float flash = smoothstep(0.0, 0.06, f) * pow(1.0 - f, 2.2);
	float k = gx_rand(NUMBER * 7919u + INDEX, 9u);
	vec3 col = mix(vec3(0.55, 0.78, 1.0), gx_palette(heat), 0.35 + 0.3 * k);
	TRANSFORM = gx_place(p, 0.025 + 0.04 * flash + 0.02 * k);
	COLOR = vec4(col * flash * (4.0 + 3.0 * k), 1.0);
}
