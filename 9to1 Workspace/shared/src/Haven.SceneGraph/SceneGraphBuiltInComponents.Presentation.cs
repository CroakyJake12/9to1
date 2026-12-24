using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

public static partial class SceneGraphBuiltInCatalog
{
    private static readonly SceneGraphComponentDefinition[] InputComponents =
    [
        ComponentCore(
            "9to1.input.action", "Input", SceneGraphCategories.Input,
            "One input action (digital button, analogue axis or 2D axis) with bindings, dead zone and typed events.",
            "gamepad",
            [
                Str("ActionName", "Fire", "Stable action name used by configuration and scripts.", "Action", 64),
                Enum("ValueType", "Digital", ["Digital", "Axis", "Axis2D"], "Kind of value the action produces.", "Action"),
                Array("Bindings", SceneGraphValueType.Struct(
                    Field("device", SceneGraphValueType.Enumeration("Keyboard", "Mouse", "Gamepad"), "Input device."),
                    Field("control", SceneGraphValueType.String(48), "Key, button or axis name."),
                    Field("scale", SceneGraphValueType.Number(-100, 100), "Value scale."),
                    Field("modifiers", SceneGraphValueType.Array(SceneGraphValueType.String(24)), "Required modifier keys.")), null,
                    "Bindings for this action. Empty uses the project's Input_Configuration mapping.", "Binding", 12),
                Num("DeadZone", 0.15, "Analogue dead zone between 0 and 1.", "Action", 0, 1),
                Bool("Enabled", true, "Whether the action dispatches events.", "Action"),
                Bool("Pressed", false, "Whether the action is currently pressed.", "Runtime", runtime: true),
                Num("Value", 0, "Current digital or axis value.", "Runtime", runtime: true),
                Vector("Axis", 0, 0, 0, "Current 2D axis value (x, y).", "Runtime", runtime: true),
                Int("PressCount", 0, "Number of presses since creation.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Enable", "Enable action dispatch."),
                Method("Disable", "Disable action dispatch and release any pressed state."),
                Method("SetPressed", "Feed a digital state from the input backend or a test harness.", [Param("pressed", SceneGraphValueType.Boolean(), "True when pressed.")], SceneGraphValueType.Boolean()),
                Method("SetAxis", "Feed an analogue axis value.", [Param("value", SceneGraphValueType.Number(-1, 1), "Axis value.")], null),
                Method("Rebind", "Replace this action's bindings at runtime.", [Param("device", SceneGraphValueType.Enumeration("Keyboard", "Mouse", "Gamepad"), "Input device."), Param("control", SceneGraphValueType.String(48), "Key, button or axis name.")], null),
                Method("Reset", "Clear pressed and axis state without raising release events.")
            ],
            [
                Event("OnPressed", "Raised when the action transitions to pressed."),
                Event("OnReleased", "Raised when the action transitions to released."),
                Event("OnAxisChanged", "Raised when an axis value changes.", Payload("value", SceneGraphValueType.Number(-1, 1), "New axis value."))
            ],
            ["input", "action", "binding", "keyboard", "mouse", "gamepad"],
            "Input actions are Scene Graph components, not separate primary asset types. Bind Input.OnPressed and OnReleased to capabilities such as Hitscan_Weapon.Fire, Animation.Play and Sound.Play through the Inspector or Automations Graph. Native Unreal Enhanced Input is mapped by the UE6 provider where enabled.",
            InputFeature),

        ComponentCore(
            "9to1.input.configuration", "Input_Configuration", SceneGraphCategories.Input,
            "Project-level input settings and default action mappings owned by a scene entity.",
            "sliders",
            [
                Num("MouseSensitivity", 1, "Global mouse look sensitivity multiplier.", "Pointer", 0.05, 20),
                Bool("InvertY", false, "Invert vertical pointer look.", "Pointer"),
                Num("GamepadDeadZone", 0.15, "Default gamepad analogue dead zone.", "Gamepad", 0, 1),
                Num("GamepadLookSensitivity", 1, "Gamepad look sensitivity multiplier.", "Gamepad", 0.05, 20),
                Array("DefaultMappings", SceneGraphValueType.Struct(
                    Field("actionName", SceneGraphValueType.String(64), "Action name."),
                    Field("device", SceneGraphValueType.Enumeration("Keyboard", "Mouse", "Gamepad"), "Input device."),
                    Field("control", SceneGraphValueType.String(48), "Control name."),
                    Field("scale", SceneGraphValueType.Number(-100, 100), "Value scale.")), null,
                    "Default bindings used by Input actions without explicit bindings.", "Mappings", 64)
            ],
            [
                Method("SetMouseSensitivity", "Change pointer sensitivity.", [Param("sensitivity", SceneGraphValueType.Number(0.05, 20), "Sensitivity multiplier.")]),
                Method("SetGamepadDeadZone", "Change default gamepad dead zone.", [Param("deadZone", SceneGraphValueType.Number(0, 1), "Dead zone.")]),
                Method("SetMapping", "Add or replace a default action mapping.", [
                    Param("actionName", SceneGraphValueType.String(64), "Action name."),
                    Param("device", SceneGraphValueType.Enumeration("Keyboard", "Mouse", "Gamepad"), "Input device."),
                    Param("control", SceneGraphValueType.String(48), "Control name."),
                    Param("scale", SceneGraphValueType.Number(-100, 100), "Value scale.", 1.0, false)])
            ],
            [
                Event("OnInputSettingsChanged", "Raised when a setting or mapping changes.")
            ],
            ["input", "configuration", "mapping", "sensitivity", "deadzone"],
            "Input_Configuration owns global mapping and sensitivity settings. Individual Input actions own their state and events. The shared 9to1 project input settings and native engine input systems remain the storage and backend.",
            InputFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] AnimationComponents =
    [
        ComponentCore(
            "9to1.animation.player", "Animation", SceneGraphCategories.Animation,
            "Cue-driven animation playback usable by weapons, vehicles, characters, doors or any animated entity.",
            "play",
            [
                Asset("DefaultAnimation", "", "animation", "Animation played when Play is called without a cue.", "Animation"),
                Array("Cues", SceneGraphValueType.Struct(
                    Field("cueName", SceneGraphValueType.String(48), "Cue name such as Fire, Reload or Idle."),
                    Field("animation", SceneGraphValueType.Asset("animation"), "Animation asset for this cue."),
                    Field("speed", SceneGraphValueType.Number(0.01, 20), "Playback speed multiplier."),
                    Field("loop", SceneGraphValueType.Boolean(), "Loop this cue.")), null,
                    "Named animation cues. Each cue is selected by Play(cue).", "Animation", 32),
                Num("Speed", 1, "Global playback speed multiplier.", "Playback", 0.01, 20),
                Bool("Loop", false, "Loop the current cue by default.", "Playback"),
                Num("DefaultCueDuration", 1.0, "Duration in seconds used for animation cues when no asset length is available.", "Playback", 0.01, 3600, "s"),
                Str("CurrentCue", "", "Currently playing cue name.", "Runtime", 48, runtime: true),
                Bool("Playing", false, "Whether an animation is playing.", "Runtime", runtime: true),
                Bool("Paused", false, "Whether playback is paused.", "Runtime", runtime: true),
                Num("CurrentTime", 0, "Elapsed time in the current cue.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Play", "Play a named cue, or the default animation when cue is empty.", [Param("cue", SceneGraphValueType.String(48), "Cue name.", "", false)], SceneGraphValueType.Boolean()),
                Method("Stop", "Stop playback and clear the current cue."),
                Method("Pause", "Pause playback at the current time."),
                Method("Resume", "Resume a paused animation."),
                Method("SetSpeed", "Change global playback speed.", [Param("speed", SceneGraphValueType.Number(0.01, 20), "Speed multiplier.")]),
                Method("SetCue", "Add or replace a named cue.", [Param("cue", SceneGraphValueType.String(48), "Cue name."), Param("animation", SceneGraphValueType.Asset("animation"), "Animation asset."), Param("speed", SceneGraphValueType.Number(0.01, 20), "Playback speed.", 1.0, false), Param("loop", SceneGraphValueType.Boolean(), "Loop the cue.", false, false)])
            ],
            [
                Event("OnPlayed", "Raised when a cue starts.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnCompleted", "Raised when a non-looping cue completes.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnPaused", "Raised when playback pauses."),
                Event("OnResumed", "Raised when playback resumes.")
            ],
            ["animation", "playback", "cue", "reusable"],
            "Animation is presentation-only and reusable on any entity. It never owns weapon or vehicle logic; gameplay components call Play with a cue or bind events to it.",
            AnimationFeature),

        ComponentCore(
            "9to1.animation.graph", "Animation_Graph", SceneGraphCategories.Animation,
            "Parameter-driven animation graph resource binding for state machines and blend layers.",
            "transition",
            [
                Asset("GraphAsset", "", "animation-graph", "Animation graph asset evaluated at runtime.", "Graph"),
                Array("Parameters", SceneGraphValueType.Struct(
                    Field("name", SceneGraphValueType.String(48), "Parameter name."),
                    Field("type", SceneGraphValueType.Enumeration("Boolean", "Number", "Trigger"), "Parameter kind."),
                    Field("value", SceneGraphValueType.String(64), "Current serialized value.")), null,
                    "Graph parameters. Runtime updates are reflected here.", "Graph", 32),
                Num("EvaluationRate", 30, "Graph evaluation rate in hertz.", "Graph", 1, 240, "Hz"),
                Bool("Active", true, "Whether the graph evaluates.", "Graph")
            ],
            [
                Method("SetBool", "Set a boolean graph parameter.", [Param("name", SceneGraphValueType.String(48), "Parameter name."), Param("value", SceneGraphValueType.Boolean(), "Parameter value.")], SceneGraphValueType.Boolean()),
                Method("SetNumber", "Set a numeric graph parameter.", [Param("name", SceneGraphValueType.String(48), "Parameter name."), Param("value", SceneGraphValueType.Number(-1_000_000, 1_000_000), "Parameter value.")], SceneGraphValueType.Boolean()),
                Method("Trigger", "Fire a trigger parameter.", [Param("name", SceneGraphValueType.String(48), "Parameter name.")], SceneGraphValueType.Boolean()),
                Method("SetActive", "Activate or deactivate graph evaluation.", [Param("active", SceneGraphValueType.Boolean(), "True to evaluate.")])
            ],
            [
                Event("OnParameterChanged", "Raised when a parameter changes.", Payload("name", SceneGraphValueType.String(48), "Parameter name.")),
                Event("OnGraphActivated", "Raised when evaluation starts."),
                Event("OnGraphDeactivated", "Raised when evaluation stops.")
            ],
            ["animation", "graph", "state-machine", "blend"],
            "Animation_Graph references an animation graph asset and owns parameter values. It is distinct from the shared Automations Graph, which owns gameplay and event automation.",
            AnimationFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] SoundComponents =
    [
        ComponentCore(
            "9to1.sound.player", "Sound", SceneGraphCategories.Sound,
            "Cue-driven audio playback usable for weapon, environment, character and UI or world sound.",
            "volume",
            [
                Asset("SoundAsset", "", "sound", "Default sound asset.", "Sound"),
                Array("Cues", SceneGraphValueType.Struct(
                    Field("cueName", SceneGraphValueType.String(48), "Cue name such as Gunshot, Reload or Empty."),
                    Field("sound", SceneGraphValueType.Asset("sound"), "Sound asset for this cue."),
                    Field("volume", SceneGraphValueType.Number(0, 4), "Cue volume multiplier."),
                    Field("pitch", SceneGraphValueType.Number(0.1, 4), "Cue pitch multiplier."),
                    Field("loop", SceneGraphValueType.Boolean(), "Loop this cue.")), null,
                    "Named sound cues selected by Play(cue).", "Sound", 32),
                Num("Volume", 1, "Master volume multiplier.", "Playback", 0, 4),
                Num("Pitch", 1, "Master pitch multiplier.", "Playback", 0.1, 4),
                Bool("Loop", false, "Loop the default sound.", "Playback"),
                Bool("Spatialized", true, "Attenuate and pan in 3D.", "Spatialisation"),
                Num("AttenuationRadius", 2500, "Distance at which spatial sound fades out.", "Spatialisation", 1, 1_000_000, "cm"),
                Array("ActiveCues", SceneGraphValueType.String(48), [], "Cues currently playing.", "Runtime", 32),
                Bool("IsPlaying", false, "Whether any cue is playing.", "Runtime", runtime: true)
            ],
            [
                Method("Play", "Play a named cue or the default sound.", [Param("cue", SceneGraphValueType.String(48), "Cue name.", "", false)], SceneGraphValueType.Boolean()),
                Method("Stop", "Stop a named cue, or all cues when empty.", [Param("cue", SceneGraphValueType.String(48), "Cue name.", "", false)]),
                Method("SetVolume", "Change master volume.", [Param("volume", SceneGraphValueType.Number(0, 4), "Volume multiplier.")]),
                Method("SetPitch", "Change master pitch.", [Param("pitch", SceneGraphValueType.Number(0.1, 4), "Pitch multiplier.")]),
                Method("SetCue", "Add or replace a cue.", [Param("cue", SceneGraphValueType.String(48), "Cue name."), Param("sound", SceneGraphValueType.Asset("sound"), "Sound asset."), Param("volume", SceneGraphValueType.Number(0, 4), "Volume.", 1.0, false), Param("pitch", SceneGraphValueType.Number(0.1, 4), "Pitch.", 1.0, false), Param("loop", SceneGraphValueType.Boolean(), "Loop.", false, false)])
            ],
            [
                Event("OnStarted", "Raised when a cue starts.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnFinished", "Raised when a non-looping cue finishes.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnStopped", "Raised when a cue is stopped.", Payload("cue", SceneGraphValueType.String(48), "Cue name."))
            ],
            ["sound", "audio", "cue", "reusable"],
            "Sound owns audio playback cues only and works on any entity. On Unreal Engine 6 the Games provider maps playback to native audio components when available and records whether native playback was performed.",
            SoundFeature,
            examples: ["Bind Hitscan_Weapon.OnFire -> Sound.Play with the literal cue Gunshot; OnMagazineEmpty -> Sound.Play with Empty."]),

        ComponentCore(
            "9to1.sound.pgc-audio", "PGC_Audio", SceneGraphCategories.Sound,
            "MetaSound-backed procedural audio parameter control and cue playback.",
            "wave",
            [
                Asset("MetaSoundAsset", "", "metasound", "MetaSound source asset.", "MetaSound"),
                Array("Parameters", SceneGraphValueType.Struct(
                    Field("name", SceneGraphValueType.String(48), "MetaSound input parameter."),
                    Field("number", SceneGraphValueType.Number(-1_000_000, 1_000_000), "Numeric value."),
                    Field("text", SceneGraphValueType.String(64), "Text value.")), null,
                    "Exposed MetaSound parameters.", "MetaSound", 32),
                Bool("AutoPlay", false, "Play when created.", "Playback"),
                Bool("Looping", true, "Keep the MetaSound playing.", "Playback"),
                Num("Volume", 1, "Output volume.", "Playback", 0, 4),
                Bool("IsPlaying", false, "Whether the source is running.", "Runtime", runtime: true)
            ],
            [
                Method("Play", "Start the MetaSound source."),
                Method("Stop", "Stop the MetaSound source."),
                Method("SetNumberParameter", "Set a numeric MetaSound input.", [Param("name", SceneGraphValueType.String(48), "Parameter name."), Param("value", SceneGraphValueType.Number(-1_000_000, 1_000_000), "Parameter value.")], SceneGraphValueType.Boolean()),
                Method("SetTextParameter", "Set a text MetaSound input.", [Param("name", SceneGraphValueType.String(48), "Parameter name."), Param("value", SceneGraphValueType.String(64), "Parameter value.")], SceneGraphValueType.Boolean()),
                Method("SetVolume", "Change output volume.", [Param("volume", SceneGraphValueType.Number(0, 4), "Volume multiplier.")])
            ],
            [
                Event("OnStarted", "Raised when the source starts."),
                Event("OnStopped", "Raised when the source stops."),
                Event("OnParameterChanged", "Raised when a MetaSound parameter changes.", Payload("name", SceneGraphValueType.String(48), "Parameter name."))
            ],
            ["sound", "metasound", "procedural", "audio"],
            "PGC_Audio owns MetaSound parameters and playback. It requires the MetaSound engine feature; the UE6 provider verifies the MetasoundExperimental plugin is installed rather than faking rendering.",
            SoundFeature,
            dependencies: [Requires("9to1.sound.player", reason: "PGC_Audio extends the shared Sound playback contract.")],
            requiredFeatureId: "9to1.feature.metasound"),
    ];

    private static readonly SceneGraphComponentDefinition[] VfxAndUiComponents =
    [
        ComponentCore(
            "9to1.vfx.player", "Visual_Effect", SceneGraphCategories.Vfx,
            "Cue-driven Niagara visual effect playback reusable on any entity.",
            "sparkles",
            [
                Asset("SystemAsset", "", "niagara", "Default Niagara system asset.", "Effect"),
                Array("Cues", SceneGraphValueType.Struct(
                    Field("cueName", SceneGraphValueType.String(48), "Cue name such as MuzzleFlash or Explosion."),
                    Field("system", SceneGraphValueType.Asset("niagara"), "Niagara system asset."),
                    Field("scale", SceneGraphValueType.Number(0.01, 100), "Effect scale."),
                    Field("color", SceneGraphValueType.Color(), "Effect colour.")), null,
                    "Named effect cues selected by Play(cue).", "Effect", 32),
                Bool("AutoActivate", false, "Play the default system when created.", "Effect"),
                Bool("Looping", false, "Loop the effect while active.", "Effect"),
                Num("DefaultCueDuration", 1.5, "Duration in seconds used for non-looping effect cues when no asset length is available.", "Effect", 0.01, 3600, "s"),
                Str("ActiveCue", "", "Currently active cue.", "Runtime", 48, runtime: true),
                Bool("Active", false, "Whether an effect is active.", "Runtime", runtime: true)
            ],
            [
                Method("Play", "Play a cue or the default system.", [Param("cue", SceneGraphValueType.String(48), "Cue name.", "", false)], SceneGraphValueType.Boolean()),
                Method("Stop", "Stop a cue or all active effects.", [Param("cue", SceneGraphValueType.String(48), "Cue name.", "", false)]),
                Method("SetCue", "Add or replace an effect cue.", [Param("cue", SceneGraphValueType.String(48), "Cue name."), Param("system", SceneGraphValueType.Asset("niagara"), "Niagara asset."), Param("scale", SceneGraphValueType.Number(0.01, 100), "Scale.", 1.0, false), Param("color", SceneGraphValueType.Color(), "Colour.", "#FFFFFFFF", false)])
            ],
            [
                Event("OnActivated", "Raised when an effect starts.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnCompleted", "Raised when a non-looping effect completes.", Payload("cue", SceneGraphValueType.String(48), "Cue name.")),
                Event("OnStopped", "Raised when an effect is stopped.", Payload("cue", SceneGraphValueType.String(48), "Cue name."))
            ],
            ["vfx", "niagara", "effect", "cue", "reusable"],
            "Visual_Effect owns effect playback only. It requires Niagara in Unreal Engine 6; the UE6 provider checks the Niagara plugin and maps playback to native Niagara components where available.",
            VfxFeature,
            examples: ["Bind Hitscan_Weapon.OnFire -> Visual_Effect.Play with the literal cue MuzzleFlash."]),

        ComponentCore(
            "9to1.ui.reticle", "Reticle", SceneGraphCategories.Ui,
            "Crosshair appearance and aiming spread presentation driven by gameplay state.",
            "target",
            [
                Asset("ReticleAsset", "", "texture", "Optional crosshair texture; empty uses the CUI default reticle.", "Appearance"),
                Bool("Visible", true, "Whether the reticle is shown.", "Appearance"),
                Color("Color", "#FFFFFFFF", "Reticle colour.", "Appearance"),
                Num("HipSpread", 24, "Crosshair gap while hip firing.", "Spread", 0, 400, "px"),
                Num("AdsSpread", 8, "Crosshair gap while aiming.", "Spread", 0, 400, "px"),
                Num("MovementSpread", 10, "Additional gap at full movement.", "Spread", 0, 400, "px"),
                Num("HitMarkerDuration", 0.2, "Seconds a hit marker remains visible.", "Feedback", 0, 5, "s"),
                Bool("Aiming", false, "Whether aim is held.", "Runtime", runtime: true),
                Num("CurrentSpread", 24, "Current crosshair gap in pixels.", "Runtime", runtime: true, min: 0),
                Bool("HitMarkerActive", false, "Whether a hit marker is visible.", "Runtime", runtime: true)
            ],
            [
                Method("Show", "Show the reticle."),
                Method("Hide", "Hide the reticle."),
                Method("SetAiming", "Switch between hip and aim spread.", [Param("aiming", SceneGraphValueType.Boolean(), "True while aiming.")]),
                Method("SetSpread", "Set the crosshair gap directly.", [Param("spread", SceneGraphValueType.Number(0, 400), "Gap in pixels.")]),
                Method("ShowHitMarker", "Show a hit marker, optionally critical.", [Param("critical", SceneGraphValueType.Boolean(), "True for a critical hit marker.", false, false)]),
                Method("SetColor", "Change reticle colour.", [Param("color", SceneGraphValueType.Color(), "Reticle colour.")])
            ],
            [
                Event("OnVisibilityChanged", "Raised when visibility changes.", Payload("visible", SceneGraphValueType.Boolean(), "Visibility.")),
                Event("OnHitMarker", "Raised when a hit marker is shown.", Payload("critical", SceneGraphValueType.Boolean(), "Whether the hit was critical.")),
                Event("OnSpreadChanged", "Raised when the spread changes.", Payload("spread", SceneGraphValueType.Number(0), "Gap in pixels."))
            ],
            ["ui", "hud", "reticle", "crosshair", "aim"],
            "Reticle owns only reticle presentation. Aim state comes from the weapon through typed event bindings; CUI renders the reticle in the game HUD using the shared 9UI design system.",
            UiFeature),

        ComponentCore(
            "9to1.ui.element", "UI_Element", SceneGraphCategories.Ui,
            "Binds a CUI HUD resource to an entity with visibility, data context and typed events.",
            "ui",
            [
                Asset("UiResource", "", "cui", "CUI HUD resource owned by the shared 9to1 UI layer.", "UI"),
                Bool("Visible", true, "Whether the UI element is shown.", "UI"),
                Str("DataContext", "", "Optional data context identifier passed to the CUI binding.", "UI", 128),
                Array("VisibleWithTags", SceneGraphValueType.String(32), [], "Only show when the entity carries one of these tags.", "UI", 16),
                Bool("Rendered", false, "Whether the host reported a rendered frame.", "Runtime", runtime: true)
            ],
            [
                Method("Show", "Show the UI element."),
                Method("Hide", "Hide the UI element."),
                Method("Toggle", "Toggle visibility.", null, SceneGraphValueType.Boolean()),
                Method("SetDataContext", "Change the data context passed to CUI.", [Param("context", SceneGraphValueType.String(128), "Data context identifier.")])
            ],
            [
                Event("OnShown", "Raised when shown."),
                Event("OnHidden", "Raised when hidden."),
                Event("OnDataContextChanged", "Raised when the data context changes.", Payload("context", SceneGraphValueType.String(128), "New context."))
            ],
            ["ui", "cui", "hud", "resource"],
            "UI_Element owns only the HUD resource binding. Layout, styling and controls live in CUI/9UI; gameplay state is supplied through bindings and the data context.",
            UiFeature,
            dependencies: [Requires("9to1.core.tags", reason: "Tag-based visibility queries use the shared Tags capability.")]),
    ];

    private static readonly SceneGraphComponentDefinition[] CameraAndNetworkComponents =
    [
        ComponentCore(
            "9to1.camera.camera", "Camera", SceneGraphCategories.Camera,
            "Configurable game camera with field of view, zoom, recoil response, shake and look-at operations.",
            "vision",
            [
                Num("FieldOfView", 90, "Current base vertical field of view.", "Lens", 5, 170, "°"),
                Num("MinimumFieldOfView", 20, "Smallest field of view reachable by zoom.", "Lens", 5, 170, "°"),
                Num("MaximumFieldOfView", 120, "Largest field of view reachable by zoom.", "Lens", 5, 170, "°"),
                Num("Zoom", 1, "Zoom multiplier; values above one narrow the field of view.", "Lens", 0.1, 10),
                Num("NearClip", 10, "Near clipping plane.", "Lens", 0.1, 1000, "cm"),
                Num("FarClip", 100000, "Far clipping plane.", "Lens", 100, 10_000_000, "cm"),
                Num("RecoilRecovery", 8, "Recoil return speed per second.", "Response", 0, 100, "1/s"),
                Num("ShakeIntensity", 0, "Current shake intensity.", "Runtime", runtime: true, min: 0),
                Num("ShakeRemaining", 0, "Remaining shake duration.", "Runtime", runtime: true, min: 0),
                Num("CurrentFieldOfView", 90, "Effective field of view after zoom and aim.", "Runtime", runtime: true, min: 5, max: 170),
                Vector("RecoilOffset", 0, 0, 0, "Current accumulated recoil response.", "Runtime", runtime: true)
            ],
            [
                Method("SetZoom", "Set zoom multiplier.", [Param("zoom", SceneGraphValueType.Number(0.1, 10), "Zoom factor.")]),
                Method("AddRecoil", "Add a recoil kick that recovers over time.", [Param("recoil", SceneGraphValueType.Vector(), "Recoil kick vector.")]),
                Method("AddShake", "Start camera shake.", [Param("intensity", SceneGraphValueType.Number(0, 100), "Shake intensity."), Param("duration", SceneGraphValueType.Number(0, 60), "Duration in seconds.")]),
                Method("LookAt", "Point the camera at a world position.", [Param("target", SceneGraphValueType.Vector(), "World target.")]),
                Method("SetFieldOfView", "Set the base field of view.", [Param("degrees", SceneGraphValueType.Number(5, 170), "Field of view in degrees.")]),
                Method("Reset", "Clear zoom, recoil and shake.")
            ],
            [
                Event("OnZoomChanged", "Raised when zoom changes.", Payload("zoom", SceneGraphValueType.Number(0.1, 10), "Zoom factor.")),
                Event("OnRecoilApplied", "Raised when recoil is applied.", Payload("recoil", SceneGraphValueType.Vector(), "Recoil kick.")),
                Event("OnShakeStarted", "Raised when shake starts.", Payload("intensity", SceneGraphValueType.Number(0), "Shake intensity."), Payload("duration", SceneGraphValueType.Number(0), "Duration.")),
                Event("OnShakeFinished", "Raised when shake ends.")
            ],
            ["camera", "zoom", "shake", "recoil", "fov"],
            "Camera owns camera behaviour and presentation only. Weapon recoil is emitted by Hitscan_Weapon.OnRecoil and routed to Camera.AddRecoil through an Inspector or Automations binding; the weapon never moves the camera itself.",
            CameraFeature),

        ComponentCore(
            "9to1.networking.replication", "Networked_Identity", SceneGraphCategories.Networking,
            "Replication and ownership metadata for an entity in multiplayer sessions.",
            "devices-network",
            [
                Enum("OwnershipMode", "Server", ["Server", "Client", "OwningClient"], "Who simulates this entity.", "Authority"),
                Bool("ReplicateTransform", true, "Replicate transform changes to other peers.", "Replication"),
                Bool("ReplicateComponents", true, "Replicate component state to other peers.", "Replication"),
                Num("ReplicationRate", 20, "State updates per second.", "Replication", 1, 120, "Hz"),
                Num("RelevanceRadius", 15000, "Distance outside which updates may be culled.", "Replication", 0, 10_000_000, "cm"),
                Str("NetworkId", "", "Stable network id assigned at runtime.", "Runtime", 64, runtime: true),
                Str("Authority", "Server", "Current simulating peer.", "Runtime", 32, runtime: true)
            ],
            [
                Method("RequestOwnership", "Request simulation authority for a peer.", [Param("peerId", SceneGraphValueType.String(64), "Peer identifier.")], SceneGraphValueType.Boolean()),
                Method("SetAuthority", "Set the simulating peer directly.", [Param("peerId", SceneGraphValueType.String(64), "Peer identifier.")]),
                Method("ReleaseOwnership", "Return authority to the server."),
                Method("IsLocallyControlled", "Report whether a peer currently has authority.", [Param("peerId", SceneGraphValueType.String(64), "Peer identifier.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnAuthorityChanged", "Raised when simulation authority changes.", Payload("peerId", SceneGraphValueType.String(64), "New authority.")),
                Event("OnReplicated", "Raised when a replication update is observed.", Payload("rate", SceneGraphValueType.Number(0), "Configured rate."))
            ],
            ["networking", "replication", "ownership", "multiplayer"],
            "Networked_Identity owns replication metadata only. On Unreal Engine 6 it maps to the native replication_component and retains engine authority rules.",
            NetworkingFeature,
            "/EntityFramework/_Verse/VNI/Entity.replication_component"),
    ];
}
