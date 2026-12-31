using Haven.Core;

namespace Haven.Desktop.Views.Shell;

/// <summary>
/// Identifies the shell operation that owns an App launch. The policy is kept
/// free of Avalonia controls so every registered App route can be protected by
/// automated tests before the legacy launcher and presentation paths are removed.
/// </summary>
public enum HavenAppRouteKind
{
    BaseMode = 0,
    Go = 1,
    Dashboard = 2,
    Browse = 3,
    Plan = 4,
    Training = 5,
    ModeWorkspace = 6,
    Write = 7,
    Imagine = 8,
    Vision = 9,
    Automations = 10,
    Translate = 11,
    Terminal = 12,
    Play = 13,
    Mesh = 14,
    Spaces = 15,
    Maps = 16,
    Forms = 17,
    Files = 18,
    Dev = 19,
    Assistants = 20
}

/// <summary>Describes the concrete route and visible surface for an App.</summary>
public readonly record struct HavenAppRoute(HavenAppRouteKind Kind, HavenSurface Surface,
    string? DestinationPath = null);

/// <summary>Provides one exhaustive routing policy for built-in and user Apps.</summary>
public static class HavenAppRoutePolicy
{
    // Keep the old catalogue identity resolvable for pins, usage and saved links.
    // These identities were folded into their canonical owners and are no longer
    // standalone tiles in the Apps catalogue, but their stored IDs and aliases
    // remain resolvable for compatibility:
    //   - assistants/dashboard/study/tasks/translate -> Spaces/Haven (owner fold,
    //     16-18 October 2026).
    //   - browse (9to1 Haven super-app), chat (Spaces Chat), go, launcher, mesh
    //     (feature) and training (inside AI Studio) -> latest direct owner roster
    //     amendment, 2026-10-21.
    // Dev is deliberately NOT excluded: it is the canonical Build owner
    // (Dev/Sites/Stacks) and is projected once as "Build".
    public static bool IsDeprecatedStandalone(ModeDefinition app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Key.Trim().ToLowerInvariant() switch
        {
            "assistants" => true,
            "dashboard" => true,
            "study" => true,
            "tasks" => true,
            "translate" => true,
            "browse" => true,
            "chat" => true,
            "go" => true,
            "launcher" => true,
            "mesh" => true,
            "training" => true,
            _ => false
        };
    }

    public static HavenAppRoute Resolve(ModeDefinition app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var key = app.Key.Trim().ToLowerInvariant();

        return key switch
        {
            "go" => new(HavenAppRouteKind.Go, HavenSurface.Go),
            "dashboard" => new(HavenAppRouteKind.Dashboard, HavenSurface.Dashboard),
            "browse" or "browser" or "web" => new(HavenAppRouteKind.Browse, HavenSurface.Browse),
            "plan" => new(HavenAppRouteKind.Plan, HavenSurface.Plan),
            "connect" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Mail),
            "train" or "training" => new(HavenAppRouteKind.Training, HavenSurface.Training),
            "automations" => new(HavenAppRouteKind.Automations, HavenSurface.Automations),
            "terminal" => new(HavenAppRouteKind.Terminal, HavenSurface.Terminal),
            "imagine" => new(HavenAppRouteKind.Imagine, HavenSurface.Imagine),
            "write" => new(HavenAppRouteKind.Write, HavenSurface.Write),
            "canvas" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Canvas),
            "present" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Present),
            "data-spreadsheet" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Data),
            "data-database" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Data),
            "data" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Data),
            "vision" => new(HavenAppRouteKind.Vision, HavenSurface.Vision),
            "play" => new(HavenAppRouteKind.Play, HavenSurface.Play),
            "studio" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Studio),
            "translate" => new(HavenAppRouteKind.Translate, HavenSurface.Translate),
            "mesh" => new(HavenAppRouteKind.Mesh, HavenSurface.Mesh),
            "spaces" => new(HavenAppRouteKind.Spaces, HavenSurface.Spaces),
            "assistants" => new(HavenAppRouteKind.Spaces, HavenSurface.Spaces, "assistants"),
            "dev" => new(HavenAppRouteKind.Dev, HavenSurface.Studio),
            "games" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Studio),
            "boards" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Boards),
            "maps" => new(HavenAppRouteKind.Maps, HavenSurface.Maps),
            "forms" => new(HavenAppRouteKind.Forms, HavenSurface.Forms),
            "files" => new(HavenAppRouteKind.Files, HavenSurface.Files),
            "wave" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Wave),
            "motion" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Motion),
            "flow" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Flow),
            "cards" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Cards),
            "launcher" => new(HavenAppRouteKind.ModeWorkspace, HavenSurface.Launcher),
            _ => new(HavenAppRouteKind.BaseMode, SurfaceFor(app.BaseMode))
        };
    }

    private static HavenSurface SurfaceFor(HavenMode mode) => mode switch
    {
        HavenMode.Study => HavenSurface.Study,
        HavenMode.Tasks => HavenSurface.Tasks,
        HavenMode.Studio => HavenSurface.Studio,
        _ => HavenSurface.Chat
    };
}
