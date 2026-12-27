shader_type spatial;
render_mode unshaded, cull_disabled, shadows_disabled;
// Projectiles, particles and markers: flat palette colours, never dithered.
vec3 linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }
void fragment() { ALBEDO = linear(COLOR.rgb); }
