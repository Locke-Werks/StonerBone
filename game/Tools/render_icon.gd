extends SceneTree

# Renders the application icon source at 1024px from the card-art shader plus a
# bone glyph, so the icon follows the same no-AI-art rule as the cards.
# Run windowed (it needs a renderer):
#   godot --path game --script res://Tools/render_icon.gd -- <out.png>
# Rounded corners and the multi-size .ico are done afterwards in Pillow.

const SIZE := 1024

class Bone extends Control:
	func _draw() -> void:
		var c := Vector2(SIZE, SIZE) * 0.5
		var dir := Vector2(1, -1).normalized()
		var perp := Vector2(dir.y, -dir.x)
		var half := SIZE * 0.25
		var shaft := SIZE * 0.1
		var knob := SIZE * 0.12
		_bone(c, dir, perp, half, shaft + 26.0, knob + 26.0, Color(0.02, 0.0, 0.04, 0.85))
		_bone(c, dir, perp, half, shaft, knob, Color(1.0, 0.97, 0.88))

	func _bone(c: Vector2, dir: Vector2, perp: Vector2, half: float, shaft: float, knob: float, col: Color) -> void:
		var a := c - dir * half
		var b := c + dir * half
		draw_colored_polygon(PackedVector2Array([
			a + perp * shaft, b + perp * shaft, b - perp * shaft, a - perp * shaft]), col)
		for end in [a, b]:
			var outward: Vector2 = (end - c).normalized()
			draw_circle(end + perp * knob * 0.8 + outward * knob * 0.35, knob, col)
			draw_circle(end - perp * knob * 0.8 + outward * knob * 0.35, knob, col)

func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	var out := args[0] if args.size() > 0 else "user://icon_1024.png"

	var vp := SubViewport.new()
	vp.size = Vector2i(SIZE, SIZE)
	vp.transparent_bg = true
	vp.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(vp)

	var bg := ColorRect.new()
	bg.size = Vector2(SIZE, SIZE)
	var mat := ShaderMaterial.new()
	mat.shader = load("res://Art/card_art.gdshader")
	# Engine pattern, frozen (speed 0), in the CopyTrigger magenta palette.
	mat.set_shader_parameter("kind", 1)
	mat.set_shader_parameter("seed", 0.37)
	mat.set_shader_parameter("folds", 8)
	mat.set_shader_parameter("speed", 0.0)
	mat.set_shader_parameter("density", 6.5)
	mat.set_shader_parameter("color_a", Color("2a0628"))
	mat.set_shader_parameter("color_b", Color("b02aa6"))
	mat.set_shader_parameter("color_c", Color("ffb0f4"))
	bg.material = mat
	vp.add_child(bg)

	var bone := Bone.new()
	bone.size = Vector2(SIZE, SIZE)
	vp.add_child(bone)

	for i in 4:
		await process_frame
	await RenderingServer.frame_post_draw
	var img := vp.get_texture().get_image()
	img.save_png(out)
	print("wrote ", out)
	quit(0)
