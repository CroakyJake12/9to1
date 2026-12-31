namespace Haven.Desktop.Services;

public sealed record BlitzPreferences(string Mode = "Off", string Annotations = "Ask", bool VirtualKeyboard = false)
{
    public bool IsValid() => Mode is "On" or "View Only" or "Off" && Annotations is "Ask" or "Allow" or "Block";
}
