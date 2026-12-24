using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

public static partial class SceneGraphBuiltInCatalog
{
    private static readonly SceneGraphComponentDefinition[] UtilityComponents =
    [
        ComponentCore(
            "9to1.utilities.object-spawner", "Object_Spawner", SceneGraphCategories.Utilities,
            "Spawns prefab assets or template-based entities at a configured local offset with limits and cooldown.",
            "square-plus",
            [
                Asset("PrefabAsset", "", "prefab", "Prefab asset to instantiate. Empty uses TemplateId.", "Spawn"),
                Str("TemplateId", "", "Shared Scene Graph template id used when no prefab asset is set.", "Spawn", 96),
                Vector("SpawnOffset", 0, 0, 100, "Local offset from the spawner entity transform.", "Spawn"),
                Int("SpawnCount", 1, "Entities created per Spawn call.", "Spawn", 1, 100),
                Num("Cooldown", 1, "Seconds between automatic spawns.", "Spawn", 0, 3600, "s"),
                Bool("AutoSpawn", false, "Spawn on cooldown while active.", "Spawn"),
                Int("MaximumInstances", 10, "Maximum simultaneously tracked instances.", "Spawn", 1, 1000),
                Bool("Active", true, "Whether the spawner may spawn.", "Spawn"),
                Int("ActiveInstances", 0, "Number of tracked instances.", "Runtime", runtime: true, min: 0),
                Num("CooldownRemaining", 0, "Seconds until the next automatic spawn.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Spawn", "Spawn at the configured offset.", null, SceneGraphValueType.Boolean()),
                Method("SpawnAt", "Spawn at a world position.", [Param("position", SceneGraphValueType.Vector(), "World position.")], SceneGraphValueType.Boolean()),
                Method("SetActive", "Enable or disable spawning.", [Param("active", SceneGraphValueType.Boolean(), "True to enable.")]),
                Method("CanSpawn", "Report whether another spawn is allowed.", null, SceneGraphValueType.Boolean()),
                Method("ClearInstances", "Forget tracked instances so the limit frees up.")
            ],
            [
                Event("OnSpawned", "Raised for each spawned entity.", Payload("entityId", SceneGraphValueType.EntityReference(), "Spawned entity."), Payload("templateId", SceneGraphValueType.String(96), "Template or prefab id.")),
                Event("OnLimitReached", "Raised when spawning is refused by MaximumInstances."),
                Event("OnSpawnFailed", "Raised when a spawn cannot be completed.", Payload("reason", SceneGraphValueType.String(80), "Reason."))
            ],
            ["utility", "spawner", "prefab", "template"],
            "Object_Spawner creates ordinary prefab or template entities; spawned entities are independent and fully editable. It does not use a special entity classification.",
            UtilitiesFeature),

        ComponentCore(
            "9to1.utilities.trigger-zone", "Trigger_Zone", SceneGraphCategories.Utilities,
            "A configured zone that reports entity entry and exit using tag filters and one-shot or repeating behaviour.",
            "target",
            [
                Enum("Shape", "Box", ["Box", "Sphere"], "Zone shape.", "Zone"),
                Vector("Size", 200, 200, 200, "Box size in scene units.", "Zone"),
                Num("Radius", 200, "Sphere radius.", "Zone", 1, 100_000, "cm"),
                Array("FilterTags", SceneGraphValueType.String(32), [], "Only entities carrying one of these tags trigger the zone. Empty accepts all.", "Filtering", 16),
                Bool("Once", false, "Disable after the first activation.", "Behaviour"),
                Bool("Enabled", true, "Whether the zone is active.", "Behaviour"),
                Bool("Triggered", false, "Whether the zone has activated at least once.", "Runtime", runtime: true),
                Int("OverlapCount", 0, "Entities currently inside the zone.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Activate", "Enable the zone."),
                Method("Deactivate", "Disable the zone."),
                Method("Reset", "Clear Triggered and allow activation again."),
                Method("TestPoint", "Report whether a world point lies inside the zone.", [Param("point", SceneGraphValueType.Vector(), "World point.")], SceneGraphValueType.Boolean()),
                Method("NotifyEnter", "Report an entity entering the zone.", [Param("entityId", SceneGraphValueType.EntityReference(), "Entering entity.")], SceneGraphValueType.Boolean()),
                Method("NotifyExit", "Report an entity leaving the zone.", [Param("entityId", SceneGraphValueType.EntityReference(), "Leaving entity.")])
            ],
            [
                Event("OnEntered", "Raised when an accepted entity enters.", Payload("entityId", SceneGraphValueType.EntityReference(), "Entering entity.")),
                Event("OnExited", "Raised when an accepted entity leaves.", Payload("entityId", SceneGraphValueType.EntityReference(), "Leaving entity.")),
                Event("OnTriggered", "Raised when the zone activates.", Payload("entityId", SceneGraphValueType.EntityReference(), "Triggering entity."))
            ],
            ["utility", "trigger", "zone", "volume", "overlap"],
            "Trigger_Zone owns zone membership and activation state. Responses such as spawning, opening a barrier or playing audio are wired to its events through other components or Automations Graph.",
            UtilitiesFeature),

        ComponentCore(
            "9to1.utilities.timer", "Timer", SceneGraphCategories.Utilities,
            "A reusable timer with pause, resume, repeat, completion counts and typed tick events.",
            "history",
            [
                Num("Duration", 5, "Timer duration in seconds.", "Timer", 0.01, 86_400, "s"),
                Bool("AutoStart", false, "Start immediately when created.", "Timer"),
                Bool("Repeat", false, "Restart automatically after completion.", "Timer"),
                Int("RepeatCount", 0, "Maximum completions; zero means unlimited while Repeat is on.", "Timer", 0, 100_000),
                Num("TimeScale", 1, "Time scale multiplier.", "Timer", 0.01, 100),
                Bool("Running", false, "Whether the timer is counting down.", "Runtime", runtime: true),
                Num("Remaining", 0, "Seconds remaining.", "Runtime", runtime: true, min: 0),
                Int("CompletedCount", 0, "Number of completed intervals.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Start", "Start or restart the timer.", [Param("duration", SceneGraphValueType.Number(0.01, 86400), "Optional duration; zero keeps the configured Duration.", 0.0, false)], SceneGraphValueType.Boolean()),
                Method("Pause", "Pause the timer."),
                Method("Resume", "Resume a paused timer."),
                Method("Stop", "Stop and reset the timer."),
                Method("Reset", "Reset remaining time to Duration."),
                Method("Advance", "Advance the timer clock by a delta.", [Param("deltaSeconds", SceneGraphValueType.Number(0, 3600), "Elapsed seconds.")], SceneGraphValueType.IntegerValue(0, 100_000))
            ],
            [
                Event("OnStarted", "Raised when the timer starts.", Payload("duration", SceneGraphValueType.Number(0), "Duration.")),
                Event("OnTick", "Raised on each advance while running.", Payload("elapsed", SceneGraphValueType.Number(0), "Elapsed time.")),
                Event("OnCompleted", "Raised when an interval completes.", Payload("completedCount", SceneGraphValueType.IntegerValue(0), "Completion count."))
            ],
            ["utility", "timer", "delay", "schedule"],
            "Timer owns timing only. Use bindings to trigger Spawn, Play, Barrier or Score operations on completion; no gameplay behaviour is hardcoded in the timer.",
            UtilitiesFeature),

        ComponentCore(
            "9to1.utilities.barrier", "Barrier", SceneGraphCategories.Utilities,
            "A togglable blocking volume that controls passage for tagged entities.",
            "shield",
            [
                Bool("Enabled", true, "Whether the barrier blocks passage.", "Barrier"),
                Vector("Size", 200, 20, 200, "Barrier dimensions.", "Barrier"),
                Array("BlockedTags", SceneGraphValueType.String(32), [], "Tags blocked by the barrier. Empty blocks all entities with a collider.", "Filtering", 16),
                Asset("VisualAsset", "", "mesh", "Optional mesh displayed for the barrier.", "Appearance"),
                Bool("Blocking", true, "Current blocking state.", "Runtime", runtime: true)
            ],
            [
                Method("Enable", "Enable blocking."),
                Method("Disable", "Disable blocking for all entities."),
                Method("Toggle", "Toggle blocking.", null, SceneGraphValueType.Boolean()),
                Method("Blocks", "Report whether an entity with the given tags is blocked while enabled.", [Param("tags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Tags of the entity.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnEnabled", "Raised when blocking starts."),
                Event("OnDisabled", "Raised when blocking ends."),
                Event("OnBlocked", "Raised when an entity is refused passage.", Payload("entityId", SceneGraphValueType.EntityReference(), "Blocked entity."))
            ],
            ["utility", "barrier", "door", "blocking"],
            "Barrier owns passage gating only. Timers, triggers or scripts call Enable/Disable; visual and audio feedback are separate components bound to its events.",
            UtilitiesFeature),

        ComponentCore(
            "9to1.utilities.teleporter", "Teleporter", SceneGraphCategories.Utilities,
            "Moves an entity to a configured destination with cooldown and typed events.",
            "arrow-up-right",
            [
                Vector("Destination", 0, 0, 0, "World destination position.", "Teleport"),
                Str("DestinationEntityId", "", "Optional destination entity; overrides Destination when set.", "Teleport", 128),
                Bool("PreserveRotation", true, "Keep the teleported entity's rotation.", "Teleport"),
                Num("Cooldown", 1, "Seconds before the teleporter can be used again.", "Teleport", 0, 3600, "s"),
                Array("AllowedTags", SceneGraphValueType.String(32), [], "Tags an entity must carry to teleport. Empty accepts all.", "Filtering", 16),
                Num("CooldownRemaining", 0, "Remaining cooldown.", "Runtime", runtime: true, min: 0),
                Int("UseCount", 0, "Successful teleports.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Teleport", "Teleport an entity to the destination when cooldown allows.", [Param("entityId", SceneGraphValueType.EntityReference(), "Entity to move.")], SceneGraphValueType.Boolean()),
                Method("SetDestination", "Change the world destination.", [Param("destination", SceneGraphValueType.Vector(), "World position.")]),
                Method("SetDestinationEntity", "Use another entity's transform as the destination.", [Param("entityId", SceneGraphValueType.EntityReference(), "Destination entity.")]),
                Method("ResetCooldown", "Clear the cooldown immediately.")
            ],
            [
                Event("OnTeleported", "Raised after an entity moves.", Payload("entityId", SceneGraphValueType.EntityReference(), "Moved entity."), Payload("from", SceneGraphValueType.Vector(), "Origin position."), Payload("to", SceneGraphValueType.Vector(), "Destination position.")),
                Event("OnRefused", "Raised when a teleport is refused.", Payload("reason", SceneGraphValueType.String(80), "Reason.")),
                Event("OnCooldownStarted", "Raised when cooldown begins.", Payload("duration", SceneGraphValueType.Number(0), "Cooldown duration."))
            ],
            ["utility", "teleporter", "portal", "movement"],
            "Teleporter owns destination and cooldown only and changes the target entity's Transform capability. Effects and sounds are separate components bound to OnTeleported.",
            UtilitiesFeature,
            dependencies: [Requires("9to1.core.transform", reason: "Teleporting moves the target entity's Transform.")]),

        ComponentCore(
            "9to1.utilities.sequence-player", "Sequence_Player", SceneGraphCategories.Utilities,
            "Plays timed sequences and cues that automation, cinematics or level events can drive.",
            "add-slide",
            [
                Asset("SequenceAsset", "", "sequence", "Sequence asset to play by default.", "Sequence"),
                Bool("PlayOnStart", false, "Play when created.", "Sequence"),
                Bool("Loop", false, "Loop the sequence.", "Sequence"),
                Num("Speed", 1, "Playback speed multiplier.", "Sequence", 0.01, 20),
                Array("Cues", SceneGraphValueType.Struct(
                    Field("time", SceneGraphValueType.Number(0), "Cue time in seconds."),
                    Field("cueName", SceneGraphValueType.String(48), "Cue name.")), null,
                    "Named cues emitted as playback passes each time.", "Sequence", 64),
                Num("Duration", 0, "Sequence duration in seconds; zero uses the asset length.", "Sequence", 0, 86_400, "s"),
                Bool("Playing", false, "Whether playback is active.", "Runtime", runtime: true),
                Bool("Paused", false, "Whether playback is paused.", "Runtime", runtime: true),
                Num("CurrentTime", 0, "Playback position in seconds.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Play", "Start or restart playback.", null, SceneGraphValueType.Boolean()),
                Method("Pause", "Pause playback."),
                Method("Resume", "Resume paused playback."),
                Method("Stop", "Stop playback and reset the position."),
                Method("Seek", "Move to a playback position.", [Param("time", SceneGraphValueType.Number(0, 86400), "Time in seconds.")]),
                Method("Advance", "Advance playback and emit cues.", [Param("deltaSeconds", SceneGraphValueType.Number(0, 3600), "Elapsed seconds.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnStarted", "Raised when playback starts."),
                Event("OnCompleted", "Raised when playback completes."),
                Event("OnCue", "Raised when playback passes a cue.", Payload("cueName", SceneGraphValueType.String(48), "Cue name."), Payload("time", SceneGraphValueType.Number(0), "Cue time.")),
                Event("OnStopped", "Raised when playback stops.")
            ],
            ["utility", "sequence", "timeline", "cue", "cinematic"],
            "Sequence_Player owns timeline position and cue emission only. Bound components (Animation, Sound, Visual_Effect, Object_Spawner) perform the actual responses.",
            UtilitiesFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] EnvironmentComponents =
    [
        ComponentCore(
            "9to1.environment.wind-zone", "Wind_Zone", SceneGraphCategories.Environment,
            "A directed wind volume that can apply force to physics bodies inside it.",
            "wave",
            [
                Vector("Direction", 1, 0, 0, "Wind direction; normalized by the runtime.", "Wind"),
                Num("Strength", 250, "Wind strength.", "Wind", 0, 100_000),
                Num("Turbulence", 0.2, "Turbulence fraction added to the wind force.", "Wind", 0, 5),
                Vector("Size", 1000, 1000, 1000, "Zone size in scene units.", "Zone"),
                Bool("Enabled", true, "Whether the wind applies force.", "Wind"),
                Array("AffectedTags", SceneGraphValueType.String(32), [], "Only entities with these tags are affected. Empty affects every Physics_Body.", "Filtering", 16)
            ],
            [
                Method("SetStrength", "Change wind strength.", [Param("strength", SceneGraphValueType.Number(0, 100000), "New strength.")]),
                Method("SetDirection", "Change wind direction.", [Param("direction", SceneGraphValueType.Vector(), "Direction vector.")]),
                Method("Enable", "Enable the zone."),
                Method("Disable", "Disable the zone.")
            ],
            [
                Event("OnChanged", "Raised when wind settings change."),
                Event("OnEnabled", "Raised when the zone is enabled."),
                Event("OnDisabled", "Raised when the zone is disabled.")
            ],
            ["environment", "wind", "force", "zone"],
            "Wind_Zone owns environmental force only. Physics_Body owns integration; Wind_Zone applies force to bodies in its volume without duplicating physics state.",
            EnvironmentFeature,
            dependencies: [Optional("9to1.physics.body", reason: "Physics bodies inside the zone are affected by wind.")]),
    ];

    private static readonly SceneGraphComponentDefinition[] SystemComponents =
    [
        ComponentCore(
            "9to1.gameplay.game-mode", "Game_Mode", SceneGraphCategories.GameplaySystems,
            "Match lifecycle state, rules and start/end events for a scene.",
            "play",
            [
                Num("MatchDuration", 300, "Maximum match length in seconds; zero is unlimited.", "Rules", 0, 86_400, "s"),
                Int("MinimumPlayers", 1, "Players required before a match can start.", "Rules", 1, 128),
                Int("MaximumPlayers", 16, "Maximum supported players.", "Rules", 1, 256),
                Bool("AllowRespawn", true, "Whether players may respawn.", "Rules"),
                Int("ScoreLimit", 0, "Score that ends the match; zero disables score victory.", "Rules", 0, 1_000_000),
                Enum("State", "Lobby", ["Lobby", "Starting", "Playing", "Ended"], "Current match state.", "Runtime", runtime: true),
                Num("Elapsed", 0, "Seconds elapsed in the current match.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("StartMatch", "Enter Playing from Lobby or Ended.", null, SceneGraphValueType.Boolean()),
                Method("EndMatch", "End the match with a reason.", [Param("reason", SceneGraphValueType.String(80), "End reason.", "Completed", false)]),
                Method("ResetMatch", "Return to Lobby and clear elapsed time."),
                Method("BeginStarting", "Enter the Starting countdown state.", null, SceneGraphValueType.Boolean()),
                Method("Advance", "Advance match time.", [Param("deltaSeconds", SceneGraphValueType.Number(0, 3600), "Elapsed seconds.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnMatchStarted", "Raised when the match enters Playing."),
                Event("OnMatchEnded", "Raised when the match ends.", Payload("reason", SceneGraphValueType.String(80), "Reason.")),
                Event("OnStateChanged", "Raised when match state changes.", Payload("previous", SceneGraphValueType.String(32), "Previous state."), Payload("current", SceneGraphValueType.String(32), "New state."))
            ],
            ["gameplay", "match", "rules", "lifecycle"],
            "Game_Mode owns match lifecycle only. Spawning, scoring, UI and networking are separate capabilities wired through bindings.",
            GameplaySystemsFeature),

        ComponentCore(
            "9to1.gameplay.score-tracker", "Score_Tracker", SceneGraphCategories.GameplaySystems,
            "Individual and team scoring with score limits and change events.",
            "chart",
            [
                Num("Score", 0, "Primary score.", "Score", 0, 1_000_000_000),
                Array("TeamScores", SceneGraphValueType.Struct(
                    Field("teamName", SceneGraphValueType.String(32), "Team name."),
                    Field("score", SceneGraphValueType.Number(0, 1_000_000_000), "Team score.")), null,
                    "Scores per team.", "Teams", 16),
                Num("ScoreLimit", 0, "Score that ends the match; zero disables.", "Rules", 0, 1_000_000_000),
                Num("LastDelta", 0, "Most recent score delta.", "Runtime", runtime: true)
            ],
            [
                Method("AddScore", "Add score to the primary or a named team.", [Param("amount", SceneGraphValueType.Number(-1_000_000_000, 1_000_000_000), "Score delta."), Param("team", SceneGraphValueType.String(32), "Team name; empty uses primary score.", "", false)], SceneGraphValueType.Boolean()),
                Method("GetScore", "Read the primary or a named team score.", [Param("team", SceneGraphValueType.String(32), "Team name; empty uses primary score.", "", false)], SceneGraphValueType.Number(0)),
                Method("ResetScores", "Reset primary and all team scores."),
                Method("IsLimitReached", "Report whether the score limit has been reached.", null, SceneGraphValueType.Boolean())
            ],
            [
                Event("OnScoreChanged", "Raised when a score changes.", Payload("score", SceneGraphValueType.Number(0), "New score."), Payload("delta", SceneGraphValueType.Number(-1_000_000_000), "Delta.")),
                Event("OnScoreLimitReached", "Raised when the score limit is reached.")
            ],
            ["gameplay", "score", "team", "match"],
            "Score_Tracker owns score arithmetic only; UI and match end are wired to its events.",
            GameplaySystemsFeature),

        ComponentCore(
            "9to1.gameplay.objective", "Objective", SceneGraphCategories.GameplaySystems,
            "A trackable objective with progress, completion and reset semantics.",
            "check",
            [
                Str("ObjectiveId", "objective", "Stable objective identifier.", "Objective", 64),
                Str("Description", "", "User-facing objective description.", "Objective", 280),
                Num("RequiredProgress", 1, "Progress required for completion.", "Objective", 0.0001, 1_000_000),
                Bool("AutoComplete", true, "Complete automatically when progress reaches the requirement.", "Objective"),
                Num("CurrentProgress", 0, "Current progress.", "Runtime", runtime: true, min: 0),
                Bool("Completed", false, "Whether the objective is complete.", "Runtime", runtime: true)
            ],
            [
                Method("AddProgress", "Add progress toward completion.", [Param("amount", SceneGraphValueType.Number(-1_000_000, 1_000_000), "Progress delta.")], SceneGraphValueType.Number(0)),
                Method("Complete", "Mark the objective complete."),
                Method("Reset", "Clear progress and completion state."),
                Method("ProgressFraction", "Return progress between zero and one.", null, SceneGraphValueType.Number(0, 1))
            ],
            [
                Event("OnProgress", "Raised when progress changes.", Payload("current", SceneGraphValueType.Number(0), "Current progress."), Payload("required", SceneGraphValueType.Number(0), "Required progress.")),
                Event("OnCompleted", "Raised when the objective completes."),
                Event("OnReset", "Raised when the objective resets.")
            ],
            ["gameplay", "objective", "quest", "progress"],
            "Objective owns progress and completion only. Rewards, UI and spawning are separate components bound to OnCompleted.",
            GameplaySystemsFeature),
    ];
}
