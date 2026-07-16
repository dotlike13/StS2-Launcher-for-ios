extends SceneTree


var _files: PackedStringArray = []
var _overrides: Dictionary = {}
var _skips: Dictionary = {}


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 3:
		printerr("usage: godot --headless --script repack-pck.gd -- INPUT.pck OUTPUT.pck OVERRIDE_DIR [res://skip ...]")
		quit(2)
		return

	var input_pck := args[0]
	var output_pck := args[1]
	var override_dir := args[2]
	for path in args.slice(3):
		_skips[path] = true

	if not ProjectSettings.load_resource_pack(input_pck, true):
		printerr("failed to load PCK: %s" % input_pck)
		quit(1)
		return

	_collect_pack_files("res://")
	_collect_overrides(override_dir, override_dir)
	for path in _overrides:
		_skips[path] = true

	var packer := PCKPacker.new()
	var start_error := packer.pck_start(output_pck)
	if start_error != OK:
		printerr("failed to create PCK: %s" % error_string(start_error))
		quit(1)
		return

	var added := 0
	for path in _files:
		if _skips.has(path):
			continue
		var add_error := packer.add_file(path, path)
		if add_error != OK:
			printerr("failed to add %s: %s" % [path, error_string(add_error)])
			quit(1)
			return
		added += 1
		if added % 2000 == 0:
			print("packed original files: %d" % added)

	for path in _overrides:
		var add_error := packer.add_file(path, _overrides[path])
		if add_error != OK:
			printerr("failed to add override %s: %s" % [path, error_string(add_error)])
			quit(1)
			return
		print("override: %s" % path)

	var flush_error := packer.flush()
	if flush_error != OK:
		printerr("failed to finish PCK: %s" % error_string(flush_error))
		quit(1)
		return

	print("wrote=%s original_files=%d overrides=%d" % [output_pck, added, _overrides.size()])
	quit()


func _collect_pack_files(path: String) -> void:
	var directory := DirAccess.open(path)
	if directory == null:
		return
	directory.include_hidden = true
	directory.list_dir_begin()
	var name := directory.get_next()
	while not name.is_empty():
		var child := path.path_join(name)
		if directory.current_is_dir():
			_collect_pack_files(child)
		else:
			_files.append(child)
		name = directory.get_next()
	directory.list_dir_end()


func _collect_overrides(root: String, path: String) -> void:
	var directory := DirAccess.open(path)
	if directory == null:
		return
	directory.include_hidden = true
	directory.list_dir_begin()
	var name := directory.get_next()
	while not name.is_empty():
		var child := path.path_join(name)
		if directory.current_is_dir():
			_collect_overrides(root, child)
		else:
			var relative_path := child.trim_prefix(root).trim_prefix("/")
			_overrides["res://" + relative_path] = child
		name = directory.get_next()
	directory.list_dir_end()
