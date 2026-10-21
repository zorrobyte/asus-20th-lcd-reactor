shader_type particles;
// Twin relativistic jets from the core while a game runs; speed (and so length and density) follows FPS.
// CUSTOM = (side, cone angle, cone radius, age).
#include "res://shaders/common.gdshaderinc"

uniform float speed = 2.0;
uniform float heat = 0.5;

void start() {
	uint n = NUMBER * 7919u + INDEX;
	float side = gx_rand(n, 1u) < 0.5 ? -1.0 : 1.0;
	CUSTOM = vec4(side, gx_rand(n, 2u) * 6.2831853, pow(gx_rand(n, 3u), 1.5), 0.0);
	TRANSFORM = gx_place(vec3(0.0), 0.0);
	VELOCITY = vec3(0.0);
}

void process() {
	CUSTOM.w += DELTA;
	float f = clamp(CUSTOM.w / LIFETIME, 0.0, 1.0);
	uint n = NUMBER * 7919u + INDEX;
	float dist = CUSTOM.w * speed * (0.85 + 0.3 * gx_rand(n, 5u));
	float a = CUSTOM.y + dist * 5.0;                 // helical twist along the beam
	float rad = CUSTOM.z * (0.02 + 0.07 * dist);     // narrow, slowly flaring
	vec3 p = vec3(cos(a) * rad, CUSTOM.x * dist, sin(a) * rad);
	float fade = smoothstep(0.0, 0.04, f) * pow(1.0 - f, 1.4);
	float hot = exp(-CUSTOM.z * 3.0);                // the spine of the beam burns brightest
	vec3 col = mix(vec3(0.50, 0.75, 1.0), gx_palette(heat * 0.6), 0.3) * (0.8 + 1.6 * hot);
	TRANSFORM = gx_place(p, 0.018 + 0.03 * f);
	COLOR = vec4(col * fade * 1.6, 1.0);
}
