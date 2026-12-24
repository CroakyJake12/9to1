using System.Text.Json;

namespace Haven.SceneGraph;

public sealed partial class SceneGraphRuntime
{
    private static void RegisterCoreBehaviours(Dictionary<string, ComponentBehaviour> map)
    {
        map["9to1.core.transform"] = new TransformBehaviour();
        map["9to1.core.tags"] = new TagsBehaviour();
        map["9to1.rendering.mesh"] = new MeshBehaviour();
        map["9to1.rendering.light"] = new LightBehaviour();
        map["9to1.character.movement"] = new CharacterMovementBehaviour();
        map["9to1.vehicle.body"] = new VehicleBodyBehaviour();
        map["9to1.vehicle.suspension"] = new VehicleSuspensionBehaviour();
        map["9to1.vehicle.wheels"] = new VehicleWheelsBehaviour();
        map["9to1.vehicle.drive"] = new VehicleDriveBehaviour();
        map["9to1.vehicle.window"] = new VehicleWindowBehaviour();
        map["9to1.vehicle.drift"] = new VehicleDriftBehaviour();
        map["9to1.vehicle.jump"] = new VehicleJumpBehaviour();
        map["9to1.inventory.inventory"] = new InventoryBehaviour();
        map["9to1.inventory.item"] = new ItemBehaviour();
        map["9to1.inventory.item-stack"] = new ItemStackBehaviour();
        map["9to1.inventory.item-pickup"] = new ItemPickupBehaviour();
        map["9to1.inventory.equipment"] = new EquipmentBehaviour();
    }
}

internal static class JsonHelpers
{
    public static JsonElement Bool(bool value) => JsonSerializer.SerializeToElement(value);
    public static JsonElement Int(int value) => JsonSerializer.SerializeToElement(value);
    public static JsonElement Num(double value) => JsonSerializer.SerializeToElement(value);
    public static JsonElement Str(string? value) => JsonSerializer.SerializeToElement(value ?? "");
    public static JsonElement Vec(double x, double y, double z) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["x"] = x, ["y"] = y, ["z"] = z });
    public static JsonElement Arr(IEnumerable<string> values) => JsonSerializer.SerializeToElement(values);
    public static JsonElement Arr(IEnumerable<object?> values) => JsonSerializer.SerializeToElement(values);

    public static string[] StringArray(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Array } array) return [];
        return array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? "").ToArray();
    }

    public static double NumberFrom(IReadOnlyDictionary<string, JsonElement> args, string name, double fallback = 0) =>
        args.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : fallback;

    public static int IntFrom(IReadOnlyDictionary<string, JsonElement> args, string name, int fallback = 0) =>
        args.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    public static bool BoolFrom(IReadOnlyDictionary<string, JsonElement> args, string name, bool fallback = false) =>
        args.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    public static string StrFrom(IReadOnlyDictionary<string, JsonElement> args, string name, string fallback = "") =>
        args.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    public static (double X, double Y, double Z) VecFrom(IReadOnlyDictionary<string, JsonElement> args, string name,
        (double X, double Y, double Z) fallback = default)
    {
        if (!args.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.Object) return fallback;
        return (Axis(value, "x"), Axis(value, "y"), Axis(value, "z"));
    }

    private static double Axis(JsonElement value, string name) =>
        value.TryGetProperty(name, out var axis) && axis.ValueKind == JsonValueKind.Number && axis.TryGetDouble(out var number) ? number : 0;
}

internal sealed class TransformBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component) => SyncFromEntity(component);

    private static void SyncFromEntity(RuntimeComponent component)
    {
        var transform = component.Entity.Transform;
        component.SetVector("Position", transform.Position.X, transform.Position.Y, transform.Position.Z);
        component.SetVector("Rotation", transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z);
        component.SetVector("Scale", transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
        component.State["initialized"] = true;
    }

    private static void Apply(RuntimeContext context, RuntimeComponent component, double px, double py, double pz,
        double rx, double ry, double rz, double sx, double sy, double sz)
    {
        component.Entity.Transform = new SceneGraphTransform(
            new SceneGraphVector3(px, py, pz), new SceneGraphVector3(rx, ry, rz), new SceneGraphVector3(Math.Max(sx, 1e-4), Math.Max(sy, 1e-4), Math.Max(sz, 1e-4)));
        component.SetVector("Position", px, py, pz);
        component.SetVector("Rotation", rx, ry, rz);
        component.SetVector("Scale", sx, sy, sz);
        context.Emit(component, "OnTransformChanged", ("position", JsonHelpers.Vec(px, py, pz)), ("rotation", JsonHelpers.Vec(rx, ry, rz)), ("scale", JsonHelpers.Vec(sx, sy, sz)));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var t = component.Entity.Transform;
        switch (method)
        {
            case "SetPosition":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "position");
                Apply(context, component, x, y, z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Scale.X, t.Scale.Y, t.Scale.Z);
                return JsonHelpers.Bool(true);
            }
            case "SetRotation":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "rotation");
                Apply(context, component, t.Position.X, t.Position.Y, t.Position.Z, x, y, z, t.Scale.X, t.Scale.Y, t.Scale.Z);
                return JsonHelpers.Bool(true);
            }
            case "SetScale":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "scale");
                if (x <= 0 || y <= 0 || z <= 0) throw new SceneGraphRuntimeException("scale_invalid", "Scale on every axis must be greater than zero.");
                Apply(context, component, t.Position.X, t.Position.Y, t.Position.Z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, x, y, z);
                return JsonHelpers.Bool(true);
            }
            case "Translate":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "delta");
                Apply(context, component, t.Position.X + x, t.Position.Y + y, t.Position.Z + z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Scale.X, t.Scale.Y, t.Scale.Z);
                return JsonHelpers.Bool(true);
            }
            case "Rotate":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "delta");
                Apply(context, component, t.Position.X, t.Position.Y, t.Position.Z, t.Rotation.X + x, t.Rotation.Y + y, t.Rotation.Z + z, t.Scale.X, t.Scale.Y, t.Scale.Z);
                return JsonHelpers.Bool(true);
            }
            case "LookAt":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "target");
                var (wx, wy, wz) = context.WorldPosition(component.Entity);
                var dx = x - wx; var dy = y - wy; var dz = z - wz;
                var horizontal = Math.Sqrt(dx * dx + dy * dy);
                var yaw = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                var pitch = horizontal < 1e-9 ? (dz >= 0 ? 90.0 : -90.0) : Math.Atan2(dz, horizontal) * 180.0 / Math.PI;
                Apply(context, component, t.Position.X, t.Position.Y, t.Position.Z, pitch, yaw, 0, t.Scale.X, t.Scale.Y, t.Scale.Z);
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class TagsBehaviour : ComponentBehaviour
{
    private static HashSet<string> Tags(RuntimeComponent component) =>
        new(JsonHelpers.StringArray(component.Value("Tags")), StringComparer.OrdinalIgnoreCase);

    private static void Save(RuntimeComponent component, HashSet<string> tags) =>
        component.Set("Tags", JsonHelpers.Arr(tags.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)));

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var tags = Tags(component);
        switch (method)
        {
            case "AddTag":
            {
                var tag = JsonHelpers.StrFrom(arguments, "tag").Trim();
                if (tag.Length == 0) return JsonHelpers.Bool(false);
                if (!tags.Add(tag)) return JsonHelpers.Bool(false);
                Save(component, tags);
                context.Emit(component, "OnTagAdded", ("tag", tag));
                return JsonHelpers.Bool(true);
            }
            case "RemoveTag":
            {
                var tag = JsonHelpers.StrFrom(arguments, "tag").Trim();
                if (!tags.Remove(tag)) return JsonHelpers.Bool(false);
                Save(component, tags);
                context.Emit(component, "OnTagRemoved", ("tag", tag));
                return JsonHelpers.Bool(true);
            }
            case "HasTag":
                return JsonHelpers.Bool(tags.Contains(JsonHelpers.StrFrom(arguments, "tag").Trim()));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class MeshBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetMesh":
                component.SetText("MeshAsset", JsonHelpers.StrFrom(arguments, "mesh"));
                context.Emit(component, "OnMeshChanged");
                return JsonHelpers.Bool(true);
            case "SetMaterial":
                component.SetText("Material", JsonHelpers.StrFrom(arguments, "material"));
                context.Emit(component, "OnMeshChanged");
                return JsonHelpers.Bool(true);
            case "SetVisible":
                component.SetFlag("Visible", JsonHelpers.BoolFrom(arguments, "visible"));
                context.Emit(component, "OnMeshChanged");
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class LightBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "TurnOn":
                component.SetFlag("Enabled", true);
                context.Emit(component, "OnLightChanged");
                return JsonHelpers.Bool(true);
            case "TurnOff":
                component.SetFlag("Enabled", false);
                context.Emit(component, "OnLightChanged");
                return JsonHelpers.Bool(true);
            case "SetIntensity":
                component.SetNumber("Intensity", JsonHelpers.NumberFrom(arguments, "intensity"));
                context.Emit(component, "OnLightChanged");
                return JsonHelpers.Bool(true);
            case "SetColor":
                component.Set("Color", arguments.TryGetValue("color", out var color) ? color.CloneElement() : JsonHelpers.Str("#FFFFFFFF"));
                context.Emit(component, "OnLightChanged");
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class CharacterMovementBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Grounded", true);
        component.SetFlag("Crouching", false);
        component.SetVector("Velocity", 0, 0, 0);
        var (_, _, z) = context.WorldPosition(component.Entity);
        component.State["groundZ"] = z;
        component.State["moving"] = false;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Move":
            {
                var (dx, dy, dz) = JsonHelpers.VecFrom(arguments, "direction");
                var maxSpeed = component.Number("MaxSpeed") * component.Number("SpeedScale");
                var horizontal = Math.Sqrt(dx * dx + dy * dy);
                if (horizontal > 1) { dx /= horizontal; dy /= horizontal; }
                var speed = Math.Min(horizontal, 1) * maxSpeed;
                var velocity = component.Vector("Velocity");
                component.SetVector("Velocity", horizontal > 1e-9 ? dx / horizontal * speed : 0,
                    horizontal > 1e-9 ? dy / horizontal * speed : 0, velocity.Z);
                if (horizontal > 1e-9 && component.State.GetValueOrDefault("moving") is not true)
                {
                    component.State["moving"] = true;
                    context.Emit(component, "OnMoveStarted");
                }
                else if (horizontal <= 1e-9 && component.State.GetValueOrDefault("moving") is true)
                {
                    component.State["moving"] = false;
                    context.Emit(component, "OnMoveStopped");
                }
                _ = dz;
                return JsonHelpers.Bool(true);
            }
            case "Jump":
            {
                if (!component.Flag("AllowJump") || !component.Flag("Grounded")) return JsonHelpers.Bool(false);
                var gravity = 981.0 * Math.Abs(component.Number("GravityScale"));
                var height = Math.Max(0, component.Number("JumpHeight"));
                if (gravity <= 1e-6 || height <= 0) return JsonHelpers.Bool(false);
                var velocity = component.Vector("Velocity");
                component.SetVector("Velocity", velocity.X, velocity.Y, Math.Sqrt(2 * gravity * height));
                component.SetFlag("Grounded", false);
                var position = context.WorldPosition(component.Entity);
                context.Emit(component, "OnJumped", ("position", JsonHelpers.Vec(position.X, position.Y, position.Z)));
                return JsonHelpers.Bool(true);
            }
            case "Stop":
            {
                component.SetVector("Velocity", 0, 0, 0);
                if (component.State.GetValueOrDefault("moving") is true)
                {
                    component.State["moving"] = false;
                    context.Emit(component, "OnMoveStopped");
                }
                return JsonHelpers.Bool(true);
            }
            case "Crouch":
            {
                var crouched = JsonHelpers.BoolFrom(arguments, "crouched");
                if (component.Flag("Crouching") == crouched) return JsonHelpers.Bool(false);
                component.SetFlag("Crouching", crouched);
                context.Emit(component, "OnCrouchChanged", ("crouched", crouched));
                return JsonHelpers.Bool(true);
            }
            case "SetSpeedScale":
                component.SetNumber("SpeedScale", JsonHelpers.NumberFrom(arguments, "scale", 1));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var velocity = component.Vector("Velocity");
        if (!component.Flag("Grounded"))
        {
            var gravity = 981.0 * component.Number("GravityScale");
            velocity.Z -= gravity * deltaSeconds;
            component.SetVector("Velocity", velocity.X, velocity.Y, velocity.Z);
        }
        else if (Math.Abs(velocity.X) < 1e-9 && Math.Abs(velocity.Y) < 1e-9)
        {
            return;
        }
        var (x, y, z) = context.WorldPosition(component.Entity);
        var nx = x + velocity.X * deltaSeconds;
        var ny = y + velocity.Y * deltaSeconds;
        var nz = z + velocity.Z * deltaSeconds;
        var groundZ = component.State.GetValueOrDefault("groundZ") is double stored ? stored : 0;
        if (!component.Flag("Grounded") && component.Number("GravityScale") > 0 && nz <= groundZ)
        {
            var impact = Math.Abs(velocity.Z);
            nz = groundZ;
            component.SetVector("Velocity", velocity.X, velocity.Y, 0);
            component.SetFlag("Grounded", true);
            context.Emit(component, "OnLanded", ("impactSpeed", impact));
        }
        component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(nx, ny, nz), component.Entity.Transform.Rotation, component.Entity.Transform.Scale);
        var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
        if (transform is not null) transform.SetVector("Position", nx, ny, nz);
        if (component.Flag("Grounded") && Math.Abs(velocity.X) < 1e-9 && Math.Abs(velocity.Y) < 1e-9
            && component.State.GetValueOrDefault("moving") is true)
        {
            component.State["moving"] = false;
            context.Emit(component, "OnMoveStopped");
        }
    }
}

internal sealed class VehicleBodyBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetMass":
                component.SetNumber("Mass", JsonHelpers.NumberFrom(arguments, "mass", 1));
                return JsonHelpers.Bool(true);
            case "Repair":
                component.SetFlag("Destroyed", false);
                component.SetNumber("Integrity", 100);
                return JsonHelpers.Bool(true);
            case "ApplyImpact":
            {
                var speed = JsonHelpers.NumberFrom(arguments, "speed");
                var integrity = Math.Max(0, component.Number("Integrity") - speed / 10.0);
                component.SetNumber("Integrity", integrity);
                context.Emit(component, "OnImpact", ("impactSpeed", speed));
                if (integrity <= 0 && !component.Flag("Destroyed"))
                {
                    component.SetFlag("Destroyed", true);
                    context.Emit(component, "OnDestroyed");
                }
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        if (!component.Value("Integrity")!.Value.TryGetDouble(out var integrity) || integrity > 100 || integrity < 0)
            component.SetNumber("Integrity", 100);
    }
}

internal sealed class VehicleSuspensionBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetRideHeight":
                component.SetNumber("RideHeight", JsonHelpers.NumberFrom(arguments, "height"));
                return JsonHelpers.Bool(true);
            case "SetStiffness":
                component.SetNumber("Stiffness", JsonHelpers.NumberFrom(arguments, "stiffness", 1));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var body = context.FindComponentByDefinition(component.Entity, "9to1.vehicle.body");
        if (body is null) return;
        // Emit a bottoming-out event after a hard impact.
        if (component.State.TryGetValue("bottomedPending", out var pending) && pending is double remaining)
        {
            remaining -= deltaSeconds;
            if (remaining <= 0)
            {
                component.State.Remove("bottomedPending");
                context.Emit(component, "OnBottomedOut", ("wheelIndex", 0));
            }
            else component.State["bottomedPending"] = remaining;
        }
    }
}

internal sealed class VehicleWheelsBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var existing = component.Value("Wheels");
        if (existing is not { ValueKind: JsonValueKind.Array } || existing.Value.GetArrayLength() == 0)
        {
            var count = Math.Clamp(component.Integer("WheelCount"), 2, 8);
            var layout = component.Text("DriveLayout");
            var radius = component.Number("WheelRadius");
            var wheelBase = component.Number("WheelBase");
            var track = component.Number("TrackWidth");
            var wheels = new List<Dictionary<string, object?>>();
            for (var index = 0; index < count; index++)
            {
                var front = index < count / 2;
                var left = index % 2 == 0;
                var driven = layout == "AWD" || (layout == "RWD" && !front) || (layout == "FWD" && front);
                wheels.Add(new Dictionary<string, object?>
                {
                    ["name"] = "Wheel " + (index + 1),
                    ["radius"] = radius,
                    ["driven"] = driven,
                    ["steerable"] = front,
                    ["offset"] = new Dictionary<string, object?> { ["x"] = front ? wheelBase / 2 : -wheelBase / 2, ["y"] = left ? track / 2 : -track / 2, ["z"] = 0.0 },
                    ["mesh"] = ""
                });
            }
            component.Set("Wheels", JsonSerializer.SerializeToElement(wheels));
        }
        if (component.Value("SteeringAngles") is not { ValueKind: JsonValueKind.Array } angles || angles.GetArrayLength() == 0)
            component.Set("SteeringAngles", JsonHelpers.Arr(Enumerable.Repeat<object?>(0.0, Math.Max(2, component.Integer("WheelCount")))));
    }

    private static List<Dictionary<string, object?>> ReadWheels(RuntimeComponent component)
    {
        var list = new List<Dictionary<string, object?>>();
        if (component.Value("Wheels") is not { ValueKind: JsonValueKind.Array } array) return list;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var entry = new Dictionary<string, object?>
            {
                ["name"] = item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : "Wheel",
                ["radius"] = item.TryGetProperty("radius", out var radius) && radius.ValueKind == JsonValueKind.Number ? radius.GetDouble() : 34.0,
                ["driven"] = item.TryGetProperty("driven", out var driven) && driven.ValueKind is JsonValueKind.True or JsonValueKind.False && driven.GetBoolean(),
                ["steerable"] = item.TryGetProperty("steerable", out var steerable) && steerable.ValueKind is JsonValueKind.True or JsonValueKind.False && steerable.GetBoolean(),
                ["offset"] = new Dictionary<string, object?>
                {
                    ["x"] = item.TryGetProperty("offset", out var offset) && offset.ValueKind == JsonValueKind.Object && offset.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0.0,
                    ["y"] = item.TryGetProperty("offset", out offset) && offset.ValueKind == JsonValueKind.Object && offset.TryGetProperty("y", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetDouble() : 0.0,
                    ["z"] = item.TryGetProperty("offset", out offset) && offset.ValueKind == JsonValueKind.Object && offset.TryGetProperty("z", out var z) && z.ValueKind == JsonValueKind.Number ? z.GetDouble() : 0.0
                },
                ["mesh"] = item.TryGetProperty("mesh", out var mesh) && mesh.ValueKind == JsonValueKind.String ? mesh.GetString() : ""
            };
            list.Add(entry);
        }
        return list;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "ConfigureWheel":
            {
                var index = JsonHelpers.IntFrom(arguments, "wheelIndex", -1);
                var wheels = ReadWheels(component);
                if (index < 0 || index >= wheels.Count) return JsonHelpers.Bool(false);
                wheels[index]["driven"] = JsonHelpers.BoolFrom(arguments, "driven");
                wheels[index]["steerable"] = JsonHelpers.BoolFrom(arguments, "steerable");
                component.Set("Wheels", JsonSerializer.SerializeToElement(wheels));
                return JsonHelpers.Bool(true);
            }
            case "SetSteering":
            {
                var angle = JsonHelpers.NumberFrom(arguments, "angle");
                var wheels = ReadWheels(component);
                var angles = wheels.Select(wheel => wheel["steerable"] is true ? angle : 0.0).ToArray();
                component.Set("SteeringAngles", JsonHelpers.Arr(angles.Cast<object?>()));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class VehicleDriveBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetInteger("CurrentGear", 0);
        component.SetNumber("Speed", 0);
        component.SetNumber("Rpm", component.Number("IdleRpm"));
        component.SetNumber("Throttle", 0);
        component.State["brake"] = 0.0;
        component.State["handbrake"] = false;
    }

    private int ForwardGearCount(RuntimeComponent component) =>
        component.Value("GearRatios") is { ValueKind: JsonValueKind.Array } array ? Math.Max(1, array.GetArrayLength()) : 1;

    private static void EmitGear(RuntimeContext context, RuntimeComponent component, int gear) =>
        context.Emit(component, "OnGearChanged", ("gear", gear));

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetThrottle":
                component.SetNumber("Throttle", JsonHelpers.NumberFrom(arguments, "amount"));
                component.State["brake"] = 0.0;
                if (component.Integer("CurrentGear") == 0) { component.SetInteger("CurrentGear", 1); EmitGear(context, component, 1); }
                return JsonHelpers.Bool(true);
            case "Brake":
                component.SetNumber("Throttle", 0);
                component.State["brake"] = Math.Clamp(JsonHelpers.NumberFrom(arguments, "amount"), 0, 1);
                return JsonHelpers.Bool(true);
            case "SetHandbrake":
            {
                var engaged = JsonHelpers.BoolFrom(arguments, "engaged");
                component.State["handbrake"] = engaged;
                context.Emit(component, "OnHandbrakeChanged", ("engaged", engaged));
                return JsonHelpers.Bool(true);
            }
            case "Reverse":
                component.SetInteger("CurrentGear", -1);
                EmitGear(context, component, -1);
                return JsonHelpers.Bool(true);
            case "ShiftUp":
            {
                var gear = component.Integer("CurrentGear");
                var max = ForwardGearCount(component);
                if (gear >= max) return JsonHelpers.Bool(false);
                gear = Math.Max(1, gear + 1);
                component.SetInteger("CurrentGear", gear);
                EmitGear(context, component, gear);
                return JsonHelpers.Bool(true);
            }
            case "ShiftDown":
            {
                var gear = component.Integer("CurrentGear");
                if (gear <= -1) return JsonHelpers.Bool(false);
                gear -= 1;
                component.SetInteger("CurrentGear", gear);
                EmitGear(context, component, gear);
                return JsonHelpers.Bool(true);
            }
            case "StopEngine":
                component.SetNumber("Throttle", 0);
                component.State["brake"] = 1.0;
                component.State["handbrake"] = false;
                return JsonHelpers.Bool(true);
            case "CanShift":
            {
                var target = JsonHelpers.IntFrom(arguments, "gear");
                return JsonHelpers.Bool(target >= -1 && target <= ForwardGearCount(component));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var forwardGears = ForwardGearCount(component);
        var gear = component.Integer("CurrentGear");
        var torque = component.Number("EngineTorque");
        var maxSpeed = Math.Max(10, component.Number("MaxRpm") / 60.0 * 2 * Math.PI * 0.34 * (forwardGears * 0.6));
        var speed = component.Number("Speed");
        var throttle = component.Number("Throttle");
        var brake = component.State.GetValueOrDefault("brake") is double braking ? braking : 0.0;
        var handbrake = component.State.GetValueOrDefault("handbrake") is true;
        var mass = context.FindComponentByDefinition(component.Entity, "9to1.vehicle.body")?.Number("Mass") ?? 1500;
        if (gear != 0 && throttle > 0)
        {
            var ratio = gear <= 0 ? 1.2 : 1.0 + (forwardGears - Math.Min(Math.Max(gear, 1), forwardGears)) * 0.6;
            var acceleration = torque * ratio * throttle / Math.Max(mass, 1) * 250.0;
            speed += acceleration * deltaSeconds;
        }
        if (brake > 0)
            speed = Math.Max(0, speed - component.Number("BrakingForce") * brake / Math.Max(mass, 1) * deltaSeconds);
        if (handbrake)
            speed = Math.Max(0, speed - component.Number("HandbrakeForce") / Math.Max(mass, 1) * deltaSeconds);
        speed = Math.Max(0, Math.Min(maxSpeed, speed * (1 - 0.02 * deltaSeconds)));
        component.SetNumber("Speed", speed);
        var rpm = component.Number("IdleRpm") + (component.Number("MaxRpm") - component.Number("IdleRpm")) * Math.Min(1, speed / Math.Max(maxSpeed, 1e-6));
        component.SetNumber("Rpm", rpm);
        if (rpm >= component.Number("MaxRpm") - 1) context.Emit(component, "OnRedline");
        if (component.Flag("AutomaticGearbox") && forwardGears > 1 && speed > 0.1)
        {
            var desired = Math.Clamp((int)Math.Ceiling(Math.Min(1, speed / Math.Max(maxSpeed, 1e-6)) * forwardGears), 1, forwardGears);
            if (gear > 0 && desired != gear)
            {
                component.SetInteger("CurrentGear", desired);
                EmitGear(context, component, desired);
            }
        }
        if (speed > 0.01)
        {
            var sign = component.Integer("CurrentGear") < 0 ? -1.0 : 1.0;
            var (fx, fy, _) = context.Forward(component.Entity);
            var position = component.Entity.Transform.Position;
            var (x, y, z) = (position.X, position.Y, position.Z);
            var (dx, dy) = (fx * speed * sign * deltaSeconds, fy * speed * sign * deltaSeconds);
            component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(x + dx, y + dy, z), component.Entity.Transform.Rotation, component.Entity.Transform.Scale);
            var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
            if (transform is not null) transform.SetVector("Position", x + dx, y + dy, z);
        }
    }
}

internal sealed class VehicleWindowBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Shatter":
            {
                var impulse = JsonHelpers.VecFrom(arguments, "impulse");
                if (component.Flag("Shattered")) return JsonHelpers.Bool(false);
                component.SetFlag("Shattered", true);
                context.Emit(component, "OnShattered", ("impulse", JsonHelpers.Vec(impulse.X, impulse.Y, impulse.Z)));
                return JsonHelpers.Bool(true);
            }
            case "Repair":
                component.SetFlag("Shattered", false);
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class VehicleDriftBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Drifting", false);
        component.State["driftTime"] = 0.0;
    }

    private static double SpeedOf(RuntimeContext context, RuntimeComponent component) =>
        context.FindComponentByDefinition(component.Entity, "9to1.vehicle.drive")?.Number("Speed") ?? 0;

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "StartDrift":
            {
                if (component.Flag("Drifting")) return JsonHelpers.Bool(false);
                if (SpeedOf(context, component) <= 0.1) return JsonHelpers.Bool(false);
                component.SetFlag("Drifting", true);
                component.State["driftTime"] = 0.0;
                context.Emit(component, "OnDriftStarted");
                return JsonHelpers.Bool(true);
            }
            case "StopDrift":
            {
                if (!component.Flag("Drifting")) return JsonHelpers.Bool(false);
                component.SetFlag("Drifting", false);
                var duration = component.State.GetValueOrDefault("driftTime") is double time ? time : 0;
                var score = component.Number("DriftScore");
                context.Emit(component, "OnDriftEnded", ("duration", duration), ("score", score));
                return JsonHelpers.Bool(true);
            }
            case "ResetScore":
                component.SetNumber("DriftScore", 0);
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Drifting")) return;
        component.State["driftTime"] = (component.State.GetValueOrDefault("driftTime") is double time ? time : 0) + deltaSeconds;
        component.SetNumber("DriftScore", component.Number("DriftScore") + SpeedOf(context, component) * 0.1 * deltaSeconds);
        if (SpeedOf(context, component) <= 0.1) component.SetFlag("Drifting", false);
    }
}

internal sealed class VehicleJumpBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Charging", false);
        component.SetNumber("Charge", 0);
        component.SetNumber("CooldownRemaining", 0);
        component.State["airTime"] = 0.0;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "BeginCharge":
                if (component.Number("CooldownRemaining") > 0) return JsonHelpers.Bool(false);
                component.SetFlag("Charging", true);
                component.SetNumber("Charge", 0);
                context.Emit(component, "OnJumpStarted");
                return JsonHelpers.Bool(true);
            case "Jump":
            {
                if (component.Number("CooldownRemaining") > 0 || component.State.GetValueOrDefault("airTime") is double air && air > 0) return JsonHelpers.Bool(false);
                var factor = component.Flag("Charging") ? Math.Max(0.25, component.Number("Charge")) : 1.0;
                var impulse = component.Number("JumpImpulse") * factor;
                component.SetFlag("Charging", false);
                component.SetNumber("Charge", 0);
                component.SetNumber("CooldownRemaining", component.Number("Cooldown"));
                component.State["airTime"] = 0.6;
                context.Emit(component, "OnJumpStarted");
                context.Emit(component, "OnJumped", ("impulse", impulse));
                return JsonHelpers.Bool(true);
            }
            case "CancelCharge":
                if (!component.Flag("Charging")) return JsonHelpers.Bool(false);
                component.SetFlag("Charging", false);
                component.SetNumber("Charge", 0);
                return JsonHelpers.Bool(true);
            case "CanJump":
                return JsonHelpers.Bool(component.Number("CooldownRemaining") <= 0 && !(component.State.GetValueOrDefault("airTime") is double time && time > 0));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Number("CooldownRemaining") > 0)
            component.SetNumber("CooldownRemaining", Math.Max(0, component.Number("CooldownRemaining") - deltaSeconds));
        if (component.Flag("Charging"))
        {
            var chargeTime = Math.Max(component.Number("ChargeTime"), 0.01);
            var charge = Math.Min(1, component.Number("Charge") + deltaSeconds / chargeTime);
            component.SetNumber("Charge", charge);
        }
        if (component.State.GetValueOrDefault("airTime") is double air && air > 0)
        {
            air -= deltaSeconds;
            if (air <= 0)
            {
                component.State["airTime"] = 0.0;
                context.Emit(component, "OnLanded");
            }
            else component.State["airTime"] = air;
        }
    }
}

internal sealed record InventoryStack(string ItemDefinitionId, string DisplayName, int Quantity, double Weight, string[] Tags);

internal static class InventoryData
{
    public static List<InventoryStack> Read(RuntimeComponent component)
    {
        var stacks = new List<InventoryStack>();
        if (component.Value("Stacks") is not { ValueKind: JsonValueKind.Array } array) return stacks;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = item.TryGetProperty("itemDefinitionId", out var idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() ?? "" : "";
            var name = item.TryGetProperty("displayName", out var nameValue) && nameValue.ValueKind == JsonValueKind.String ? nameValue.GetString() ?? "" : "";
            var quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt32(out var qi) ? qi : 0;
            var weight = item.TryGetProperty("weight", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetDouble(out var wd) ? wd : 0;
            var tags = item.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String).Select(tag => tag.GetString() ?? "").ToArray()
                : [];
            if (quantity > 0) stacks.Add(new InventoryStack(id, name, quantity, weight, tags));
        }
        return stacks;
    }

    public static void Write(RuntimeComponent component, List<InventoryStack> stacks)
    {
        var values = stacks.Select(stack => (object?)new Dictionary<string, object?>
        {
            ["itemDefinitionId"] = stack.ItemDefinitionId,
            ["displayName"] = stack.DisplayName,
            ["quantity"] = stack.Quantity,
            ["weight"] = stack.Weight,
            ["tags"] = stack.Tags
        }).ToArray();
        component.Set("Stacks", JsonHelpers.Arr(values));
        RefreshSummary(component, stacks, component.Integer("Capacity"));
    }

    public static void RefreshSummary(RuntimeComponent component, List<InventoryStack> stacks, int capacity)
    {
        component.SetNumber("TotalWeight", stacks.Sum(stack => stack.Weight * stack.Quantity));
        component.SetInteger("FreeSlots", Math.Max(0, capacity - stacks.Count));
    }
}

internal sealed class InventoryBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var stacks = InventoryData.Read(component);
        InventoryData.Write(component, stacks);
    }

    public static bool Add(RuntimeContext context, RuntimeComponent component, string itemId, string displayName, int quantity, double weight)
    {
        if (quantity <= 0) return false;
        var stacks = InventoryData.Read(component);
        var capacity = component.Integer("Capacity");
        var maxWeight = component.Number("MaximumWeight");
        var totalWeight = stacks.Sum(stack => stack.Weight * stack.Quantity);
        if (maxWeight > 0 && totalWeight + weight * quantity > maxWeight + 1e-9)
        {
            context.Emit(component, "OnInventoryFull");
            return false;
        }
        var existing = stacks.FindIndex(stack => string.Equals(stack.ItemDefinitionId, itemId, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            var current = stacks[existing];
            stacks[existing] = current with { Quantity = current.Quantity + quantity };
        }
        else
        {
            if (stacks.Count >= capacity)
            {
                context.Emit(component, "OnInventoryFull");
                return false;
            }
            stacks.Add(new InventoryStack(itemId, displayName, quantity, weight, []));
        }
        if (component.Flag("SortByWeight")) stacks.Sort((left, right) => right.Weight.CompareTo(left.Weight));
        InventoryData.Write(component, stacks);
        context.Emit(component, "OnItemAdded", ("itemId", itemId), ("quantity", quantity));
        context.Emit(component, "OnInventoryChanged");
        return true;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "AddItem":
                return JsonHelpers.Bool(Add(context, component, JsonHelpers.StrFrom(arguments, "itemDefinitionId"),
                    JsonHelpers.StrFrom(arguments, "displayName"), JsonHelpers.IntFrom(arguments, "quantity", 1), JsonHelpers.NumberFrom(arguments, "weight")));
            case "RemoveItem":
                return JsonHelpers.Bool(Remove(context, component, JsonHelpers.StrFrom(arguments, "itemDefinitionId"), JsonHelpers.IntFrom(arguments, "quantity", 1)));
            case "CountItem":
                return JsonHelpers.Int(InventoryData.Read(component).Where(stack => string.Equals(stack.ItemDefinitionId, JsonHelpers.StrFrom(arguments, "itemDefinitionId"), StringComparison.OrdinalIgnoreCase)).Sum(stack => stack.Quantity));
            case "HasItem":
                return JsonHelpers.Bool(InventoryData.Read(component).Where(stack => string.Equals(stack.ItemDefinitionId, JsonHelpers.StrFrom(arguments, "itemDefinitionId"), StringComparison.OrdinalIgnoreCase)).Sum(stack => stack.Quantity) >= JsonHelpers.IntFrom(arguments, "quantity", 1));
            case "TransferTo":
            {
                var targetId = JsonHelpers.StrFrom(arguments, "targetInventory");
                var target = context.FindComponentById(targetId)
                    ?? context.ComponentsByDefinition("9to1.inventory.inventory").FirstOrDefault(item => string.Equals(item.Instance.Id, targetId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Instance.Name, targetId, StringComparison.OrdinalIgnoreCase));
                if (target is null || target.Instance.Id == component.Instance.Id) return JsonHelpers.Bool(false);
                var itemId = JsonHelpers.StrFrom(arguments, "itemDefinitionId");
                var quantity = JsonHelpers.IntFrom(arguments, "quantity", 1);
                var available = InventoryData.Read(component).Where(stack => string.Equals(stack.ItemDefinitionId, itemId, StringComparison.OrdinalIgnoreCase)).Sum(stack => stack.Quantity);
                if (available < quantity) return JsonHelpers.Bool(false);
                var stack = InventoryData.Read(component).First(item => string.Equals(item.ItemDefinitionId, itemId, StringComparison.OrdinalIgnoreCase));
                if (!Add(context, target, itemId, stack.DisplayName, quantity, stack.Weight)) return JsonHelpers.Bool(false);
                return JsonHelpers.Bool(Remove(context, component, itemId, quantity));
            }
            case "Clear":
            {
                var count = InventoryData.Read(component).Count;
                InventoryData.Write(component, []);
                context.Emit(component, "OnInventoryChanged");
                return JsonHelpers.Int(count);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public static bool Remove(RuntimeContext context, RuntimeComponent component, string itemId, int quantity)
    {
        if (quantity <= 0) return false;
        var stacks = InventoryData.Read(component);
        var index = stacks.FindIndex(stack => string.Equals(stack.ItemDefinitionId, itemId, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || stacks[index].Quantity < quantity) return false;
        var current = stacks[index];
        if (current.Quantity == quantity) stacks.RemoveAt(index);
        else stacks[index] = current with { Quantity = current.Quantity - quantity };
        InventoryData.Write(component, stacks);
        context.Emit(component, "OnItemRemoved", ("itemId", itemId), ("quantity", quantity));
        context.Emit(component, "OnInventoryChanged");
        return true;
    }
}

internal sealed class ItemBehaviour : ComponentBehaviour
{
    private static bool CanUse(RuntimeComponent component, string[] userTags)
    {
        var allowed = JsonHelpers.StringArray(component.Value("UsableBy"));
        if (allowed.Length == 0) return true;
        return allowed.Any(tag => userTags.Any(user => string.Equals(tag, user, StringComparison.OrdinalIgnoreCase)));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanUse":
                return JsonHelpers.Bool(CanUse(component, JsonHelpers.StringArray(arguments.GetValueOrDefault("userTags"))));
            case "Use":
            {
                var tags = JsonHelpers.StringArray(arguments.GetValueOrDefault("userTags"));
                if (!CanUse(component, tags))
                {
                    context.Emit(component, "OnUseDenied", ("reason", "Item cannot be used by this entity."));
                    return JsonHelpers.Bool(false);
                }
                var charges = component.Integer("UseCharges");
                if (charges <= 0 && !component.Flag("Consumable"))
                {
                    context.Emit(component, "OnUseDenied", ("reason", "Item has no remaining uses."));
                    return JsonHelpers.Bool(false);
                }
                if (charges > 0) charges--;
                component.SetInteger("UseCharges", charges);
                context.Emit(component, "OnUsed", ("remainingCharges", charges));
                return JsonHelpers.Bool(true);
            }
            case "Recharge":
                component.SetInteger("UseCharges", Math.Min(9999, component.Integer("UseCharges") + JsonHelpers.IntFrom(arguments, "charges")));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class ItemStackBehaviour : ComponentBehaviour
{
    private static void Changed(RuntimeContext context, RuntimeComponent component)
    {
        context.Emit(component, "OnQuantityChanged", ("quantity", component.Integer("Quantity")));
        if (component.Integer("Quantity") <= 0) context.Emit(component, "OnEmptied");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Add":
            {
                var room = Math.Max(0, component.Integer("MaximumQuantity") - component.Integer("Quantity"));
                var added = Math.Min(room, Math.Max(0, JsonHelpers.IntFrom(arguments, "amount", 1)));
                if (added <= 0) return JsonHelpers.Int(0);
                component.SetInteger("Quantity", component.Integer("Quantity") + added);
                Changed(context, component);
                return JsonHelpers.Int(added);
            }
            case "Split":
            {
                var amount = Math.Min(component.Integer("Quantity"), Math.Max(0, JsonHelpers.IntFrom(arguments, "amount", 1)));
                if (amount <= 0) return JsonHelpers.Int(0);
                component.SetInteger("Quantity", component.Integer("Quantity") - amount);
                Changed(context, component);
                return JsonHelpers.Int(amount);
            }
            case "MergeFrom":
            {
                var room = Math.Max(0, component.Integer("MaximumQuantity") - component.Integer("Quantity"));
                var moved = Math.Min(room, Math.Max(0, JsonHelpers.IntFrom(arguments, "otherQuantity", 1)));
                if (moved <= 0) return JsonHelpers.Int(0);
                component.SetInteger("Quantity", component.Integer("Quantity") + moved);
                Changed(context, component);
                return JsonHelpers.Int(moved);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class ItemPickupBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Collected", false);
        component.SetText("CollectedBy", "");
    }

    private static bool Eligible(RuntimeContext context, RuntimeComponent pickup, SceneGraphEntity collector)
    {
        var required = JsonHelpers.StringArray(pickup.Value("CollectorTags"));
        if (required.Length == 0) return true;
        var tags = context.ComponentsOf(collector).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
        return required.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
    }

    private static double Distance(RuntimeContext context, RuntimeComponent pickup, SceneGraphEntity collector)
    {
        var (px, py, pz) = context.WorldPosition(pickup.Entity);
        var (cx, cy, cz) = context.WorldPosition(collector);
        return RuntimeContext.Distance(px, py, pz, cx, cy, cz);
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanCollect":
            {
                var collector = context.FindEntity(JsonHelpers.StrFrom(arguments, "collectorEntityId"));
                if (component.Flag("Collected") || collector is null) return JsonHelpers.Bool(false);
                return JsonHelpers.Bool(Distance(context, component, collector) <= component.Number("PickupRadius") && Eligible(context, component, collector));
            }
            case "Collect":
            {
                if (component.Flag("Collected")) return JsonHelpers.Bool(false);
                var collectorId = JsonHelpers.StrFrom(arguments, "collectorEntityId");
                var collector = context.FindEntity(collectorId);
                if (collector is null)
                {
                    context.Emit(component, "OnCollectDenied", ("reason", "Collector entity is missing."));
                    return JsonHelpers.Bool(false);
                }
                if (!Eligible(context, component, collector) || Distance(context, component, collector) > component.Number("PickupRadius"))
                {
                    context.Emit(component, "OnCollectDenied", ("reason", "Collector is out of range or lacks the required tags."));
                    return JsonHelpers.Bool(false);
                }
                var targetId = JsonHelpers.StrFrom(arguments, "targetInventory");
                var target = context.FindComponentById(targetId)
                    ?? context.ComponentsOf(collector).FirstOrDefault(item => item.Definition.Id == "9to1.inventory.inventory")
                    ?? context.ComponentsByDefinition("9to1.inventory.inventory").FirstOrDefault(item => string.Equals(item.Instance.Name, targetId, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                {
                    context.Emit(component, "OnCollectDenied", ("reason", "Target inventory is missing."));
                    return JsonHelpers.Bool(false);
                }
                var quantity = component.Integer("Quantity");
                if (!InventoryBehaviour.Add(context, target, component.Text("ItemDefinitionId"), component.Text("DisplayName"), quantity, 0))
                {
                    context.Emit(component, "OnCollectDenied", ("reason", "Target inventory is full."));
                    return JsonHelpers.Bool(false);
                }
                component.SetFlag("Collected", true);
                component.SetText("CollectedBy", collectorId);
                context.Emit(component, "OnCollected", ("collectorEntityId", collectorId), ("quantity", quantity));
                if (component.Flag("DestroyOnCollect"))
                {
                    foreach (var other in context.ComponentsOf(component.Entity))
                        if (other.Instance.Id != component.Instance.Id) other.Instance.Enabled = false;
                }
                return JsonHelpers.Bool(true);
            }
            case "ResetPickup":
                component.SetFlag("Collected", false);
                component.SetText("CollectedBy", "");
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        _ = deltaSeconds;
        if (!component.Flag("AutoCollect") || component.Flag("Collected")) return;
        foreach (var entity in context.Entities.ToArray())
        {
            if (entity.Id == component.Entity.Id) continue;
            if (context.FindComponentByDefinition(entity, "9to1.inventory.inventory") is null) continue;
            if (!Eligible(context, component, entity) || Distance(context, component, entity) > component.Number("PickupRadius")) continue;
            var inventory = context.FindComponentByDefinition(entity, "9to1.inventory.inventory")!;
            try
            {
                context.Invoke(component, "Collect", new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["collectorEntityId"] = JsonHelpers.Str(entity.Id),
                    ["targetInventory"] = JsonHelpers.Str(inventory.Instance.Id)
                });
            }
            catch (SceneGraphRuntimeException) { }
            break;
        }
    }
}

internal sealed class EquipmentBehaviour : ComponentBehaviour
{
    private sealed record Slot(string Name, string[] AcceptedTags, string EquippedItemId, string EquippedComponentId);

    private static List<Slot> Read(RuntimeComponent component)
    {
        var slots = new List<Slot>();
        if (component.Value("Slots") is not { ValueKind: JsonValueKind.Array } array) return slots;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = item.TryGetProperty("slotName", out var nameValue) && nameValue.ValueKind == JsonValueKind.String ? nameValue.GetString() ?? "" : "";
            var tags = item.TryGetProperty("acceptedTags", out var tagsValue) && tagsValue.ValueKind == JsonValueKind.Array
                ? tagsValue.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String).Select(tag => tag.GetString() ?? "").ToArray()
                : [];
            var itemId = item.TryGetProperty("equippedItemId", out var itemValue) && itemValue.ValueKind == JsonValueKind.String ? itemValue.GetString() ?? "" : "";
            var componentId = item.TryGetProperty("equippedComponentId", out var componentValue) && componentValue.ValueKind == JsonValueKind.String ? componentValue.GetString() ?? "" : "";
            if (name.Length > 0) slots.Add(new Slot(name, tags, itemId, componentId));
        }
        return slots;
    }

    private static void Write(RuntimeComponent component, List<Slot> slots) =>
        component.Set("Slots", JsonSerializer.SerializeToElement(slots.Select(slot => new Dictionary<string, object?>
        {
            ["slotName"] = slot.Name,
            ["acceptedTags"] = slot.AcceptedTags,
            ["equippedItemId"] = slot.EquippedItemId,
            ["equippedComponentId"] = slot.EquippedComponentId
        }).ToArray()));

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var slots = Read(component);
        switch (method)
        {
            case "Equip":
            {
                var slotName = JsonHelpers.StrFrom(arguments, "slotName");
                var itemEntityId = JsonHelpers.StrFrom(arguments, "itemEntityId");
                var index = slots.FindIndex(slot => string.Equals(slot.Name, slotName, StringComparison.OrdinalIgnoreCase));
                var itemEntity = context.FindEntity(itemEntityId);
                if (index < 0 || itemEntity is null) return JsonHelpers.Bool(false);
                var slot = slots[index];
                var item = context.FindComponentByDefinition(itemEntity, "9to1.inventory.item") ?? context.FindComponentByDefinition(itemEntity, "9to1.inventory.item-stack");
                var tags = item is null ? [] : JsonHelpers.StringArray(item.Value("Tags"));
                if (slot.AcceptedTags.Length > 0 && !slot.AcceptedTags.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase))) return JsonHelpers.Bool(false);
                var previous = slot.EquippedItemId;
                slots[index] = slot with { EquippedItemId = itemEntity.Id, EquippedComponentId = item?.Instance.Id ?? "" };
                Write(component, slots);
                if (previous.Length > 0) context.Emit(component, "OnUnequipped", ("slotName", slot.Name), ("itemEntityId", previous));
                context.Emit(component, "OnEquipped", ("slotName", slot.Name), ("itemEntityId", itemEntity.Id));
                return JsonHelpers.Bool(true);
            }
            case "Unequip":
            {
                var slotName = JsonHelpers.StrFrom(arguments, "slotName");
                var index = slots.FindIndex(slot => string.Equals(slot.Name, slotName, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || slots[index].EquippedItemId.Length == 0) return JsonHelpers.Bool(false);
                var removed = slots[index].EquippedItemId;
                slots[index] = slots[index] with { EquippedItemId = "", EquippedComponentId = "" };
                Write(component, slots);
                context.Emit(component, "OnUnequipped", ("slotName", slots[index].Name), ("itemEntityId", removed));
                return JsonHelpers.Bool(true);
            }
            case "GetEquipped":
                return JsonHelpers.Str(slots.FirstOrDefault(slot => string.Equals(slot.Name, JsonHelpers.StrFrom(arguments, "slotName"), StringComparison.OrdinalIgnoreCase))?.EquippedItemId ?? "");
            case "SetActiveSlot":
            {
                var slotName = JsonHelpers.StrFrom(arguments, "slotName");
                var slot = slots.FirstOrDefault(item => string.Equals(item.Name, slotName, StringComparison.OrdinalIgnoreCase));
                if (slot is null) return JsonHelpers.Bool(false);
                component.SetText("ActiveSlot", slot.Name);
                context.Emit(component, "OnActiveSlotChanged", ("slotName", slot.Name));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}
