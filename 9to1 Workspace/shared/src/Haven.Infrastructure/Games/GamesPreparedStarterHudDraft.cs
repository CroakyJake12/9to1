using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Haven.Application.Games;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Games;

/// <summary>Qualified prepared-project attachment: attach only the proven starter label and
/// typed dismiss capability. No setup, project registration, package writes, generic
/// capability discovery, project edits or disk saves happen here.</summary>
public sealed class GamesPreparedStarterHudDraft : IDisposable
{
    public static bool IsPreparedReviewEnabled => GamesPrivateCleanHudRuntime.Enabled || GamesPrivateHudInstallFeed.HasReleaseTrust;
    public const string Asset = "Hud/Starter.cui";
    private const string PreparedProject = "GamesHudStarter.csproj";
    private const string ExpectedMarkup = """
        <Cui>
          <Actions><Action Name="Invoke" Command="game.hud.dismiss" Parameter="{Binding GamePayload}"/></Actions>
          <Container Type="Canvas" Background="Transparent">
            <Container Type="Vertical Stack" Position="50,50" Width="132" Height="40">
              <Button id="game-command" Text="Close HUD" Width="132" Height="40" Background="#FF0020AF" Action="Invoke"/>
            </Container>
          </Container>
        </Cui>
        """;

    private readonly SafeFileHandle _root;
    private readonly GamesPrivateHudInstallFeed _feed;
    private readonly Dictionary<string, (LinuxOriginalDownloadIdentity Identity, string Digest, int Limit)> _pins = new(StringComparer.Ordinal);
    private int _applied;
    public string ProjectRoot { get; }
    public string ScenePath { get; }
    public string AssetLabel { get; }
    public string SourceDigest { get; }
    public string Draft { get; }

    private GamesPreparedStarterHudDraft(SafeFileHandle root, string project, string scenePath, string sceneSha, bool usePrivateCanary)
    {
        _root = root; ProjectRoot = project; ScenePath = scenePath; SourceDigest = sceneSha;
        Capture("project.godot", GamesPrivateCleanHudRuntime.GameConfigSha, 64 * 1024);
        Capture(PreparedProject, GamesPrivateHudInstallFeed.PreparedProjectSha(usePrivateCanary), 64 * 1024);
        Capture("StarterGame.cs", GamesPrivateCleanHudRuntime.StarterGameSha, 64 * 1024);
        Capture(GamesSavedHudPlayDeclaration.CompanionPath, GamesSavedHudPlayDeclaration.CompanionSha256, 64 * 1024);
        Capture(GamesPrivateCleanHudRuntime.SavedRuntimeManifest, GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, 8 * 1024);
        var scene = Decode(Capture(scenePath, sceneSha, GodotSceneDocument.MaximumSourceBytes + 3));
        var hud = Decode(Capture(Asset, expected: null, GamesSavedHudPlayDeclaration.MaximumAssetBytes));
        AssetLabel = ReadOnlyQualifiedLabel(hud);
        Draft = GodotSceneDocument.Parse(project, scenePath, scene).DraftPreparedStarterHud(
            new(Asset, _pins[Asset].Digest, "hud.dismiss", GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256));
        _feed = GamesPrivateHudInstallFeed.CaptureForReviewedStarter(usePrivateCanary);
    }

    public static Task<GamesPreparedStarterHudDraft> ReviewAsync(GodotProjectSnapshot project, GodotSourceSnapshot scene,
        string selectedPath, CancellationToken token) => Task.Run(() =>
    {
        if (!IsPreparedReviewEnabled || !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || project.Truncated || selectedPath != Asset
            || GodotDiagnostics.SafeProjectRelativePath(scene.RelativePath) != scene.RelativePath
            || project.Files.Count(f => f.RelativePath == scene.RelativePath && f.Kind == GodotFileKind.Scene) != 1
            || project.Files.Count(f => f.RelativePath == selectedPath) != 1
            || project.Files.Count(f => f.RelativePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) != 1
            || project.Files.Any(f => f.RelativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && f.RelativePath is not ("StarterGame.cs" or GamesSavedHudPlayDeclaration.CompanionPath)))
            throw new InvalidDataException("This attachment is available for saved HUDs in the prepared Linux starter project.");
        token.ThrowIfCancellationRequested();
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root));
        SafeFileHandle? root = null;
        try
        {
            root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(normalized, mutable: false);
            var result = new GamesPreparedStarterHudDraft(root, normalized, scene.RelativePath, scene.Sha256, GamesPrivateCleanHudRuntime.Enabled);
            root = null;
            if (token.IsCancellationRequested) { result.Dispose(); token.ThrowIfCancellationRequested(); }
            return result;
        }
        catch (System.ComponentModel.Win32Exception error)
        { throw new IOException("This project does not have the prepared HUD setup. No files were changed.", error); }
        finally { root?.Dispose(); }
    }, token);

    public async Task<string> ApplyReviewOnceAsync(string projectRoot, string scenePath, string currentSha, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _applied, 1) != 0 || projectRoot != ProjectRoot
            || scenePath != ScenePath || currentSha != SourceDigest)
            throw new InvalidDataException("The scene or HUD review changed. Review the attachment again.");
        await DemandStillCurrentAsync(token).ConfigureAwait(false);
        return Draft;
    }

    /// <summary>Can verify a consumed review for the ordinary exact scene Save. Never grants another draft effect.</summary>
    public Task DemandStillCurrentAsync(CancellationToken token) => Task.Run(() =>
    {
        _feed.DemandCurrent();
        foreach (var pin in _pins)
        {
            token.ThrowIfCancellationRequested();
            var read = Observe(pin.Key, pin.Value.Digest, pin.Value.Limit);
            if (!read.Identity.SameReadVersion(pin.Value.Identity))
                throw new InvalidDataException("A saved scene or HUD dependency changed. Review the attachment again.");
        }
    }, token);

    private byte[] Capture(string relative, string? expected, int limit)
    {
        var item = Observe(relative, expected, limit);
        _pins.Add(relative, (item.Identity, item.Digest, limit));
        return item.Bytes;
    }

    private (LinuxOriginalDownloadIdentity Identity, string Digest, byte[] Bytes) Observe(string relative, string? expected, int limit)
    {
        LinuxOriginalDownloadPaths.DemandPath(_root, ProjectRoot, directory: true);
        using var fd = LinuxOriginalDownloadPaths.OpenAt(_root, relative, 0x80000UL | 0x800UL);
        var first = LinuxOriginalDownloadPaths.ReadIdentity(fd);
        if (!first.IsRegular || first.Links != 1 || first.Size is 0 || first.Size > (ulong)limit)
            throw new InvalidDataException("The saved HUD setup is incomplete or contains an unsupported file.");
        using var input = new FileStream(fd, FileAccess.Read);
        var bytes = new byte[(int)first.Size];
        input.ReadExactly(bytes);
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (input.ReadByte() != -1 || !first.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(fd))
            || expected is not null && digest != expected)
            throw new InvalidDataException("The scene or prepared HUD setup changed on disk. No files were changed.");
        LinuxOriginalDownloadPaths.DemandPath(fd, Path.Combine(ProjectRoot, relative), directory: false);
        LinuxOriginalDownloadPaths.DemandPath(_root, ProjectRoot, directory: true);
        return (first, digest, bytes);
    }

    private static string Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> body = bytes;
        if (body.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) body = body[3..];
        return new UTF8Encoding(false, true).GetString(body);
    }

    private static string ReadOnlyQualifiedLabel(string text)
    {
        // Conformance check for the exact already qualified starter, not a second
        // renderer or a general-purpose CUI/action validator. Only button text varies.
        static XElement ParseRoot(string value)
        {
            using var data = new StringReader(value);
            using var reader = XmlReader.Create(data, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true,
                MaxCharactersInDocument = GamesSavedHudPlayDeclaration.MaximumAssetBytes
            });
            return XDocument.Load(reader).Root
                ?? throw new InvalidDataException("The saved starter HUD needs a CUI root.");
        }
        var actual = ParseRoot(text);
        var expected = ParseRoot(ExpectedMarkup);
        var buttons = actual.Descendants("Button").ToArray();
        var label = buttons.Length == 1 ? (string?)buttons[0].Attribute("Text") : null;
        if (label is not { Length: > 0 and <= 28 } || string.IsNullOrWhiteSpace(label)
            || label.Any(c => char.IsControl(c) || c is '{' or '}' or '<' or '>'))
            throw new InvalidDataException("Use one short plain-text label on the starter HUD button.");
        buttons[0].SetAttributeValue("Text", "Close HUD");
        if (!XNode.DeepEquals(actual, expected))
            throw new InvalidDataException("The saved HUD uses features beyond the prepared starter. Only its button label can change here.");
        return label;
    }
    public void Dispose() { try { _feed.Dispose(); } finally { _root.Dispose(); } }
}
