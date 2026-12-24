using System.Text.Json;
using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

/// <summary>Metadata for the canonical built-in 9to1 capability provider. Built-in
/// components are registered once as versioned reusable capabilities; projects reference
/// definitions by id and version rather than copying generated source into every project.
/// Native Epic UE6 components are registered by the Unreal provider in the same registry
/// and may be used as canonical implementations for mapped capabilities.</summary>
public static class SceneGraphBuiltInProvider
{
    public const string ProviderId = "9to1.builtin";
    public const string ProviderVersion = "1.0.0";

    public static SceneGraphProviderInfo Info => new(ProviderId, "9to1 Built-in Scene Graph",
        SceneGraphSourceKind.BuiltIn, null, true, true);
}

public static partial class SceneGraphBuiltInCatalog
{
    public const string CoreFeature = "9to1.feature.core";
    public const string RenderingFeature = "9to1.feature.rendering";
    public const string CharacterFeature = "9to1.feature.character";
    public const string VehicleFeature = "9to1.feature.vehicle";
    public const string InventoryFeature = "9to1.feature.inventory";
    public const string CombatFeature = "9to1.feature.combat";
    public const string PhysicsFeature = "9to1.feature.physics";
    public const string AiFeature = "9to1.feature.ai";
    public const string InputFeature = "9to1.feature.input";
    public const string AnimationFeature = "9to1.feature.animation";
    public const string SoundFeature = "9to1.feature.sound";
    public const string VfxFeature = "9to1.feature.vfx";
    public const string UiFeature = "9to1.feature.ui";
    public const string CameraFeature = "9to1.feature.camera";
    public const string NetworkingFeature = "9to1.feature.networking";
    public const string UtilitiesFeature = "9to1.feature.utilities";
    public const string EnvironmentFeature = "9to1.feature.environment";
    public const string GameplaySystemsFeature = "9to1.feature.gameplay-systems";

    private const string EntityFrameworkPlugin = "EntityFramework";
    private const string NiagaraPlugin = "Niagara";
    private const string EnhancedInputPlugin = "EnhancedInput";
    private const string VehiclesPlugin = "ChaosVehiclesPlugin";
    private const string MetasoundPlugin = "MetasoundExperimental";

    private static SceneGraphComponentDefinition ComponentCore(
        string id, string displayName, string category, string summary, string icon,
        SceneGraphPropertyDefinition[] properties,
        SceneGraphMethodDefinition[] methods,
        SceneGraphEventDefinition[] events,
        string[] tags,
        string documentation,
        string featureId,
        string? nativeMapping = null,
        SceneGraphComponentDependency[]? dependencies = null,
        string[]? examples = null,
        string? requiredFeatureId = null)
        => Component(id, displayName, category, summary, icon, properties, methods, events, tags, documentation,
            dependencies, nativeMapping, requiredFeatureId ?? featureId, examples);

    private static readonly SceneGraphComponentDefinition[] CoreComponents =
    [
        ComponentCore(
            "9to1.core.transform", "Transform", SceneGraphComponentCategories.Core,
            "Position, rotation and scale of an entity in its scene hierarchy.",
            "move",
            [
                Vector("Position", 0, 0, 0, "World-space position in scene units.", "Transform"),
                Vector("Rotation", 0, 0, 0, "Rotation in degrees (pitch around Y, yaw around Z, roll around X).", "Transform"),
                Vector("Scale", 1, 1, 1, "Local scale applied to this entity and its children.", "Transform"),
                Bool("WorldSpace", true, "Whether Position and Rotation are authored in world space.", "Transform")
            ],
            [
                Method("SetPosition", "Move the entity to an absolute position.", [Param("position", SceneGraphValueType.Vector(), "Target position in scene units.")]),
                Method("SetRotation", "Set the entity rotation in degrees.", [Param("rotation", SceneGraphValueType.Vector(), "Pitch, yaw and roll in degrees.")]),
                Method("SetScale", "Set the entity local scale.", [Param("scale", SceneGraphValueType.Vector(), "Positive scale on each axis.")]),
                Method("Translate", "Offset the entity by a delta.", [Param("delta", SceneGraphValueType.Vector(), "Offset in scene units.")]),
                Method("Rotate", "Add a rotation delta in degrees.", [Param("delta", SceneGraphValueType.Vector(), "Pitch, yaw and roll delta.")]),
                Method("LookAt", "Rotate the entity so its forward axis points at a world position.", [Param("target", SceneGraphValueType.Vector(), "World position to look at.")])
            ],
            [
                Event("OnTransformChanged", "Raised after any transform mutation.", Payload("position", SceneGraphValueType.Vector(), "New position."), Payload("rotation", SceneGraphValueType.Vector(), "New rotation in degrees."), Payload("scale", SceneGraphValueType.Vector(), "New scale."))
            ],
            ["transform", "position", "rotation", "scale"],
            "The Transform capability owns only spatial placement. Rendering, physics and gameplay components read it without duplicating position state. On Unreal Engine 6 it maps to the native transform_component on the entity.",
            CoreFeature,
            "/EntityFramework/_Verse/VNI/Entity.transform_component",
            examples: ["Bind Input.OnAxisChanged to Transform.Translate to move an entity from an input action."]),

        ComponentCore(
            "9to1.core.tags", "Tags", SceneGraphComponentCategories.Core,
            "Named classification tags used by queries, AI filters, damage rules and automation conditions.",
            "filter",
            [
                Array("Tags", SceneGraphValueType.String(32), [], "Case-insensitive tags attached to the entity.", "Tags", 32)
            ],
            [
                Method("AddTag", "Add a tag if it is not already present.", [Param("tag", SceneGraphValueType.String(32), "Tag to add.")], SceneGraphValueType.Boolean()),
                Method("RemoveTag", "Remove a tag if present.", [Param("tag", SceneGraphValueType.String(32), "Tag to remove.")], SceneGraphValueType.Boolean()),
                Method("HasTag", "Report whether the entity carries a tag.", [Param("tag", SceneGraphValueType.String(32), "Tag to test.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnTagAdded", "Raised when a tag is added.", Payload("tag", SceneGraphValueType.String(32), "Added tag.")),
                Event("OnTagRemoved", "Raised when a tag is removed.", Payload("tag", SceneGraphValueType.String(32), "Removed tag."))
            ],
            ["tags", "filter", "query", "classification"],
            "Tags are ordinary data; gameplay components decide what a tag means through their own configured rules. No component ownership or hidden entity classification is introduced.",
            CoreFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] RenderingComponents =
    [
        ComponentCore(
            "9to1.rendering.mesh", "Mesh", SceneGraphCategories.Rendering,
            "Displays a static or skeletal mesh with material overrides, visibility and shadow settings.",
            "box",
            [
                Asset("MeshAsset", "", "mesh", "Mesh asset rendered by this component.", "Rendering"),
                Asset("Material", "", "material", "Primary material override. Empty uses the mesh default.", "Rendering"),
                Bool("Visible", true, "Show or hide the mesh without removing the component.", "Rendering"),
                Bool("CastShadow", true, "Contribute a shadow to the scene lighting.", "Rendering"),
                Bool("Collidable", true, "Participate in collision queries where the engine supports it.", "Physics"),
                Bool("Queryable", true, "Respond to visibility and input queries.", "Queries"),
                Color("Tint", "#FFFFFFFF", "Tint applied to material instances that support tinting.", "Rendering")
            ],
            [
                Method("SetMesh", "Replace the rendered mesh asset.", [Param("mesh", SceneGraphValueType.Asset("mesh"), "Mesh asset path.")]),
                Method("SetMaterial", "Replace the primary material override.", [Param("material", SceneGraphValueType.Asset("material"), "Material asset path.")]),
                Method("SetVisible", "Show or hide the mesh.", [Param("visible", SceneGraphValueType.Boolean(), "True to show.")])
            ],
            [
                Event("OnMeshChanged", "Raised after the mesh asset or material changes.")
            ],
            ["mesh", "render", "model", "material"],
            "Mesh is a presentation capability. Damage, health, inventory and movement stay in their own components. On Unreal Engine 6 it maps to the native mesh_component.",
            RenderingFeature,
            "/EntityFramework/_Verse/VNI/Component.mesh_component"),

        ComponentCore(
            "9to1.rendering.light", "Light", SceneGraphCategories.Rendering,
            "A configurable point, spot, rectangular or directional light.",
            "sparkles",
            [
                Enum("LightType", "Point", ["Point", "Spot", "Rect", "Directional"], "Light shape.", "Light"),
                Bool("Enabled", true, "Whether the light contributes to the scene.", "Light"),
                Color("Color", "#FFFFFFFF", "Light colour.", "Light"),
                Num("Intensity", 1000, "Luminous intensity in the engine's light units.", "Light", 0, 1_000_000, "cd"),
                Num("Radius", 1000, "Attenuation radius for point, spot and rect lights.", "Light", 1, 1_000_000, "cm"),
                Num("ConeAngle", 45, "Outer cone angle for spot lights in degrees.", "Light", 1, 90, "°"),
                Num("SourceWidth", 100, "Rect light width in scene units.", "Light", 1, 100_000, "cm"),
                Num("SourceHeight", 100, "Rect light height in scene units.", "Light", 1, 100_000, "cm"),
                Bool("CastShadows", true, "Cast dynamic shadows where supported.", "Shadows"),
                Num("Temperature", 6500, "Colour temperature used when UseTemperature is on.", "Light", 1000, 40000, "K"),
                Bool("UseTemperature", false, "Interpret colour through the temperature value.", "Light")
            ],
            [
                Method("TurnOn", "Enable the light."),
                Method("TurnOff", "Disable the light."),
                Method("SetIntensity", "Change luminous intensity.", [Param("intensity", SceneGraphValueType.Number(0, 1000000), "Intensity in candelas.")]),
                Method("SetColor", "Change light colour.", [Param("color", SceneGraphValueType.Color(), "Colour value.")])
            ],
            [
                Event("OnLightChanged", "Raised when the light configuration changes.")
            ],
            ["light", "render", "illumination", "shadow"],
            "Light exposes lighting controls only. Visual effects and procedural flicker belong in Visual_Effect or Automation graphs, not in this component.",
            RenderingFeature,
            "/EntityFramework/_Verse/VNI/Component.directional_light_component"),
    ];

    private static readonly SceneGraphComponentDefinition[] CharacterComponents =
    [
        ComponentCore(
            "9to1.character.movement", "Character_Movement", SceneGraphComponentCategories.Character,
            "Ground and air movement for a character entity, with configurable speed, acceleration and jumping.",
            "route",
            [
                Num("MaxSpeed", 600, "Maximum ground speed.", "Movement", 0, 100_000, "cm/s"),
                Num("Acceleration", 2000, "Ground acceleration.", "Movement", 0, 1_000_000, "cm/s²"),
                Num("Deceleration", 2500, "Ground braking deceleration.", "Movement", 0, 1_000_000, "cm/s²"),
                Num("RotationRate", 540, "Turn rate while moving.", "Movement", 0, 3600, "°/s"),
                Num("GravityScale", 1, "Multiplier for world gravity.", "Movement", -10, 10),
                Num("JumpHeight", 300, "Desired jump apex height.", "Jumping", 0, 100_000, "cm"),
                Num("AirControl", 0.35, "Fraction of ground control available in the air.", "Jumping", 0, 1),
                Num("StepHeight", 45, "Maximum step height that can be climbed.", "Movement", 0, 1000, "cm"),
                Num("SpeedScale", 1, "Temporary multiplier for speed.", "Movement", 0, 10),
                Bool("AllowJump", true, "Whether Jump() is accepted.", "Jumping"),
                Bool("Grounded", true, "Current ground contact state.", "Runtime", runtime: true),
                Bool("Crouching", false, "Current crouch state.", "Runtime", runtime: true),
                Vector("Velocity", 0, 0, 0, "Current linear velocity.", "Runtime", runtime: true)
            ],
            [
                Method("Move", "Apply a movement input direction for this frame.", [Param("direction", SceneGraphValueType.Vector(), "Normalized desired movement direction in world space.")]),
                Method("Jump", "Start a jump when grounded and allowed."),
                Method("Stop", "Clear current movement input and velocity."),
                Method("Crouch", "Enter crouched movement.", [Param("crouched", SceneGraphValueType.Boolean(), "True to crouch, false to stand.", false, false)]),
                Method("SetSpeedScale", "Change the temporary speed multiplier.", [Param("scale", SceneGraphValueType.Number(0, 10), "Multiplier applied to MaxSpeed.")])
            ],
            [
                Event("OnJumped", "Raised when a jump starts.", Payload("position", SceneGraphValueType.Vector(), "World position where the jump started.")),
                Event("OnLanded", "Raised when the character touches ground again.", Payload("impactSpeed", SceneGraphValueType.Number(0), "Downward speed at landing.")),
                Event("OnMoveStarted", "Raised when movement begins."),
                Event("OnMoveStopped", "Raised when movement stops."),
                Event("OnCrouchChanged", "Raised when crouch state changes.", Payload("crouched", SceneGraphValueType.Boolean(), "New crouch state."))
            ],
            ["character", "movement", "jump", "locomotion"],
            "Movement owns locomotion state only. Animation, sound, camera and input are separate components that subscribe to its events or call its methods.",
            CharacterFeature,
            examples: ["Compose Character_Movement with Input, Animation, Sound and Camera to build a player or NPC."]),
    ];

    private static readonly SceneGraphComponentDefinition[] VehicleComponents =
    [
        ComponentCore(
            "9to1.vehicle.body", "Vehicle_Body", SceneGraphCategories.Vehicle,
            "Chassis mass properties and impact reporting for a vehicle entity.",
            "box",
            [
                Num("Mass", 1500, "Chassis mass.", "Body", 1, 100_000, "kg"),
                Num("DragCoefficient", 0.35, "Aerodynamic drag coefficient.", "Body", 0, 5),
                Num("Downforce", 0.4, "Downforce coefficient at speed.", "Body", 0, 10),
                Vector("CentreOfMass", 0, 0, -20, "Local centre of mass offset.", "Body"),
                Bool("CollisionEnabled", true, "Whether the chassis collides with the world.", "Collision"),
                Bool("Destroyed", false, "Whether the vehicle has reached zero structural integrity.", "Runtime", runtime: true),
                Num("Integrity", 100, "Remaining structural integrity.", "Runtime", runtime: true, min: 0, max: 100)
            ],
            [
                Method("SetMass", "Change chassis mass.", [Param("mass", SceneGraphValueType.Number(1, 100000), "Mass in kilograms.")]),
                Method("Repair", "Restore full structural integrity and clear Destroyed."),
                Method("ApplyImpact", "Apply a collision impact to integrity.", [Param("speed", SceneGraphValueType.Number(0), "Impact speed.")])
            ],
            [
                Event("OnImpact", "Raised when the vehicle receives an impact.", Payload("impactSpeed", SceneGraphValueType.Number(0), "Impact speed.")),
                Event("OnDestroyed", "Raised when structural integrity reaches zero.")
            ],
            ["vehicle", "chassis", "mass", "collision"],
            "Vehicle_Body owns mass and structural integrity only. Suspension, drive, wheels, windows, drift and jumping are separate vehicle capabilities that can be combined freely.",
            VehicleFeature,
            "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_vehicle_component"),

        ComponentCore(
            "9to1.vehicle.suspension", "Vehicle_Suspension", SceneGraphCategories.Vehicle,
            "Spring and damper settings for each wheel contact point.",
            "layers",
            [
                Num("Stiffness", 45000, "Spring stiffness per contact.", "Suspension", 1, 10_000_000, "N/m"),
                Num("Damping", 4500, "Damper resistance.", "Suspension", 0, 1_000_000, "Ns/m"),
                Num("Travel", 20, "Maximum suspension travel.", "Suspension", 1, 200, "cm"),
                Num("RideHeight", 12, "Target resting height above the ground.", "Suspension", 0, 200, "cm"),
                Num("AntiRoll", 8000, "Anti-roll bar stiffness across axles.", "Suspension", 0, 1_000_000),
                Num("Preload", 0.2, "Initial spring compression fraction.", "Suspension", 0, 1)
            ],
            [
                Method("SetRideHeight", "Adjust target ride height.", [Param("height", SceneGraphValueType.Number(0, 200), "Ride height in centimetres.")]),
                Method("SetStiffness", "Adjust spring stiffness.", [Param("stiffness", SceneGraphValueType.Number(1, 10000000), "Stiffness value.")])
            ],
            [
                Event("OnBottomedOut", "Raised when a suspension compresses to its travel limit.", Payload("wheelIndex", SceneGraphValueType.IntegerValue(0, 7), "Wheel contact index."))
            ],
            ["vehicle", "suspension", "spring", "damper"],
            "Suspension depends only on the vehicle contact points; it does not own wheels, drive torque or body mass. Unreal Engine 6 maps this capability to the native Vehicles_vehicle_suspension_component.",
            VehicleFeature,
            "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_vehicle_suspension_component",
            [Requires("9to1.vehicle.body", reason: "Suspension reacts against the chassis mass.")]),

        ComponentCore(
            "9to1.vehicle.wheels", "Vehicle_Wheels", SceneGraphCategories.Vehicle,
            "Wheel layout, geometry and per-wheel driven or steerable configuration.",
            "rotate-right",
            [
                Int("WheelCount", 4, "Number of wheel contact points.", "Wheels", 2, 8),
                Num("WheelRadius", 34, "Default wheel radius.", "Wheels", 1, 200, "cm"),
                Num("WheelBase", 280, "Distance between front and rear axles.", "Wheels", 1, 2000, "cm"),
                Num("TrackWidth", 160, "Distance between left and right wheels.", "Wheels", 1, 1000, "cm"),
                Enum("DriveLayout", "AWD", ["RWD", "FWD", "AWD"], "Which wheels receive drive torque.", "Wheels"),
                Array("Wheels", SceneGraphValueType.Struct(
                    Field("name", SceneGraphValueType.String(32), "Wheel label."),
                    Field("radius", SceneGraphValueType.Number(1, 200), "Wheel radius in centimetres."),
                    Field("driven", SceneGraphValueType.Boolean(), "Receives drive torque."),
                    Field("steerable", SceneGraphValueType.Boolean(), "Turns with steering."),
                    Field("offset", SceneGraphValueType.Vector(), "Local wheel mount offset."),
                    Field("mesh", SceneGraphValueType.Asset("mesh"), "Optional wheel mesh.")), null,
                    "Per-wheel configuration. Empty uses the default layout computed from the layout fields.", "Wheels", 8),
                Array("SteeringAngles", SceneGraphValueType.Number(-90, 90), null, "Current per-wheel steering angles in degrees.", "Runtime", 8)
            ],
            [
                Method("ConfigureWheel", "Set one wheel's drive and steering flags.",
                    [
                        Param("wheelIndex", SceneGraphValueType.IntegerValue(0, 7), "Zero-based wheel index."),
                        Param("driven", SceneGraphValueType.Boolean(), "Receives drive torque."),
                        Param("steerable", SceneGraphValueType.Boolean(), "Turns with steering.")
                    ]),
                Method("SetSteering", "Set the steering angle applied to steerable wheels.", [Param("angle", SceneGraphValueType.Number(-90, 90), "Angle in degrees.")])
            ],
            [
                Event("OnWheelSlip", "Raised when a wheel exceeds its grip limit.", Payload("wheelIndex", SceneGraphValueType.IntegerValue(0, 7), "Wheel index."), Payload("slip", SceneGraphValueType.Number(0), "Slip ratio."))
            ],
            ["vehicle", "wheels", "drivetrain", "steering"],
            "Wheels describes wheel geometry and configuration. Drive torque is supplied by Vehicle_Drive; friction loss by Vehicle_Drift.",
            VehicleFeature,
            dependencies: [Requires("9to1.vehicle.body", reason: "Wheels attach to the vehicle chassis.")]),

        ComponentCore(
            "9to1.vehicle.drive", "Vehicle_Drive", SceneGraphCategories.Vehicle,
            "Engine torque, gearbox, throttle, braking and reverse control.",
            "bolt",
            [
                Num("EngineTorque", 450, "Peak engine torque.", "Engine", 0, 100_000, "Nm"),
                Num("MaxRpm", 7500, "Engine redline.", "Engine", 100, 30_000, "rpm"),
                Num("IdleRpm", 850, "Idle engine speed.", "Engine", 0, 10_000, "rpm"),
                Array("GearRatios", SceneGraphValueType.Number(0.1, 20), [3.2, 2.1, 1.5, 1.1, 0.85, 0.65], "Forward gear ratios in order.", "Transmission", 12),
                Num("ReverseRatio", 3.0, "Reverse gear ratio.", "Transmission", 0.1, 20),
                Num("FinalDriveRatio", 3.5, "Final drive ratio.", "Transmission", 0.1, 20),
                Num("BrakingForce", 18000, "Service brake force.", "Braking", 0, 1_000_000, "N"),
                Num("HandbrakeForce", 12000, "Handbrake force applied to rear wheels.", "Braking", 0, 1_000_000, "N"),
                Bool("AutomaticGearbox", true, "Shift automatically based on engine speed.", "Transmission"),
                Int("CurrentGear", 0, "Current gear index; 0 is neutral, negative is reverse.", "Runtime", runtime: true, min: -1, max: 12),
                Num("Speed", 0, "Current forward speed.", "Runtime", runtime: true, min: 0),
                Num("Rpm", 850, "Current engine speed.", "Runtime", runtime: true, min: 0),
                Num("Throttle", 0, "Current throttle input (0-1).", "Runtime", runtime: true, min: 0, max: 1)
            ],
            [
                Method("SetThrottle", "Set throttle input.", [Param("amount", SceneGraphValueType.Number(0, 1), "Throttle between 0 and 1.")]),
                Method("Brake", "Apply service braking.", [Param("amount", SceneGraphValueType.Number(0, 1), "Brake strength between 0 and 1.")]),
                Method("SetHandbrake", "Apply or release the handbrake.", [Param("engaged", SceneGraphValueType.Boolean(), "True to engage.")]),
                Method("Reverse", "Engage reverse gear."),
                Method("ShiftUp", "Select the next forward gear."),
                Method("ShiftDown", "Select the previous gear or reverse."),
                Method("StopEngine", "Clear throttle and brake and settle to idle."),
                Method("CanShift", "Check whether automatic or manual shifting to the requested gear is valid.", [Param("gear", SceneGraphValueType.IntegerValue(-1, 12), "Gear index.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnGearChanged", "Raised when the selected gear changes.", Payload("gear", SceneGraphValueType.IntegerValue(-1, 12), "New gear index.")),
                Event("OnRedline", "Raised when engine speed reaches the redline."),
                Event("OnHandbrakeChanged", "Raised when the handbrake engages or releases.", Payload("engaged", SceneGraphValueType.Boolean(), "Handbrake state."))
            ],
            ["vehicle", "engine", "gearbox", "throttle", "brake"],
            "Vehicle_Drive owns the engine and transmission only. It never plays audio, effects, animations or camera changes; bind its events to Sound, Visual_Effect, Animation and Camera components in the Inspector or Automations Graph.",
            VehicleFeature,
            "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_driving_vehicle_component",
            [Requires("9to1.vehicle.body", reason: "Drive torque acts on the vehicle chassis.")]),

        ComponentCore(
            "9to1.vehicle.window", "Vehicle_Window", SceneGraphCategories.Vehicle,
            "Breakable vehicle glazing with material, tint and shatter state.",
            "window",
            [
                Asset("GlassMaterial", "", "material", "Material used for the glass surface.", "Appearance"),
                Color("Tint", "#99FFFFFF", "Glass tint.", "Appearance"),
                Num("Opacity", 0.35, "Opacity between transparent (0) and opaque (1).", "Appearance", 0, 1),
                Num("BreakThreshold", 400, "Impact speed required to shatter the glass.", "Durability", 0, 100_000, "cm/s"),
                Bool("Shattered", false, "Current shattered state.", "Runtime", runtime: true)
            ],
            [
                Method("Shatter", "Break the glass with an impact direction.", [Param("impulse", SceneGraphValueType.Vector(), "Impact direction and strength.")]),
                Method("Repair", "Restore the glass to its intact state.")
            ],
            [
                Event("OnShattered", "Raised when the glass breaks.", Payload("impulse", SceneGraphValueType.Vector(), "Impact direction and strength."))
            ],
            ["vehicle", "window", "glass", "destructible"],
            "Vehicle_Window is reusable on any entity and owns only glazing state. Shards and sound are separate Visual_Effect and Sound components.",
            VehicleFeature,
            dependencies: [Requires("9to1.vehicle.body", reason: "A vehicle window belongs to a vehicle chassis.")]),

        ComponentCore(
            "9to1.vehicle.drift", "Vehicle_Drift", SceneGraphCategories.Vehicle,
            "Slip-angle drift configuration, handbrake drift assist and drift scoring.",
            "wave",
            [
                Num("SlipAngleThreshold", 12, "Slip angle in degrees above which drifting starts.", "Drift", 1, 90, "°"),
                Num("DriftTorqueFactor", 0.6, "Additional yaw torque factor while drifting.", "Drift", 0, 5),
                Num("HandbrakeDriftFactor", 0.8, "Rear grip reduction when the handbrake is applied.", "Drift", 0, 1),
                Num("RecoveryRate", 1.2, "How quickly stability recovers after releasing drift.", "Drift", 0, 10),
                Num("DriftScore", 0, "Accumulated drift score.", "Runtime", runtime: true, min: 0),
                Bool("Drifting", false, "Whether the vehicle is currently drifting.", "Runtime", runtime: true)
            ],
            [
                Method("StartDrift", "Begin a controlled drift if the vehicle is moving."),
                Method("StopDrift", "End the drift and award the accumulated score."),
                Method("ResetScore", "Reset the accumulated drift score to zero.")
            ],
            [
                Event("OnDriftStarted", "Raised when drifting begins."),
                Event("OnDriftEnded", "Raised when drifting ends.", Payload("duration", SceneGraphValueType.Number(0), "Drift duration in seconds."), Payload("score", SceneGraphValueType.Number(0), "Awarded score."))
            ],
            ["vehicle", "drift", "handling", "score"],
            "Drift owns only vehicle handling behaviour and drift scoring. Presentation and rewards are wired separately.",
            VehicleFeature,
            dependencies: [Requires("9to1.vehicle.drive", reason: "Drift behaviour reacts to vehicle drive state.")]),

        ComponentCore(
            "9to1.vehicle.jump", "Vehicle_Jump", SceneGraphCategories.Vehicle,
            "Charged or instant vehicle jump impulse with cooldown and air control.",
            "arrow-up",
            [
                Num("JumpImpulse", 900, "Upward impulse applied when jumping.", "Jump", 0, 100_000),
                Num("ChargeTime", 0.5, "Seconds of charging required for a full jump.", "Jump", 0, 10, "s"),
                Num("Cooldown", 1.5, "Seconds before another jump is allowed.", "Jump", 0, 60, "s"),
                Num("AirControl", 0.25, "Fraction of steering authority retained in the air.", "Jump", 0, 1),
                Bool("Charging", false, "Whether a charged jump is in progress.", "Runtime", runtime: true),
                Num("Charge", 0, "Current charge between 0 and 1.", "Runtime", runtime: true, min: 0, max: 1),
                Num("CooldownRemaining", 0, "Remaining cooldown in seconds.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("BeginCharge", "Start charging a jump."),
                Method("Jump", "Perform an instant jump if cooldown allows."),
                Method("CancelCharge", "Cancel a charged jump without applying an impulse."),
                Method("CanJump", "Report whether jumping is currently possible.", null, SceneGraphValueType.Boolean())
            ],
            [
                Event("OnJumpStarted", "Raised when a charge or jump begins."),
                Event("OnJumped", "Raised when the vehicle leaves the ground.", Payload("impulse", SceneGraphValueType.Number(0), "Applied upward impulse.")),
                Event("OnLanded", "Raised when the vehicle lands.")
            ],
            ["vehicle", "jump", "stunt", "charging"],
            "Vehicle_Jump owns only jump impulse timing. Sound and visual effects for the jump are bound to its events through Sound and Visual_Effect components.",
            VehicleFeature,
            dependencies: [Requires("9to1.vehicle.body", reason: "Jump impulse acts on the vehicle chassis.")]),
    ];
}

/// <summary>Short aliases keep category references readable in component definitions.</summary>
internal static class SceneGraphCategories
{
    public const string Rendering = SceneGraphComponentCategories.Rendering;
    public const string Character = SceneGraphComponentCategories.Character;
    public const string Vehicle = SceneGraphComponentCategories.Vehicle;
    public const string Inventory = SceneGraphComponentCategories.Inventory;
    public const string Combat = SceneGraphComponentCategories.Combat;
    public const string Physics = SceneGraphComponentCategories.Physics;
    public const string Ai = SceneGraphComponentCategories.ArtificialIntelligence;
    public const string Navigation = SceneGraphComponentCategories.Navigation;
    public const string Input = SceneGraphComponentCategories.Input;
    public const string Animation = SceneGraphComponentCategories.Animation;
    public const string Sound = SceneGraphComponentCategories.Sound;
    public const string Vfx = SceneGraphComponentCategories.VisualEffects;
    public const string Ui = SceneGraphComponentCategories.UserInterface;
    public const string Camera = SceneGraphComponentCategories.Camera;
    public const string Networking = SceneGraphComponentCategories.Networking;
    public const string Utilities = SceneGraphComponentCategories.Utilities;
    public const string Environment = SceneGraphComponentCategories.Environment;
    public const string GameplaySystems = SceneGraphComponentCategories.GameplaySystems;
}
