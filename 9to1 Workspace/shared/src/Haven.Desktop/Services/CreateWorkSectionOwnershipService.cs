using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Product-side ownership declarations for the Create and Work
/// sections. Existing product, experience, capability and authority owners are
/// registered through the canonical SectionOwnership service and every named item
/// resolves to an existing registered owner. The section declarations are
/// applied once per product V10 runtime boot, after the Build and Organise
/// declarations from R-0007/R-0011, and audited before the runtime is
/// published to product services.</summary>
internal static class CreateWorkSectionOwnershipService
{
    internal static readonly SectionAuthorityDeclaration CreateDeclaration = new(
        "s4.C.e",
        "Create",
        [
            new SectionOwnedItem("product", "product.create.frame", "F-INFO"),
            new SectionOwnedItem("product", "product.create.wave", "F-INFO"),
            new SectionOwnedItem("product", "product.create.motion", "F-INFO"),
            new SectionOwnedItem("product", "product.create.sculpt", "F-INFO"),
            new SectionOwnedItem("experience", "experience.create.candidates", "F-PLAT"),
            new SectionOwnedItem("capability", "capability.create.candidate", "F-INFO"),
            new SectionOwnedItem("authority", "authority.create.output", "F-TRUST")
        ],
        CompetingCapabilities: ["capability.create.existing"]);

    internal static readonly SectionAuthorityDeclaration WorkDeclaration = new(
        "s4.C.f",
        "Work",
        [
            new SectionOwnedItem("product", "product.work.write", "F-INFO"),
            new SectionOwnedItem("product", "product.work.present", "F-INFO"),
            new SectionOwnedItem("product", "product.work.boards", "F-INFO"),
            new SectionOwnedItem("product", "product.work.canvas", "F-INFO"),
            new SectionOwnedItem("product", "product.work.flow", "F-INFO"),
            new SectionOwnedItem("product", "product.work.decks", "F-INFO"),
            new SectionOwnedItem("product", "product.work.forms", "F-INFO"),
            new SectionOwnedItem("experience", "experience.work.selected-content", "F-PLAT"),
            new SectionOwnedItem("capability", "capability.work.content", "F-INFO"),
            new SectionOwnedItem("authority", "authority.work.edit", "F-TRUST")
        ],
        CompetingCapabilities: ["capability.work.existing"]);

    internal static async Task<IReadOnlyList<SectionAuthorityAuditResult>> EnsureOnRuntimeAsync(
        V10Runtime runtime, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        // R-0016 integrates with the R-0007/R-0011 section declarations on
        // this same runtime before publishing Create and Work ownership.
        var build = await runtime.SectionOwnership.InspectSectionAsync(
            BuildSectionOwnershipService.Declaration.SectionId, runtime.OwnerContext, token).ConfigureAwait(false);
        var organise = await runtime.SectionOwnership.InspectSectionAsync(
            OrganiseSectionOwnershipService.Declaration.SectionId, runtime.OwnerContext, token).ConfigureAwait(false);
        if (!build.Valid || !organise.Valid)
            throw new InvalidOperationException(
                "The Create and Work section ownership declarations require the valid Build and Organise declarations on the same runtime.");

        var results = new List<SectionAuthorityAuditResult>();
        results.Add(await EnsureSectionAsync(runtime, CreateDeclaration, "create", "capability.create.candidate",
            "capability.create.existing", token).ConfigureAwait(false));
        results.Add(await EnsureSectionAsync(runtime, WorkDeclaration, "work", "capability.work.content",
            "capability.work.existing", token).ConfigureAwait(false));
        return results;
    }

    private static async Task<SectionAuthorityAuditResult> EnsureSectionAsync(V10Runtime runtime,
        SectionAuthorityDeclaration declaration, string prefix, string capability, string competing,
        CancellationToken token)
    {
        await RegisterExistingCapabilityOwnerAsync(runtime, capability, prefix, token).ConfigureAwait(false);
        await RegisterExistingCapabilityOwnerAsync(runtime, competing, prefix, token).ConfigureAwait(false);
        foreach (var item in declaration.NamedItems.Where(item => item.Kind != "capability"))
        {
            await runtime.SectionOwnership.RegisterOwnerAsync(item, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        var result = await runtime.SectionOwnership.AuditSectionAsync(declaration, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        if (!result.Valid)
            throw new InvalidOperationException(
                $"The {declaration.SectionName} section ownership declaration is invalid: " + result.Message);
        return result;
    }

    private static Task RegisterExistingCapabilityOwnerAsync(V10Runtime runtime, string capabilityId,
        string prefix, CancellationToken token) =>
        runtime.Ownership.RegisterAsync(new CapabilityDescriptor
        {
            CapabilityId = capabilityId,
            Version = V10Runtime.RuntimeVersion,
            Owner = "F-INFO",
            Provider = $"haven-{prefix}",
            Consumers = ["F-PLAT", "F-INFO"],
            EntryPoints = [capabilityId],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
            BackendMatrix = ["in-process"],
            Description = $"Existing {prefix} section capability owner declaration for {capabilityId}."
        }, runtime.OwnerContext, token);

    public static async Task<SectionAuthorityAuditResult> InspectAsync(V10FoundationService foundation,
        bool work, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(foundation);
        var runtime = await foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var sectionId = work ? WorkDeclaration.SectionId : CreateDeclaration.SectionId;
        return await runtime.SectionOwnership.InspectSectionAsync(sectionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
