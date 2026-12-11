using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Haven.Application.Games;

/// <summary>
/// Exact proposed source changes, not authority to write them. The Files owner
/// must still hold the original four-file footprint, the signed installed
/// runtime and the compiled same-root action evidence for Home's one review.
/// </summary>
public sealed record GamesHudExistingProjectEdit(string ProjectText, string SceneText,
    IReadOnlyList<GamesHudRecoveryFileEffect> Effects)
{
    public static GamesHudExistingProjectEdit Prepare(GodotSceneDocument scene, GamesSavedHudPlayDeclaration attachment,
        string projectFile, string originalProjectText, string reviewedRootScript, string companionSha, string runtimeManifestSha,
        Guid setupOperationId)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(attachment);
        if (setupOperationId == Guid.Empty || attachment.SetupOperationId is not null && attachment.SetupOperationId != setupOperationId
            || projectFile.Contains('/') || GodotDiagnostics.SafeProjectRelativePath(projectFile) != projectFile
            || !projectFile.EndsWith(".csproj", StringComparison.Ordinal)
            || companionSha != GamesSavedHudPlayDeclaration.CompanionSha256
            || runtimeManifestSha != GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256
            || attachment.RuntimeManifestSha256 != runtimeManifestSha)
            throw new InvalidDataException("Use the original C# game project and the installed HUD runtime.");
        var proposedProject = UpdateProject(originalProjectText);
        var proposedScene = scene.DraftReviewedHudAttachment(attachment with { SetupOperationId = setupOperationId }, reviewedRootScript);
        var effects = GamesHudAttachmentRecoveryShape.ClosedFootprint(projectFile, scene.SceneRelativePath,
            companionSha, runtimeManifestSha, Sha(originalProjectText), Sha(proposedProject),
            Sha(scene.SourceText), Sha(proposedScene));
        return new(proposedProject, proposedScene, effects);
    }

    private static string UpdateProject(string text)
    {
        if (text.Length is 0 or > 65536 || text.Contains('\0'))
            throw new InvalidDataException("The saved C# project is empty or too large to review.");
        using var reader = new StringReader(text);
        using var xml = XmlReader.Create(reader, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        });
        var project = XDocument.Load(xml, LoadOptions.PreserveWhitespace).Root;
        if (project is null || project.Name != "Project" || (string?)project.Attribute("Sdk") != "Godot.NET.Sdk/4.7.2"
            || project.Attributes().Any(a => a.Name != "Sdk")
            || project.Descendants("TargetFramework").ToArray() is not [var tfm] || tfm.Value.Trim() != "net10.0"
            || tfm.Parent?.Name != "PropertyGroup" || tfm.Parent.HasAttributes || tfm.HasAttributes
            || project.Descendants().Any(x => x.Name.LocalName is "Import" or "UsingTask" or "Target" or "Choose"
                or "TargetFrameworks" or "PackageReference" or "PackageDownload" or "ProjectReference"
                or "RestoreSources" or "RestoreConfigFile" or "RestoreAdditionalProjectSources"
                or "EnableDefaultItems" or "EnableDefaultCompileItems" or "EnableDefaultNoneItems"
                or "DefaultItemExcludes" or "CopyLocalLockFileAssemblies"))
            throw new InvalidDataException("HUD setup supports a simple C# .NET 10 game project with its original offline SDK. No existing project files were changed.");
        if (project.Descendants().Any(x => x.Name.LocalName is "Compile" or "None"
            && x.Attributes().Any(a => a.Name.LocalName is "Include" or "Remove" or "Update")))
            throw new InvalidDataException("HUD setup cannot safely change a project that overrides its C# or asset file list.");

        // Append an exact group into the validated source; keep all original
        // comments and formatting. Ambiguous/comment lookalike closings refuse.
        var end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (end < 0 || text[(end + "</Project>".Length)..].Any(x => !char.IsWhiteSpace(x)))
            throw new InvalidDataException("The saved C# project needs one canonical closing Project tag.");
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var addition = string.Join(eol,
            "", "  <PropertyGroup>", "    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>",
            "  </PropertyGroup>", "  <ItemGroup>",
            "    <PackageReference Include=\"NineToOne.Games.CuiHud.Runtime\" Version=\"[0.1.0-preview.2]\" />",
            "    <None Remove=\"Hud/9to1-game-hud-runtime.sha256\" />",
            "    <None Include=\"Hud/9to1-game-hud-runtime.sha256\" CopyToOutputDirectory=\"PreserveNewest\" TargetPath=\"9to1-game-hud-runtime.sha256\" />",
            "  </ItemGroup>", "");
        var updated = text.Insert(end, addition);
        using var newReader = XmlReader.Create(new StringReader(updated), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 66560
        });
        var verified = XDocument.Load(newReader).Root;
        if (verified?.Elements("ItemGroup").LastOrDefault()?.Element("PackageReference")?.Attribute("Version")?.Value
            != "[0.1.0-preview.2]")
            throw new InvalidDataException("The proposed HUD setup could not be represented in this C# project.");
        return updated;
    }

    private static string Sha(string body) =>
        Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(body)));
}
