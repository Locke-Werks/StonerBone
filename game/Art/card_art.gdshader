shader_type canvas_item;

// kind: 0 = Well (slow concentric rings), 1 = Engine (rotating radial symmetry),
// 2 = Spark (burst lines). All variation beyond that comes from seed-derived uniforms.
uniform int kind = 0;
uniform float seed = 0.0;
uniform int folds = 3;
uniform float speed = 1.0;
uniform float density = 8.0;
uniform vec4 color_a : source_color = vec4(0.1, 0.1, 0.2, 1.0);
uniform vec4 color_b : source_color = vec4(0.9, 0.5, 0.2, 1.0);
uniform vec4 color_c : source_color = vec4(1.0, 1.0, 1.0, 1.0);

float hash(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

void fragment() {
	vec2 uv = UV * 2.0 - 1.0;
	float r = length(uv);
	float a = atan(uv.y, uv.x);
	float t = TIME * speed;
	float v = 0.0;
	float glow = 0.0;

	if (kind == 0) {
		float warp = sin(a * float(folds) + seed * 6.0 + t * 0.3) * 0.04;
		float rings = sin((r + warp) * density * 3.0 - t * 0.6 + seed * 10.0);
		v = smoothstep(0.2, 0.9, rings * 0.5 + 0.5);
		glow = exp(-r * 2.2);
	} else if (kind == 1) {
		float n = float(max(folds, 1));
		float sector = TAU / n;
		float aa = a + t * 0.25;
		aa = mod(aa, sector);
		aa = abs(aa - sector * 0.5);
		vec2 q = vec2(cos(aa), sin(aa)) * r;
		float pat = sin(q.x * density * 2.0 + seed * 8.0) * sin(q.y * density * 2.0 - seed * 5.0 + t * 0.5);
		v = smoothstep(-0.1, 0.6, pat * 0.5 + 0.5 + sin(r * 6.0 - t) * 0.15);
		glow = exp(-r * 1.6);
	} else {
		float nb = density * 2.0;
		float cell = floor((a + PI) / TAU * nb);
		float h = hash(vec2(cell, seed * 31.0));
		float ang = fract((a + PI) / TAU * nb);
		float line = smoothstep(0.5, 0.0, abs(ang - 0.5) * (1.0 + r * 5.0));
		float reach = 0.35 + h * 0.65;
		float pulse = 0.75 + 0.25 * sin(t * 2.0 + h * TAU);
		v = line * smoothstep(reach, reach - 0.35, r) * pulse;
		glow = exp(-r * 3.5);
	}

	vec3 col = mix(color_a.rgb, color_b.rgb, clamp(v, 0.0, 1.0));
	col += color_c.rgb * glow * 0.35;
	col *= 1.0 - smoothstep(0.7, 1.5, r) * 0.55;
	COLOR = vec4(col, 1.0);
}
