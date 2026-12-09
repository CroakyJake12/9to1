using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Haven.Application.Games;

public enum GodotCsharpExportLiteralKind { Boolean, Int32, String }
public sealed record GodotCsharpExportLiteral(string Name, GodotCsharpExportLiteralKind Kind,
    string DefaultGodotLiteral, string? ExistingGodotLiteral, bool? BooleanValue, int? IntegerValue, string? StringValue);

public sealed partial class GodotSceneDocument
{
    /// <summary>Lists narrow, source-declared candidates for one attached C#
    /// script. No assembly is loaded, and no compile, editor code or game runs.
    /// The original-workspace caller must retain and re-read the exact script
    /// and scene witnesses across async work; this is not engine acceptance.</summary>
    public ImmutableArray<GodotCsharpExportLiteral> InspectLocalCsharpExportLiterals(string current,
        GodotSceneNodeIdentity identity, GodotSourceSnapshot attachedScript)
    {
        var node = DemandCurrent(current, identity);
        var scriptBytes = DemandGameplaySnapshot(attachedScript, ".cs", "attached C# script");
        if (scriptBytes > 256 * 1024 || attachedScript.RelativePath != node.ScriptPath
            || node.Type is not ("Node" or "Node2D" or "Node3D")
            || node.Property("script") is not { } assignment
            || node.Properties.Count(property => property.Name == "script") != 1)
            throw new InvalidDataException("Select a plain local node with one unchanged C# script attached.");

        // A locally typed child inside an instance still is not independently
        // owned. Check the complete declared path before admitting an override.
        for (var parent = node; ; parent = GetNode(parent.Parent!))
        {
            var declaration = _nodeSections[parent.NodePath];
            if (!parent.IsEditable || parent.Type is null || declaration.Attributes.ContainsKey("instance")
                || declaration.Attributes.ContainsKey("instance_placeholder") || declaration.Attributes.ContainsKey("owner"))
                throw new InvalidDataException("Inherited or instanced scene entities cannot use these overrides.");
            if (parent.Parent is null) break;
            if (!_nodeSections.TryGetValue(parent.Parent, out var ancestor) || ancestor.Header.Number >= declaration.Header.Number)
                throw new InvalidDataException("The selected object's original parent chain is ambiguous.");
        }

        var syntax = CSharpSyntaxTree.ParseText(attachedScript.Text);
        if (syntax.GetDiagnostics().Any(item => item.Severity == DiagnosticSeverity.Error))
            throw new InvalidDataException("The attached script does not have supported C# syntax.");
        var unit = syntax.GetCompilationUnitRoot();
        var members = unit.Members;
        if (members.Count == 1 && members[0] is BaseNamespaceDeclarationSyntax ns)
            members = ns.Members;
        var className = Path.GetFileNameWithoutExtension(attachedScript.RelativePath);
        if (unit.ContainsDirectives || members.Count != 1 || members[0] is not ClassDeclarationSyntax declarationClass
            || declarationClass.Identifier.Text != className || declarationClass.TypeParameterList is not null
            || declarationClass.Modifiers.Count != 2
            || !declarationClass.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword))
            || !declarationClass.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PublicKeyword))
            || declarationClass.BaseList?.Types.Count != 1
            || declarationClass.BaseList.Types[0].Type.ToString() != "global::Godot." + node.Type)
            throw new InvalidDataException("This source-only inspector needs one matching public partial script with an explicitly qualified Godot base.");

        var exports = ImmutableArray.CreateBuilder<GodotCsharpExportLiteral>();
        foreach (var property in declarationClass.Members.OfType<PropertyDeclarationSyntax>())
        {
            var name = property.Identifier.Text;
            if (name.Length is < 1 or > 128 || !char.IsAsciiLetterUpper(name[0]) || !name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
                || property.Modifiers.Count != 1 || !property.Modifiers[0].IsKind(SyntaxKind.PublicKeyword)
                || property.AttributeLists.Count != 1 || property.AttributeLists[0].Target is not null
                || property.AttributeLists[0].Attributes.Count != 1 || property.AttributeLists[0].Attributes[0] is not { ArgumentList: null } attribute
                || attribute.Name.ToString() is not ("global::Godot.Export" or "global::Godot.ExportAttribute")
                || property.AccessorList?.Accessors.Count != 2
                || !property.AccessorList.Accessors.All(accessor => accessor.Modifiers.Count == 0
                    && accessor.AttributeLists.Count == 0 && accessor.Body is null && accessor.ExpressionBody is null
                    && !accessor.SemicolonToken.IsMissing)
                || !property.AccessorList.Accessors.Any(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
                || !property.AccessorList.Accessors.Any(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration))
                || property.Initializer?.Value is not LiteralExpressionSyntax initial)
                continue;
            var candidate = (property.Type.ToString(), initial.Token.Value) switch
            {
                ("bool", bool boolean) when initial.IsKind(SyntaxKind.TrueLiteralExpression)
                    || initial.IsKind(SyntaxKind.FalseLiteralExpression) => (GodotCsharpExportLiteralKind.Boolean, boolean ? "true" : "false"),
                ("int", int integer) when initial.IsKind(SyntaxKind.NumericLiteralExpression) => (GodotCsharpExportLiteralKind.Int32, integer.ToString(CultureInfo.InvariantCulture)),
                ("string", string text) when initial.IsKind(SyntaxKind.StringLiteralExpression) && ValidExportString(text) => (GodotCsharpExportLiteralKind.String, Quoted(text)),
                _ => ((GodotCsharpExportLiteralKind Kind, string Literal)?)null
            };
            if (candidate is not { } allowed) continue;
            if (declarationClass.Members.OfType<PropertyDeclarationSyntax>().Count(member => member.Identifier.ValueText == name) != 1)
                throw new InvalidDataException("More than one property has the same exported name.");
            var saved = node.Properties.Where(existing => existing.Name == name).ToArray();
            if (saved.Length > 1) throw new InvalidDataException("More than one scene override has the same property name.");
            if (saved.FirstOrDefault() is { } existing && (!ExistingExportLiteralMatches(existing, allowed.Item1)
                || existing.ValueSpan.Start <= assignment.ValueSpan.End))
                continue; // Preserve unsupported/bound literals without exposing an editor.
            var present = saved.FirstOrDefault();
            exports.Add(new(name, allowed.Item1, allowed.Item2, present?.RawValue,
                allowed.Item1 == GodotCsharpExportLiteralKind.Boolean ? present?.Boolean ?? (bool)initial.Token.Value! : null,
                allowed.Item1 == GodotCsharpExportLiteralKind.Int32 ? present is null ? (int)initial.Token.Value!
                    : int.Parse(present.RawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : null,
                allowed.Item1 == GodotCsharpExportLiteralKind.String ? present?.Text ?? (string)initial.Token.Value! : null));
        }
        return exports.ToImmutable();
    }

    /// <summary>Applies one typed literal to the document draft. Re-inspects
    /// the exact supplied script instead of trusting an externally built descriptor.</summary>
    public string ApplyLocalCsharpExportLiteral(string current, GodotSceneNodeIdentity identity,
        GodotSourceSnapshot attachedScript, string name, object value)
    {
        var export = InspectLocalCsharpExportLiterals(current, identity, attachedScript)
            .SingleOrDefault(item => item.Name == name)
            ?? throw new InvalidDataException("The selected C# export is not a supported literal.");
        var literal = (export.Kind, value) switch
        {
            (GodotCsharpExportLiteralKind.Boolean, bool boolean) => boolean ? "true" : "false",
            (GodotCsharpExportLiteralKind.Int32, int integer) => integer.ToString(CultureInfo.InvariantCulture),
            (GodotCsharpExportLiteralKind.String, string text) when ValidExportString(text) => Quoted(text),
            _ => throw new InvalidDataException("The value does not match the declared C# export type.")
        };
        var node = GetNode(identity.NodePath);
        if (node.Property(name) is { } existing)
            return existing.RawValue == literal ? current : Replace(current, [(existing.ValueSpan, literal)]);
        // Godot needs the script installed before deserialising its overrides.
        // Insert directly after the complete original script property line.
        var assignment = node.Property("script")!;
        var line = Lines(SourceText).Single(item => item.Number == assignment.SourceLine);
        if (assignment.ValueSpan.End > line.ContentEnd)
            throw new InvalidDataException("A multiline script assignment cannot admit a new override.");
        var ending = SourceText[line.ContentEnd..line.End];
        var addition = ending.Length == 0 ? PreferredNewline() + name + " = " + literal
            : name + " = " + literal + ending;
        return Replace(current, [(new(line.End, 0), addition)]);
    }

    private static bool ValidExportString(string text) => text.Length <= 4096
        && !text.Any(character => char.IsControl(character));

    private static bool ExistingExportLiteralMatches(GodotSceneDocumentProperty property, GodotCsharpExportLiteralKind kind) =>
        property.IsEditable && (kind switch
        {
            GodotCsharpExportLiteralKind.Boolean => property.Kind == GodotSceneValueKind.Boolean,
            GodotCsharpExportLiteralKind.String => property.Kind == GodotSceneValueKind.String
                && property.Text is { } text && ValidExportString(text),
            GodotCsharpExportLiteralKind.Int32 => property.Kind == GodotSceneValueKind.Number
                && int.TryParse(property.RawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
            _ => false
        });
}
