using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>One original composition for the canonical Space Builder page.
/// The caller still owns the actual profile/Space admission, navigation,
/// activation, publication, preparation and retirement. This factory is not a
/// substitute for those checks and never creates a second registry or owner.</summary>
internal static class SpaceBuilderPageFactory
{
    internal static SpaceBuilderPage AcquireConfigured(IServiceProvider services,
        SpaceRegistry registry, SpaceDefinition admittedSpace, ICuiSceneReadiness readiness,
        Func<Task, bool>? queueBack, Action<SpaceBuilderPage> retainOriginal,
        SpaceBuilderExpertSection? initialExpertSection = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(admittedSpace);
        ArgumentNullException.ThrowIfNull(readiness);
        ArgumentNullException.ThrowIfNull(retainOriginal);
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(services.GetRequiredService<SpaceRegistry>(), registry))
            throw new UnauthorizedAccessException("Space Builder requires the same original Space registry.");
        if (admittedSpace.Id == Guid.Empty || admittedSpace.IsArchived || admittedSpace.IsBuiltIn ||
            admittedSpace.Origin != SpaceOrigin.UserCreated)
            throw new InvalidOperationException("Only an admitted active user-created Space has an editable builder.");

        var extensions = services.GetService<ExtensionManager>();
        var page = new SpaceBuilderPage(registry, admittedSpace.Id, readiness, queueBack, extensions, initialExpertSection);
        // This is the caller's ORIGINAL retained cohort, not a factory-owned
        // lifetime. Capture the physical page before owner-binding callbacks.
        retainOriginal(page);
        var source = services.GetRequiredService<OriginalSpaceRequestPolicySource>();
        page.BindOriginalBoardsContextSource(source);
        page.BindOriginalFilesContextSource(source);
        page.BindOriginalActivationValidator(new OriginalSpaceDraftActivationValidator(services, registry));
        return page;
    }
}
