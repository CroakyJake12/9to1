using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

public static partial class SceneGraphBuiltInCatalog
{
    private static readonly SceneGraphValueType DamageOverrideType = SceneGraphValueType.Struct(
        Field("entityType", SceneGraphValueType.String(64), "Entity tag or type name this override applies to."),
        Field("damageMultiplier", SceneGraphValueType.Number(0, 100), "Damage multiplier for matching entities."));

    private static readonly SceneGraphValueType DamageFalloffType = SceneGraphValueType.Struct(
        Field("startDistance", SceneGraphValueType.Number(0), "Distance where falloff begins."),
        Field("endDistance", SceneGraphValueType.Number(0), "Distance where the minimum multiplier is reached."),
        Field("minimumMultiplier", SceneGraphValueType.Number(0, 1), "Damage multiplier at and beyond endDistance."));

    private static readonly SceneGraphValueType CriticalHitType = SceneGraphValueType.Struct(
        Field("enabled", SceneGraphValueType.Boolean(), "Enable critical hit resolution."),
        Field("hitZones", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Hit zones that count as critical."),
        Field("multiplier", SceneGraphValueType.Number(1, 100), "Damage multiplier for critical hits."));

    private static readonly SceneGraphValueType SpreadType = SceneGraphValueType.Struct(
        Field("hipFireSpread", SceneGraphValueType.Number(0, 90), "Spread in degrees while hip firing."),
        Field("adsSpread", SceneGraphValueType.Number(0, 90), "Spread in degrees while aiming down sights."),
        Field("movementSpread", SceneGraphValueType.Number(0, 90), "Additional spread while moving."),
        Field("firstShotAccuracyMultiplier", SceneGraphValueType.Number(0, 1), "Spread multiplier for the first shot after settling."));

    private static readonly SceneGraphComponentDefinition[] CombatComponents =
    [
        ComponentCore(
            "9to1.combat.hitscan-weapon", "Hitscan_Weapon", SceneGraphCategories.Combat,
            "A hitscan ranged weapon owning firing, ammunition, reloading, damage, accuracy, burst and recoil information.",
            "target",
            [
                // General
                Bool("Enabled", true, "Whether the weapon can fire.", "General"),
                Enum("FireMode", "Automatic", ["Single", "Burst", "Automatic"], "Trigger firing behaviour.", "General"),
                Num("FireRate", 8, "Rounds fired per second.", "General", 0.1, 120, "rounds/s"),
                Num("MaximumRange", 10000, "Maximum hitscan distance.", "General", 1, 1000000, "cm"),
                // Ammunition
                Int("MagazineSize", 30, "Rounds a full magazine holds.", "Ammunition", 1, 500),
                Int("StartingAmmunition", 30, "Rounds loaded when the component starts.", "Ammunition", 0, 500),
                Bool("InfiniteAmmunition", false, "Fire without consuming rounds.", "Ammunition"),
                Num("ReloadDuration", 2.0, "Seconds a reload takes.", "Ammunition", 0, 60, "s"),
                Bool("AutomaticReload", true, "Start reloading when the magazine empties.", "Ammunition"),
                // Damage
                Num("DefaultDamage", 25, "Damage per hit before modifiers.", "Damage", 0, 100000),
                Array("PerEntityTypeDamage", DamageOverrideType, null,
                    "Per-entity-type damage overrides.", "Damage", 32),
                Array("DamageFalloff", DamageFalloffType, null,
                    "Distance falloff points evaluated in order.", "Damage", 32),
                Record("CriticalHitOptions", CriticalHitType.Fields!,
                    new Dictionary<string, object?> { ["enabled"] = true, ["hitZones"] = new[] { "Head" }, ["multiplier"] = 2.0 },
                    "Critical hit configuration.", "Damage"),
                // Burst
                Int("BurstCount", 3, "Rounds in one burst.", "Burst Fire", 1, 20),
                Num("BurstInterval", 0.08, "Delay between burst rounds.", "Burst Fire", 0.01, 5, "s"),
                Num("BurstCooldown", 0.35, "Minimum delay between bursts.", "Burst Fire", 0, 10, "s"),
                // Accuracy
                Num("HipFireSpread", 2, "Spread in degrees while hip firing.", "Accuracy", 0, 90, "°"),
                Num("AdsSpread", 0.5, "Spread in degrees while aiming.", "Accuracy", 0, 90, "°"),
                Num("MovementSpread", 1.5, "Additional spread while moving.", "Accuracy", 0, 90, "°"),
                Num("FirstShotAccuracy", 0.4, "Spread multiplier for a settled first shot.", "Accuracy", 0, 1),
                // Recoil
                Enum("RecoilBehaviour", "Pattern", ["Pattern", "RandomCone", "None"], "How each shot derives recoil information.", "Recoil"),
                Array("RecoilPattern", SceneGraphValueType.Vector(), [
                    new Dictionary<string, object?> { ["x"] = 0.0, ["y"] = 0.35, ["z"] = 0.0 },
                    new Dictionary<string, object?> { ["x"] = 0.1, ["y"] = 0.45, ["z"] = 0.0 }
                ], "Recoil pattern vectors; y is vertical kick, x is horizontal kick.", "Recoil", 32),
                Num("RecoilRecoveryRate", 6, "Recovery speed units per second.", "Recoil", 0, 100, "1/s"),
                // Runtime state
                Int("Ammunition", 30, "Rounds currently loaded.", "Runtime", runtime: true, min: 0, max: 500),
                Bool("IsReloading", false, "Whether a reload is in progress.", "Runtime", runtime: true),
                Num("ReloadRemaining", 0, "Seconds left in the current reload.", "Runtime", runtime: true, min: 0),
                Bool("IsAiming", false, "Whether aim is held.", "Runtime", runtime: true),
                Bool("IsFiring", false, "Whether the trigger is currently held.", "Runtime", runtime: true),
                Num("CurrentSpread", 2, "Effective spread in degrees for the next shot.", "Runtime", runtime: true, min: 0),
                Int("ShotIndex", 0, "Number of shots fired since creation.", "Runtime", runtime: true, min: 0),
                Num("RecoilOffset", 0, "Accumulated, not yet recovered vertical recoil.", "Runtime", runtime: true)
            ],
            [
                Method("Fire", "Fire one round (or start a burst) when the weapon can fire.", null, SceneGraphValueType.Boolean()),
                Method("Release", "Release the trigger, ending automatic fire.", null, SceneGraphValueType.Boolean()),
                Method("Aim", "Begin aiming down sights.", null, SceneGraphValueType.Boolean()),
                Method("ReleaseAim", "Stop aiming down sights.", null, SceneGraphValueType.Boolean()),
                Method("Reload", "Start a reload if the weapon can reload.", null, SceneGraphValueType.Boolean()),
                Method("CancelReload", "Cancel an in-progress reload without refilling the magazine.", null, SceneGraphValueType.Boolean()),
                Method("CanFire", "Report whether the weapon can fire now.", null, SceneGraphValueType.Boolean()),
                Method("CanReload", "Report whether the weapon can reload now.", null, SceneGraphValueType.Boolean()),
                Method("SetAmmunition", "Set loaded rounds for testing or pickup effects.", [Param("rounds", SceneGraphValueType.IntegerValue(0, 500), "Rounds to load.")]),
                Method("ResolveHit", "Resolve a hit against a target entity and apply damage modifiers.", [
                    Param("targetEntityId", SceneGraphValueType.EntityReference(), "Entity that was hit."),
                    Param("distance", SceneGraphValueType.Number(0), "Distance to the target."),
                    Param("hitZone", SceneGraphValueType.String(32), "Hit zone name.", "Body", false),
                    Param("targetTags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Tags describing the target type.", null, false)],
                    SceneGraphValueType.Number(0))
            ],
            [
                Event("OnFire", "Raised for each round fired.", Payload("shotIndex", SceneGraphValueType.IntegerValue(0), "Shot index."), Payload("origin", SceneGraphValueType.Vector(), "Shot origin."), Payload("direction", SceneGraphValueType.Vector(), "Shot direction.")),
                Event("OnRelease", "Raised when the trigger is released."),
                Event("OnAim", "Raised when aiming starts."),
                Event("OnAimRelease", "Raised when aiming ends."),
                Event("OnReload", "Raised when a reload starts.", Payload("duration", SceneGraphValueType.Number(0), "Reload duration in seconds.")),
                Event("OnReloadComplete", "Raised when a reload finishes."),
                Event("OnReloadCancelled", "Raised when a reload is cancelled."),
                Event("OnMagazineEmpty", "Raised when the magazine reaches zero rounds."),
                Event("OnAmmoChanged", "Raised when loaded ammunition changes.", Payload("ammunition", SceneGraphValueType.IntegerValue(0), "Rounds loaded."), Payload("magazineSize", SceneGraphValueType.IntegerValue(1), "Magazine capacity.")),
                Event("OnHit", "Raised when a shot resolves a hit.", Payload("targetEntityId", SceneGraphValueType.EntityReference(), "Hit entity."), Payload("damage", SceneGraphValueType.Number(0), "Applied damage."), Payload("distance", SceneGraphValueType.Number(0), "Distance to target."), Payload("point", SceneGraphValueType.Vector(), "Hit point.")),
                Event("OnMiss", "Raised when a shot resolves without a hit.", Payload("origin", SceneGraphValueType.Vector(), "Shot origin."), Payload("direction", SceneGraphValueType.Vector(), "Shot direction.")),
                Event("OnRecoil", "Raised with the recoil kick for a shot; camera components own camera movement.", Payload("recoil", SceneGraphValueType.Vector(), "Recoil kick vector (x horizontal, y vertical)."))
            ],
            ["weapon", "hitscan", "ranged", "combat", "ammunition", "reload", "recoil", "damage"],
            "Hitscan_Weapon owns firing, ammunition, reloading, damage, accuracy, burst and recoil information only. Animation, Sound, Visual_Effect, Input, Camera, Reticle and Inventory are separate components bound through typed events or methods in the Inspector or Automations Graph.",
            CombatFeature,
            dependencies: [Optional("9to1.inventory.item", reason: "Weapon entities can also be inventory items.")],
            examples: [
                "Bind Input.OnPressed -> Hitscan_Weapon.Fire, Input.OnReleased -> Hitscan_Weapon.Release, Hitscan_Weapon.OnFire -> Animation.Play(\"Fire\"), Sound.Play(\"Gunshot\"), Visual_Effect.Play(\"MuzzleFlash\") and Reticle.SetSpread(\"$payload.direction\"/spread).",
                "Bind Hitscan_Weapon.OnReload -> Animation.Play(\"Reload\"), Sound.Play(\"Reload\"); OnMagazineEmpty -> Sound.Play(\"Empty\"); OnRecoil -> Camera.AddRecoil(\"$payload.recoil\")."
            ]),

        ComponentCore(
            "9to1.combat.projectile-weapon", "Projectile_Weapon", SceneGraphCategories.Combat,
            "A ranged weapon that launches travelling projectiles with speed, gravity, lifetime and impact handling.",
            "arrow-up-right",
            [
                Bool("Enabled", true, "Whether the weapon can fire.", "General"),
                Enum("FireMode", "Automatic", ["Single", "Burst", "Automatic"], "Trigger firing behaviour.", "General"),
                Num("FireRate", 4, "Shots per second.", "General", 0.1, 60, "shots/s"),
                Int("MagazineSize", 12, "Rounds per magazine.", "Ammunition", 1, 500),
                Int("StartingAmmunition", 12, "Rounds loaded at start.", "Ammunition", 0, 500),
                Bool("InfiniteAmmunition", false, "Fire without consuming rounds.", "Ammunition"),
                Num("ReloadDuration", 2.4, "Seconds a reload takes.", "Ammunition", 0, 60, "s"),
                Bool("AutomaticReload", true, "Reload when empty.", "Ammunition"),
                Num("ProjectileSpeed", 4000, "Launch speed.", "Projectile", 1, 1_000_000, "cm/s"),
                Num("ProjectileGravityScale", 0.5, "Gravity multiplier for the projectile.", "Projectile", -10, 10),
                Num("ProjectileLifetime", 5, "Seconds before a projectile expires.", "Projectile", 0.1, 120, "s"),
                Num("ProjectileRadius", 8, "Collision radius of the launched projectile.", "Projectile", 0.1, 1000, "cm"),
                Num("ProjectileDamage", 60, "Damage applied on impact.", "Damage", 0, 100000),
                Num("BlastRadius", 0, "Optional splash radius; zero is a single target hit.", "Damage", 0, 10000, "cm"),
                Asset("ProjectileMesh", "", "mesh", "Mesh used for the visual projectile.", "Projectile"),
                Asset("ProjectileEffect", "", "niagara", "Optional travelling effect asset.", "Projectile"),
                // Runtime
                Int("Ammunition", 12, "Rounds loaded.", "Runtime", runtime: true, min: 0, max: 500),
                Bool("IsReloading", false, "Reload in progress.", "Runtime", runtime: true),
                Num("ReloadRemaining", 0, "Seconds left in reload.", "Runtime", runtime: true, min: 0),
                Bool("IsFiring", false, "Trigger held.", "Runtime", runtime: true),
                Int("ActiveProjectiles", 0, "Projectiles currently travelling.", "Runtime", runtime: true, min: 0),
                Int("ShotIndex", 0, "Shots fired since creation.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Fire", "Launch a projectile when ready.", null, SceneGraphValueType.Boolean()),
                Method("Release", "Release the trigger.", null, SceneGraphValueType.Boolean()),
                Method("Reload", "Start reloading.", null, SceneGraphValueType.Boolean()),
                Method("CancelReload", "Cancel an active reload.", null, SceneGraphValueType.Boolean()),
                Method("CanFire", "Report whether a shot can be fired now.", null, SceneGraphValueType.Boolean()),
                Method("CanReload", "Report whether a reload is possible now.", null, SceneGraphValueType.Boolean()),
                Method("SetAmmunition", "Set loaded rounds.", [Param("rounds", SceneGraphValueType.IntegerValue(0, 500), "Rounds to load.")])
            ],
            [
                Event("OnFire", "Raised when a projectile is launched.", Payload("shotIndex", SceneGraphValueType.IntegerValue(0), "Shot index."), Payload("origin", SceneGraphValueType.Vector(), "Launch origin."), Payload("direction", SceneGraphValueType.Vector(), "Launch direction.")),
                Event("OnProjectileLaunched", "Raised with the new projectile id.", Payload("projectileId", SceneGraphValueType.String(64), "Runtime projectile id."), Payload("speed", SceneGraphValueType.Number(0), "Launch speed.")),
                Event("OnProjectileExpired", "Raised when a projectile reaches its lifetime.", Payload("projectileId", SceneGraphValueType.String(64), "Expired projectile id.")),
                Event("OnHit", "Raised when a projectile hits a target.", Payload("targetEntityId", SceneGraphValueType.EntityReference(), "Hit entity."), Payload("damage", SceneGraphValueType.Number(0), "Damage applied."), Payload("point", SceneGraphValueType.Vector(), "Impact point.")),
                Event("OnMiss", "Raised when a projectile expires without hitting.", Payload("point", SceneGraphValueType.Vector(), "Expiry point.")),
                Event("OnReload", "Raised when a reload starts.", Payload("duration", SceneGraphValueType.Number(0), "Reload duration.")),
                Event("OnReloadComplete", "Raised when a reload completes."),
                Event("OnReloadCancelled", "Raised when a reload is cancelled."),
                Event("OnMagazineEmpty", "Raised when the magazine empties."),
                Event("OnAmmoChanged", "Raised when ammunition changes.", Payload("ammunition", SceneGraphValueType.IntegerValue(0), "Rounds loaded."), Payload("magazineSize", SceneGraphValueType.IntegerValue(1), "Magazine capacity."))
            ],
            ["weapon", "projectile", "ranged", "combat", "ammunition"],
            "Projectile_Weapon owns launching, ammunition, reload and projectile flight metadata. Explosion effects, sounds and animation are bound to its events through separate components.",
            CombatFeature,
            dependencies: [Requires("9to1.physics.body", reason: "Projectile flight and collision use physics simulation.")]),

        ComponentCore(
            "9to1.combat.pellet-weapon", "Pellet_Weapon", SceneGraphCategories.Combat,
            "A multi-pellet ranged weapon with per-pellet damage, cone spread and distance falloff.",
            "sparkles",
            [
                Bool("Enabled", true, "Whether the weapon can fire.", "General"),
                Num("FireRate", 1.1, "Shots per second.", "General", 0.1, 30, "shots/s"),
                Int("MagazineSize", 6, "Shells per magazine.", "Ammunition", 1, 100),
                Int("StartingAmmunition", 6, "Shells loaded at start.", "Ammunition", 0, 100),
                Bool("InfiniteAmmunition", false, "Fire without consuming shells.", "Ammunition"),
                Num("ReloadDuration", 2.8, "Seconds to reload.", "Ammunition", 0, 60, "s"),
                Bool("AutomaticReload", true, "Reload when empty.", "Ammunition"),
                Int("PelletCount", 8, "Pellets fired per shot.", "Pellets", 1, 64),
                Num("SpreadAngle", 6, "Cone half-angle containing the pellets.", "Pellets", 0, 90, "°"),
                Num("PelletDamage", 8, "Damage per pellet before falloff.", "Damage", 0, 10000),
                Num("MaximumRange", 2500, "Maximum pellet travel distance.", "Damage", 1, 100000, "cm"),
                Array("DamageFalloff", DamageFalloffType, null,
                    "Distance falloff points evaluated in order.", "Damage", 16),
                Int("Ammunition", 6, "Shells loaded.", "Runtime", runtime: true, min: 0, max: 100),
                Bool("IsReloading", false, "Reload in progress.", "Runtime", runtime: true),
                Num("ReloadRemaining", 0, "Seconds left in reload.", "Runtime", runtime: true, min: 0),
                Bool("IsFiring", false, "Trigger held.", "Runtime", runtime: true),
                Int("ShotIndex", 0, "Shots fired.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Fire", "Fire one shell of pellets.", null, SceneGraphValueType.Boolean()),
                Method("Release", "Release the trigger.", null, SceneGraphValueType.Boolean()),
                Method("Reload", "Begin reloading.", null, SceneGraphValueType.Boolean()),
                Method("CancelReload", "Cancel an active reload.", null, SceneGraphValueType.Boolean()),
                Method("CanFire", "Report whether a shot can be fired.", null, SceneGraphValueType.Boolean()),
                Method("CanReload", "Report whether a reload is possible.", null, SceneGraphValueType.Boolean()),
                Method("SetAmmunition", "Set loaded shells.", [Param("rounds", SceneGraphValueType.IntegerValue(0, 100), "Shells to load.")]),
                Method("ResolvePelletDamage", "Compute damage for one pellet at a distance.", [
                    Param("distance", SceneGraphValueType.Number(0), "Pellet travel distance.")], SceneGraphValueType.Number(0))
            ],
            [
                Event("OnFire", "Raised for each shot.", Payload("shotIndex", SceneGraphValueType.IntegerValue(0), "Shot index."), Payload("origin", SceneGraphValueType.Vector(), "Shot origin."), Payload("direction", SceneGraphValueType.Vector(), "Centre direction."), Payload("pellets", SceneGraphValueType.IntegerValue(1), "Number of pellets.")),
                Event("OnHit", "Raised when pellets hit a target.", Payload("targetEntityId", SceneGraphValueType.EntityReference(), "Hit entity."), Payload("damage", SceneGraphValueType.Number(0), "Total damage."), Payload("pelletsHit", SceneGraphValueType.IntegerValue(0), "Pellets that hit."), Payload("point", SceneGraphValueType.Vector(), "Hit point.")),
                Event("OnMiss", "Raised when all pellets miss."),
                Event("OnReload", "Raised when reload starts.", Payload("duration", SceneGraphValueType.Number(0), "Reload duration.")),
                Event("OnReloadComplete", "Raised when reload completes."),
                Event("OnReloadCancelled", "Raised when reload is cancelled."),
                Event("OnMagazineEmpty", "Raised when ammunition reaches zero."),
                Event("OnAmmoChanged", "Raised when ammunition changes.", Payload("ammunition", SceneGraphValueType.IntegerValue(0), "Shells loaded."), Payload("magazineSize", SceneGraphValueType.IntegerValue(1), "Magazine capacity."))
            ],
            ["weapon", "pellet", "shotgun", "ranged", "combat"],
            "Pellet_Weapon owns pellet dispersion, shell ammunition and per-pellet damage. Presentation components subscribe to its events.",
            CombatFeature),

        ComponentCore(
            "9to1.combat.melee-weapon", "Melee_Weapon", SceneGraphCategories.Combat,
            "A close-range weapon with swing timing, reach, arc, damage and combo progression.",
            "bolt",
            [
                Bool("Enabled", true, "Whether the weapon can swing.", "General"),
                Num("SwingRate", 1.6, "Swings per second.", "General", 0.1, 20, "swings/s"),
                Num("Reach", 220, "Maximum hit distance.", "General", 1, 10000, "cm"),
                Num("ArcAngle", 110, "Horizontal hit arc in degrees.", "General", 1, 360, "°"),
                Num("Damage", 35, "Damage per swing.", "Damage", 0, 100000),
                Array("ComboDamageMultipliers", SceneGraphValueType.Number(0.1, 10), [1.0, 1.1, 1.5],
                    "Damage multiplier per combo step.", "Combo", 8),
                Num("ComboGracePeriod", 1.2, "Seconds before the combo resets.", "Combo", 0, 10, "s"),
                Str("SwingAnimation", "Swing", "Animation cue raised with each swing.", "Presentation", 64),
                Int("ComboStep", 0, "Current combo step.", "Runtime", runtime: true, min: 0),
                Bool("IsSwinging", false, "Whether a swing is in progress.", "Runtime", runtime: true),
                Int("SwingIndex", 0, "Swings performed.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("Swing", "Perform a melee swing.", null, SceneGraphValueType.Boolean()),
                Method("Release", "Cancel or release an active swing.", null, SceneGraphValueType.Boolean()),
                Method("CanSwing", "Report whether a swing is possible now.", null, SceneGraphValueType.Boolean()),
                Method("ResetCombo", "Return the combo to its first step."),
                Method("ResolveHit", "Resolve a hit against a target in front of the weapon.", [
                    Param("targetEntityId", SceneGraphValueType.EntityReference(), "Target entity."),
                    Param("distance", SceneGraphValueType.Number(0), "Distance to the target."),
                    Param("angleDegrees", SceneGraphValueType.Number(0), "Angle from forward.")], SceneGraphValueType.Number(0))
            ],
            [
                Event("OnSwing", "Raised when a swing starts.", Payload("swingIndex", SceneGraphValueType.IntegerValue(0), "Swing index."), Payload("comboStep", SceneGraphValueType.IntegerValue(0), "Combo step.")),
                Event("OnHit", "Raised when a swing connects.", Payload("targetEntityId", SceneGraphValueType.EntityReference(), "Hit entity."), Payload("damage", SceneGraphValueType.Number(0), "Applied damage."), Payload("point", SceneGraphValueType.Vector(), "Hit point.")),
                Event("OnMiss", "Raised when a swing misses."),
                Event("OnComboChanged", "Raised when the combo step changes.", Payload("comboStep", SceneGraphValueType.IntegerValue(0), "New combo step."), Payload("multiplier", SceneGraphValueType.Number(0.1, 10), "Current damage multiplier."))
            ],
            ["weapon", "melee", "combat", "combo"],
            "Melee_Weapon owns swing and damage logic only. Animation and Sound components can subscribe to OnSwing and OnHit and play the cues carried in the event payloads.",
            CombatFeature),

        ComponentCore(
            "9to1.combat.health", "Health", SceneGraphCategories.Combat,
            "A health pool with regeneration, healing, damage and death events.",
            "shield-check",
            [
                Num("MaxHealth", 100, "Maximum health.", "Health", 1, 1_000_000),
                Num("StartingHealth", 100, "Health at creation.", "Health", 0, 1_000_000),
                Num("RegenerationPerSecond", 0, "Health restored per second while regenerating.", "Regeneration", 0, 100_000, "/s"),
                Num("RegenerationDelay", 5, "Seconds after damage before regeneration starts.", "Regeneration", 0, 600, "s"),
                Bool("Invulnerable", false, "Ignore damage while true.", "Health"),
                Num("CurrentHealth", 100, "Remaining health.", "Runtime", runtime: true, min: 0, max: 1_000_000),
                Num("TimeSinceDamage", 0, "Seconds since the last damage.", "Runtime", runtime: true, min: 0),
                Bool("IsAlive", true, "Whether health is above zero.", "Runtime", runtime: true)
            ],
            [
                Method("Damage", "Remove health and raise damage and death events.", [Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Damage amount."), Param("sourceEntityId", SceneGraphValueType.EntityReference(), "Source of the damage.", "", false)], SceneGraphValueType.Number(0)),
                Method("Heal", "Restore health up to MaxHealth.", [Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Healing amount.")], SceneGraphValueType.Number(0)),
                Method("SetHealth", "Set current health directly.", [Param("health", SceneGraphValueType.Number(0, 1_000_000), "New current health.")]),
                Method("SetMaxHealth", "Change maximum health and clamp current health.", [Param("maxHealth", SceneGraphValueType.Number(1, 1_000_000), "New maximum health.")]),
                Method("Restore", "Restore full health and clear death."),
                Method("Kill", "Reduce health to zero and raise death if alive."),
                Method("IsAliveNow", "Report whether the entity is alive.", null, SceneGraphValueType.Boolean())
            ],
            [
                Event("OnHealthChanged", "Raised when health changes.", Payload("current", SceneGraphValueType.Number(0), "Current health."), Payload("maximum", SceneGraphValueType.Number(0), "Maximum health."), Payload("delta", SceneGraphValueType.Number(-1_000_000, 1_000_000), "Change amount.")),
                Event("OnDamaged", "Raised after damage is applied.", Payload("amount", SceneGraphValueType.Number(0), "Applied damage."), Payload("sourceEntityId", SceneGraphValueType.EntityReference(), "Damage source.")),
                Event("OnHealed", "Raised after healing is applied.", Payload("amount", SceneGraphValueType.Number(0), "Healed amount.")),
                Event("OnDied", "Raised when health reaches zero.", Payload("sourceEntityId", SceneGraphValueType.EntityReference(), "Last damage source.")),
                Event("OnRevived", "Raised when health returns above zero.")
            ],
            ["combat", "health", "damage", "heal", "death"],
            "Health owns only a health pool and death state. Shields, damage resistance and damage-over-time systems are separate components composed on the same entity.",
            CombatFeature),

        ComponentCore(
            "9to1.combat.shield", "Shield", SceneGraphCategories.Combat,
            "A rechargeable shield pool that absorbs damage before health.",
            "shield",
            [
                Num("MaxShield", 50, "Maximum shield capacity.", "Shield", 0, 1_000_000),
                Num("StartingShield", 50, "Shield at creation.", "Shield", 0, 1_000_000),
                Num("RechargePerSecond", 15, "Shield restored per second after the delay.", "Recharge", 0, 100_000, "/s"),
                Num("RechargeDelay", 4, "Seconds after absorbing damage before recharge begins.", "Recharge", 0, 600, "s"),
                Num("CurrentShield", 50, "Remaining shield.", "Runtime", runtime: true, min: 0, max: 1_000_000),
                Num("TimeSinceAbsorb", 0, "Seconds since the shield last absorbed damage.", "Runtime", runtime: true, min: 0),
                Bool("Depleted", false, "Whether the shield is at zero.", "Runtime", runtime: true)
            ],
            [
                Method("Absorb", "Absorb up to the requested amount and return the unabsorbed remainder.", [Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Incoming damage.")], SceneGraphValueType.Number(0)),
                Method("Recharge", "Restore shield immediately.", [Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Shield to restore.")], SceneGraphValueType.Number(0)),
                Method("SetShield", "Set current shield directly.", [Param("shield", SceneGraphValueType.Number(0, 1_000_000), "New current shield.")]),
                Method("BreakShield", "Reduce current shield to zero.")
            ],
            [
                Event("OnShieldChanged", "Raised when shield value changes.", Payload("current", SceneGraphValueType.Number(0), "Current shield."), Payload("maximum", SceneGraphValueType.Number(0), "Maximum shield.")),
                Event("OnShieldBroken", "Raised when shield reaches zero."),
                Event("OnShieldRestored", "Raised when shield returns above zero.")
            ],
            ["combat", "shield", "damage", "recharge"],
            "Shield owns only a shield pool and recharge timing. Damage_Receiver routes incoming damage through Shield before Health when its references are configured.",
            CombatFeature),

        ComponentCore(
            "9to1.combat.damage-receiver", "Damage_Receiver", SceneGraphCategories.Combat,
            "Receives incoming damage, applies resistances and routes it through shield and health components.",
            "shield-check",
            [
                Str("HealthComponent", "Health", "Name of the Health component on this entity.", "Routing", 64),
                Str("ShieldComponent", "", "Optional Shield component name on this entity.", "Routing", 64),
                Num("Armour", 0, "Flat damage reduction per hit.", "Mitigation", 0, 1_000_000),
                Array("DamageTypeModifiers", SceneGraphValueType.Struct(
                    Field("damageType", SceneGraphValueType.String(32), "Damage type name."),
                    Field("multiplier", SceneGraphValueType.Number(0, 100), "Multiplier for this damage type.")), null,
                    "Per-damage-type multipliers.", "Mitigation", 16),
                Array("BlockedTags", SceneGraphValueType.String(32), [], "Incoming damage whose damageType matches one of these is blocked.", "Mitigation", 16),
                Bool("Invulnerable", false, "Block all incoming damage while true.", "Mitigation"),
                Int("TotalReceived", 0, "Total damage received.", "Runtime", runtime: true, min: 0),
                Int("HitCount", 0, "Number of damaging hits received.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("ReceiveDamage", "Apply mitigation and route damage to shield and health.", [
                    Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Incoming damage."),
                    Param("damageType", SceneGraphValueType.String(32), "Damage type name."),
                    Param("sourceEntityId", SceneGraphValueType.EntityReference(), "Source entity.", "", false)], SceneGraphValueType.Number(0)),
                Method("CanReceiveDamage", "Report whether incoming damage would be accepted.", [
                    Param("damageType", SceneGraphValueType.String(32), "Damage type name.")], SceneGraphValueType.Boolean()),
                Method("CalculateMitigatedDamage", "Calculate final damage after armour and modifiers.", [
                    Param("amount", SceneGraphValueType.Number(0, 1_000_000), "Incoming damage."),
                    Param("damageType", SceneGraphValueType.String(32), "Damage type name.")], SceneGraphValueType.Number(0))
            ],
            [
                Event("OnDamageReceived", "Raised after damage is routed.", Payload("amount", SceneGraphValueType.Number(0), "Damage applied to shield or health."), Payload("damageType", SceneGraphValueType.String(32), "Damage type."), Payload("sourceEntityId", SceneGraphValueType.EntityReference(), "Damage source.")),
                Event("OnDamageBlocked", "Raised when damage is fully blocked.", Payload("amount", SceneGraphValueType.Number(0), "Blocked amount."), Payload("reason", SceneGraphValueType.String(80), "Reason.")),
                Event("OnShieldAbsorbed", "Raised when the shield absorbs part of the damage.", Payload("absorbed", SceneGraphValueType.Number(0), "Damage absorbed by shield."), Payload("remaining", SceneGraphValueType.Number(0), "Damage passed to health.")),
                Event("OnHealthDamaged", "Raised after health damage is applied.", Payload("amount", SceneGraphValueType.Number(0), "Health damage."))
            ],
            ["combat", "damage", "resistance", "shield", "health"],
            "Damage_Receiver owns incoming damage routing and mitigation. It references the entity's Health and Shield components by name and keeps their pools as the single source of truth; it does not duplicate health or shield properties.",
            CombatFeature,
            dependencies: [
                Requires("9to1.combat.health", reason: "Received damage is routed to a Health component."),
                Optional("9to1.combat.shield", reason: "When present, the shield absorbs damage before health.")
            ]),
    ];

    private static readonly SceneGraphComponentDefinition[] PhysicsComponents =
    [
        ComponentCore(
            "9to1.physics.body", "Physics_Body", SceneGraphCategories.Physics,
            "Rigid-body simulation settings and force/impulse operations for dynamic entities.",
            "cpu",
            [
                Num("Mass", 10, "Body mass.", "Body", 0.001, 1_000_000, "kg"),
                Num("Drag", 0.1, "Linear drag coefficient.", "Body", 0, 100),
                Num("AngularDrag", 0.05, "Angular drag coefficient.", "Body", 0, 100),
                Num("GravityScale", 1, "Multiplier for world gravity.", "Body", -10, 10),
                Bool("UseGravity", true, "Whether the body is affected by gravity.", "Body"),
                Bool("Kinematic", false, "Move by script without dynamic forces.", "Body"),
                Bool("FreezeRotation", false, "Prevent rotational simulation.", "Constraints"),
                Bool("Sleeping", false, "Whether the body is asleep.", "Runtime", runtime: true),
                Vector("Velocity", 0, 0, 0, "Current linear velocity.", "Runtime", runtime: true),
                Vector("AngularVelocity", 0, 0, 0, "Current angular velocity.", "Runtime", runtime: true)
            ],
            [
                Method("ApplyForce", "Apply a force for the next simulation step.", [Param("force", SceneGraphValueType.Vector(), "Force vector in newtons.")], null),
                Method("ApplyImpulse", "Change velocity by an impulse.", [Param("impulse", SceneGraphValueType.Vector(), "Impulse vector.")], null),
                Method("SetVelocity", "Set linear velocity directly.", [Param("velocity", SceneGraphValueType.Vector(), "New velocity.")]),
                Method("SetKinematic", "Switch between dynamic and kinematic movement.", [Param("kinematic", SceneGraphValueType.Boolean(), "True for kinematic.")]),
                Method("Rest", "Zero velocity and enter sleep."),
                Method("Wake", "Wake the body and clear sleep state.")
            ],
            [
                Event("OnCollision", "Raised when the body collides with another entity.", Payload("otherEntityId", SceneGraphValueType.EntityReference(), "Other entity."), Payload("impactSpeed", SceneGraphValueType.Number(0), "Relative impact speed.")),
                Event("OnSleep", "Raised when the body sleeps."),
                Event("OnWake", "Raised when the body wakes.")
            ],
            ["physics", "rigidbody", "force", "collision"],
            "Physics_Body owns rigid-body simulation only. Colliders define shapes and triggers; gameplay components subscribe to collision events or apply impulses.",
            PhysicsFeature,
            "/EntityFramework/_Verse/VNI/Component.physics_component"),

        ComponentCore(
            "9to1.physics.collider", "Collider", SceneGraphCategories.Physics,
            "Collision or trigger shape attached to an entity.",
            "shape",
            [
                Enum("Shape", "Box", ["Box", "Sphere", "Capsule", "Mesh"], "Collision shape.", "Collider"),
                Vector("Size", 100, 100, 100, "Box extents in scene units.", "Collider"),
                Num("Radius", 50, "Sphere or capsule radius.", "Collider", 0.1, 10_000, "cm"),
                Num("Height", 100, "Capsule half-height.", "Collider", 0.1, 10_000, "cm"),
                Asset("Mesh", "", "mesh", "Mesh used for mesh collision.", "Collider"),
                Bool("Enabled", true, "Whether the collider participates in queries.", "Collider"),
                Bool("Trigger", false, "Overlap-only trigger without physical blocking.", "Behaviour"),
                Array("BlockedByTags", SceneGraphValueType.String(32), [], "Tags of entities that cannot pass through this collider.", "Filtering", 16)
            ],
            [
                Method("SetTrigger", "Enable or disable trigger mode.", [Param("trigger", SceneGraphValueType.Boolean(), "True for trigger mode.")]),
                Method("SetEnabled", "Enable or disable the collider.", [Param("enabled", SceneGraphValueType.Boolean(), "True to enable.")]),
                Method("OverlapsPoint", "Test whether a world point lies inside the collider.", [Param("point", SceneGraphValueType.Vector(), "World point.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnEnter", "Raised when an entity enters the collider.", Payload("entityId", SceneGraphValueType.EntityReference(), "Entering entity.")),
                Event("OnExit", "Raised when an entity exits the collider.", Payload("entityId", SceneGraphValueType.EntityReference(), "Exiting entity.")),
                Event("OnTrigger", "Raised once when a trigger is entered.", Payload("entityId", SceneGraphValueType.EntityReference(), "Triggering entity."))
            ],
            ["physics", "collider", "trigger", "collision"],
            "Collider owns shape and overlap queries only. Trigger behaviour such as spawning or barring passage is composed through Object_Spawner or Barrier components.",
            PhysicsFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] AiComponents =
    [
        ComponentCore(
            "9to1.ai.controller", "AI_Controller", SceneGraphCategories.Ai,
            "Finite-state AI decisions for idle, patrol, chase, attack and flee behaviours.",
            "assistant-bot",
            [
                Str("TargetEntityId", "", "Entity currently targeted by the AI.", "Target", 128),
                Enum("State", "Idle", ["Idle", "Patrol", "Chase", "Attack", "Flee", "Dead"], "Current AI state.", "Behaviour"),
                Num("SightRange", 2000, "Maximum chase detection range.", "Perception", 0, 100_000, "cm"),
                Num("AttackRange", 200, "Distance at which the AI attacks.", "Perception", 0, 100_000, "cm"),
                Num("MoveSpeed", 350, "Chase movement speed.", "Movement", 0, 10_000, "cm/s"),
                Num("FleeHealthFraction", 0.25, "Health fraction below which the AI flees.", "Behaviour", 0, 1),
                Array("StatesEnabled", SceneGraphValueType.String(32), ["Idle", "Chase", "Attack"], "States the controller may enter.", "Behaviour", 8)
            ],
            [
                Method("SetTarget", "Assign a target entity and enter chase when in sight range.", [Param("entityId", SceneGraphValueType.EntityReference(), "Target entity id.")]),
                Method("ClearTarget", "Return to idle."),
                Method("SetState", "Change the AI state explicitly.", [Param("state", SceneGraphValueType.String(32), "State name.")], SceneGraphValueType.Boolean()),
                Method("MoveTowardsTarget", "Step toward the current target.", [Param("deltaSeconds", SceneGraphValueType.Number(0, 60), "Elapsed time.")], SceneGraphValueType.Boolean()),
                Method("CanSeeTarget", "Report whether the current target is within sight range.", null, SceneGraphValueType.Boolean())
            ],
            [
                Event("OnTargetChanged", "Raised when the target changes.", Payload("targetEntityId", SceneGraphValueType.EntityReference(), "New target.")),
                Event("OnStateChanged", "Raised when the AI state changes.", Payload("previous", SceneGraphValueType.String(32), "Previous state."), Payload("current", SceneGraphValueType.String(32), "New state.")),
                Event("OnTargetLost", "Raised when the target can no longer be seen.")
            ],
            ["ai", "controller", "npc", "state"],
            "AI_Controller decides states and target movement only. Perception, navigation, animation and weapons are separate components. No NPC or character class is hardcoded.",
            AiFeature),

        ComponentCore(
            "9to1.ai.perception", "Perception", SceneGraphCategories.Ai,
            "Sight and hearing detection with configurable ranges, field of view and detectable tags.",
            "vision",
            [
                Num("SightRange", 2500, "Maximum sight distance.", "Sight", 0, 100_000, "cm"),
                Num("FieldOfView", 110, "Horizontal sight field in degrees.", "Sight", 1, 360, "°"),
                Num("HearingRange", 1200, "Maximum hearing distance.", "Hearing", 0, 100_000, "cm"),
                Array("DetectableTags", SceneGraphValueType.String(32), [], "Tags a target must carry to be detected.", "Sight", 16),
                Array("DetectedEntityIds", SceneGraphValueType.String(128), [], "Entities currently detected.", "Runtime", 64)
            ],
            [
                Method("CanSee", "Test whether an entity is within sight range and field of view.", [Param("entityId", SceneGraphValueType.EntityReference(), "Candidate entity.")], SceneGraphValueType.Boolean()),
                Method("Hear", "Report a sound at a world position.", [Param("position", SceneGraphValueType.Vector(), "Sound position."), Param("loudness", SceneGraphValueType.Number(0, 100), "Loudness multiplier.", 1.0, false)], SceneGraphValueType.Boolean()),
                Method("ForgetAll", "Clear the detected entity list.")
            ],
            [
                Event("OnDetected", "Raised when an entity becomes detected.", Payload("entityId", SceneGraphValueType.EntityReference(), "Detected entity.")),
                Event("OnLost", "Raised when an entity is no longer detected.", Payload("entityId", SceneGraphValueType.EntityReference(), "Lost entity.")),
                Event("OnHeard", "Raised when a sound is within hearing range.", Payload("position", SceneGraphValueType.Vector(), "Sound position."), Payload("loudness", SceneGraphValueType.Number(0, 100), "Loudness."))
            ],
            ["ai", "perception", "sight", "hearing", "detection"],
            "Perception only reports detections. AI_Controller, UI markers or other components subscribe to OnDetected and OnLost.",
            AiFeature),
    ];

    private static readonly SceneGraphComponentDefinition[] NavigationComponents =
    [
        ComponentCore(
            "9to1.navigation.nav-agent", "NavAgent", SceneGraphCategories.Navigation,
            "Destination seeking and path state for entities that navigate a scene.",
            "route",
            [
                Num("AgentRadius", 35, "Radius used for path clearance.", "Agent", 1, 1000, "cm"),
                Num("AgentHeight", 180, "Height used for path clearance.", "Agent", 1, 2000, "cm"),
                Num("MaxSpeed", 400, "Maximum path following speed.", "Agent", 0, 10_000, "cm/s"),
                Num("Acceleration", 1500, "Path following acceleration.", "Agent", 0, 100_000, "cm/s²"),
                Num("StoppingDistance", 20, "Distance at which arrival is reported.", "Agent", 0, 1000, "cm"),
                Bool("Avoidance", true, "Adjust path around other agents where supported.", "Agent"),
                Vector("Destination", 0, 0, 0, "Current destination.", "Path"),
                Bool("HasPath", false, "Whether a path is currently active.", "Runtime", runtime: true),
                Num("PathLength", 0, "Remaining path length.", "Runtime", runtime: true, min: 0)
            ],
            [
                Method("SetDestination", "Compute and follow a path to a world position.", [Param("destination", SceneGraphValueType.Vector(), "Target world position.")], SceneGraphValueType.Boolean()),
                Method("Stop", "Stop following the current path."),
                Method("Recalculate", "Recalculate the path to the current destination.", null, SceneGraphValueType.Boolean()),
                Method("MoveAlongPath", "Advance along the active path.", [Param("deltaSeconds", SceneGraphValueType.Number(0, 60), "Elapsed time.")], SceneGraphValueType.Vector())
            ],
            [
                Event("OnPathStarted", "Raised when path following starts.", Payload("destination", SceneGraphValueType.Vector(), "Destination.")),
                Event("OnPathCompleted", "Raised when the agent arrives."),
                Event("OnPathFailed", "Raised when no path can be found.", Payload("reason", SceneGraphValueType.String(80), "Failure reason."))
            ],
            ["navigation", "pathfinding", "ai", "movement"],
            "NavAgent owns path destination and arrival reporting only. Locomotion animation and AI decisions belong to Animation and AI_Controller components.",
            AiFeature),
    ];
}
