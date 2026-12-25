using System.Collections.Concurrent;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Thread-scoped document state with idempotent incremental patch application.</summary>
public sealed partial class GenUiInstanceStore
{
    private readonly ConcurrentDictionary<Guid, InstanceState> _instances = new();

    public event EventHandler<GenUiDocument>? DocumentChanged;

    public void Register(GenUiDocument document)
    {
        GenerativeUiContractValidator.ValidateAndThrow(document);
        var id = document.Origin.InstanceId;
        while (true)
        {
            if (!_instances.TryGetValue(id, out var existing))
            {
                if (_instances.TryAdd(id, new InstanceState(document))) break;
                continue;
            }
            // Reserve the exact state used by original mutation commits. Public
            // update callbacks already own this gate; no inverse namespace lock.
            lock (existing.Gate)
            {
                if (!_instances.TryGetValue(id, out var current) || !ReferenceEquals(current, existing)) continue;
                if (existing.Document.Origin.ThreadId != document.Origin.ThreadId)
                    throw new InvalidOperationException("An instance ID cannot move between threads.");
                if (_instances.TryUpdate(id, new InstanceState(document), existing)) break;
            }
        }
        DocumentChanged?.Invoke(this, document);
    }

    public GenUiDocument? TryGet(Guid instanceId) =>
        _instances.TryGetValue(instanceId, out var state) ? state.Document : null;

    public IReadOnlyList<GenUiDocument> GetForThread(Guid threadId) =>
        _instances.Values.Select(state => state.Document)
            .Where(document => document.Origin.ThreadId == threadId)
            .OrderBy(document => document.UpdatedAt)
            .ToArray();

    public Task ApplyResultAsync(GenUiActionResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Patches is null) throw new InvalidOperationException("Action result patches are required.");
        if (result.Patches.Count > 100) throw new InvalidOperationException("An action result exceeds the patch batch limit.");
        if (result.Status != GenUiActionStatus.Completed && result.Patches.Count > 0 && !IsFailureDisplayOnly(result))
            throw new InvalidOperationException("A non-completed action cannot mutate generated UI state.");
        if (result.Patches.Any(patch => patch.InstanceId != result.Origin.InstanceId || patch.PatchId == Guid.Empty))
            throw new InvalidOperationException("Action result patches must target the originating instance and have stable IDs.");
        ApplyPatchesAtomically(result.Patches);
        return Task.CompletedTask;
    }

    /// <summary>A failed result may only show its exact safe summary in an existing passive status display.</summary>
    public bool IsFailureDisplayOnly(GenUiActionResult result)
    {
        if (result.Status != GenUiActionStatus.Failed || result.Patches.Count != 1 ||
            result.Summary.Length > 4096 || !_instances.TryGetValue(result.Origin.InstanceId, out var instance)) return false;
        lock (instance.Gate)
        {
            var patch = result.Patches[0];
            if (patch.Operation != GenUiPatchOperation.Replace || patch.Path != "text" ||
                patch.Value is not { ValueKind: JsonValueKind.String } value || value.GetString() != result.Summary) return false;
            var component = FindDisplay(instance.Document.Root, patch.TargetId);
            return component is { ComponentType: "HavenStatus", Actions.Count: 0, Children.Count: 0 };
        }
    }

    private static GenUiComponent? FindDisplay(GenUiComponent component, string id) =>
        component.ComponentId == id ? component : component.Children.Select(child => FindDisplay(child, id)).FirstOrDefault(found => found is not null);

    public bool ApplyPatch(GenUiStatePatch patch)
    {
        if (!_instances.TryGetValue(patch.InstanceId, out var instance))
            throw new InvalidOperationException($"GenUI instance '{patch.InstanceId}' is not registered.");
        lock (instance.Gate)
        {
            if (instance.AppliedPatches.Contains(patch.PatchId)) return false;
            var document = patch.TargetId.Equals("state", StringComparison.Ordinal)
                ? PatchState(instance.Document, patch)
                : PatchComponent(instance.Document, patch);
            GenerativeUiContractValidator.ValidateAndThrow(document);
            instance.Document = document with { UpdatedAt = patch.Timestamp };
            instance.AppliedPatches.Add(patch.PatchId);
        }
        DocumentChanged?.Invoke(this, instance.Document);
        return true;
    }

    /// <summary>Applies a validated document mutation once, committing its ID only after success.</summary>
    public bool ApplyDocumentChange(Guid changeId, Guid instanceId, Func<GenUiDocument, GenUiDocument> update, DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (changeId == Guid.Empty) throw new InvalidOperationException("A change ID is required.");
        if (!_instances.TryGetValue(instanceId, out var instance))
            throw new InvalidOperationException($"GenUI instance '{instanceId}' is not registered.");

        GenUiDocument changed;
        lock (instance.Gate)
        {
            if (instance.AppliedChanges.Contains(changeId)) return false;
            var candidate = update(instance.Document) ?? throw new InvalidOperationException("A document change cannot return null.");
            candidate = candidate with { UpdatedAt = timestamp };
            GenerativeUiContractValidator.ValidateAndThrow(candidate);
            instance.Document = candidate;
            instance.AppliedChanges.Add(changeId);
            changed = candidate;
        }
        DocumentChanged?.Invoke(this, changed);
        return true;
    }

    public IReadOnlyList<bool> ApplyPatchesAtomically(IReadOnlyList<GenUiStatePatch> patches)
    {
        if (patches.Count == 0) return [];
        var instanceId = patches[0].InstanceId;
        if (patches.Any(patch => patch.InstanceId != instanceId))
            throw new InvalidOperationException("An atomic GenUI patch batch cannot span multiple instances.");
        if (!_instances.TryGetValue(instanceId, out var instance))
            throw new InvalidOperationException($"GenUI instance '{instanceId}' is not registered.");

        GenUiDocument? changed = null;
        bool[] results;
        lock (instance.Gate)
        {
            var staged = instance.Document;
            var stagedIds = new HashSet<Guid>(instance.AppliedPatches);
            results = new bool[patches.Count];
            for (var i = 0; i < patches.Count; i++)
            {
                var patch = patches[i];
                if (!stagedIds.Add(patch.PatchId)) continue;
                staged = patch.TargetId.Equals("state", StringComparison.Ordinal)
                    ? PatchState(staged, patch)
                    : PatchComponent(staged, patch);
                GenerativeUiContractValidator.ValidateAndThrow(staged);
                staged = staged with { UpdatedAt = patch.Timestamp };
                results[i] = true;
            }

            if (results.Any(value => value))
            {
                instance.Document = staged;
                instance.AppliedPatches.Clear();
                instance.AppliedPatches.UnionWith(stagedIds);
                changed = staged;
            }
        }
        if (changed is not null) DocumentChanged?.Invoke(this, changed);
        return results;
    }
    public bool Remove(Guid instanceId)
    {
        while (_instances.TryGetValue(instanceId, out var existing))
        {
            lock (existing.Gate)
                if (((ICollection<KeyValuePair<Guid, InstanceState>>)_instances).Remove(new(instanceId, existing))) return true;
        }
        return false;
    }

    private static GenUiDocument PatchState(GenUiDocument document, GenUiStatePatch patch)
    {
        var state = new Dictionary<string, JsonElement>(document.State, StringComparer.Ordinal);
        ApplyValue(state, patch.Path, patch);
        return document with { State = state };
    }

    private static GenUiDocument PatchComponent(GenUiDocument document, GenUiStatePatch patch)
    {
        var found = false;
        GenUiComponent Visit(GenUiComponent component)
        {
            if (component.ComponentId.Equals(patch.TargetId, StringComparison.Ordinal))
            {
                found = true;
                if (patch.Path.Equals("children", StringComparison.Ordinal))
                {
                    component = PatchChildren(component, patch);
                }
                else
                {
                    var properties = new Dictionary<string, JsonElement>(component.Properties, StringComparer.Ordinal);
                    ApplyValue(properties, patch.Path, patch);
                    component = component with { Properties = properties };
                }
            }
            return component with { Children = component.Children.Select(Visit).ToArray() };
        }

        var root = Visit(document.Root);
        if (!found) throw new InvalidOperationException($"Patch target component '{patch.TargetId}' does not exist.");
        return document with { Root = root };
    }

    private static GenUiComponent PatchChildren(GenUiComponent component, GenUiStatePatch patch)
    {
        var value = patch.Value ?? throw new InvalidOperationException("A children patch requires a component payload.");
        switch (patch.Operation)
        {
            case GenUiPatchOperation.Append:
                var appended = JsonSerializer.Deserialize<GenUiComponent>(value.GetRawText())
                    ?? throw new InvalidOperationException("The appended component is invalid.");
                return component with { Children = [.. component.Children, appended] };
            case GenUiPatchOperation.Replace when value.ValueKind == JsonValueKind.Array:
                var replacement = JsonSerializer.Deserialize<GenUiComponent[]>(value.GetRawText())
                    ?? throw new InvalidOperationException("The replacement children are invalid.");
                return component with { Children = replacement };
            default:
                throw new InvalidOperationException($"Unsupported children patch operation '{patch.Operation}'.");
        }
    }

    private static void ApplyValue(Dictionary<string, JsonElement> values, string key, GenUiStatePatch patch)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Patch path is required.");
        switch (patch.Operation)
        {
            case GenUiPatchOperation.Remove:
                values.Remove(key);
                break;
            case GenUiPatchOperation.Add when values.ContainsKey(key):
                throw new InvalidOperationException($"Patch cannot add existing path '{key}'.");
            case GenUiPatchOperation.Add or GenUiPatchOperation.Replace:
                values[key] = patch.Value ?? JsonSerializer.SerializeToElement<object?>(null);
                break;
            case GenUiPatchOperation.Append:
                var items = values.TryGetValue(key, out var current) && current.ValueKind == JsonValueKind.Array
                    ? current.EnumerateArray().Select(item => item.Clone()).ToList()
                    : [];
                items.Add((patch.Value ?? JsonSerializer.SerializeToElement<object?>(null)).Clone());
                values[key] = JsonSerializer.SerializeToElement(items);
                break;
        }
    }

    private sealed class InstanceState(GenUiDocument document)
    {
        public object Gate { get; } = new();
        public HashSet<Guid> AppliedPatches { get; } = [];
        public HashSet<Guid> AppliedChanges { get; } = [];
        public GenUiDocument Document { get; set; } = document;
    }
}
