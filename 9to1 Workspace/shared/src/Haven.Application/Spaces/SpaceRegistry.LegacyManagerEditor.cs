namespace Haven.Application;

/// <summary>Only the seven legacy manager editor fields, never whole Space,
/// membership, capability, resource or share replacement.</summary>
public sealed record SpaceLegacyManagerEditorFields(string Name, string Description, string? ModelName,
    string Instructions, SpaceThinkingMode ThinkingMode, IReadOnlyList<SpaceExamplePair> ExamplePairs,
    SpaceGeneratedSurface? GeneratedSurface);

public sealed partial class SpaceRegistry
{
    /// <summary>Bounded compatibility for the still-supported native built-in
    /// and generated-surface editor only. The ordinary editable Space uses
    /// SaveDraftAsync and ActivateDraftAsync instead. Never replace an existing
    /// saved Builder draft, and never weaken the canonical activation validator.</summary>
    public Task<SpaceDefinition> SaveObservedLegacyManagerFieldsAsync(Guid id, SpaceLegacyManagerEditorFields fields,
        long expectedSpaceRevision, long expectedDraftRevision, long expectedActiveRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(fields.ExamplePairs);
        var examples = fields.ExamplePairs.ToArray();
        return MutateSpaceAsync(id, (current, spaces) =>
        {
            if (current.Revision != expectedSpaceRevision)
                throw new SpaceRevisionConflictException(id, expectedSpaceRevision, current.Revision);
            if (current.DraftConfigurationRevision != expectedDraftRevision)
                throw new SpaceDraftRevisionConflictException(id, expectedDraftRevision, current.DraftConfigurationRevision);
            if (current.ActiveConfigurationRevision != expectedActiveRevision || current.DraftConfiguration is not null)
                throw new InvalidOperationException("The active version or saved Builder draft changed. Reload without replacing the draft.");
            if (current.IsArchived) throw new InvalidOperationException("Restore this Space before editing it.");
            if (current.Shares?.Count > 0)
                throw new InvalidOperationException("Shared Space changes need validation through their owning services.");
            if (!current.IsBuiltIn && current.GeneratedSurface is null && fields.GeneratedSurface is null)
                throw new InvalidOperationException("Use Save draft and Activate for ordinary Space configuration.");
            var name = current.IsBuiltIn ? current.Name : NormalizeName(fields.Name);
            if (!current.IsBuiltIn) EnsureUniqueName(spaces, name, id);
            // Preserve the legacy built-in protections from UpdateAsync. No
            // other authored fields are copied from an outdated client record.
            return current with
            {
                Name = name,
                Description = current.IsBuiltIn ? current.Description : fields.Description,
                Instructions = current.IsBuiltIn ? current.Instructions : fields.Instructions,
                ThinkingMode = current.IsBuiltIn ? current.ThinkingMode : fields.ThinkingMode,
                ModelName = fields.ModelName,
                ExamplePairs = examples,
                GeneratedSurface = fields.GeneratedSurface,
                UpdatedAt = _clock()
            };
        }, cancellationToken);
    }
}
