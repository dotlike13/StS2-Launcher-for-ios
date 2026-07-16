extends SceneTree


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 3:
		printerr("usage: godot --headless --script extract-pck-files.gd -- INPUT.pck OUTPUT_DIR res://path [...]")
		quit(2)
		return

	var input_pck := args[0]
	var output_dir := args[1]
	if not ProjectSettings.load_resource_pack(input_pck, true):
		printerr("failed to load PCK: %s" % input_pck)
		quit(1)
		return

	for resource_path in args.slice(2):
		if not FileAccess.file_exists(resource_path):
			printerr("missing: %s" % resource_path)
			continue

		var relative_path: String = resource_path.trim_prefix("res://")
		var destination := output_dir.path_join(relative_path)
		DirAccess.make_dir_recursive_absolute(destination.get_base_dir())
		var source_file := FileAccess.open(resource_path, FileAccess.READ)
		var destination_file := FileAccess.open(destination, FileAccess.WRITE)
		if source_file == null or destination_file == null:
			printerr("failed to copy: %s" % resource_path)
			quit(1)
			return
		destination_file.store_buffer(source_file.get_buffer(source_file.get_length()))
		print("extracted: %s" % resource_path)

	quit()
