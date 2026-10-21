shader_type spatial;
// Towers and filler buildings (one MultiMesh each). Unshaded: every light in the city is emissive, so the iGPU
// never pays for real lights. Per instance: COLOR = window tint, INSTANCE_CUSTOM = (load 0-1, seed, kind, 0)
// with kind 0 = a CPU thread tower (lit from the ground up to its load, with a glowing level ring) and
// kind 1 = a dim filler building.
render_mode unshaded, cull_back;

uniform float time_s = 0.0;
uniform vec3 trim_col : source_color = vec3(0.9, 0.71, 0.27);
uniform float win_gain = 2.2;

varying vec3 lpos;
varying vec3 lnrm;
varying vec3 tsize;
varying vec4 cdata;
varying vec3 tint;

float h21(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

void vertex() {
	tsize = vec3(length(MODEL_MATRIX[0].xyz), length(MODEL_MATRIX[1].xyz), length(MODEL_MATRIX[2].xyz));
	lpos = VERTEX * tsize;
	lnrm = NORMAL;
	cdata = INSTANCE_CUSTOM;
	tint = COLOR.rgb;
}

void fragment() {
	float load = cdata.x;
	float seed = cdata.y;
	bool tower = cdata.z < 0.5;
	float y = lpos.y + tsize.y * 0.5;
	float hf = y / tsize.y;
	vec3 n = normalize(lnrm);

	// Night facade: near black glass, a touch lighter toward the top, sides slightly different so the
	// volumes read even where windows are dark.
	float side = abs(n.x) > 0.5 ? 1.0 : 0.72;
	vec3 col = vec3(0.0035, 0.0045, 0.008) * side * (0.5 + 0.8 * hf);

	if (abs(n.y) > 0.5) {
		// Roof: dark with a thin gold rim on the towers.
		vec2 e = tsize.xz * 0.5 - abs(lpos.xz);
		float rim = 1.0 - smoothstep(0.0, 0.07, min(e.x, e.y));
		col = vec3(0.005, 0.0055, 0.008) + (tower ? trim_col * rim * (0.6 + 1.6 * load) : trim_col * rim * 0.05);
	} else {
		float u = abs(n.x) > 0.5 ? lpos.z : lpos.x;
		float uw = abs(n.x) > 0.5 ? tsize.z : tsize.x;
		vec2 cell = vec2((u + uw * 0.5) / 0.3, y / 0.4);
		vec2 id = floor(cell);
		vec2 f = fract(cell);
		float r = h21(id + vec2(seed * 91.7, n.x * 3.0 + n.z * 7.0));
		float r2 = h21(id.yx + vec2(seed * 13.1 + 5.0, n.z * 11.0));
		float win = smoothstep(0.12, 0.2, f.x) * smoothstep(0.88, 0.8, f.x) * smoothstep(0.2, 0.3, f.y) * smoothstep(0.86, 0.78, f.y);
		// no windows on the ground floor or in the last half column at the corners
		win *= step(0.6, y) * step(0.12, (uw * 0.5 - abs(u)));

		float lit;
		if (tower) {
			// Lit from the street up to the thread's load, with a ragged edge; a few lights above it.
			float edge = load + (r - 0.5) * 0.08;
			lit = (step(hf, edge) * step(0.1, r2)) + step(edge, hf) * step(r2, 0.07) * 0.6;
		} else {
			lit = step(r, load);
		}
		// slow office flicker: a few windows switch now and then
		float fl = h21(id + vec2(floor(time_s * 0.35 + r * 9.0), seed));
		lit *= step(0.03, fl);
		vec3 wc = tint * (0.75 + 0.5 * r2);
		wc = mix(wc, vec3(1.0, 0.93, 0.8) * length(tint) * 0.6, step(0.85, r) * 0.6);

		// Far away the grid would alias: fade to its average brightness.
		float fw = max(fwidth(cell.x), fwidth(cell.y));
		float avg = (tower ? clamp(1.0 - hf + load, 0.0, 1.0) * step(hf, load + 0.02) * 0.9 : load) * 0.33;
		float w = mix(win * lit, avg, smoothstep(0.35, 0.9, fw));
		col += wc * w * win_gain;
		// unlit panes still catch a little sky: a faint glass grid so the dark floors read as glass, not void
		col += vec3(0.007, 0.01, 0.018) * win * (1.0 - lit) * (1.0 - smoothstep(0.35, 0.9, fw)) * (0.4 + 0.6 * hf);

		if (tower) {
			// Level ring: a bright band around the tower at its load height, the "fill line".
			float d = (hf - load) * tsize.y;
			float ring = exp(-d * d / 0.012) * smoothstep(0.0, 0.03, load);
			col += mix(tint, vec3(1.0, 0.86, 0.55), 0.35) * ring * 3.2;
			// warm glow seeping up the glass below the line
			col += tint * 0.07 * step(hf, load) * (0.4 + hf);
			// gold corner trims
			float c = 1.0 - smoothstep(0.0, 0.05, uw * 0.5 - abs(u));
			col += trim_col * c * (0.12 + 0.5 * step(hf, load));
		}
	}
	ALBEDO = col;
}
