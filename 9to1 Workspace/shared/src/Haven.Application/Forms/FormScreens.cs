using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Core.Forms;

namespace Haven.Application;

/// <summary>Versioned entry and completion copy travels with the canonical form.
/// This non-answer component never participates in the field or marking order.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FormScreens(bool ShowWelcome = true, string Introduction = "", string BeginLabel = "Begin",
    string Completion = "Thank you for your response.", bool ReturnToAttempts = false)
{
    private const string Type = "9to1.forms.screens.v1";
    public string Schema => Type;

    private static FormComponent? Component(FormProject project) => project.Components.SingleOrDefault(item =>
        item.Kind == FormComponentKind.RichText && item.Configuration.TryGetProperty(nameof(Schema), out var schema)
        && schema.ValueKind == JsonValueKind.String && schema.GetString() == Type);

    public static int OtherComponentCount(FormProject project) => project.Components.Count - (Component(project) is null ? 0 : 1);

    public static FormScreens Read(FormProject project)
    {
        if (Component(project) is not { } component) return new();
        if (component.ChildFieldIDs.Count != 0 || component.AssetID is not null ||
            project.Pages.Any(page => page.Children.Any(child => child.ID == component.ComponentID)))
            throw new InvalidDataException("Welcome and Finish cannot own answer fields.");
        var screens = component.Configuration.Deserialize<FormScreens>() ?? throw new InvalidDataException();
        screens.Validate();
        return screens;
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(BeginLabel) || BeginLabel.Length > 80 ||
            Introduction is null or { Length: > 8192 } || string.IsNullOrWhiteSpace(Completion) || Completion.Length > 8192)
            throw new InvalidDataException("Check the Welcome and Finish content.");
    }

    internal FormProject Apply(FormProject project, DateTimeOffset now)
    {
        Validate();
        if (now < project.ModifiedAt) throw new InvalidOperationException("RevisionConflict");
        _ = Read(project);
        var data = JsonSerializer.SerializeToElement(this);
        var existing = Component(project);
        var components = existing is null
            ? project.Components.Append(new FormComponent(Guid.NewGuid(), FormComponentKind.RichText, new(), [], data))
            : project.Components.Select(item => item.ComponentID == existing.ComponentID
                ? item with { Configuration = data, Revision = checked(item.Revision + 1) } : item);
        return FormProjectCodec.Capture(project with
        {
            Components = components.ToArray(), ModifiedAt = now, Revision = checked(project.Revision + 1)
        });
    }
}
