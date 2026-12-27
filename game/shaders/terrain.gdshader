shader_type spatial;
render_mode unshaded, cull_back;

// Terrain uses only the muted half of the palette. All mixing is ordered dither locked to the
// world, so it does not crawl when the camera scrolls. COLOR.r is the surface type, COLOR.g light.
uniform sampler2D fog : filter_linear, repeat_disable;
uniform float map_size = 72.0;
uniform vec2 scroll = vec2(0.0);

varying vec3 world;

const vec3 BLACK = vec3(0.0);
const vec3 BLUE = vec3(0.0, 0.0, 0.6667);
const vec3 GREEN = vec3(0.0, 0.6667, 0.0);
const vec3 CYAN = vec3(0.0, 0.6667, 0.6667);
const vec3 BROWN = vec3(0.6667, 0.3333, 0.0);
const vec3 GREY = vec3(0.3333);

float bayer(vec2 p) {
	ivec2 i = ivec2(mod(p, 4.0));
	const float m[16] = float[](0.0, 8.0, 2.0, 10.0, 12.0, 4.0, 14.0, 6.0, 3.0, 11.0, 1.0, 9.0, 15.0, 7.0, 13.0, 5.0);
	return (m[i.y * 4 + i.x] + 0.5) / 16.0;
}

float hash(vec2 p) { return fract(sin(dot(p, vec2(41.3, 289.1))) * 43758.5); }
float noise(vec2 p) {
	vec2 i = floor(p), f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0)), f.x), f.y);
}

vec3 linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }

void vertex() { world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

void fragment() {
	float b = bayer(floor(FRAGCOORD.xy) + scroll);
	int type = int(COLOR.r * 8.0 + 0.5);
	float light = COLOR.g;
	float n = noise(world.xz * 0.45) * 0.6 + noise(world.xz * 1.7 + world.y * 3.0) * 0.4;
	vec3 lo = BLACK, hi = GREY;
	float k = 0.0;
	if (type == 0) { k = 0.12 + n * 0.42; }                                    // ground
	else if (type == 1) { lo = BLACK; hi = BROWN; k = 0.18 + n * 0.5; }        // rough
	else if (type == 2) {                                                       // coolant
		float w = sin(world.x * 1.6 + TIME * 0.7 + n * 5.0) * sin(world.z * 1.3 - TIME * 0.5);
		lo = BLUE; hi = CYAN; k = smoothstep(0.35, 1.0, w) * 0.6;
	}
	else if (type == 3) { k = 0.42 + n * 0.2 + step(0.5, fract((world.x + world.z) * 1.5)) * 0.18; } // ramp
	else if (type == 4) { lo = GREY; hi = BROWN; k = n * 0.6; if (light < 0.6) { lo = BLACK; } }      // rock
	else if (type == 5) { k = 0.3 + n * 0.45; }                                 // high ground
	else { lo = BLACK; hi = GREY; k = light * 0.9 + n * 0.12 + step(0.86, fract(world.y * 3.0)) * 0.3; }  // cliff wall
	vec3 c = k > b ? hi : lo;
	float seen = texture(fog, world.xz / map_size).r;
	// Explored but unseen ground keeps about half its pixels; unexplored ground is black.
	if (seen * 1.05 < bayer(floor(FRAGCOORD.xy) + scroll + vec2(2.0, 1.0))) { c = BLACK; }
	ALBEDO = linear(c);
}
