shader_type spatial;

// Procedural wood, plywood, MDF and chipboard. The pattern is a 3D function of the fragment position
// in the part's own box frame (l along the grain, w across, t through the thickness, in mm), so faces,
// edges and end grain agree with each other and neighbouring parts of one board share one figure.

uniform vec4 base_color : source_color = vec4(0.72, 0.72, 0.74, 1.0);
uniform vec4 grain_color : source_color = vec4(0.55, 0.55, 0.58, 1.0);
uniform int kind = 0;               // 0 solid wood, 1 plywood, 2 MDF, 3 chipboard, 4 other
uniform float assigned = 0.0;       // 0: flat neutral colour, no grain
uniform float grain_scale = 1.0;
uniform vec3 box_center = vec3(0.0);
uniform vec3 axis_l = vec3(1.0, 0.0, 0.0);
uniform vec3 axis_w = vec3(0.0, 1.0, 0.0);
uniform vec3 axis_t = vec3(0.0, 0.0, 1.0);
uniform vec3 box_size = vec3(1000.0, 100.0, 20.0);
uniform vec2 board_offset = vec2(0.0);
uniform float board_rotated = 0.0;
uniform float board_seed = 0.0;
uniform float use_texture = 0.0;
uniform vec2 texture_size = vec2(1024.0);
uniform sampler2D surface_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform float selected = 0.0;
uniform float dimmed = 0.0;

varying vec3 v_pos;
varying vec3 v_nrm;

float h13(vec3 p) {
	p = fract(p * 0.1031);
	p += dot(p, p.zyx + 31.32);
	return fract((p.x + p.y) * p.z);
}

float vn(vec3 p) {
	vec3 i = floor(p);
	vec3 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	float a = mix(mix(h13(i), h13(i + vec3(1.0, 0.0, 0.0)), f.x),
			mix(h13(i + vec3(0.0, 1.0, 0.0)), h13(i + vec3(1.0, 1.0, 0.0)), f.x), f.y);
	float b = mix(mix(h13(i + vec3(0.0, 0.0, 1.0)), h13(i + vec3(1.0, 0.0, 1.0)), f.x),
			mix(h13(i + vec3(0.0, 1.0, 1.0)), h13(i + vec3(1.0, 1.0, 1.0)), f.x), f.y);
	return mix(a, b, f.z);
}

// 1 while a detail with this many cycles per mm is larger than a pixel, 0 once it would only be speckle.
float keep(float cycles_per_mm, float mm_per_pixel) {
	return 1.0 - smoothstep(0.35, 0.9, cycles_per_mm * mm_per_pixel);
}

void vertex() {
	v_pos = VERTEX;
	v_nrm = NORMAL;
}

void fragment() {
	vec3 col = base_color.rgb;
	float rough = 0.6;

	if (assigned > 0.5 && kind != 4) {
		vec3 d = v_pos - box_center;
		float l = dot(d, axis_l) + box_size.x * 0.5;
		float w = dot(d, axis_w) + box_size.y * 0.5;
		float t = dot(d, axis_t) + box_size.z * 0.5;
		vec3 n = normalize(v_nrm);
		bool edge = abs(dot(n, axis_t)) < 0.7;

		// Position on the board: u runs along the board (grain), v across it.
		float u = board_rotated > 0.5 ? w : l;
		float v = board_rotated > 0.5 ? l : w;
		u += board_offset.x;
		v += board_offset.y;

		float s1 = fract(board_seed * 0.7548);
		float s2 = fract(board_seed * 0.5698);
		float s3 = fract(board_seed * 0.3819);
		u += s2 * 900.0;
		float gs = 1.0 / max(grain_scale, 0.05);
		float pu = u * gs;
		float pv = v * gs;
		float pt = t * gs;
		// Millimetres covered by one pixel, across the grain and through the thickness.
		float px = max(fwidth(pv), fwidth(pt));
		float t_px = fwidth(t);

		if (kind == 0) {
			// Slice of a log: distorted, slightly tilted cylinders far below the board.
			float vc = 150.0 + 350.0 * s1;
			float radius = 110.0 + 150.0 * s3;
			float slope = 0.02 + 0.04 * s2;
			float dv = pv - vc;
			float dz = pt + radius - pu * slope;
			float r = sqrt(dv * dv + dz * dz);
			vec3 sp = vec3(s1, s2, s3) * 40.0;
			r += (vn(vec3(pu * 0.004, pv * 0.02, pt * 0.02) + sp) - 0.5) * 14.0;
			r += (vn(vec3(pu * 0.02, pv * 0.25, pt * 0.25) + sp) - 0.5) * 1.6;
			float spacing = 3.2 + 1.8 * s1;
			float ring = r / spacing;
			float f = fract(ring);
			// Rings and fibres finer than a pixel fade to their average tone instead of turning into speckle.
			float ring_keep = 1.0 - smoothstep(0.35, 0.9, fwidth(ring));
			float tone = mix(0.25, smoothstep(0.3, 1.0, f) * 0.7, ring_keep);
			float fibre = vn(vec3(pu * 0.012, pv * 0.4, pt * 0.4) + sp);
			float streak = vn(vec3(pu * 0.03, pv * 1.5, pt * 1.5) + sp);
			float pores = vn(vec3(pu * 0.2, pv * 3.5, pt * 3.5) + sp);
			tone += (fibre - 0.5) * 0.3 * keep(0.4, px);
			tone += (streak - 0.5) * 0.35 * keep(1.5, px) + (pores - 0.5) * 0.15 * keep(3.5, px);
			float broad = vn(vec3(pu * 0.003, pv * 0.01, pt * 0.05) + sp);
			col = mix(base_color.rgb, grain_color.rgb, clamp(tone, 0.0, 1.0) * 0.9);
			col *= 0.92 + 0.14 * broad;
			rough = 0.62;
		} else if (kind == 1) {
			if (edge) {
				// Alternating light and dark plies, about 1.5 mm each.
				float tt = t / 1.5;
				float idx = floor(tt);
				float fr = fract(tt);
				float odd = mod(idx, 2.0);
				float rnd = h13(vec3(idx, board_seed, 3.0));
				float ply_keep = keep(1.0 / 1.5, t_px);
				float tone = mix(0.37, 0.12 + odd * 0.5 + (rnd - 0.5) * 0.25, ply_keep);
				col = mix(base_color.rgb, grain_color.rgb, clamp(tone, 0.0, 1.0));
				float glue = smoothstep(0.0, 0.12, fr) * (1.0 - smoothstep(0.88, 1.0, fr));
				col *= mix(0.95, 0.78 + 0.22 * glue, ply_keep);
				col *= 0.95 + 0.1 * vn(vec3(l, w, t) * vec3(0.05, 0.05, 1.0));
			} else {
				// Broad calm rotary-cut figure.
				vec3 sp = vec3(s1, s2, s3) * 40.0;
				float wob = vn(vec3(pu * 0.003, pv * 0.01, 2.0) + sp);
				float f = fract(pv * 0.035 + wob * 3.0 + (vn(vec3(pu * 0.008, pv * 0.02, 5.0) + sp) - 0.5) * 0.8);
				float tone = smoothstep(0.2, 1.0, f) * 0.45;
				tone += (vn(vec3(pu * 0.04, pv * 1.2, 7.0) + sp) - 0.5) * 0.3 * keep(1.2, px);
				col = mix(base_color.rgb, grain_color.rgb, clamp(tone, 0.0, 1.0) * 0.8);
			}
			rough = 0.55;
		} else if (kind == 2) {
			float sp = vn(vec3(l, w, t) * 2.5);
			col = base_color.rgb * (0.95 + 0.1 * sp);
			if (edge) col *= 0.88;
			rough = 0.85;
		} else if (kind == 3) {
			if (edge) {
				float c1 = vn(vec3(l, w, t) * 0.9);
				float c2 = vn(vec3(l, w, t) * 2.3 + 11.0);
				float chip = smoothstep(0.5, 0.7, c1) * 0.7 + smoothstep(0.6, 0.8, c2) * 0.3;
				col = mix(base_color.rgb, grain_color.rgb, clamp(chip, 0.0, 1.0));
			} else {
				col = base_color.rgb * (0.98 + 0.04 * vn(vec3(l, w, t) * 0.3));
			}
			rough = 0.75;
		}

		if (use_texture > 0.5 && kind <= 1 && !edge) {
			float ppm = max(texture_size.x, texture_size.y) / (1000.0 * max(grain_scale, 0.05));
			vec2 pix = texture_size.x >= texture_size.y ? vec2(u, v) * ppm : vec2(v, u) * ppm;
			col = texture(surface_tex, pix / texture_size).rgb;
		}
	}

	if (dimmed > 0.5) {
		float lum = dot(col, vec3(0.299, 0.587, 0.114));
		col = mix(col, vec3(lum), 0.7);
		col = mix(col, vec3(0.8), 0.5);
	}

	vec3 tint = vec3(0.15, 0.5, 1.0);
	col = mix(col, tint, 0.3 * selected);
	EMISSION = tint * 0.06 * selected;

	ALBEDO = col;
	ROUGHNESS = rough;
	METALLIC = 0.0;
	SPECULAR = 0.35;
}
