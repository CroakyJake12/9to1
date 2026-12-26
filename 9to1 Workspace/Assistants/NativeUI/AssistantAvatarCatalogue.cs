namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Product labels for existing canonical HavenIconCatalog keys. These
/// packaged line icons are preferences, never files, remote URLs or resource grants.</summary>
internal static class AssistantAvatarCatalogue
{
    internal sealed record Choice(string Key, string Label, string Description);
    internal static readonly IReadOnlyList<Choice> Choices = Array.AsReadOnly(new[]
    {
        new Choice("chat", "Conversation", "A thoughtful everyday companion"),
        new Choice("study", "Learning", "Study, explain and explore"),
        new Choice("code", "Code", "Build and understand software"),
        new Choice("target", "Focus", "Keep a clear goal in view"),
        new Choice("palette", "Creative", "Ideas, design and expression"),
        new Choice("tasks", "Planning", "Organise work and next steps"),
        new Choice("rocket", "Discovery", "Explore a new direction"),
        new Choice("browse", "Research", "Connect ideas and information"),
        new Choice("notes", "Writing", "Shape and refine your words"),
        new Choice("calendar", "Calendar", "Make time for what matters"),
        new Choice("cpu", "Technical", "Understand systems and details"),
        new Choice("vision", "Perspective", "Look closely and notice more")
    });
    internal static readonly string[] Colours = ["Sea", "Iris", "Amber", "Coral", "Mint", "Sky", "Rose", "Pear"];
    internal static readonly string[] Faces = ["Smile", "Wink", "Glasses", "Curious", "Calm", "Joy"];

    // Only the two small indices are stored. A custom photo uses a separate
    // opaque id resolved by the local profile, never a path or network URI.
    internal static string Dot(int colour, int face) => $"dot-{colour}-{face}";
    internal static bool TryDot(string? key, out int colour, out int face)
    {
        colour = face = 0;
        if (key is not { Length: 7 } || !key.StartsWith("dot-", StringComparison.Ordinal) ||
            key[5] != '-' || (uint)(key[4] - '0') >= Colours.Length || (uint)(key[6] - '0') >= Faces.Length)
            return false;
        colour = key[4] - '0'; face = key[6] - '0';
        return true;
    }

    internal static string DisplayKey(string? saved, string? seed = null)
    {
        if (!string.IsNullOrWhiteSpace(saved)) return saved;
        // A name gives even unsaved assistants a stable preview, across restarts.
        uint value = 17;
        foreach (var c in seed ?? "") value = unchecked(value * 31 + c);
        return Dot((int)(value % (uint)Colours.Length), (int)((value / 13) % (uint)Faces.Length));
    }
    internal static string Label(string? key) =>
        TryDot(key, out var colour, out var face) ? Colours[colour] + " · " + Faces[face] :
        key?.StartsWith("photo-", StringComparison.Ordinal) == true ? "Custom image" :
        Choices.FirstOrDefault(choice => choice.Key == key)?.Label ?? "Assistant avatar";
    internal static bool IsListed(string? saved) => string.IsNullOrWhiteSpace(saved) ||
        TryDot(saved, out _, out _) || Choices.Any(choice => choice.Key == saved);
}
