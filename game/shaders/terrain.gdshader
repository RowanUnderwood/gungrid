shader_type spatial;
render_mode unshaded, cull_back;

// Flat Tandy 16-colour tiled ground art with palette-swap explored fog (no 1-pixel dither; see docs/ART.md).
// Textures are sampled without source_color so exact sRGB palette bytes come through before linear().
// COLOR.r is the surface type (0..6), COLOR.g is wall/surface light.
uniform sampler2D fog : filter_linear, repeat_disable;
uniform sampler2D tex_low : filter_nearest, repeat_enable;
uniform sampler2D tex_high : filter_nearest, repeat_enable;
uniform sampler2D tex_rough : filter_nearest, repeat_enable;
uniform sampler2D tex_cliff : filter_nearest, repeat_enable;
uniform float map_size = 72.0;

varying vec3 world;

const vec3 BLACK = vec3(0.0);
const vec3 BLUE = vec3(0.0, 0.0, 0.6666667);
const vec3 CYAN = vec3(0.0, 0.6666667, 0.6666667);
const vec3 DARK = vec3(0.33333334);
const vec3 GREY = vec3(0.6666667);

float hash(vec2 p) { return fract(sin(dot(p, vec2(41.3, 289.1))) * 43758.5); }
float noise(vec2 p) {
	vec2 i = floor(p), f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0)), f.x), f.y);
}

// World-locked 2x2 coarse Bayer (never 1px checkerboard, so LCD-safe while softening cloud edges).
float bayer2x2(vec2 p) {
	ivec2 i = ivec2(mod(floor(p), 2.0));
	const float m[4] = float[](0.0, 2.0, 3.0, 1.0);
	return (m[i.y * 2 + i.x] + 0.5) / 4.0;
}

vec3 linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }

// Strict Tandy palette step-down for explored fog and shadowed cliff walls.
vec3 darken(vec3 c) {
	if (c.r > 0.85 && c.g > 0.85 && c.b > 0.85) { return GREY; }
	if (c.r < 0.2 && c.g > 0.5 && c.b > 0.5) { return BLUE; } // cyan -> blue
	if (max(c.r, max(c.g, c.b)) > 0.5) {
		if (c.r < 0.2 && c.g < 0.2) { return BLACK; } // blue -> black
		return DARK; // grey, brown, green, red, magenta -> dark
	}
	return BLACK; // dark, black -> black
}

void vertex() { world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

void fragment() {
	int type = int(COLOR.r * 8.0 + 0.5);
	float light = COLOR.g;
	// 128x128 tile mapped across 4x4 world tiles (~32 texels/tile, ~1:1 at 640x360).
	vec2 uv = world.xz * 0.25;
	vec3 c = DARK;
	float water_w = 0.0;
	if (type == 0) {
		c = texture(tex_low, uv).rgb;
	} else if (type == 1) {
		c = texture(tex_rough, uv).rgb;
	} else if (type == 2) { // coolant: drifting reflected clouds over deep blue
		float n = noise(world.xz * 0.45) * 0.6 + noise(world.xz * 1.7) * 0.4;
		water_w = sin(world.x * 1.6 + TIME * 0.7 + n * 5.0) * sin(world.z * 1.3 - TIME * 0.5);
		float k = smoothstep(0.25, 0.95, water_w) * 0.75;
		c = k > bayer2x2(world.xz * 12.0) ? CYAN : BLUE;
	} else if (type == 3) { // crisp horizontal ramp treads perpendicular to slope
		float tread = fract(world.y * 5.0);
		c = tread < 0.22 ? BLACK : (tread < 0.36 ? GREY : DARK);
	} else if (type == 4 && light >= 0.8) { // rock cap
		c = texture(tex_cliff, world.xz * 0.3).rgb;
	} else if (type == 5) { // high ground plateau
		c = texture(tex_high, uv).rgb;
	} else { // cliff wall (type 6) or rock side face (type 4, light < 0.8)
		float u = (world.x + world.z) * 0.25;
		float v = clamp(1.0 - mod(max(world.y, 0.0), 0.901) / 0.9, 0.01, 0.99);
		c = texture(tex_cliff, vec2(u, v)).rgb;
		if (light < 0.45) { c = darken(c); }
	}

	float seen = texture(fog, world.xz / map_size).r;
	if (seen < 0.22) {
		c = BLACK;
	} else if (seen < 0.72) {
		// Explored coolant stays blue with dark shadow troughs so the river never vanishes into unexplored black.
		if (type == 2) { c = water_w < -0.35 ? BLACK : BLUE; }
		else { c = darken(c); }
	}
	ALBEDO = linear(c);
}
