shader_type particles;
// Places every particle analytically from its INDEX each frame (no simulation state), so the galaxy is the
// same on every start and costs one hash-and-place per particle. mode 0 = stars, 1 = nebula dust, 2 = sky.
#include "res://shaders/common.gdshaderinc"

uniform int mode = 0;
uniform float phase = 0.0;      // galaxy rotation (rad, wrapped)
uniform float arm_gain = 1.0;   // brightness of the arm stars (GPU load)
uniform float heat = 0.5;       // star colour shift (GPU temperature, 0..1)
uniform float twinkle = 0.0;    // seconds, wrapped

void place(uint i, out mat4 xf, out vec4 colr) {
	vec3 p;
	vec3 col;
	float b;
	float s;
	float pop = gx_rand(i, 1u);
	if (mode == 2) {
		// Far sky: a sphere of faint stars around everything, denser toward a band.
		float z = gx_rand(i, 2u) * 2.0 - 1.0;
		z = mix(z, z * abs(z), 0.5);
		float a = gx_rand(i, 3u) * 6.2831853;
		float rr = sqrt(1.0 - z * z);
		p = vec3(rr * cos(a), z, rr * sin(a)) * 60.0;
		col = gx_palette(0.15 + 0.6 * gx_rand(i, 4u));
		b = 0.35 + 1.4 * pow(gx_rand(i, 5u), 8.0);
		b *= 0.75 + 0.25 * sin(twinkle * (0.7 + 2.0 * gx_rand(i, 6u)) + 40.0 * gx_rand(i, 7u));
		s = 0.16 + 0.22 * gx_rand(i, 8u);
	} else if (mode == 1) {
		// Nebula dust clumps hugging the arms, slightly behind their leading edge; tinted by the heat.
		float r = 0.45 + 2.6 * pow(gx_rand(i, 2u), 0.8);
		float arm = floor(gx_rand(i, 3u) * 2.0);
		float th = gx_arm_angle(r, arm, 2.0) - 0.16 + gx_gauss(i, 4u) * 0.16 + phase;
		r += gx_gauss(i, 5u) * 0.07 * r;
		p = vec3(r * cos(th), gx_gauss(i, 6u) * 0.03, r * sin(th));
		float k = gx_rand(i, 7u);
		col = k < 0.40 ? vec3(0.85, 0.32, 0.42) : (k < 0.80 ? vec3(1.0, 0.55, 0.20) : vec3(0.35, 0.55, 1.0));
		col = mix(col, gx_palette(heat + 0.1), 0.45);
		b = (0.05 + 0.08 * gx_rand(i, 8u)) * (0.75 + 0.25 * arm_gain) * smoothstep(3.2, 1.8, r);
		s = 0.22 + 0.40 * gx_rand(i, 9u);
	} else if (pop < 0.15) {
		// Bulge: old, warm, dense.
		vec3 g = vec3(gx_gauss(i, 2u), gx_gauss(i, 4u), gx_gauss(i, 6u));
		g *= 0.75 + 0.5 * gx_rand(i, 10u);
		p = g * vec3(0.30, 0.17, 0.30);
		float rr = length(p.xz);
		float th = atan(p.z, p.x) + phase;
		p = vec3(rr * cos(th), p.y, rr * sin(th));
		col = gx_palette(heat + 0.16 + (gx_rand(i, 8u) - 0.5) * 0.22);
		b = 0.20 + 0.7 * pow(gx_rand(i, 9u), 5.0);
		s = 0.020 + 0.012 * gx_rand(i, 11u);
	} else if (pop < 0.80) {
		// Spiral arms: young, bright, bluer; brightness follows GPU load.
		float r = GX_R0 + -log(max(1.0 - gx_rand(i, 2u) * 0.985, 1e-4)) * 0.95;
		r = min(r, 3.6);
		float arms = pop < 0.68 ? 2.0 : 4.0;   // two grand arms + faint secondary spurs
		float arm = floor(gx_rand(i, 3u) * arms);
		float g = gx_gauss(i, 4u);
		float width = 0.10 + 0.05 * r;
		float th = gx_arm_angle(r, arm, arms) + g * width / max(r, 0.45) + phase;
		r *= 1.0 + gx_gauss(i, 5u) * 0.05;
		p = vec3(r * cos(th), gx_gauss(i, 6u) * (0.025 + 0.02 * exp(-r)), r * sin(th));
		float core_of_arm = exp(-g * g * 1.2);
		col = gx_palette(heat - 0.18 + 0.12 * heat + (gx_rand(i, 8u) - 0.5) * 0.30 - 0.08 * core_of_arm);
		b = (0.35 + 1.6 * pow(gx_rand(i, 9u), 7.0)) * (0.45 + 0.75 * core_of_arm) * arm_gain;
		b *= arms > 2.5 ? 0.55 : 1.0;
		b *= smoothstep(3.7, 2.6, r) * smoothstep(0.25, 0.8, r);
		s = 0.020 + 0.022 * pow(gx_rand(i, 11u), 3.0);
	} else {
		// Smooth disk between the arms.
		float r = 0.15 + -log(max(1.0 - gx_rand(i, 2u) * 0.97, 1e-4)) * 0.85;
		float th = gx_rand(i, 3u) * 6.2831853 + phase;
		p = vec3(r * cos(th), gx_gauss(i, 6u) * 0.04, r * sin(th));
		col = gx_palette(heat + (gx_rand(i, 8u) - 0.5) * 0.3);
		b = 0.16 + 0.35 * pow(gx_rand(i, 9u), 6.0);
		b *= smoothstep(3.6, 1.8, r) * smoothstep(0.2, 0.9, r);
		s = 0.018 + 0.008 * gx_rand(i, 11u);
	}
	if (mode == 0) {
		b *= 0.8 + 0.2 * sin(twinkle * (1.0 + 3.0 * gx_rand(i, 12u)) + 50.0 * gx_rand(i, 13u));
	}
	xf = gx_place(p, s);
	colr = vec4(col * b, 1.0);
}

void start() {
	place(INDEX, TRANSFORM, COLOR);
	VELOCITY = vec3(0.0);
}

void process() {
	place(INDEX, TRANSFORM, COLOR);
}
