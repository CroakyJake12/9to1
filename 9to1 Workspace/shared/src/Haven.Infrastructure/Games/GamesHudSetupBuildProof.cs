using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Haven.Application.Games;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Haven.Infrastructure.Games;

/// <summary>Actual non-running, offline compilation of one saved game in an
/// isolated directory. Source selection/consent stays with the owning caller.
/// No original game file, Home journal or SDK/package profile is modified.</summary>
public sealed record GamesHudSetupBuildProof(string AssemblySha256, string ReceiptSha256,
    string PackageSha256, string SignerSha256, string SignatureSha256, string CompanionText, string RuntimeManifestText)
{
    public static bool HasInstalledReleaseTrust => GamesPrivateHudInstallFeed.HasReleaseTrust;

    public static async Task<GamesHudSetupBuildProof> CompileAsync(string projectFile, string revisedProject,
        string originalProjectRoot, string engineProjectText, string rootScript, string action, IReadOnlyDictionary<string, string> approvedCsharpSources,
        CancellationToken cancellationToken)
    {
        if (projectFile.Contains('/') || GodotDiagnostics.SafeProjectRelativePath(projectFile) != projectFile
            || !projectFile.EndsWith(".csproj", StringComparison.Ordinal) || approvedCsharpSources.Count is 0 or > 62
            || !approvedCsharpSources.TryGetValue(rootScript, out var rootText)
            || !ValidAction(action))
            throw new InvalidDataException("Choose a saved C# scene action from this game project.");
        GamesPrivateHudInstallFeed.DemandAllowedProjectRoot(originalProjectRoot);
        DemandFiniteReviewCompilerProject(revisedProject);
        var className = Path.GetFileNameWithoutExtension(rootScript);
        DemandExplicitAction(rootText, className, action);

        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(TimeSpan.FromSeconds(75));
        var token = time.Token;
        var dotnet = GamesCsharpBuildRunner.FindDotNet()
            ?? throw new InvalidDataException(GamesCsharpBuildRunner.DotnetUnavailable);
        using var runtime = GamesPrivateHudInstallFeed.CaptureInstalled();
        var signed = runtime.ReleaseEvidence!;
        var templates = runtime.ReadInstalledStarter(); // exact signed companion and manifest, never a starter game/root script
        var companion = Decode(templates.ReadMember(GamesSavedHudPlayDeclaration.CompanionPath));
        const string runtimeManifest = "Hud/9to1-game-hud-runtime.sha256";
        var manifest = Decode(templates.ReadMember(runtimeManifest));

        var scratch = Directory.CreateTempSubdirectory("9to1-hud-check-");
        try
        {
            var stage = Directory.CreateDirectory(Path.Combine(scratch.FullName, "project")).FullName;
            var recorded = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, content) in approvedCsharpSources)
            {
                token.ThrowIfCancellationRequested();
                if (GodotDiagnostics.SafeProjectRelativePath(path) != path || !path.EndsWith(".cs", StringComparison.Ordinal)
                    || path.Split('/').Any(part => part.StartsWith('.')) || path == GamesSavedHudPlayDeclaration.CompanionPath)
                    throw new InvalidDataException("A game script is outside the supported original C# source set.");
                Put(path, content);
            }
            Put(projectFile, revisedProject);
            Put("project.godot", engineProjectText);
            Put(GamesSavedHudPlayDeclaration.CompanionPath, companion);
            Put(runtimeManifest, manifest);
            var start = GamesCsharpBuildRunner.Prepare(dotnet, stage, projectFile);
            runtime.ApplyToBuild(start);
            start.ArgumentList.Add("-p:DebugSymbols=false");
            start.ArgumentList.Add("-p:DebugType=None");
            start.ArgumentList.Add("-p:PathMap=" + stage + "=/_/GamesHudReview");
            using var slot = await GamesCsharpBuildRunner.AcquireSetupBuildSlotAsync(token).ConfigureAwait(false);
            await runtime.PrepareReleaseBuildAsync(new(), dotnet, start, scratch.FullName, null, token).ConfigureAwait(false);
            runtime.DemandCurrent();
            await RunAsync(start, token).ConfigureAwait(false);
            runtime.DemandCurrent();
            var output = Path.Combine(stage, ".godot", "mono", "temp", "bin", "Debug");
            if (!Directory.Exists(output))
                throw new IOException("The reviewed C# game did not produce a managed game assembly.");
            // The exact build that validates the typed action must also
            // produce the digest input required by ordinary Games Play.
            var outputManifest = Path.Combine(output, Path.GetFileName(runtimeManifest));
            using (var copied = File.OpenRead(outputManifest))
            {
                if (copied.Length != new UTF8Encoding(false, true).GetByteCount(manifest)
                    || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(copied)),
                        recorded[runtimeManifest], StringComparison.Ordinal))
                    throw new InvalidDataException("The reviewed C# build did not copy the exact HUD runtime manifest.");
            }
            var candidates = Directory.EnumerateFiles(output, "*.dll", SearchOption.TopDirectoryOnly).Take(129).ToArray();
            if (candidates.Length > 128) throw new InvalidDataException("The reviewed C# game output is ambiguous.");
            var matches = candidates.Where(path => HasOwnedRootAction(path, className)).Take(2).ToArray();
            if (matches is not [var assembly]) throw new InvalidDataException("The compiled saved root C# script does not register the typed HUD action.");
            var assemblyDigest = Digest(File.ReadAllBytes(assembly));
            var receipt = Digest(JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, projectFile, rootScript, action, inputs = recorded,
                package = signed.PackageSha, signer = signed.SignerSha, signature = signed.SignatureSha,
                assembly = assemblyDigest
            }));
            return new(assemblyDigest, receipt, signed.PackageSha, signed.SignerSha, signed.SignatureSha, companion, manifest);

            void Put(string relative, string text)
            {
                var encoded = new UTF8Encoding(false, true).GetBytes(text);
                if (encoded.Length == 0 || encoded.Length > 64 * 1024 + 1024 || text.Contains('\0'))
                    throw new InvalidDataException("A reviewed game source is not bounded text.");
                if (!recorded.TryAdd(relative, Digest(encoded)))
                    throw new InvalidDataException("The reviewed C# project contains duplicate source paths.");
                var path = Path.Combine(stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                stream.Write(encoded);
            }
        }
        finally
        {
            try { scratch.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // It is not sufficient for the project to lack <Target/>. MSBuild
    // property injection can select a compiler, extension or custom target.
    // The pre-review compiler accepts only these ordinary C# scaffold settings
    // and the exact generated package/manifest declarations.
    private static void DemandFiniteReviewCompilerProject(string projectText)
    {
        using var reader = XmlReader.Create(new StringReader(projectText), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 66560
        });
        var root = XDocument.Load(reader).Root;
        if (root is null || root.Name != "Project" || root.Attributes().Count() != 1
            || (string?)root.Attribute("Sdk") != "Godot.NET.Sdk/4.7.2"
            || root.Elements().Any(x => x.HasAttributes || x.Name != "PropertyGroup" && x.Name != "ItemGroup"))
            throw new InvalidDataException("The game uses custom C# build settings. Review it in Build before installing a HUD.");
        var properties = new HashSet<string>(StringComparer.Ordinal);
        var items = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in root.Elements())
        {
            foreach (var element in group.Elements())
            {
                if (element.HasElements || element.Name.Namespace != XNamespace.None)
                    throw new InvalidDataException("The game uses a custom C# build extension.");
                var key = element.Name.LocalName;
                if (group.Name == "PropertyGroup")
                {
                    var value = element.Value.Trim();
                    var valid = key switch
                    {
                        "TargetFramework" => value == "net10.0",
                        "AssemblyName" or "RootNamespace" => GamesCsharpProjectScaffold.IsAssemblyName(value),
                        "EnableDynamicLoading" or "CopyLocalLockFileAssemblies" => value == "true",
                        "Nullable" or "ImplicitUsings" => value is "enable" or "disable",
                        _ => false
                    };
                    if (element.HasAttributes || !valid || !properties.Add(key))
                        throw new InvalidDataException("The saved C# game uses settings outside the isolated HUD review.");
                    continue;
                }
                var itemKey = key == "None" && element.Attribute("Remove") is not null
                    ? "None.Remove" : key;
                var accepted = itemKey switch
                {
                    "None.Remove" => element.Attributes().Count() == 1
                        && !items.Contains("None")
                        && (string?)element.Attribute("Remove") == "Hud/9to1-game-hud-runtime.sha256",
                    "PackageReference" => element.Attributes().Count() == 2
                        && (string?)element.Attribute("Include") == "NineToOne.Games.CuiHud.Runtime"
                        && (string?)element.Attribute("Version") == "[0.1.0-preview.2]",
                    "None" => items.Contains("None.Remove") && element.Attributes().Count() == 3
                        && (string?)element.Attribute("Include") == "Hud/9to1-game-hud-runtime.sha256"
                        && (string?)element.Attribute("CopyToOutputDirectory") == "PreserveNewest"
                        && (string?)element.Attribute("TargetPath") == "9to1-game-hud-runtime.sha256",
                    _ => false
                };
                if (element.Value.Length != 0 || !accepted || !items.Add(itemKey))
                    throw new InvalidDataException("The C# game requests a dependency or build item outside the installed HUD.");
            }
        }
        if (!properties.Contains("TargetFramework") || !properties.Contains("CopyLocalLockFileAssemblies") || items.Count != 3)
            throw new InvalidDataException("The reviewed C# project does not contain the exact HUD build declarations.");
    }

    private static bool ValidAction(string action) => action is { Length: > 0 and <= 64 }
        && action.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static void DemandExplicitAction(string source, string className, string action)
    {
        var syntax = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
        var classes = syntax.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(type => type.Identifier.ValueText == className).Take(2).ToArray();
        if (classes is not [var type])
            throw new InvalidDataException("The saved C# script must declare the scene action’s one root class.");
        var constants = type.Members.OfType<FieldDeclarationSyntax>()
            .Where(field => field.Modifiers.Any(token => token.IsKind(SyntaxKind.ConstKeyword))
                && field.Declaration.Type.ToString() == "string")
            .SelectMany(field => field.Declaration.Variables)
            .Where(variable => variable.Initializer?.Value is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText == action)
            .Select(variable => variable.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        if (type.Members.OfType<MethodDeclarationSyntax>().Count(method => method.Identifier.ValueText == "TryGetHudCapability"
            && (method.DescendantNodes().OfType<LiteralExpressionSyntax>().Any(literal =>
                    literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText == action)
                || method.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id => constants.Contains(id.Identifier.ValueText)))) != 1)
            throw new InvalidDataException("Enter a named action explicitly registered by TryGetHudCapability in the scene’s saved C# script.");
    }

    private static bool HasOwnedRootAction(string path, string className)
    {
        using var file = File.OpenRead(path);
        if (file.Length is 0 or > 32 * 1024 * 1024) return false;
        try
        {
            using var pe = new PEReader(file);
            if (!pe.HasMetadata) return false;
            var mr = pe.GetMetadataReader();
            var contract = mr.TypeDefinitions.Where(handle =>
            {
                var type = mr.GetTypeDefinition(handle);
                return mr.GetString(type.Namespace) == "NineToOne.Games.CuiHud"
                    && mr.GetString(type.Name) == "IGameCuiHudCapabilities";
            }).Take(2).ToArray();
            if (contract is not [var required]) return false;
            return mr.TypeDefinitions.Select(mr.GetTypeDefinition).Count(type =>
                mr.GetString(type.Name) == className
                && type.GetInterfaceImplementations().Select(mr.GetInterfaceImplementation).Any(item => item.Interface == (EntityHandle)required)
                && type.GetMethods().Select(mr.GetMethodDefinition).Any(method =>
                    mr.GetString(method.Name).EndsWith("TryGetHudCapability", StringComparison.Ordinal) && method.RelativeVirtualAddress != 0)) == 1;
        }
        catch (BadImageFormatException) { return false; }
    }

    private static async Task RunAsync(ProcessStartInfo start, CancellationToken token)
    {
        using var process = Process.Start(start) ?? throw new IOException("The isolated C# setup check could not start.");
        using var cancel = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var stdout = DrainAsync(process.StandardOutput, token);
        var stderr = DrainAsync(process.StandardError, token);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidDataException("The saved C# game could not compile with this HUD. Correct the game script in Build, then review it again.");
    }

    private static async Task DrainAsync(StreamReader stream, CancellationToken token)
    {
        var buffer = new char[2048];
        while (await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) != 0) { }
    }

    private static string Decode(byte[] body) => new UTF8Encoding(false, true).GetString(body);
    private static string Digest(byte[] body) => Convert.ToHexStringLower(SHA256.HashData(body));
}
