extends SceneTree


var _patterns: PackedStringArray
var _matches := 0


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 2:
		printerr("usage: godot --headless --script scan-pck-text.gd -- INPUT.pck PATTERN [...]")
		quit(2)
		return

	_patterns = PackedStringArray(args.slice(1))
	if not ProjectSettings.load_resource_pack(args[0], true):
		printerr("failed to load PCK: %s" % args[0])
		quit(1)
		return

	_walk("res://")
	print("matches=%d" % _matches)
	quit()


func _walk(path: String) -> void:
	var directory := DirAccess.open(path)
	if directory == null:
		return

	directory.list_dir_begin()
	var name := directory.get_next()
	while not name.is_empty():
		var child := path.path_join(name)
		if directory.current_is_dir():
			_walk(child)
		elif child.ends_with(".tscn") or child.ends_with(".tres") or child.ends_with(".cfg") or child.ends_with(".remap"):
			var contents := FileAccess.get_file_as_string(child)
			for pattern in _patterns:
				if pattern in contents:
					print("%s: %s" % [pattern, child])
					_matches += 1
					break
		name = directory.get_next()
	directory.list_dir_end()
