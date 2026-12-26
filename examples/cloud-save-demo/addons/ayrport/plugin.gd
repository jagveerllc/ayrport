# SPDX-License-Identifier: Apache-2.0
@tool
extends EditorPlugin
## Enabling the add-on registers the "Ayrport" autoload (ayrport.gd) and packages every Web export for Ayrport
## (export_plugin.gd). Disabling it removes the autoload again.

const AUTOLOAD := "Ayrport"
const AUTOLOAD_PATH := "res://addons/ayrport/ayrport.gd"

var _export_plugin: EditorExportPlugin


func _enter_tree() -> void:
	_export_plugin = preload("res://addons/ayrport/export_plugin.gd").new()
	add_export_plugin(_export_plugin)


func _exit_tree() -> void:
	remove_export_plugin(_export_plugin)
	_export_plugin = null


func _enable_plugin() -> void:
	if not ProjectSettings.has_setting("autoload/" + AUTOLOAD):
		add_autoload_singleton(AUTOLOAD, AUTOLOAD_PATH)


func _disable_plugin() -> void:
	if ProjectSettings.has_setting("autoload/" + AUTOLOAD):
		remove_autoload_singleton(AUTOLOAD)
