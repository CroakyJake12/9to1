namespace HavenOS.Mail;

/// <summary>The native mail clients share the existing submission cap.
/// Server-specific limits can be smaller.</summary>
public static class MailAttachmentLimits
{
    public const long TotalBytes = 32L * 1024 * 1024;
    public const string LimitMessage = "Attachments exceed the 32 MiB submission limit.";

    public static bool IsFileName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name is not ("." or "..") && name.Length <= 255 &&
        name.IndexOfAny(['/', '\\']) < 0 && !name.Any(char.IsControl);
}
