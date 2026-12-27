shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;
// Solid on purpose. A checkerboard lines up with the terrain dither at some camera positions and vanishes at others.
void fragment() {
	if (distance(UV, vec2(0.5)) > 0.5) { discard; }
	ALBEDO = vec3(0.0);
}
