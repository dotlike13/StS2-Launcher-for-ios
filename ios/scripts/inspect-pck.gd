extends SceneTree


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1:
		printerr("usage: godot --headless --script scripts/inspect-pck.gd -- /path/to/game.pck")
		quit(2)
		return

	if not ProjectSettings.load_resource_pack(args[0], true):
		printerr("failed to load PCK: %s" % args[0])
		quit(1)
		return

	print("Loaded: %s" % args[0])
	_walk("res://addons")
	for extension in [
		"res://addons/fmod/fmod.gdextension",
		"res://addons/sentry/sentry.gdextension",
		"res://addons/spine/spine_godot_extension.gdextension",
	]:
		if FileAccess.file_exists(extension):
			print("\n--- %s ---" % extension)
			print(FileAccess.get_file_as_string(extension))

	print("\n--- expected iOS native files ---")
	for native_file in [
		"res://addons/fmod/libs/ios/libGodotFmod.ios.template_release.xcframework",
		"res://addons/fmod/libs/ios/libfmod_iphoneos.a",
		"res://addons/fmod/libs/ios/libfmodstudio_iphoneos.a",
		"res://addons/spine/ios/libspine_godot.ios.template_release.framework",
	]:
		var exists := FileAccess.file_exists(native_file) or DirAccess.dir_exists_absolute(native_file)
		print("%s %s" % ["PRESENT" if exists else "MISSING", native_file])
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
		elif _is_relevant(child):
			print(child)
		name = directory.get_next()
	directory.list_dir_end()


func _is_relevant(path: String) -> bool:
	var lowered := path.to_lower()
	return (
		"fmod" in lowered
		or "spine" in lowered
		or "sentry" in lowered
		or "/ios/" in lowered
		or lowered.ends_with(".gdextension")
	)
