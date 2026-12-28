using CakeOS.Cui;
using CakeOS.Cui.Language;

namespace Haven.Desktop.Views.Pages.Chat;

public static class ChatPermissionCardCuiDocument
{
    public const string ResourceName = "Haven.Desktop.Chat.PermissionCard.cui";

    public static CuiDocument Load()
    {
        var assembly = typeof(ChatPermissionCardCuiDocument).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded permission card CUI resource '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return new CuiRichParser().Parse(reader.ReadToEnd(), "ChatPermissionCard.cui");
    }
}
