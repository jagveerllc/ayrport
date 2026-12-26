# SPDX-License-Identifier: Apache-2.0
@tool
extends EditorExportPlugin
## Packages a Web export for Ayrport once Godot has written it: copies the SDK (web/ayrport.v2.js and
## web/ayrport-godot.v2.js) next to the HTML page, loads both in its <head> before the engine, and writes the
## ayrport-game.json manifest. Zip the export directory's contents (not the directory) and upload the ZIP.

const MARKER := "<!-- ayrport-game-services-v2 -->"
const SCRIPTS: PackedStringArray = ["ayrport.v2.js", "ayrport-godot.v2.js"]
const WEB_DIRECTORY := "res://addons/ayrport/web/"

var _html := ""


func _get_name() -> String:
	return "Ayrport"


func _export_begin(features: PackedStringArray, _is_debug: bool, path: String, _flags: int) -> void:
	_html = ""
	if features.has("web") and path.get_extension().to_lower() == "html":
		_html = path if path.is_absolute_path() else ProjectSettings.globalize_path("res://").path_join(path)


func _export_end() -> void:
	# Godot calls this after the Web platform has written the page and the engine files.
	if _html == "":
		return
	var html_path := _html.simplify_path()
	_html = ""
	if html_path.get_file() != "index.html":
		# Ayrport always starts a game at index.html, so any other page name would fail after the upload.
		push_error("Ayrport: export the Web preset to index.html, not %s; the export was not packaged." % html_path.get_file())
		return
	var page := FileAccess.get_file_as_string(html_path)
	if page == "" or not page.contains("</head>"):
		push_error("Ayrport: %s has no <head> to load the SDK in; the export was not packaged." % html_path)
		return
	var directory := html_path.get_base_dir()
	for script in SCRIPTS:
		var source := FileAccess.get_file_as_bytes(WEB_DIRECTORY + script)
		var copy := FileAccess.open(directory.path_join(script), FileAccess.WRITE)
		if source.is_empty() or copy == null:
			push_error("Ayrport: could not copy %s into the export." % script)
			return
		copy.store_buffer(source)
		copy.close()
	if not page.contains(MARKER):
		var tags := MARKER
		for script in SCRIPTS:
			tags += '\n<script src="%s"></script>' % script
		var file := FileAccess.open(html_path, FileAccess.WRITE)
		file.store_string(page.replace("</head>", tags + "\n</head>"))
		file.close()
	var data := {
		"schemaVersion": 2,
		"runtime": "web",
		"entrypoint": "index.html",
		"engine": "godot",
	}
	# Keep declarations explicit. Never discover or execute level scripts during export.
	if ProjectSettings.has_setting("ayrport/gamelets"):
		data["gamelets"] = ProjectSettings.get_setting("ayrport/gamelets")
	var manifest := FileAccess.open(directory.path_join("ayrport-game.json"), FileAccess.WRITE)
	if not manifest:
		push_error("Ayrport: could not write ayrport-game.json.")
		return
	manifest.store_string(JSON.stringify(data, "  ", false) + "\n")
	manifest.close()
	print("Ayrport: packaged %s (zip the contents of %s and upload the ZIP)." % [html_path.get_file(), directory])
