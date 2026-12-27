shader_type spatial;
render_mode unshaded, cull_back;

// Units use exact palette colours with three hard light levels, so they stay crisp and bright.
instance uniform float flash = 0.0;
instance uniform float ghost = 0.0;   // cloaked, or a placement preview
varying vec3 n_world;

vec3 linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }

vec3 shade(vec3 c) {
	if (c.r > 0.9 && c.g > 0.9 && c.b < 0.5) { return vec3(0.6667, 0.3333, 0.0); } // yellow to brown
	if (abs(c.r - 0.6667) < 0.1 && abs(c.g - 0.3333) < 0.1 && c.b < 0.1) { return vec3(0.3333); } // brown to dark grey
	if (max(c.r, max(c.g, c.b)) < 0.7 && min(c.r, min(c.g, c.b)) < 0.1) { return vec3(0.3333); } // dark colours to dark grey
	return max(c - vec3(0.3333), vec3(0.0));
}

void vertex() { n_world = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz); }

void fragment() {
	ivec2 p = ivec2(FRAGCOORD.xy);
	bool even = ((p.x + p.y) & 1) == 0;
	if (ghost > 0.5 && even) { discard; }
	vec3 n = normalize(n_world);
	float l = dot(n, normalize(vec3(-0.35, 0.9, 0.55)));
	vec3 c = COLOR.rgb;
	vec3 s = shade(c);
	vec3 o = l > 0.5 ? c : (l > 0.05 ? (even ? c : s) : s);
	if (flash > 0.5) { o = vec3(1.0); }
	ALBEDO = linear(o);
}
