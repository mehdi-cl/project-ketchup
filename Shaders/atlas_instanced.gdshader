// Sprite instancié (MultiMeshInstance2D) lisant sa frame dans un atlas via INSTANCE_CUSTOM.
// INSTANCE_CUSTOM : x = colonne, y = ligne, z = miroir horizontal (0/1), w = flash de dégâts (0..1)
shader_type canvas_item;

uniform vec2 atlas_cells = vec2(10.0, 18.0);

varying float v_flash;

void vertex() {
	vec2 uv = UV;
	if (INSTANCE_CUSTOM.z > 0.5) {
		uv.x = 1.0 - uv.x;
	}
	UV = (INSTANCE_CUSTOM.xy + uv) / atlas_cells;
	v_flash = INSTANCE_CUSTOM.w;
}

void fragment() {
	vec4 t = texture(TEXTURE, UV);
	vec3 col = mix(t.rgb, vec3(1.0, 0.85, 0.8), v_flash);
	COLOR = vec4(col, t.a) * COLOR;
}
