class_name AudioManagerProxy
extends Node

# Boot-only audio facade used when the licensed FMOD iOS SDK is unavailable.
# Keep method names in sync with NAudioManager's calls.

func play_loop(_path: String, _uses_loop_param: bool) -> void:
	pass


func stop_loop(_path: String) -> void:
	pass


func set_param(_path: String, _parameter: String, _value: float) -> void:
	pass


func stop_all_loops() -> void:
	pass


func play_one_shot(_path: String, _parameters: Dictionary, _volume: float = 1.0) -> void:
	pass


func play_music(_music: String) -> void:
	pass


func update_music_parameter(_parameter: String, _value: String) -> void:
	pass


func stop_music() -> void:
	pass


func set_master_volume(_volume: float) -> void:
	pass


func set_sfx_volume(_volume: float) -> void:
	pass


func set_ambience_volume(_volume: float) -> void:
	pass


func set_bgm_volume(_volume: float) -> void:
	pass
