namespace NineToOne.V10.Contracts;

/// <summary>Shared 9UI motion primitives reused by Games and other 9to1 interfaces.
/// The primitives are canonical shared behaviour; implementing them must not
/// redesign the Haven shell.</summary>
public sealed record MotionPrimitiveRequest(
    string Primitive = "overlay-transition",
    bool RenderingBackendSupportsCompositing = true,
    bool ReducedMotion = false);

public sealed record MotionPrimitiveView(
    string PrimitiveId,
    bool ProvidedByNineUi,
    bool Reusable,
    bool UsesExistingMotionPrimitive,
    bool RedesignsHavenShell,
    IReadOnlyList<string> SupportedInterfaces,
    bool SupportsNavigationTransitionsInOtherInterfaces,
    bool SupportsReverse,
    bool SupportsStopBeforeFinish,
    bool UsesCompositedOpacityAndTranslation,
    bool UsesCompositedOpacity,
    bool UsesCompositedTranslation,
    bool RenderingBackendSupportsCompositing,
    bool AvoidsAvoidableFrameDrops,
    bool AvoidsFullWorkspaceFadeForMinorControlChange,
    bool RemovesNonessentialSpatialMotionWhenReduced,
    bool PreservesAllInteractionsWhenReduced,
    string Message,
    DateTimeOffset At);
