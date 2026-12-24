using System.Text.Json;

namespace Haven.SceneGraph;

public sealed partial class SceneGraphRuntime
{
    private static void RegisterPresentationBehaviours(Dictionary<string, ComponentBehaviour> map)
    {
        map["9to1.input.action"] = new InputActionBehaviour();
        map["9to1.input.configuration"] = new InputConfigurationBehaviour();
        map["9to1.animation.player"] = new AnimationBehaviour();
        map["9to1.animation.graph"] = new AnimationGraphBehaviour();
        map["9to1.sound.player"] = new SoundBehaviour();
        map["9to1.sound.pgc-audio"] = new PgcAudioBehaviour();
        map["9to1.vfx.player"] = new VisualEffectBehaviour();
        map["9to1.ui.reticle"] = new ReticleBehaviour();
        map["9to1.ui.element"] = new UiElementBehaviour();
        map["9to1.camera.camera"] = new CameraBehaviour();
        map["9to1.networking.replication"] = new NetworkedIdentityBehaviour();
    }
}

internal sealed class InputActionBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Pressed", false);
        component.SetNumber("Value", 0);
        component.SetVector("Axis", 0, 0, 0);
        component.SetInteger("PressCount", 0);
        _ = context;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Enable":
                component.SetFlag("Enabled", true);
                return JsonHelpers.Bool(true);
            case "Disable":
                if (component.Flag("Pressed")) context.Invoke(component, "SetPressed", new Dictionary<string, JsonElement> { ["pressed"] = JsonHelpers.Bool(false) });
                component.SetFlag("Enabled", false);
                return JsonHelpers.Bool(true);
            case "SetPressed":
            {
                if (!component.Flag("Enabled")) return JsonHelpers.Bool(false);
                var pressed = JsonHelpers.BoolFrom(arguments, "pressed");
                var previous = component.Flag("Pressed");
                if (previous == pressed) return JsonHelpers.Bool(false);
                component.SetFlag("Pressed", pressed);
                component.SetNumber("Value", pressed ? 1 : 0);
                if (pressed)
                {
                    component.SetInteger("PressCount", component.Integer("PressCount") + 1);
                    context.Emit(component, "OnPressed");
                }
                else context.Emit(component, "OnReleased");
                return JsonHelpers.Bool(true);
            }
            case "SetAxis":
            {
                if (!component.Flag("Enabled")) return JsonHelpers.Bool(false);
                var value = JsonHelpers.NumberFrom(arguments, "value");
                if (Math.Abs(value) < component.Number("DeadZone") && component.Text("ValueType") != "Axis2D") value = 0;
                var type = component.Text("ValueType");
                if (type == "Axis2D")
                {
                    var axis = component.Vector("Axis");
                    component.SetVector("Axis", value, axis.Y, 0);
                    component.SetNumber("Value", value);
                }
                else
                {
                    component.SetNumber("Value", value);
                    component.SetFlag("Pressed", Math.Abs(value) > 1e-6);
                }
                context.Emit(component, "OnAxisChanged", ("value", value));
                return JsonHelpers.Bool(true);
            }
            case "Rebind":
            {
                var binding = new Dictionary<string, object?>
                {
                    ["device"] = JsonHelpers.StrFrom(arguments, "device", "Keyboard"),
                    ["control"] = JsonHelpers.StrFrom(arguments, "control"),
                    ["scale"] = 1.0,
                    ["modifiers"] = Array.Empty<string>()
                };
                component.Set("Bindings", JsonSerializer.SerializeToElement(new[] { binding }));
                return JsonHelpers.Bool(true);
            }
            case "Reset":
                component.SetFlag("Pressed", false);
                component.SetNumber("Value", 0);
                component.SetVector("Axis", 0, 0, 0);
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class InputConfigurationBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetMouseSensitivity":
                component.SetNumber("MouseSensitivity", JsonHelpers.NumberFrom(arguments, "sensitivity", 1));
                context.Emit(component, "OnInputSettingsChanged");
                return JsonHelpers.Bool(true);
            case "SetGamepadDeadZone":
                component.SetNumber("GamepadDeadZone", JsonHelpers.NumberFrom(arguments, "deadZone"));
                context.Emit(component, "OnInputSettingsChanged");
                return JsonHelpers.Bool(true);
            case "SetMapping":
            {
                var mappings = ReadMappings(component);
                var action = JsonHelpers.StrFrom(arguments, "actionName");
                mappings.RemoveAll(item => string.Equals(Convert.ToString(item["actionName"]), action, StringComparison.OrdinalIgnoreCase));
                mappings.Add(new Dictionary<string, object?>
                {
                    ["actionName"] = action,
                    ["device"] = JsonHelpers.StrFrom(arguments, "device", "Keyboard"),
                    ["control"] = JsonHelpers.StrFrom(arguments, "control"),
                    ["scale"] = JsonHelpers.NumberFrom(arguments, "scale", 1)
                });
                component.Set("DefaultMappings", JsonSerializer.SerializeToElement(mappings));
                context.Emit(component, "OnInputSettingsChanged");
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    private static List<Dictionary<string, object?>> ReadMappings(RuntimeComponent component)
    {
        var mappings = new List<Dictionary<string, object?>>();
        if (component.Value("DefaultMappings") is not { ValueKind: JsonValueKind.Array } array) return mappings;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            mappings.Add(new Dictionary<string, object?>
            {
                ["actionName"] = item.TryGetProperty("actionName", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "",
                ["device"] = item.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : "Keyboard",
                ["control"] = item.TryGetProperty("control", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "",
                ["scale"] = item.TryGetProperty("scale", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 1.0
            });
        }
        return mappings;
    }
}

internal sealed class AnimationBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetText("CurrentCue", "");
        component.SetFlag("Playing", false);
        component.SetFlag("Paused", false);
        component.SetNumber("CurrentTime", 0);
        _ = context;
    }

    private static bool FindCue(RuntimeComponent component, string cueName, out Dictionary<string, JsonElement>? fields)
    {
        fields = null;
        if (component.Value("Cues") is not { ValueKind: JsonValueKind.Array } array) return false;
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty("cueName", out var name) || name.ValueKind != JsonValueKind.String) continue;
            if (!string.Equals(name.GetString(), cueName, StringComparison.OrdinalIgnoreCase)) continue;
            fields = entry.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.CloneElement(), StringComparer.Ordinal);
            return true;
        }
        return false;
    }

    private void PlayCue(RuntimeContext context, RuntimeComponent component, string cueName, bool useDefault)
    {
        double speed = 1;
        bool loop;
        if (!useDefault)
        {
            if (!FindCue(component, cueName, out var fields) || fields is null) throw new SceneGraphRuntimeException("cue_missing", "Animation cue '" + cueName + "' is not configured.");
            if (fields.TryGetValue("speed", out var speedValue) && speedValue.ValueKind == JsonValueKind.Number) speed = speedValue.GetDouble();
            loop = fields.TryGetValue("loop", out var loopValue) && loopValue.ValueKind == JsonValueKind.True;
        }
        else loop = component.Flag("Loop");
        component.SetText("CurrentCue", cueName);
        component.SetFlag("Playing", true);
        component.SetFlag("Paused", false);
        component.SetNumber("CurrentTime", 0);
        component.State["cueSpeed"] = Math.Max(0.01, speed);
        component.State["cueLoop"] = loop;
        context.Emit(component, "OnPlayed", ("cue", cueName));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Play":
            {
                var cue = JsonHelpers.StrFrom(arguments, "cue");
                if (cue.Length == 0)
                {
                    if (string.IsNullOrEmpty(component.Text("DefaultAnimation"))) return JsonHelpers.Bool(false);
                    PlayCue(context, component, "Default", true);
                    return JsonHelpers.Bool(true);
                }
                if (!FindCue(component, cue, out _)) return JsonHelpers.Bool(false);
                PlayCue(context, component, cue, false);
                return JsonHelpers.Bool(true);
            }
            case "Stop":
                if (!component.Flag("Playing") && component.Text("CurrentCue").Length == 0) return JsonHelpers.Bool(false);
                component.SetFlag("Playing", false);
                component.SetFlag("Paused", false);
                component.SetNumber("CurrentTime", 0);
                component.SetText("CurrentCue", "");
                return JsonHelpers.Bool(true);
            case "Pause":
                if (!component.Flag("Playing") || component.Flag("Paused")) return JsonHelpers.Bool(false);
                component.SetFlag("Paused", true);
                context.Emit(component, "OnPaused");
                return JsonHelpers.Bool(true);
            case "Resume":
                if (!component.Flag("Playing") || !component.Flag("Paused")) return JsonHelpers.Bool(false);
                component.SetFlag("Paused", false);
                context.Emit(component, "OnResumed");
                return JsonHelpers.Bool(true);
            case "SetSpeed":
                component.SetNumber("Speed", JsonHelpers.NumberFrom(arguments, "speed", 1));
                return JsonHelpers.Bool(true);
            case "SetCue":
            {
                var cueName = JsonHelpers.StrFrom(arguments, "cue");
                if (cueName.Length == 0) return JsonHelpers.Bool(false);
                var cues = new List<Dictionary<string, object?>>();
                if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } existing)
                {
                    foreach (var entry in existing.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object) continue;
                        var name = entry.TryGetProperty("cueName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        if (string.Equals(name, cueName, StringComparison.OrdinalIgnoreCase)) continue;
                        cues.Add(entry.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.ToString(), StringComparer.Ordinal));
                    }
                }
                cues.Add(new Dictionary<string, object?>
                {
                    ["cueName"] = cueName,
                    ["animation"] = JsonHelpers.StrFrom(arguments, "animation"),
                    ["speed"] = JsonHelpers.NumberFrom(arguments, "speed", 1),
                    ["loop"] = JsonHelpers.BoolFrom(arguments, "loop")
                });
                component.Set("Cues", JsonSerializer.SerializeToElement(cues));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Playing") || component.Flag("Paused")) return;
        var cueSpeed = component.State.GetValueOrDefault("cueSpeed") is double s ? s : 1.0;
        var time = component.Number("CurrentTime") + deltaSeconds * Math.Max(0.01, component.Number("Speed")) * cueSpeed;
        var duration = component.Number("DefaultCueDuration") is var configured && configured > 0 ? configured : 1.0;
        if (time >= duration)
        {
            var loop = component.State.GetValueOrDefault("cueLoop") is true || component.Flag("Loop");
            if (loop)
            {
                component.SetNumber("CurrentTime", time % duration);
            }
            else
            {
                var cue = component.Text("CurrentCue");
                component.SetNumber("CurrentTime", duration);
                component.SetFlag("Playing", false);
                context.Emit(component, "OnCompleted", ("cue", cue));
            }
        }
        else component.SetNumber("CurrentTime", time);
    }
}

internal sealed class AnimationGraphBehaviour : ComponentBehaviour
{
    private sealed record Parameter(string Name, string Type, string Value);

    private static List<Parameter> Read(RuntimeComponent component)
    {
        var values = new List<Parameter>();
        if (component.Value("Parameters") is not { ValueKind: JsonValueKind.Array } array) return values;
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var name = entry.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
            var type = entry.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "Boolean" : "Boolean";
            var value = entry.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (name.Length > 0) values.Add(new Parameter(name, type, value));
        }
        return values;
    }

    private static void Write(RuntimeComponent component, List<Parameter> parameters) =>
        component.Set("Parameters", JsonSerializer.SerializeToElement(parameters.Select(item => new Dictionary<string, object?>
        {
            ["name"] = item.Name, ["type"] = item.Type, ["value"] = item.Value
        }).ToArray()));

    private bool Set(RuntimeContext context, RuntimeComponent component, string name, string type, string value)
    {
        var parameters = Read(component);
        var index = parameters.FindIndex(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        if (!string.Equals(parameters[index].Type, type, StringComparison.OrdinalIgnoreCase) && type != "Trigger") return false;
        parameters[index] = new Parameter(parameters[index].Name, parameters[index].Type, value);
        Write(component, parameters);
        context.Emit(component, "OnParameterChanged", ("name", parameters[index].Name));
        return true;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetBool":
                return JsonHelpers.Bool(Set(context, component, JsonHelpers.StrFrom(arguments, "name"), "Boolean", JsonHelpers.BoolFrom(arguments, "value") ? "true" : "false"));
            case "SetNumber":
                return JsonHelpers.Bool(Set(context, component, JsonHelpers.StrFrom(arguments, "name"), "Number", JsonHelpers.NumberFrom(arguments, "value").ToString(System.Globalization.CultureInfo.InvariantCulture)));
            case "Trigger":
            {
                var name = JsonHelpers.StrFrom(arguments, "name");
                if (!Set(context, component, name, "Trigger", "true")) return JsonHelpers.Bool(false);
                var parameters = Read(component);
                var index = parameters.FindIndex(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && string.Equals(parameters[index].Type, "Trigger", StringComparison.OrdinalIgnoreCase))
                {
                    parameters[index] = parameters[index] with { Value = "false" };
                    Write(component, parameters);
                }
                return JsonHelpers.Bool(true);
            }
            case "SetActive":
            {
                var active = JsonHelpers.BoolFrom(arguments, "active");
                if (component.Flag("Active") == active) return JsonHelpers.Bool(true);
                component.SetFlag("Active", active);
                context.Emit(component, active ? "OnGraphActivated" : "OnGraphDeactivated");
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class SoundBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.Set("ActiveCues", JsonHelpers.Arr(Array.Empty<string>()));
        component.SetFlag("IsPlaying", false);
        _ = context;
    }

    private static bool HasCue(RuntimeComponent component, string cueName)
    {
        if (cueName.Length == 0) return !string.IsNullOrEmpty(component.Text("SoundAsset"));
        if (component.Value("Cues") is not { ValueKind: JsonValueKind.Array } array) return false;
        return array.EnumerateArray().Any(entry => entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty("cueName", out var name) && name.ValueKind == JsonValueKind.String
            && string.Equals(name.GetString(), cueName, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> Active(RuntimeComponent component) => JsonHelpers.StringArray(component.Value("ActiveCues")).ToList();

    private static void SaveActive(RuntimeContext context, RuntimeComponent component, List<string> active)
    {
        component.Set("ActiveCues", JsonHelpers.Arr(active));
        component.SetFlag("IsPlaying", active.Count > 0);
        _ = context;
    }

    private static bool LoopOf(RuntimeComponent component, string cueName)
    {
        if (cueName.Length == 0) return component.Flag("Loop");
        if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } array)
            foreach (var entry in array.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("cueName", out var name)
                    && name.ValueKind == JsonValueKind.String && string.Equals(name.GetString(), cueName, StringComparison.OrdinalIgnoreCase))
                    return entry.TryGetProperty("loop", out var loop) && loop.ValueKind == JsonValueKind.True;
        return false;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Play":
            {
                var cue = JsonHelpers.StrFrom(arguments, "cue");
                if (!HasCue(component, cue)) return JsonHelpers.Bool(false);
                var label = cue.Length == 0 ? "Default" : cue;
                var active = Active(component);
                if (!active.Contains(label, StringComparer.OrdinalIgnoreCase)) active.Add(label);
                SaveActive(context, component, active);
                component.State["loop:" + label] = LoopOf(component, cue);
                context.Emit(component, "OnStarted", ("cue", label));
                return JsonHelpers.Bool(true);
            }
            case "Stop":
            {
                var cue = JsonHelpers.StrFrom(arguments, "cue");
                var label = cue.Length == 0 ? "" : cue;
                var active = Active(component);
                var removed = label.Length == 0 ? active.ToArray() : active.Where(item => string.Equals(item, label, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (removed.Length == 0) return JsonHelpers.Bool(false);
                foreach (var item in removed)
                {
                    active.RemoveAll(existing => string.Equals(existing, item, StringComparison.OrdinalIgnoreCase));
                    context.Emit(component, "OnStopped", ("cue", item));
                    if (component.State.GetValueOrDefault("loop:" + item) is not true)
                        context.Emit(component, "OnFinished", ("cue", item));
                }
                SaveActive(context, component, active);
                return JsonHelpers.Bool(true);
            }
            case "SetVolume":
                if (component.Instance.Properties is not null) component.SetNumber("Volume", JsonHelpers.NumberFrom(arguments, "volume", 1));
                return JsonHelpers.Bool(true);
            case "SetPitch":
                component.SetNumber("Pitch", JsonHelpers.NumberFrom(arguments, "pitch", 1));
                return JsonHelpers.Bool(true);
            case "SetCue":
            {
                var cueName = JsonHelpers.StrFrom(arguments, "cue");
                if (cueName.Length == 0) return JsonHelpers.Bool(false);
                var cues = new List<Dictionary<string, object?>>();
                if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } existing)
                {
                    foreach (var entry in existing.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object) continue;
                        var name = entry.TryGetProperty("cueName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        if (string.Equals(name, cueName, StringComparison.OrdinalIgnoreCase)) continue;
                        cues.Add(new Dictionary<string, object?>
                        {
                            ["cueName"] = name,
                            ["sound"] = entry.TryGetProperty("sound", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "",
                            ["volume"] = entry.TryGetProperty("volume", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 1.0,
                            ["pitch"] = entry.TryGetProperty("pitch", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 1.0,
                            ["loop"] = entry.TryGetProperty("loop", out var l) && l.ValueKind == JsonValueKind.True
                        });
                    }
                }
                cues.Add(new Dictionary<string, object?>
                {
                    ["cueName"] = cueName,
                    ["sound"] = JsonHelpers.StrFrom(arguments, "sound"),
                    ["volume"] = JsonHelpers.NumberFrom(arguments, "volume", 1),
                    ["pitch"] = JsonHelpers.NumberFrom(arguments, "pitch", 1),
                    ["loop"] = JsonHelpers.BoolFrom(arguments, "loop")
                });
                component.Set("Cues", JsonSerializer.SerializeToElement(cues));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class PgcAudioBehaviour : ComponentBehaviour
{
    private static bool SetParameter(RuntimeComponent component, string name, string? number, string? text)
    {
        var parameters = new List<Dictionary<string, object?>>();
        var found = false;
        if (component.Value("Parameters") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var entryName = entry.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                var numberValue = entry.TryGetProperty("number", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0.0;
                var textValue = entry.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
                if (string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    if (number is not null) numberValue = double.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
                    if (text is not null) textValue = text;
                }
                parameters.Add(new Dictionary<string, object?> { ["name"] = entryName, ["number"] = numberValue, ["text"] = textValue });
            }
        }
        if (!found) return false;
        component.Set("Parameters", JsonSerializer.SerializeToElement(parameters));
        return true;
    }

    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("IsPlaying", false);
        if (component.Flag("AutoPlay")) Invoke(context, component, "Play", new Dictionary<string, JsonElement>());
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Play":
                if (component.Flag("IsPlaying")) return JsonHelpers.Bool(false);
                component.SetFlag("IsPlaying", true);
                context.Emit(component, "OnStarted");
                return JsonHelpers.Bool(true);
            case "Stop":
                if (!component.Flag("IsPlaying")) return JsonHelpers.Bool(false);
                component.SetFlag("IsPlaying", false);
                context.Emit(component, "OnStopped");
                return JsonHelpers.Bool(true);
            case "SetNumberParameter":
            {
                var name = JsonHelpers.StrFrom(arguments, "name");
                var ok = SetParameter(component, name, JsonHelpers.NumberFrom(arguments, "value").ToString("R", System.Globalization.CultureInfo.InvariantCulture), null);
                if (ok) context.Emit(component, "OnParameterChanged", ("name", name));
                return JsonHelpers.Bool(ok);
            }
            case "SetTextParameter":
            {
                var name = JsonHelpers.StrFrom(arguments, "name");
                var ok = SetParameter(component, name, null, JsonHelpers.StrFrom(arguments, "value"));
                if (ok) context.Emit(component, "OnParameterChanged", ("name", name));
                return JsonHelpers.Bool(ok);
            }
            case "SetVolume":
                component.SetNumber("Volume", JsonHelpers.NumberFrom(arguments, "volume", 1));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class VisualEffectBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetText("ActiveCue", "");
        component.SetFlag("Active", false);
        if (component.Flag("AutoActivate") && !string.IsNullOrEmpty(component.Text("SystemAsset")))
        {
            component.SetFlag("Active", true);
            component.SetText("ActiveCue", "Default");
            component.State["remaining"] = component.Number("DefaultCueDuration") is var duration && duration > 0 ? duration : 1.5;
            context.Emit(component, "OnActivated", ("cue", "Default"));
        }
    }

    private static bool HasCue(RuntimeComponent component, string cue)
    {
        if (cue.Length == 0) return !string.IsNullOrEmpty(component.Text("SystemAsset"));
        if (component.Value("Cues") is not { ValueKind: JsonValueKind.Array } array) return false;
        return array.EnumerateArray().Any(entry => entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty("cueName", out var name) && name.ValueKind == JsonValueKind.String
            && string.Equals(name.GetString(), cue, StringComparison.OrdinalIgnoreCase));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Play":
            {
                var cue = JsonHelpers.StrFrom(arguments, "cue");
                if (!HasCue(component, cue)) return JsonHelpers.Bool(false);
                var label = cue.Length == 0 ? "Default" : cue;
                component.SetFlag("Active", true);
                component.SetText("ActiveCue", label);
                component.State["remaining"] = component.Number("DefaultCueDuration") is var duration && duration > 0 ? duration : 1.5;
                context.Emit(component, "OnActivated", ("cue", label));
                return JsonHelpers.Bool(true);
            }
            case "Stop":
            {
                var cue = JsonHelpers.StrFrom(arguments, "cue");
                if (!component.Flag("Active")) return JsonHelpers.Bool(false);
                if (cue.Length > 0 && !string.Equals(component.Text("ActiveCue"), cue, StringComparison.OrdinalIgnoreCase)) return JsonHelpers.Bool(false);
                var active = component.Text("ActiveCue");
                component.SetFlag("Active", false);
                component.State.Remove("remaining");
                component.SetText("ActiveCue", "");
                context.Emit(component, "OnStopped", ("cue", active));
                return JsonHelpers.Bool(true);
            }
            case "SetCue":
            {
                var cueName = JsonHelpers.StrFrom(arguments, "cue");
                if (cueName.Length == 0) return JsonHelpers.Bool(false);
                var cues = new List<Dictionary<string, object?>>();
                if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } existing)
                {
                    foreach (var entry in existing.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object) continue;
                        var name = entry.TryGetProperty("cueName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        if (string.Equals(name, cueName, StringComparison.OrdinalIgnoreCase)) continue;
                        cues.Add(new Dictionary<string, object?>
                        {
                            ["cueName"] = name,
                            ["system"] = entry.TryGetProperty("system", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "",
                            ["scale"] = entry.TryGetProperty("scale", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 1.0,
                            ["color"] = entry.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "#FFFFFFFF"
                        });
                    }
                }
                cues.Add(new Dictionary<string, object?>
                {
                    ["cueName"] = cueName,
                    ["system"] = JsonHelpers.StrFrom(arguments, "system"),
                    ["scale"] = JsonHelpers.NumberFrom(arguments, "scale", 1),
                    ["color"] = arguments.TryGetValue("color", out var color) ? color.GetString() ?? "#FFFFFFFF" : "#FFFFFFFF"
                });
                component.Set("Cues", JsonSerializer.SerializeToElement(cues));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Active")) return;
        if (!component.State.TryGetValue("remaining", out var value) || value is not double remaining)
        {
            if (component.Flag("Looping")) return;
            return;
        }
        remaining -= deltaSeconds;
        if (remaining <= 0)
        {
            if (component.Flag("Looping"))
            {
                component.State["remaining"] = component.Number("DefaultCueDuration") is var duration && duration > 0 ? duration : 1.5;
            }
            else
            {
                var cue = component.Text("ActiveCue");
                component.SetFlag("Active", false);
                component.SetText("ActiveCue", "");
                component.State.Remove("remaining");
                context.Emit(component, "OnCompleted", ("cue", cue));
            }
        }
        else component.State["remaining"] = remaining;
    }
}

internal sealed class ReticleBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Aiming", false);
        component.SetNumber("CurrentSpread", component.Number("HipSpread"));
        component.SetFlag("HitMarkerActive", false);
        component.State["hitMarkerRemaining"] = 0.0;
        _ = context;
    }

    private static void SetAiming(RuntimeContext context, RuntimeComponent component, bool aiming)
    {
        component.SetFlag("Aiming", aiming);
        SetSpread(context, component, aiming ? component.Number("AdsSpread") : component.Number("HipSpread"));
    }

    private static void SetSpread(RuntimeContext context, RuntimeComponent component, double pixels)
    {
        var value = Math.Clamp(pixels, 0, 400);
        if (Math.Abs(component.Number("CurrentSpread") - value) < 1e-9) return;
        component.SetNumber("CurrentSpread", value);
        context.Emit(component, "OnSpreadChanged", ("spread", value));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Show":
                if (component.Flag("Visible")) return JsonHelpers.Bool(false);
                component.SetFlag("Visible", true);
                context.Emit(component, "OnVisibilityChanged", ("visible", true));
                return JsonHelpers.Bool(true);
            case "Hide":
                if (!component.Flag("Visible")) return JsonHelpers.Bool(false);
                component.SetFlag("Visible", false);
                context.Emit(component, "OnVisibilityChanged", ("visible", false));
                return JsonHelpers.Bool(true);
            case "SetAiming":
                SetAiming(context, component, JsonHelpers.BoolFrom(arguments, "aiming"));
                return JsonHelpers.Bool(true);
            case "SetSpread":
                SetSpread(context, component, JsonHelpers.NumberFrom(arguments, "spread"));
                return JsonHelpers.Bool(true);
            case "ShowHitMarker":
                component.SetFlag("HitMarkerActive", true);
                component.State["hitMarkerRemaining"] = Math.Max(0, component.Number("HitMarkerDuration"));
                context.Emit(component, "OnHitMarker", ("critical", JsonHelpers.BoolFrom(arguments, "critical")));
                return JsonHelpers.Bool(true);
            case "SetColor":
                component.Set("Color", arguments.TryGetValue("color", out var color) ? color.CloneElement() : JsonHelpers.Str("#FFFFFFFF"));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("hitMarkerRemaining") is double remaining && remaining > 0)
        {
            remaining -= deltaSeconds;
            component.State["hitMarkerRemaining"] = remaining <= 0 ? 0.0 : remaining;
            if (remaining <= 0) component.SetFlag("HitMarkerActive", false);
        }
        var moving = context.ComponentsOf(component.Entity).Any(other =>
        {
            if (other.Definition.Id is not ("9to1.physics.body" or "9to1.character.movement")) return false;
            var velocity = other.Vector("Velocity");
            return Math.Abs(velocity.X) > 1 || Math.Abs(velocity.Y) > 1 || Math.Abs(velocity.Z) > 1;
        });
        var baseSpread = component.Flag("Aiming") ? component.Number("AdsSpread") : component.Number("HipSpread");
        SetSpread(context, component, baseSpread + (moving ? component.Number("MovementSpread") : 0));
    }
}

internal sealed class UiElementBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Rendered", false);
        _ = context;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Show":
                if (component.Flag("Visible")) return JsonHelpers.Bool(false);
                component.SetFlag("Visible", true);
                context.Emit(component, "OnShown");
                return JsonHelpers.Bool(true);
            case "Hide":
                if (!component.Flag("Visible")) return JsonHelpers.Bool(false);
                component.SetFlag("Visible", false);
                context.Emit(component, "OnHidden");
                return JsonHelpers.Bool(true);
            case "Toggle":
                if (component.Flag("Visible")) return Invoke(context, component, "Hide", arguments);
                return Invoke(context, component, "Show", arguments);
            case "SetDataContext":
                component.SetText("DataContext", JsonHelpers.StrFrom(arguments, "context"));
                context.Emit(component, "OnDataContextChanged", ("context", component.Text("DataContext")));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class CameraBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.State["recoil"] = (X: 0.0, Y: 0.0, Z: 0.0);
        component.State["shakeDuration"] = 0.0;
        component.SetVector("RecoilOffset", 0, 0, 0);
        component.SetNumber("ShakeIntensity", 0);
        component.SetNumber("ShakeRemaining", 0);
        UpdateFov(component);
        _ = context;
    }

    private static void UpdateFov(RuntimeComponent component)
    {
        var zoom = Math.Max(0.1, component.Number("Zoom"));
        var fov = component.Number("FieldOfView") / zoom;
        fov = Math.Clamp(fov, component.Number("MinimumFieldOfView"), component.Number("MaximumFieldOfView"));
        component.SetNumber("CurrentFieldOfView", fov);
    }

    private static (double X, double Y, double Z) StateRecoil(RuntimeComponent component) =>
        component.State.GetValueOrDefault("recoil") is (double x, double y, double z) ? (x, y, z) : (0, 0, 0);

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetZoom":
            {
                var zoom = Math.Clamp(JsonHelpers.NumberFrom(arguments, "zoom", 1), 0.1, 10);
                component.SetNumber("Zoom", zoom);
                UpdateFov(component);
                context.Emit(component, "OnZoomChanged", ("zoom", zoom));
                return JsonHelpers.Bool(true);
            }
            case "AddRecoil":
            {
                var (rx, ry, rz) = JsonHelpers.VecFrom(arguments, "recoil");
                var current = StateRecoil(component);
                var next = (current.X + rx, current.Y + ry, current.Z + rz);
                component.State["recoil"] = next;
                component.SetVector("RecoilOffset", next.Item1, next.Item2, next.Item3);
                context.Emit(component, "OnRecoilApplied", ("recoil", JsonHelpers.Vec(rx, ry, rz)));
                return JsonHelpers.Bool(true);
            }
            case "AddShake":
            {
                var intensity = Math.Max(0, JsonHelpers.NumberFrom(arguments, "intensity"));
                var duration = Math.Max(0, JsonHelpers.NumberFrom(arguments, "duration"));
                component.SetNumber("ShakeIntensity", intensity);
                component.SetNumber("ShakeRemaining", duration);
                component.State["shakeDuration"] = duration;
                context.Emit(component, "OnShakeStarted", ("intensity", intensity), ("duration", duration));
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
                component.Entity.Transform = component.Entity.Transform with { Rotation = new SceneGraphVector3(pitch, yaw, 0) };
                var transform = context.FindComponentByDefinition(component.Entity, "9to1.core.transform");
                if (transform is not null) transform.SetVector("Rotation", pitch, yaw, 0);
                return JsonHelpers.Bool(true);
            }
            case "SetFieldOfView":
                component.SetNumber("FieldOfView", JsonHelpers.NumberFrom(arguments, "degrees", 90));
                UpdateFov(component);
                return JsonHelpers.Bool(true);
            case "Reset":
                component.SetNumber("Zoom", 1);
                component.State["recoil"] = (0.0, 0.0, 0.0);
                component.SetVector("RecoilOffset", 0, 0, 0);
                component.SetNumber("ShakeIntensity", 0);
                component.SetNumber("ShakeRemaining", 0);
                component.State["shakeDuration"] = 0.0;
                UpdateFov(component);
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        var recoil = StateRecoil(component);
        var magnitude = Math.Sqrt(recoil.X * recoil.X + recoil.Y * recoil.Y + recoil.Z * recoil.Z);
        if (magnitude > 1e-9)
        {
            var recovery = Math.Max(0, component.Number("RecoilRecovery")) * deltaSeconds;
            if (recovery >= magnitude) recoil = (0, 0, 0);
            else
            {
                var scale = (magnitude - recovery) / magnitude;
                recoil = (recoil.X * scale, recoil.Y * scale, recoil.Z * scale);
            }
            component.State["recoil"] = recoil;
            component.SetVector("RecoilOffset", recoil.X, recoil.Y, recoil.Z);
        }
        var remaining = component.Number("ShakeRemaining");
        if (remaining > 0)
        {
            remaining -= deltaSeconds;
            if (remaining <= 0)
            {
                component.SetNumber("ShakeRemaining", 0);
                component.SetNumber("ShakeIntensity", 0);
                context.Emit(component, "OnShakeFinished");
            }
            else
            {
                var total = component.State.GetValueOrDefault("shakeDuration") is double duration && duration > 0 ? duration : remaining + deltaSeconds;
                component.SetNumber("ShakeRemaining", remaining);
                component.SetNumber("ShakeIntensity", component.Number("ShakeIntensity") * Math.Max(0, remaining / total));
            }
        }
    }
}

internal sealed class NetworkedIdentityBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        var id = component.Text("NetworkId");
        if (id.Length == 0) component.SetText("NetworkId", component.Entity.Id.Length > 12 ? component.Entity.Id[..12] : component.Entity.Id);
        var mode = component.Text("OwnershipMode");
        component.SetText("Authority", mode == "Server" ? "Server" : "OwningClient");
        _ = context;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "RequestOwnership":
                return Invoke(context, component, "SetAuthority", arguments);
            case "SetAuthority":
            {
                var peer = JsonHelpers.StrFrom(arguments, "peerId");
                if (peer.Length == 0) return JsonHelpers.Bool(false);
                component.SetText("Authority", peer);
                context.Emit(component, "OnAuthorityChanged", ("peerId", peer));
                return JsonHelpers.Bool(true);
            }
            case "ReleaseOwnership":
                component.SetText("Authority", "Server");
                context.Emit(component, "OnAuthorityChanged", ("peerId", "Server"));
                return JsonHelpers.Bool(true);
            case "IsLocallyControlled":
                return JsonHelpers.Bool(string.Equals(component.Text("Authority"), JsonHelpers.StrFrom(arguments, "peerId"), StringComparison.OrdinalIgnoreCase));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}
