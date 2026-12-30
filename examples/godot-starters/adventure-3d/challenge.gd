extends RefCounted

# Signals stay in this document. The host may listen for completion but must
# never treat client events as evidence of an entitlement or a trusted score.
static func emit(stage: String, status: String) -> void:
    var event := "challenge:%s:%s" % [stage, status]
    print(event)
    if OS.has_feature("web"):
        var window := JavaScriptBridge.get_interface("window")
        window.dispatchEvent(JavaScriptBridge.create_object("Event", event))
