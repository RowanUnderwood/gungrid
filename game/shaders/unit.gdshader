shader_type spatial;
render_mode unshaded, cull_back;

// Units use exact palette colours with three hard light levels, so they stay crisp and bright.
// Structure faces encode their building texture slot in COLOR.a (0.2 Base, 0.4 Factory, 0.6 Depot, 0.8 Shop)
// and map the 4-level grayscale mask onto the entity's exact Tandy palette ramp (Black / Dark / TeamDark / Team).
uniform sampler2D tex_base : filter_nearest, repeat_enable;
uniform sampler2D tex_factory : filter_nearest, repeat_enable;
uniform sampler2D tex_depot : filter_nearest, repeat_enable;
uniform sampler2D tex_shop : filter_nearest, repeat_enable;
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
	vec3 o;
	if (COLOR.a < 0.9) {
		float m = COLOR.a < 0.3 ? texture(tex_base, UV).r
			: (COLOR.a < 0.5 ? texture(tex_factory, UV).r
			: (COLOR.a < 0.7 ? texture(tex_depot, UV).r : texture(tex_shop, UV).r));
		vec3 d = shade(s);
		if (l > 0.5) {
			o = m < 0.15 ? vec3(0.0) : (m < 0.5 ? s : c);
		} else if (l > 0.05) {
			o = m < 0.15 ? vec3(0.0) : (m < 0.5 ? d : (m > 0.85 ? c : s));
		} else {
			o = m < 0.2 ? vec3(0.0) : (m < 0.55 ? d : s);
		}
	} else {
		o = l > 0.5 ? c : (l > 0.05 ? (even ? c : s) : s);
	}
	if (flash > 0.5) { o = vec3(1.0); }
	ALBEDO = linear(o);
}
