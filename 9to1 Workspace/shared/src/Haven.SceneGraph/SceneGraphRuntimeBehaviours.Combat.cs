using System.Text.Json;

namespace Haven.SceneGraph;

public sealed partial class SceneGraphRuntime
{
    private static void RegisterCombatBehaviours(Dictionary<string, ComponentBehaviour> map)
    {
        map["9to1.combat.hitscan-weapon"] = new HitscanWeaponBehaviour();
        map["9to1.combat.projectile-weapon"] = new ProjectileWeaponBehaviour();
        map["9to1.combat.pellet-weapon"] = new PelletWeaponBehaviour();
        map["9to1.combat.melee-weapon"] = new MeleeWeaponBehaviour();
        map["9to1.combat.health"] = new HealthBehaviour();
        map["9to1.combat.shield"] = new ShieldBehaviour();
        map["9to1.combat.damage-receiver"] = new DamageReceiverBehaviour();
        map["9to1.physics.body"] = new PhysicsBodyBehaviour();
        map["9to1.physics.collider"] = new ColliderBehaviour();
        map["9to1.ai.controller"] = new AiControllerBehaviour();
        map["9to1.ai.perception"] = new PerceptionBehaviour();
        map["9to1.navigation.nav-agent"] = new NavAgentBehaviour();
    }
}

internal abstract class WeaponBehaviourBase : ComponentBehaviour
{
    protected virtual bool HasAiming => false;

    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var magazine = Math.Max(1, component.Integer("MagazineSize"));
        var starting = component.Integer("StartingAmmunition");
        component.SetInteger("Ammunition", Math.Clamp(starting, 0, magazine));
        component.SetFlag("IsReloading", false);
        component.SetNumber("ReloadRemaining", 0);
        component.SetInteger("ShotIndex", 0);
        if (component.Property("IsFiring") is not null) component.SetFlag("IsFiring", false);
        if (HasAiming)
        {
            component.SetFlag("IsAiming", false);
            component.SetNumber("RecoilOffset", 0);
        }
        component.State["cooldown"] = 0.0;
        component.State["burstRemaining"] = 0;
        component.State["burstTimer"] = 0.0;
        component.State["burstCooldown"] = 0.0;
        UpdateSpread(context, component);
    }

    protected virtual void UpdateSpread(RuntimeContext context, RuntimeComponent component)
    {
        if (component.Property("CurrentSpread") is null) return;
        var aiming = component.Flag("IsAiming");
        var spread = aiming ? component.Number("AdsSpread") : component.Number("HipFireSpread");
        var moving = context.ComponentsOf(component.Entity).Any(other =>
        {
            if (other.Definition.Id is not ("9to1.physics.body" or "9to1.character.movement")) return false;
            var velocity = other.Vector("Velocity");
            return Math.Abs(velocity.X) > 1 || Math.Abs(velocity.Y) > 1 || Math.Abs(velocity.Z) > 1;
        });
        if (moving) spread += component.Number("MovementSpread");
        if (component.Integer("ShotIndex") == 0) spread *= component.Number("FirstShotAccuracy");
        component.SetNumber("CurrentSpread", Math.Max(0, spread));
    }

    protected bool CanReloadNow(RuntimeComponent component)
    {
        if (component.Flag("IsReloading") || component.Flag("InfiniteAmmunition")) return false;
        var magazine = component.Integer("MagazineSize");
        if (magazine <= 0) return false;
        return component.Integer("Ammunition") < magazine;
    }

    protected bool CanFireNow(RuntimeContext context, RuntimeComponent component)
    {
        if (!component.Flag("Enabled") || component.Flag("IsReloading")) return false;
        if (component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 1e-9) return false;
        if (component.State.GetValueOrDefault("burstCooldown") is double burstCooldown && burstCooldown > 1e-9) return false;
        if (!component.Flag("InfiniteAmmunition") && component.Integer("Ammunition") <= 0) return false;
        _ = context;
        return true;
    }

    protected bool StartReload(RuntimeContext context, RuntimeComponent component)
    {
        if (!CanReloadNow(component)) return false;
        var duration = Math.Max(0, component.Number("ReloadDuration"));
        component.SetFlag("IsReloading", true);
        component.SetNumber("ReloadRemaining", duration);
        context.Emit(component, "OnReload", ("duration", duration));
        if (duration <= 0) CompleteReload(context, component);
        return true;
    }

    private void CompleteReload(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("IsReloading", false);
        component.SetNumber("ReloadRemaining", 0);
        component.SetInteger("Ammunition", component.Integer("MagazineSize"));
        context.Emit(component, "OnReloadComplete");
        context.Emit(component, "OnAmmoChanged", ("ammunition", component.Integer("Ammunition")), ("magazineSize", component.Integer("MagazineSize")));
    }

    protected bool FireShot(RuntimeContext context, RuntimeComponent component)
    {
        if (!CanFireNow(context, component)) return false;
        var mode = component.Text("FireMode");
        if (mode == "Burst" && !(component.State.GetValueOrDefault("burstRemaining") is int pending && pending > 0))
        {
            component.State["burstRemaining"] = Math.Clamp(component.Integer("BurstCount"), 1, 20);
            component.State["burstTimer"] = 0.0;
        }
        if (!ConsumeAndShoot(context, component)) return false;
        var fireRate = Math.Max(0.01, component.Number("FireRate"));
        component.State["cooldown"] = 1.0 / fireRate;
        if (mode == "Burst")
        {
            var remaining = (component.State.GetValueOrDefault("burstRemaining") is int value ? value : 1) - 1;
            component.State["burstRemaining"] = remaining;
            if (remaining > 0)
                component.State["burstTimer"] = component.Number("BurstInterval");
            else
            {
                component.State["burstCooldown"] = component.Number("BurstCooldown");
                component.State["cooldown"] = Math.Max(1.0 / fireRate, component.Number("BurstCooldown"));
            }
        }
        return true;
    }

    private bool ConsumeAndShoot(RuntimeContext context, RuntimeComponent component)
    {
        if (!component.Flag("InfiniteAmmunition"))
        {
            var ammo = component.Integer("Ammunition");
            if (ammo <= 0) return false;
            component.SetInteger("Ammunition", ammo - 1);
            context.Emit(component, "OnAmmoChanged", ("ammunition", component.Integer("Ammunition")), ("magazineSize", component.Integer("MagazineSize")));
            if (component.Integer("Ammunition") <= 0)
            {
                context.Emit(component, "OnMagazineEmpty");
                if (component.Flag("AutomaticReload") && CanReloadNow(component)) StartReload(context, component);
            }
        }
        UpdateSpread(context, component);
        var shotIndex = component.Integer("ShotIndex") + 1;
        component.SetInteger("ShotIndex", shotIndex);
        var origin = context.WorldPosition(component.Entity);
        var direction = AdjustedDirection(context, component, context.Forward(component.Entity), shotIndex);
        context.Emit(component, "OnFire", ("shotIndex", shotIndex),
            ("origin", JsonHelpers.Vec(origin.X, origin.Y, origin.Z)),
            ("direction", JsonHelpers.Vec(direction.X, direction.Y, direction.Z)));
        EmitRecoil(context, component, shotIndex);
        OnShot(context, component, origin, direction, shotIndex);
        return true;
    }

    private static (double X, double Y, double Z) AdjustedDirection(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) forward, int shotIndex)
    {
        var spreadProperty = component.Property("CurrentSpread") is not null ? component.Number("CurrentSpread") : 0;
        if (spreadProperty <= 0) return forward;
        var angle = spreadProperty * Math.PI / 180.0;
        var horizontal = Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y);
        if (horizontal < 1e-9) return forward;
        // Deterministic spread cone derived from the shot index; each shot receives its own deflection.
        var phase = shotIndex * 2.399963229728653;
        var deflection = Math.Sin(phase) * angle;
        var side = Math.Cos(phase) * angle * 0.5;
        var yaw = Math.Atan2(forward.Y, forward.X) + side;
        var pitch = Math.Asin(Math.Clamp(forward.Z, -1, 1)) + deflection;
        return (Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
    }

    private static void EmitRecoil(RuntimeContext context, RuntimeComponent component, int shotIndex)
    {
        var behaviour = component.Text("RecoilBehaviour");
        var recoil = (X: 0.0, Y: 0.0, Z: 0.0);
        if (behaviour == "Pattern" && component.Value("RecoilPattern") is { ValueKind: JsonValueKind.Array } pattern && pattern.GetArrayLength() > 0)
        {
            var entry = pattern.EnumerateArray().ElementAt((shotIndex - 1) % pattern.GetArrayLength());
            if (entry.ValueKind == JsonValueKind.Object)
            {
                recoil.X = entry.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0;
                recoil.Y = entry.TryGetProperty("y", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetDouble() : 0;
                recoil.Z = entry.TryGetProperty("z", out var z) && z.ValueKind == JsonValueKind.Number ? z.GetDouble() : 0;
            }
        }
        else if (behaviour == "RandomCone")
        {
            recoil = (Math.Sin(shotIndex * 1.7) * 0.2, 0.3 + Math.Abs(Math.Cos(shotIndex * 1.3)) * 0.2, 0);
        }
        if (component.Property("RecoilOffset") is not null)
            component.SetNumber("RecoilOffset", component.Number("RecoilOffset") + recoil.Y);
        context.Emit(component, "OnRecoil", ("recoil", JsonHelpers.Vec(recoil.X, recoil.Y, recoil.Z)));
    }

    protected abstract void OnShot(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, int shotIndex);

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Fire":
            {
                if (component.Flag("IsFiring")) return JsonHelpers.Bool(false);
                if (component.Text("FireMode") == "Burst" && component.State.GetValueOrDefault("burstRemaining") is int pending && pending > 0)
                    return JsonHelpers.Bool(false);
                component.SetFlag("IsFiring", true);
                var fired = FireShot(context, component);
                if (!fired) component.SetFlag("IsFiring", false);
                return JsonHelpers.Bool(fired);
            }
            case "Release":
                if (!component.Flag("IsFiring") && !(component.State.GetValueOrDefault("burstRemaining") is int r && r > 0)) return JsonHelpers.Bool(false);
                component.SetFlag("IsFiring", false);
                // An in-progress burst still completes after trigger release in standard burst weapons.
                context.Emit(component, "OnRelease");
                return JsonHelpers.Bool(true);
            case "Reload":
                return JsonHelpers.Bool(StartReload(context, component));
            case "CancelReload":
                if (!component.Flag("IsReloading")) return JsonHelpers.Bool(false);
                component.SetFlag("IsReloading", false);
                component.SetNumber("ReloadRemaining", 0);
                context.Emit(component, "OnReloadCancelled");
                return JsonHelpers.Bool(true);
            case "CanFire":
                return JsonHelpers.Bool(CanFireNow(context, component));
            case "CanReload":
                return JsonHelpers.Bool(CanReloadNow(component));
            case "SetAmmunition":
            {
                var rounds = Math.Clamp(JsonHelpers.IntFrom(arguments, "rounds"), 0, Math.Max(1, component.Integer("MagazineSize")));
                component.SetInteger("Ammunition", rounds);
                context.Emit(component, "OnAmmoChanged", ("ammunition", rounds), ("magazineSize", component.Integer("MagazineSize")));
                return JsonHelpers.Bool(true);
            }
            case "Aim":
                if (!HasAiming) return base.Invoke(context, component, method, arguments);
                if (component.Flag("IsAiming")) return JsonHelpers.Bool(false);
                component.SetFlag("IsAiming", true);
                UpdateSpread(context, component);
                context.Emit(component, "OnAim");
                return JsonHelpers.Bool(true);
            case "ReleaseAim":
                if (!HasAiming) return base.Invoke(context, component, method, arguments);
                if (!component.Flag("IsAiming")) return JsonHelpers.Bool(false);
                component.SetFlag("IsAiming", false);
                UpdateSpread(context, component);
                context.Emit(component, "OnAimRelease");
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 0)
            component.State["cooldown"] = Math.Max(0, cooldown - deltaSeconds);
        if (component.State.GetValueOrDefault("burstCooldown") is double burstCooldown && burstCooldown > 0)
            component.State["burstCooldown"] = Math.Max(0, burstCooldown - deltaSeconds);
        if (component.Flag("IsReloading"))
        {
            var remaining = component.Number("ReloadRemaining") - deltaSeconds;
            if (remaining <= 0)
            {
                CompleteReload(context, component);
            }
            else component.SetNumber("ReloadRemaining", remaining);
        }
        if (HasAiming)
        {
            var offset = component.Number("RecoilOffset");
            if (offset > 0)
                component.SetNumber("RecoilOffset", Math.Max(0, offset - component.Number("RecoilRecoveryRate") * deltaSeconds));
        }
        // Burst continuation fires one scheduled round at each interval while cooldown allows.
        if (component.State.GetValueOrDefault("burstRemaining") is int pending && pending > 0)
        {
            var timer = component.State.GetValueOrDefault("burstTimer") is double value ? value - deltaSeconds : 0.0;
            if (timer <= 0 && (component.State.GetValueOrDefault("cooldown") is not double c || c <= 1e-9))
            {
                if (CompatibleFire(context, component)) { pending--; component.State["burstRemaining"] = pending; component.State["burstTimer"] = component.Number("BurstInterval"); }
            }
            else component.State["burstTimer"] = timer;
        }
        if (component.Flag("IsFiring") && component.Text("FireMode") == "Automatic" && CanFireNow(context, component))
            FireShot(context, component);
        UpdateSpread(context, component);
    }

    private static bool CompatibleFire(RuntimeContext context, RuntimeComponent component)
    {
        if (component.Flag("IsReloading")) return false;
        // Fire without toggling IsFiring semantics: consume a round and shoot.
        var behaviour = component.Behaviour as WeaponBehaviourBase;
        return behaviour is not null && behaviour.ContinueBurst(context, component);
    }

    protected bool ContinueBurst(RuntimeContext context, RuntimeComponent component)
    {
        if (!component.Flag("Enabled") || component.Flag("IsReloading")) return false;
        if (!component.Flag("InfiniteAmmunition") && component.Integer("Ammunition") <= 0) return false;
        if (!ConsumeAndShoot(context, component)) return false;
        component.State["cooldown"] = 1.0 / Math.Max(0.01, component.Number("FireRate"));
        return true;
    }
}

internal sealed class HitscanWeaponBehaviour : WeaponBehaviourBase
{
    protected override bool HasAiming => true;

    public static double DamageFor(RuntimeComponent component, SceneGraphEntity? target, double distance, string hitZone, string[] targetTags)
    {
        double damage = component.Number("DefaultDamage");
        if (component.Value("DamageFalloff") is { ValueKind: JsonValueKind.Array } falloff && falloff.GetArrayLength() > 0)
        {
            var points = new List<(double Start, double End, double Min)>();
            foreach (var entry in falloff.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var start = entry.TryGetProperty("startDistance", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
                var end = entry.TryGetProperty("endDistance", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : start;
                var min = entry.TryGetProperty("minimumMultiplier", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 1;
                points.Add((start, end, min));
            }
            foreach (var point in points.OrderBy(item => item.Start))
            {
                if (distance <= point.Start) break;
                if (distance >= point.End) { damage *= point.Min; break; }
                var t = (distance - point.Start) / Math.Max(1e-6, point.End - point.Start);
                damage *= 1 - t * (1 - point.Min);
                break;
            }
        }
        if (component.Value("PerEntityTypeDamage") is { ValueKind: JsonValueKind.Array } overrides)
        {
            foreach (var entry in overrides.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var type = entry.TryGetProperty("entityType", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
                var multiplier = entry.TryGetProperty("damageMultiplier", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 1;
                if (type.Length > 0 && targetTags.Contains(type, StringComparer.OrdinalIgnoreCase)) { damage *= multiplier; break; }
            }
        }
        if (component.Value("CriticalHitOptions") is { ValueKind: JsonValueKind.Object } crit
            && crit.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True
            && crit.TryGetProperty("hitZones", out var zones) && zones.ValueKind == JsonValueKind.Array)
        {
            var critical = zones.EnumerateArray().Any(zone => zone.ValueKind == JsonValueKind.String && string.Equals(zone.GetString(), hitZone, StringComparison.OrdinalIgnoreCase));
            if (critical)
            {
                var multiplier = crit.TryGetProperty("multiplier", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 1;
                damage *= multiplier;
            }
        }
        _ = target;
        return Math.Max(0, damage);
    }

    private static string[] TagsOf(SceneGraphEntity? target, RuntimeContext context)
    {
        if (target is null) return [];
        return context.ComponentsOf(target).SelectMany(component => JsonHelpers.StringArray(component.Value("Tags"))).ToArray();
    }

    private void ResolveInternal(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, int shotIndex)
    {
        _ = shotIndex;
        var hit = context.Raycast(component.Entity, origin, direction, component.Number("MaximumRange"));
        if (hit is null)
        {
            context.Emit(component, "OnMiss", ("origin", JsonHelpers.Vec(origin.X, origin.Y, origin.Z)), ("direction", JsonHelpers.Vec(direction.X, direction.Y, direction.Z)));
            return;
        }
        var damage = DamageFor(component, hit.Value.Entity, hit.Value.Distance, "Body", TagsOf(hit.Value.Entity, context));
        context.ApplyDamageToEntity(hit.Value.Entity, damage, component.Entity.Id, "Hitscan");
        context.Emit(component, "OnHit", ("targetEntityId", hit.Value.Entity.Id), ("damage", damage),
            ("distance", hit.Value.Distance), ("point", JsonHelpers.Vec(hit.Value.Point.X, hit.Value.Point.Y, hit.Value.Point.Z)));
    }

    protected override void OnShot(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, int shotIndex) =>
        ResolveInternal(context, component, origin, direction, shotIndex);

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "ResolveHit":
            {
                var target = context.FindEntity(JsonHelpers.StrFrom(arguments, "targetEntityId"));
                if (target is null) return JsonHelpers.Num(0);
                var distance = JsonHelpers.NumberFrom(arguments, "distance");
                var hitZone = JsonHelpers.StrFrom(arguments, "hitZone", "Body");
                var tags = arguments.TryGetValue("targetTags", out var tagValue) && tagValue.ValueKind == JsonValueKind.Array
                    ? JsonHelpers.StringArray(tagValue)
                    : TagsOf(target, context);
                var damage = DamageFor(component, target, distance, hitZone, tags);
                context.ApplyDamageToEntity(target, damage, component.Entity.Id, "Hitscan");
                return JsonHelpers.Num(damage);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class ProjectileWeaponBehaviour : WeaponBehaviourBase
{
    protected override void OnShot(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, int shotIndex)
    {
        _ = shotIndex;
        var speed = component.Number("ProjectileSpeed");
        var projectile = new RuntimeProjectile
        {
            Id = context.NextProjectileId(),
            X = origin.X, Y = origin.Y, Z = origin.Z,
            Vx = direction.X * speed, Vy = direction.Y * speed, Vz = direction.Z * speed,
            GravityScale = component.Number("ProjectileGravityScale"),
            Lifetime = component.Number("ProjectileLifetime"),
            Radius = component.Number("ProjectileRadius"),
            Damage = component.Number("ProjectileDamage"),
            BlastRadius = component.Number("BlastRadius"),
            SourceEntityId = component.Entity.Id
        };
        context.AddProjectile(component.Instance.Id, projectile);
        component.SetInteger("ActiveProjectiles", context.Projectiles(component.Instance.Id).Count);
        context.Emit(component, "OnProjectileLaunched", ("projectileId", projectile.Id), ("speed", speed));
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var projectiles = context.Projectiles(component.Instance.Id);
        if (projectiles.Count == 0)
        {
            base.Advance(context, component, deltaSeconds);
            return;
        }
        for (var index = projectiles.Count - 1; index >= 0; index--)
        {
            var projectile = projectiles[index];
            var speed = Math.Sqrt(projectile.Vx * projectile.Vx + projectile.Vy * projectile.Vy + projectile.Vz * projectile.Vz);
            var travel = speed * deltaSeconds;
            var maxStep = Math.Max(1.0, Math.Min(Math.Max(projectile.Radius, 8.0), 25.0));
            var steps = Math.Clamp((int)Math.Ceiling(travel / maxStep), 1, 2000);
            var stepDelta = deltaSeconds / steps;
            var resolved = false;
            for (var step = 0; step < steps && !resolved; step++)
            {
                projectile.Vz -= 981.0 * projectile.GravityScale * stepDelta;
                projectile.X += projectile.Vx * stepDelta;
                projectile.Y += projectile.Vy * stepDelta;
                projectile.Z += projectile.Vz * stepDelta;
                projectile.Lifetime -= stepDelta;
                SceneGraphEntity? hit = null;
                (double X, double Y, double Z) hitPoint = default;
                foreach (var collider in context.Colliders())
                {
                    if (collider.Entity.Id == component.Entity.Id) continue;
                    if (!context.ColliderContains(collider, projectile.X, projectile.Y, projectile.Z)) continue;
                    hit = collider.Entity;
                    hitPoint = (projectile.X, projectile.Y, projectile.Z);
                    break;
                }
                if (hit is not null)
                {
                    resolved = true;
                    projectiles.RemoveAt(index);
                    component.SetInteger("ActiveProjectiles", projectiles.Count);
                    if (projectile.BlastRadius > 0)
                    {
                        foreach (var candidate in context.Entities.ToArray())
                        {
                            if (candidate.Id == component.Entity.Id) continue;
                            var (cx, cy, cz) = context.WorldPosition(candidate);
                            var distance = RuntimeContext.Distance(cx, cy, cz, hitPoint.X, hitPoint.Y, hitPoint.Z);
                            if (distance <= projectile.BlastRadius)
                                context.ApplyDamageToEntity(candidate, projectile.Damage * Math.Max(0, 1 - distance / Math.Max(projectile.BlastRadius, 1e-6)), component.Entity.Id, "Projectile");
                        }
                    }
                    else context.ApplyDamageToEntity(hit, projectile.Damage, component.Entity.Id, "Projectile");
                    context.Emit(component, "OnHit", ("targetEntityId", hit.Id), ("damage", projectile.Damage), ("point", JsonHelpers.Vec(hitPoint.X, hitPoint.Y, hitPoint.Z)));
                    break;
                }
                if (projectile.Lifetime <= 0)
                {
                    resolved = true;
                    projectiles.RemoveAt(index);
                    component.SetInteger("ActiveProjectiles", projectiles.Count);
                    context.Emit(component, "OnProjectileExpired", ("projectileId", projectile.Id));
                    context.Emit(component, "OnMiss", ("point", JsonHelpers.Vec(projectile.X, projectile.Y, projectile.Z)));
                    break;
                }
            }
        }
        base.Advance(context, component, deltaSeconds);
    }
}

internal sealed class PelletWeaponBehaviour : WeaponBehaviourBase
{
    private sealed record PelletHit(SceneGraphEntity Entity, double Damage, int Count, (double X, double Y, double Z) Point);

    private static double PelletDamage(RuntimeComponent component, double distance)
    {
        double damage = component.Number("PelletDamage");
        if (component.Value("DamageFalloff") is { ValueKind: JsonValueKind.Array } falloff)
        {
            foreach (var entry in falloff.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var start = entry.TryGetProperty("startDistance", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
                var end = entry.TryGetProperty("endDistance", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : start;
                var min = entry.TryGetProperty("minimumMultiplier", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 1;
                if (distance <= start) break;
                if (distance >= end) { damage *= min; break; }
                var t = (distance - start) / Math.Max(1e-6, end - start);
                damage *= 1 - t * (1 - min);
                break;
            }
        }
        return Math.Max(0, damage);
    }

    protected override void OnShot(RuntimeContext context, RuntimeComponent component,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, int shotIndex)
    {
        var pellets = Math.Clamp(component.Integer("PelletCount"), 1, 64);
        var spread = component.Number("SpreadAngle") * Math.PI / 180.0;
        var range = component.Number("MaximumRange");
        var hits = new Dictionary<string, PelletHit>(StringComparer.Ordinal);
        var baseYaw = Math.Atan2(direction.Y, direction.X);
        var basePitch = Math.Asin(Math.Clamp(direction.Z, -1, 1));
        for (var pellet = 0; pellet < pellets; pellet++)
        {
            var seed = shotIndex * 97.0 + pellet * 13.37;
            var yaw = baseYaw + Math.Sin(seed) * spread;
            var pitch = basePitch + Math.Cos(seed * 1.71) * spread;
            var ray = (X: Math.Cos(pitch) * Math.Cos(yaw), Y: Math.Cos(pitch) * Math.Sin(yaw), Z: Math.Sin(pitch));
            var hit = context.Raycast(component.Entity, origin, ray, range);
            if (hit is null) continue;
            var damage = PelletDamage(component, hit.Value.Distance);
            if (hits.TryGetValue(hit.Value.Entity.Id, out var entry))
                hits[hit.Value.Entity.Id] = new PelletHit(entry.Entity, entry.Damage + damage, entry.Count + 1, entry.Point);
            else
                hits[hit.Value.Entity.Id] = new PelletHit(hit.Value.Entity, damage, 1, hit.Value.Point);
        }
        if (hits.Count == 0)
        {
            context.Emit(component, "OnMiss");
            return;
        }
        foreach (var (_, entry) in hits)
        {
            context.ApplyDamageToEntity(entry.Entity, entry.Damage, component.Entity.Id, "Pellet");
            context.Emit(component, "OnHit", ("targetEntityId", entry.Entity.Id), ("damage", entry.Damage), ("pelletsHit", entry.Count),
                ("point", JsonHelpers.Vec(entry.Point.X, entry.Point.Y, entry.Point.Z)));
        }
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        if (method == "ResolvePelletDamage")
            return JsonHelpers.Num(PelletDamage(component, JsonHelpers.NumberFrom(arguments, "distance")));
        return base.Invoke(context, component, method, arguments);
    }
}

internal sealed class MeleeWeaponBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetInteger("ComboStep", 0);
        component.SetInteger("SwingIndex", 0);
        component.SetFlag("IsSwinging", false);
        component.State["cooldown"] = 0.0;
        component.State["comboTimer"] = 0.0;
        component.State["triggered"] = false;
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 0)
            component.State["cooldown"] = Math.Max(0, cooldown - deltaSeconds);
        if (component.State.GetValueOrDefault("comboTimer") is double comboTimer && comboTimer > 0)
        {
            comboTimer -= deltaSeconds;
            if (comboTimer <= 0)
            {
                component.State["comboTimer"] = 0.0;
                if (component.Integer("ComboStep") != 0)
                {
                    component.SetInteger("ComboStep", 0);
                    context.Emit(component, "OnComboChanged", ("comboStep", 0), ("multiplier", 1.0));
                }
            }
            else component.State["comboTimer"] = comboTimer;
        }
    }

    private static double ComboMultiplier(RuntimeComponent component, int step)
    {
        if (component.Value("ComboDamageMultipliers") is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0)
        {
            var index = Math.Min(step, array.GetArrayLength() - 1);
            var item = array.EnumerateArray().ElementAt(index);
            if (item.ValueKind == JsonValueKind.Number) return item.GetDouble();
        }
        return 1;
    }

    private static void ResolveSwing(RuntimeContext context, RuntimeComponent component)
    {
        var origin = context.WorldPosition(component.Entity);
        var forward = context.Forward(component.Entity);
        var fh = Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y);
        var fYaw = Math.Atan2(forward.Y, forward.X);
        var reach = component.Number("Reach");
        var arc = component.Number("ArcAngle") * Math.PI / 180.0;
        var step = component.Integer("ComboStep");
        var multiplier = ComboMultiplier(component, step);
        var damage = component.Number("Damage") * multiplier;
        var hitAny = false;
        foreach (var collider in context.Colliders())
        {
            if (collider.Entity.Id == component.Entity.Id) continue;
            var (tx, ty, tz) = context.WorldPosition(collider.Entity);
            var dx = tx - origin.X; var dy = ty - origin.Y; var dz = tz - origin.Z;
            var horizontal = Math.Sqrt(dx * dx + dy * dy);
            var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (distance > reach + collider.Number("Radius")) continue;
            if (fh > 1e-9 && arc < Math.PI * 2)
            {
                var targetYaw = Math.Atan2(dy, dx);
                var delta = Math.Abs(NormalizeAngle(targetYaw - fYaw));
                if (delta > arc / 2 && horizontal > 1) continue;
            }
            context.ApplyDamageToEntity(collider.Entity, damage, component.Entity.Id, "Melee");
            context.Emit(component, "OnHit", ("targetEntityId", collider.Entity.Id), ("damage", damage), ("point", JsonHelpers.Vec(tx, ty, tz)));
            hitAny = true;
        }
        if (!hitAny) context.Emit(component, "OnMiss");
    }

    private static double NormalizeAngle(double angle)
    {
        while (angle > Math.PI) angle -= Math.PI * 2;
        while (angle < -Math.PI) angle += Math.PI * 2;
        return angle;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanSwing":
                return JsonHelpers.Bool(component.Flag("Enabled") && !(component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 1e-9));
            case "Swing":
            {
                if (!component.Flag("Enabled") || (component.State.GetValueOrDefault("cooldown") is double swingCooldown && swingCooldown > 1e-9)) return JsonHelpers.Bool(false);
                var triggers = component.State.GetValueOrDefault("triggered") is true;
                if (triggers) return JsonHelpers.Bool(false);
                component.State["triggered"] = true;
                component.SetFlag("IsSwinging", true);
                var swingIndex = component.Integer("SwingIndex") + 1;
                component.SetInteger("SwingIndex", swingIndex);
                var step = component.Integer("ComboStep");
                var multiplier = ComboMultiplier(component, step);
                context.Emit(component, "OnSwing", ("swingIndex", swingIndex), ("comboStep", step));
                ResolveSwing(context, component);
                component.SetFlag("IsSwinging", false);
                var next = step + 1;
                if (component.Value("ComboDamageMultipliers") is { ValueKind: JsonValueKind.Array } array && next >= array.GetArrayLength()) next = 0;
                component.SetInteger("ComboStep", next);
                context.Emit(component, "OnComboChanged", ("comboStep", next), ("multiplier", ComboMultiplier(component, next)));
                component.State["comboTimer"] = component.Number("ComboGracePeriod");
                component.State["cooldown"] = 1.0 / Math.Max(0.1, component.Number("SwingRate"));
                _ = multiplier;
                return JsonHelpers.Bool(true);
            }
            case "Release":
                if (component.State.GetValueOrDefault("triggered") is not true) return JsonHelpers.Bool(false);
                component.State["triggered"] = false;
                return JsonHelpers.Bool(true);
            case "ResetCombo":
                component.SetInteger("ComboStep", 0);
                component.State["comboTimer"] = 0.0;
                context.Emit(component, "OnComboChanged", ("comboStep", 0), ("multiplier", 1.0));
                return JsonHelpers.Bool(true);
            case "ResolveHit":
            {
                var target = context.FindEntity(JsonHelpers.StrFrom(arguments, "targetEntityId"));
                if (target is null) return JsonHelpers.Num(0);
                var distance = JsonHelpers.NumberFrom(arguments, "distance");
                var angle = Math.Abs(NormalizeAngle(JsonHelpers.NumberFrom(arguments, "angleDegrees") * Math.PI / 180.0));
                if (distance > component.Number("Reach") || angle > component.Number("ArcAngle") * Math.PI / 360.0) return JsonHelpers.Num(0);
                var damage = component.Number("Damage") * ComboMultiplier(component, component.Integer("ComboStep"));
                context.ApplyDamageToEntity(target, damage, component.Entity.Id, "Melee");
                return JsonHelpers.Num(damage);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class HealthBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var max = Math.Max(1, component.Number("MaxHealth"));
        var start = Math.Clamp(component.Number("StartingHealth"), 0, max);
        component.SetNumber("CurrentHealth", start);
        component.SetNumber("TimeSinceDamage", 0);
        component.SetFlag("IsAlive", start > 0);
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Damage":
            {
                if (component.Flag("Invulnerable") || !component.Flag("IsAlive")) return JsonHelpers.Num(0);
                var amount = Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount"));
                if (amount <= 0) return JsonHelpers.Num(0);
                var current = component.Number("CurrentHealth");
                var applied = Math.Min(current, amount);
                component.SetNumber("CurrentHealth", current - applied);
                component.SetNumber("TimeSinceDamage", 0);
                var source = JsonHelpers.StrFrom(arguments, "sourceEntityId");
                context.Emit(component, "OnHealthChanged", ("current", component.Number("CurrentHealth")), ("maximum", component.Number("MaxHealth")), ("delta", -applied));
                context.Emit(component, "OnDamaged", ("amount", applied), ("sourceEntityId", source));
                if (component.Number("CurrentHealth") <= 0 && component.Flag("IsAlive"))
                {
                    component.SetFlag("IsAlive", false);
                    context.Emit(component, "OnDied", ("sourceEntityId", source));
                }
                return JsonHelpers.Num(applied);
            }
            case "Heal":
            {
                var amount = Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount"));
                if (amount <= 0) return JsonHelpers.Num(0);
                var wasAlive = component.Flag("IsAlive");
                var current = component.Number("CurrentHealth");
                var max = component.Number("MaxHealth");
                var healed = Math.Min(amount, Math.Max(0, max - current));
                if (healed <= 0) return JsonHelpers.Num(0);
                component.SetNumber("CurrentHealth", current + healed);
                component.SetFlag("IsAlive", true);
                context.Emit(component, "OnHealthChanged", ("current", component.Number("CurrentHealth")), ("maximum", max), ("delta", healed));
                context.Emit(component, "OnHealed", ("amount", healed));
                if (!wasAlive) context.Emit(component, "OnRevived");
                return JsonHelpers.Num(healed);
            }
            case "SetHealth":
            {
                var value = Math.Clamp(JsonHelpers.NumberFrom(arguments, "health"), 0, component.Number("MaxHealth"));
                var previous = component.Number("CurrentHealth");
                component.SetNumber("CurrentHealth", value);
                component.SetFlag("IsAlive", value > 0);
                context.Emit(component, "OnHealthChanged", ("current", value), ("maximum", component.Number("MaxHealth")), ("delta", value - previous));
                return JsonHelpers.Num(value);
            }
            case "SetMaxHealth":
            {
                var max = Math.Max(1, JsonHelpers.NumberFrom(arguments, "maxHealth", 1));
                component.SetNumber("MaxHealth", max);
                var current = Math.Min(component.Number("CurrentHealth"), max);
                component.SetNumber("CurrentHealth", current);
                context.Emit(component, "OnHealthChanged", ("current", current), ("maximum", max), ("delta", 0));
                return JsonHelpers.Num(max);
            }
            case "Restore":
            {
                var wasAlive = component.Flag("IsAlive");
                component.SetNumber("CurrentHealth", component.Number("MaxHealth"));
                component.SetFlag("IsAlive", true);
                component.SetNumber("TimeSinceDamage", 0);
                context.Emit(component, "OnHealthChanged", ("current", component.Number("CurrentHealth")), ("maximum", component.Number("MaxHealth")), ("delta", 0));
                if (!wasAlive) context.Emit(component, "OnRevived");
                return JsonHelpers.Num(component.Number("CurrentHealth"));
            }
            case "Kill":
                if (!component.Flag("IsAlive")) return JsonHelpers.Num(0);
                return Invoke(context, component, "Damage", new Dictionary<string, JsonElement> { ["amount"] = JsonHelpers.Num(component.Number("CurrentHealth")), ["sourceEntityId"] = JsonHelpers.Str("") });
            case "IsAliveNow":
                return JsonHelpers.Bool(component.Flag("IsAlive"));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var since = component.Number("TimeSinceDamage") + deltaSeconds;
        component.SetNumber("TimeSinceDamage", since);
        var regen = component.Number("RegenerationPerSecond");
        if (regen <= 0 || since < component.Number("RegenerationDelay") || !component.Flag("IsAlive")) return;
        var current = component.Number("CurrentHealth");
        var max = component.Number("MaxHealth");
        if (current >= max) return;
        component.SetNumber("CurrentHealth", Math.Min(max, current + regen * deltaSeconds));
    }
}

internal sealed class ShieldBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var max = Math.Max(0, component.Number("MaxShield"));
        var start = Math.Clamp(component.Number("StartingShield"), 0, max);
        component.SetNumber("CurrentShield", start);
        component.SetFlag("Depleted", start <= 0);
        component.SetNumber("TimeSinceAbsorb", 0);
    }

    private static void Changed(RuntimeContext context, RuntimeComponent component, double previous)
    {
        var current = component.Number("CurrentShield");
        context.Emit(component, "OnShieldChanged", ("current", current), ("maximum", component.Number("MaxShield")));
        if (current <= 0 && previous > 0)
        {
            component.SetFlag("Depleted", true);
            context.Emit(component, "OnShieldBroken");
        }
        if (current > 0 && component.Flag("Depleted"))
        {
            component.SetFlag("Depleted", false);
            context.Emit(component, "OnShieldRestored");
        }
        if (current > 0) component.SetFlag("Depleted", false);
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Absorb":
            {
                var amount = Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount"));
                var current = component.Number("CurrentShield");
                var absorbed = Math.Min(current, amount);
                if (absorbed > 0)
                {
                    component.SetNumber("CurrentShield", current - absorbed);
                    component.SetNumber("TimeSinceAbsorb", 0);
                    Changed(context, component, current);
                }
                return JsonHelpers.Num(amount - absorbed);
            }
            case "Recharge":
            {
                var previous = component.Number("CurrentShield");
                var room = Math.Max(0, component.Number("MaxShield") - previous);
                var added = Math.Min(room, Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount")));
                if (added > 0) { component.SetNumber("CurrentShield", previous + added); Changed(context, component, previous); }
                return JsonHelpers.Num(added);
            }
            case "SetShield":
            {
                var previous = component.Number("CurrentShield");
                var value = Math.Clamp(JsonHelpers.NumberFrom(arguments, "shield"), 0, component.Number("MaxShield"));
                component.SetNumber("CurrentShield", value);
                Changed(context, component, previous);
                return JsonHelpers.Num(value);
            }
            case "BreakShield":
            {
                var previous = component.Number("CurrentShield");
                if (previous > 0) { component.SetNumber("CurrentShield", 0); Changed(context, component, previous); }
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var since = component.Number("TimeSinceAbsorb") + deltaSeconds;
        component.SetNumber("TimeSinceAbsorb", since);
        var recharge = component.Number("RechargePerSecond");
        if (recharge <= 0 || since < component.Number("RechargeDelay")) return;
        var current = component.Number("CurrentShield");
        var max = component.Number("MaxShield");
        if (current >= max) return;
        component.SetNumber("CurrentShield", Math.Min(max, current + recharge * deltaSeconds));
    }
}

internal sealed class DamageReceiverBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanReceiveDamage":
                return JsonHelpers.Bool(!component.Flag("Invulnerable")
                    && !JsonHelpers.StringArray(component.Value("BlockedTags")).Contains(JsonHelpers.StrFrom(arguments, "damageType"), StringComparer.OrdinalIgnoreCase));
            case "CalculateMitigatedDamage":
            {
                var amount = Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount"));
                var type = JsonHelpers.StrFrom(arguments, "damageType");
                var mitigated = Math.Max(0, amount - component.Number("Armour"));
                if (component.Value("DamageTypeModifiers") is { ValueKind: JsonValueKind.Array } modifiers)
                {
                    foreach (var entry in modifiers.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object) continue;
                        var name = entry.TryGetProperty("damageType", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
                        if (string.Equals(name, type, StringComparison.OrdinalIgnoreCase)
                            && entry.TryGetProperty("multiplier", out var m) && m.ValueKind == JsonValueKind.Number)
                        { mitigated *= m.GetDouble(); break; }
                    }
                }
                return JsonHelpers.Num(Math.Max(0, mitigated));
            }
            case "ReceiveDamage":
            {
                var amount = Math.Max(0, JsonHelpers.NumberFrom(arguments, "amount"));
                var type = JsonHelpers.StrFrom(arguments, "damageType");
                var source = JsonHelpers.StrFrom(arguments, "sourceEntityId");
                if (component.Flag("Invulnerable")
                    || JsonHelpers.StringArray(component.Value("BlockedTags")).Contains(type, StringComparer.OrdinalIgnoreCase))
                {
                    context.Emit(component, "OnDamageBlocked", ("amount", amount), ("reason", component.Flag("Invulnerable") ? "Invulnerable" : "Blocked damage type"));
                    return JsonHelpers.Num(0);
                }
                var computed = Invoke(context, component, "CalculateMitigatedDamage", new Dictionary<string, JsonElement>
                {
                    ["amount"] = JsonHelpers.Num(amount),
                    ["damageType"] = JsonHelpers.Str(type)
                });
                var mitigated = computed is { ValueKind: JsonValueKind.Number } ? computed.Value.GetDouble() : 0;
                if (mitigated <= 0)
                {
                    context.Emit(component, "OnDamageBlocked", ("amount", amount), ("reason", "Mitigated to zero"));
                    return JsonHelpers.Num(0);
                }
                var remaining = mitigated;
                var shield = FindNamed(context, component, component.Text("ShieldComponent"), "9to1.combat.shield");
                if (shield is not null)
                {
                    var remainder = shield.Behaviour.Invoke(context, shield, "Absorb", new Dictionary<string, JsonElement> { ["amount"] = JsonHelpers.Num(remaining) });
                    var carried = remainder is { ValueKind: JsonValueKind.Number } ? remainder.Value.GetDouble() : remaining;
                    var absorbed = remaining - carried;
                    if (absorbed > 0) context.Emit(component, "OnShieldAbsorbed", ("absorbed", absorbed), ("remaining", carried));
                    remaining = carried;
                }
                var healthApplied = 0.0;
                if (remaining > 0)
                {
                    var health = FindNamed(context, component, component.Text("HealthComponent"), "9to1.combat.health");
                    if (health is not null)
                    {
                        var applied = health.Behaviour.Invoke(context, health, "Damage", new Dictionary<string, JsonElement>
                        {
                            ["amount"] = JsonHelpers.Num(remaining),
                            ["sourceEntityId"] = JsonHelpers.Str(source)
                        });
                        healthApplied = applied is { ValueKind: JsonValueKind.Number } ? applied.Value.GetDouble() : 0;
                        if (healthApplied > 0) context.Emit(component, "OnHealthDamaged", ("amount", healthApplied));
                    }
                }
                var total = mitigated - remaining + healthApplied;
                if (total > 0)
                {
                    if (component.Integer("HitCount") < int.MaxValue) component.SetInteger("HitCount", component.Integer("HitCount") + 1);
                    component.SetInteger("TotalReceived", (int)Math.Min(int.MaxValue, component.Integer("TotalReceived") + total));
                    context.Emit(component, "OnDamageReceived", ("amount", total), ("damageType", type), ("sourceEntityId", source));
                }
                return JsonHelpers.Num(total);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    private static RuntimeComponent? FindNamed(RuntimeContext context, RuntimeComponent component, string name, string definitionId)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var named = context.FindComponentByName(component.Entity, name);
            if (named is not null) return named;
        }
        return context.FindComponentByDefinition(component.Entity, definitionId);
    }
}

internal sealed class PhysicsBodyBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Sleeping", false);
        component.SetVector("Velocity", 0, 0, 0);
        component.SetVector("AngularVelocity", 0, 0, 0);
        component.State["force"] = (0.0, 0.0, 0.0);
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "ApplyForce":
            {
                var (fx, fy, fz) = JsonHelpers.VecFrom(arguments, "force");
                var force = component.State.GetValueOrDefault("force") is (double x, double y, double z) ? (X: x, Y: y, Z: z) : default;
                component.State["force"] = (force.X + fx, force.Y + fy, force.Z + fz);
                return JsonHelpers.Bool(true);
            }
            case "ApplyImpulse":
            {
                var (ix, iy, iz) = JsonHelpers.VecFrom(arguments, "impulse");
                var mass = Math.Max(0.001, component.Number("Mass"));
                var velocity = component.Vector("Velocity");
                component.SetVector("Velocity", velocity.X + ix / mass, velocity.Y + iy / mass, velocity.Z + iz / mass);
                component.SetFlag("Sleeping", false);
                return JsonHelpers.Bool(true);
            }
            case "SetVelocity":
            {
                var (vx, vy, vz) = JsonHelpers.VecFrom(arguments, "velocity");
                component.SetVector("Velocity", vx, vy, vz);
                component.SetFlag("Sleeping", false);
                return JsonHelpers.Bool(true);
            }
            case "SetKinematic":
                component.SetFlag("Kinematic", JsonHelpers.BoolFrom(arguments, "kinematic"));
                return JsonHelpers.Bool(true);
            case "Rest":
            {
                var wasSleeping = component.Flag("Sleeping");
                component.SetVector("Velocity", 0, 0, 0);
                component.SetVector("AngularVelocity", 0, 0, 0);
                component.State["force"] = (0.0, 0.0, 0.0);
                component.SetFlag("Sleeping", true);
                if (!wasSleeping) context.Emit(component, "OnSleep");
                return JsonHelpers.Bool(true);
            }
            case "Wake":
            {
                var wasSleeping = component.Flag("Sleeping");
                component.SetFlag("Sleeping", false);
                if (wasSleeping) context.Emit(component, "OnWake");
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Flag("Kinematic")) return;
        var velocity = component.Vector("Velocity");
        var sleeping = component.Flag("Sleeping");
        if (sleeping && Math.Abs(velocity.X) + Math.Abs(velocity.Y) + Math.Abs(velocity.Z) < 1e-9) return;
        if (component.Flag("UseGravity"))
            velocity.Z -= 981.0 * component.Number("GravityScale") * deltaSeconds;
        if (component.State.GetValueOrDefault("force") is (double fx, double fy, double fz))
        {
            var mass = Math.Max(0.001, component.Number("Mass"));
            velocity = (velocity.X + fx / mass * deltaSeconds, velocity.Y + fy / mass * deltaSeconds, velocity.Z + fz / mass * deltaSeconds);
            component.State["force"] = (0.0, 0.0, 0.0);
        }
        var drag = 1.0 / (1.0 + Math.Max(0, component.Number("Drag")) * deltaSeconds);
        velocity = (velocity.X * drag, velocity.Y * drag, velocity.Z * drag);
        if (Math.Abs(velocity.X) + Math.Abs(velocity.Y) + Math.Abs(velocity.Z) < 1e-6
            && component.State.GetValueOrDefault("grounded") is true)
        {
            component.SetVector("Velocity", 0, 0, 0);
            if (!component.Flag("Sleeping"))
            {
                component.SetFlag("Sleeping", true);
                context.Emit(component, "OnSleep");
            }
            return;
        }
        var (x, y, z) = context.WorldPosition(component.Entity);
        var nx = x + velocity.X * deltaSeconds;
        var ny = y + velocity.Y * deltaSeconds;
        var nz = z + velocity.Z * deltaSeconds;
        // Simple environment ground at Z=0 keeps canonical physics bodies from falling forever.
        var grounded = false;
        if (nz <= 0)
        {
            nz = 0;
            if (velocity.Z < 0) velocity = (velocity.X, velocity.Y, 0);
            grounded = true;
        }
        foreach (var collider in context.Colliders())
        {
            if (collider.Entity.Id == component.Entity.Id) continue;
            if (!context.ColliderContains(collider, nx, ny, nz)) continue;
            var speed = Math.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
            if (speed > 1)
            {
                context.Emit(component, "OnCollision", ("otherEntityId", collider.Entity.Id), ("impactSpeed", speed));
            }
            velocity = (0, 0, 0);
            nz = z;
            grounded = true;
            break;
        }
        component.State["grounded"] = grounded;
        component.SetVector("Velocity", velocity.X, velocity.Y, velocity.Z);
        component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(nx, ny, nz), component.Entity.Transform.Rotation, component.Entity.Transform.Scale);
        var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
        if (transform is not null) transform.SetVector("Position", nx, ny, nz);
    }
}

internal sealed class ColliderBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component) =>
        component.State["inside"] = new HashSet<string>(StringComparer.Ordinal);

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetTrigger":
                component.SetFlag("Trigger", JsonHelpers.BoolFrom(arguments, "trigger"));
                return JsonHelpers.Bool(true);
            case "SetEnabled":
                component.SetFlag("Enabled", JsonHelpers.BoolFrom(arguments, "enabled"));
                return JsonHelpers.Bool(true);
            case "OverlapsPoint":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "point");
                return JsonHelpers.Bool(context.ColliderContains(component, x, y, z));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        _ = deltaSeconds;
        if (!component.Flag("Enabled")) return;
        if (component.State.GetValueOrDefault("inside") is not HashSet<string> inside) component.State["inside"] = inside = new HashSet<string>(StringComparer.Ordinal);
        var (cx, cy, cz) = context.WorldPosition(component.Entity);
        var othersInside = new HashSet<string>(StringComparer.Ordinal);
        foreach (var other in context.Entities)
        {
            if (other.Id == component.Entity.Id) continue;
            var (ox, oy, oz) = context.WorldPosition(other);
            if (!context.ColliderContains(component, ox, oy, oz) && !(context.FindComponentByDefinition(other, "9to1.physics.collider") is { } otherCollider && context.ColliderContains(otherCollider, cx, cy, cz))) continue;
            othersInside.Add(other.Id);
            if (inside.Add(other.Id))
            {
                context.Emit(component, "OnEnter", ("entityId", other.Id));
                if (component.Flag("Trigger")) context.Emit(component, "OnTrigger", ("entityId", other.Id));
            }
        }
        foreach (var gone in inside.Where(id => !othersInside.Contains(id)).ToArray())
        {
            inside.Remove(gone);
            context.Emit(component, "OnExit", ("entityId", gone));
        }
    }
}

internal sealed class AiControllerBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var state = component.Text("State");
        var states = JsonHelpers.StringArray(component.Value("StatesEnabled"));
        if (states.Length > 0 && !states.Contains(state, StringComparer.OrdinalIgnoreCase))
            component.SetText("State", states[0]);
        _ = context;
    }

    private bool TrySetState(RuntimeContext context, RuntimeComponent component, string state)
    {
        var allowed = JsonHelpers.StringArray(component.Value("StatesEnabled"));
        var normalised = Enum.GetNames<AiStates>().FirstOrDefault(item => string.Equals(item, state, StringComparison.OrdinalIgnoreCase));
        if (normalised is null) return false;
        if (allowed.Length > 0 && !allowed.Contains(normalised, StringComparer.OrdinalIgnoreCase)) return false;
        var previous = component.Text("State");
        if (string.Equals(previous, normalised, StringComparison.Ordinal)) return true;
        component.SetText("State", normalised);
        context.Emit(component, "OnStateChanged", ("previous", previous), ("current", normalised));
        return true;
    }

    private enum AiStates { Idle, Patrol, Chase, Attack, Flee, Dead }

    private static double Distance(RuntimeContext context, SceneGraphEntity a, SceneGraphEntity b)
    {
        var pa = context.WorldPosition(a);
        var pb = context.WorldPosition(b);
        return RuntimeContext.Distance(pa.X, pa.Y, pa.Z, pb.X, pb.Y, pb.Z);
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetTarget":
            {
                var targetId = JsonHelpers.StrFrom(arguments, "entityId");
                var target = context.FindEntity(targetId);
                if (target is null) return JsonHelpers.Bool(false);
                component.SetText("TargetEntityId", targetId);
                context.Emit(component, "OnTargetChanged", ("targetEntityId", targetId));
                if (Distance(context, component.Entity, target) <= component.Number("SightRange"))
                    TrySetState(context, component, "Chase");
                return JsonHelpers.Bool(true);
            }
            case "ClearTarget":
            {
                if (component.Text("TargetEntityId").Length == 0) return JsonHelpers.Bool(false);
                component.SetText("TargetEntityId", "");
                context.Emit(component, "OnTargetChanged", ("targetEntityId", ""));
                TrySetState(context, component, "Idle");
                return JsonHelpers.Bool(true);
            }
            case "SetState":
                return JsonHelpers.Bool(TrySetState(context, component, JsonHelpers.StrFrom(arguments, "state")));
            case "MoveTowardsTarget":
            {
                var target = context.FindEntity(component.Text("TargetEntityId"));
                if (target is null) return JsonHelpers.Bool(false);
                var delta = Math.Max(0, JsonHelpers.NumberFrom(arguments, "deltaSeconds"));
                var from = context.WorldPosition(component.Entity);
                var to = context.WorldPosition(target);
                var dx = to.X - from.X; var dy = to.Y - from.Y; var dz = to.Z - from.Z;
                var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (distance < 1e-6) return JsonHelpers.Bool(false);
                var step = Math.Min(distance, component.Number("MoveSpeed") * delta);
                var nx = from.X + dx / distance * step;
                var ny = from.Y + dy / distance * step;
                var nz = from.Z + dz / distance * step;
                component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(nx, ny, nz), component.Entity.Transform.Rotation, component.Entity.Transform.Scale);
                var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
                if (transform is not null) transform.SetVector("Position", nx, ny, nz);
                return JsonHelpers.Bool(true);
            }
            case "CanSeeTarget":
            {
                var target = context.FindEntity(component.Text("TargetEntityId"));
                return JsonHelpers.Bool(target is not null && Distance(context, component.Entity, target) <= component.Number("SightRange"));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Text("State") is not ("Chase" or "Attack")) return;
        var target = context.FindEntity(component.Text("TargetEntityId"));
        if (target is null)
        {
            context.Emit(component, "OnTargetLost");
            component.SetText("TargetEntityId", "");
            component.SetText("State", "Idle");
            context.Emit(component, "OnStateChanged", ("previous", "Chase"), ("current", "Idle"));
            return;
        }
        var distance = Distance(context, component.Entity, target);
        if (distance > component.Number("SightRange") * 1.25)
        {
            context.Emit(component, "OnTargetLost");
            TrySetState(context, component, "Idle");
            return;
        }
        if (distance <= component.Number("AttackRange"))
        {
            TrySetState(context, component, "Attack");
            return;
        }
        TrySetState(context, component, "Chase");
        Invoke(context, component, "MoveTowardsTarget", new Dictionary<string, JsonElement> { ["deltaSeconds"] = JsonHelpers.Num(deltaSeconds) });
    }
}

internal sealed class PerceptionBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.State["detected"] = new HashSet<string>(StringComparer.Ordinal);
        component.Set("DetectedEntityIds", JsonHelpers.Arr(Array.Empty<string>()));
    }

    private static double Distance(RuntimeContext context, SceneGraphEntity a, SceneGraphEntity b)
    {
        var pa = context.WorldPosition(a);
        var pb = context.WorldPosition(b);
        return RuntimeContext.Distance(pa.X, pa.Y, pa.Z, pb.X, pb.Y, pb.Z);
    }

    private static bool CanSee(RuntimeContext context, RuntimeComponent component, SceneGraphEntity target)
    {
        if (target.Id == component.Entity.Id) return false;
        var distance = Distance(context, component.Entity, target);
        if (distance > component.Number("SightRange")) return false;
        var required = JsonHelpers.StringArray(component.Value("DetectableTags"));
        if (required.Length > 0)
        {
            var tags = context.ComponentsOf(target).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
            if (!required.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase))) return false;
        }
        var fov = component.Number("FieldOfView");
        if (fov < 360 && distance > 1e-6)
        {
            var forward = context.Forward(component.Entity);
            var pa = context.WorldPosition(component.Entity);
            var pb = context.WorldPosition(target);
            var dx = pb.X - pa.X; var dy = pb.Y - pa.Y; var dz = pb.Z - pa.Z;
            var fl = Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y + forward.Z * forward.Z);
            var dl = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (fl > 1e-9 && dl > 1e-9)
            {
                var dot = Math.Clamp((forward.X * dx + forward.Y * dy + forward.Z * dz) / (fl * dl), -1, 1);
                if (Math.Acos(dot) * 180.0 / Math.PI > fov / 2) return false;
            }
        }
        return true;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanSee":
            {
                var target = context.FindEntity(JsonHelpers.StrFrom(arguments, "entityId"));
                return JsonHelpers.Bool(target is not null && CanSee(context, component, target));
            }
            case "Hear":
            {
                var (px, py, pz) = JsonHelpers.VecFrom(arguments, "position");
                var loudness = Math.Max(0, JsonHelpers.NumberFrom(arguments, "loudness", 1));
                var own = context.WorldPosition(component.Entity);
                var distance = RuntimeContext.Distance(px, py, pz, own.X, own.Y, own.Z);
                if (distance > component.Number("HearingRange") * Math.Max(loudness, 0.01)) return JsonHelpers.Bool(false);
                context.Emit(component, "OnHeard", ("position", JsonHelpers.Vec(px, py, pz)), ("loudness", loudness));
                return JsonHelpers.Bool(true);
            }
            case "ForgetAll":
            {
                if (component.State.GetValueOrDefault("detected") is HashSet<string> detected && detected.Count > 0)
                {
                    foreach (var id in detected.ToArray()) context.Emit(component, "OnLost", ("entityId", id));
                    detected.Clear();
                }
                component.Set("DetectedEntityIds", JsonHelpers.Arr(Array.Empty<string>()));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        _ = deltaSeconds;
        if (component.State.GetValueOrDefault("detected") is not HashSet<string> detected) component.State["detected"] = detected = new HashSet<string>(StringComparer.Ordinal);
        var current = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in context.Entities)
            if (CanSee(context, component, entity)) current.Add(entity.Id);
        foreach (var added in current.Where(id => !detected.Contains(id))) context.Emit(component, "OnDetected", ("entityId", added));
        foreach (var lost in detected.Where(id => !current.Contains(id)).ToArray()) context.Emit(component, "OnLost", ("entityId", lost));
        component.State["detected"] = current;
        component.Set("DetectedEntityIds", JsonHelpers.Arr(current.OrderBy(id => id, StringComparer.Ordinal)));
    }
}

internal sealed class NavAgentBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("HasPath", false);
        component.SetNumber("PathLength", 0);
    }

    private static double PathLength(RuntimeContext context, RuntimeComponent component)
    {
        var (x, y, z) = context.WorldPosition(component.Entity);
        var (tx, ty, tz) = component.Vector("Destination");
        return RuntimeContext.Distance(x, y, z, tx, ty, tz);
    }

    private void Move(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var from = context.WorldPosition(component.Entity);
        var (tx, ty, tz) = component.Vector("Destination");
        var dx = tx - from.X; var dy = ty - from.Y; var dz = tz - from.Z;
        var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        var stopping = component.Number("StoppingDistance");
        if (distance <= stopping)
        {
            component.SetNumber("PathLength", 0);
            component.SetFlag("HasPath", false);
            context.Emit(component, "OnPathCompleted");
            return;
        }
        var step = Math.Min(distance, component.Number("MaxSpeed") * deltaSeconds);
        var nx = from.X + dx / distance * step;
        var ny = from.Y + dy / distance * step;
        var nz = from.Z + dz / distance * step;
        component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(nx, ny, nz), component.Entity.Transform.Rotation, component.Entity.Transform.Scale);
        var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
        if (transform is not null) transform.SetVector("Position", nx, ny, nz);
        component.SetNumber("PathLength", RuntimeContext.Distance(nx, ny, nz, tx, ty, tz));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetDestination":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "destination");
                if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return JsonHelpers.Bool(false);
                component.SetVector("Destination", x, y, z);
                component.SetFlag("HasPath", true);
                component.SetNumber("PathLength", PathLength(context, component));
                context.Emit(component, "OnPathStarted", ("destination", JsonHelpers.Vec(x, y, z)));
                return JsonHelpers.Bool(true);
            }
            case "Stop":
                component.SetFlag("HasPath", false);
                component.SetNumber("PathLength", 0);
                return JsonHelpers.Bool(true);
            case "Recalculate":
                if (!component.Flag("HasPath")) return JsonHelpers.Bool(false);
                component.SetNumber("PathLength", PathLength(context, component));
                return JsonHelpers.Bool(true);
            case "MoveAlongPath":
            {
                if (!component.Flag("HasPath")) return JsonHelpers.Vec(0, 0, 0);
                Move(context, component, Math.Max(0, JsonHelpers.NumberFrom(arguments, "deltaSeconds")));
                var position = context.WorldPosition(component.Entity);
                return JsonHelpers.Vec(position.X, position.Y, position.Z);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Flag("HasPath")) Move(context, component, deltaSeconds);
    }
}
