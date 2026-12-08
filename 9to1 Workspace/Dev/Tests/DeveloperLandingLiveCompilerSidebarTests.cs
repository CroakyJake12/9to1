#if HAVEN_OPERATION_LIVE
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using HavenOS.Apps.Dev;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperLandingLiveCompilerSidebarTests
{
    [Fact]
    public void BadSidebarPaddingHasExactDiagnosticWhileValidHeadingAndRecoveryCompile()
    {
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        var source = ChangeLiteral(baseline, DeveloperLandingLiveCompiler.SidebarProjectsButtonId, "Padding", "-1");
        source = ChangeLiteral(source, DeveloperLandingLiveCompiler.ButtonId, "Padding", "18 10");
        var parsed = XDocument.Parse(source, LoadOptions.SetLineInfo);
        var location = (IXmlLineInfo)Find(parsed, DeveloperLandingLiveCompiler.SidebarProjectsButtonId).Attribute("Padding")!;
        var mixed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source);
        Assert.Null(mixed.DocumentDiagnostic);
        var error = Assert.Single(mixed.Groups, group => group.Id == DeveloperLandingLiveCompiler.SidebarProjectsButtonId);
        Assert.False(error.Outcome.Applicable);
        Assert.False(error.AllowsBackground);
        Assert.Equal("LR010", error.Outcome.DiagnosticId);
        Assert.StartsWith("LR010:", error.Outcome.Diagnostic);
        Assert.Equal((location.LineNumber, location.LinePosition), (error.Line, error.Column));
        var valid = Assert.Single(mixed.Groups, group => group.Id == DeveloperLandingLiveCompiler.ButtonId);
        Assert.True(valid.Outcome.Applicable, valid.Outcome.Diagnostic);
        Assert.Equal(new Thickness(18, 10), valid.Outcome.Padding);

        var corrected = ChangeLiteral(source, DeveloperLandingLiveCompiler.SidebarProjectsButtonId, "Padding", "22 11");
        var recovered = DeveloperLandingLiveCompiler.CompileIndependent(baseline, corrected);
        Assert.Null(recovered.DocumentDiagnostic);
        var ready = Assert.Single(recovered.Groups, group => group.Id == DeveloperLandingLiveCompiler.SidebarProjectsButtonId);
        Assert.True(ready.Outcome.Applicable, ready.Outcome.Diagnostic);
        Assert.Null(ready.Outcome.DiagnosticId);
        Assert.Null(ready.Outcome.Background);
        Assert.Equal(new Thickness(22, 11), ready.Outcome.Padding);
    }

    [Fact]
    public void BadHeadingBackgroundHasExactTypedProblemWhileIndependentHeadingAndRepairCompile()
    {
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        const string badId = DeveloperLandingLiveCompiler.ButtonId;
        const string independentId = DeveloperLandingLiveCompiler.OpenButtonId;
        // These headings inherit their baseline paint; append the reviewed literal.
        var source = baseline.Replace($"id=\"{badId}\"", $"id=\"{badId}\" Background=\"#ZZZZZZ\"", StringComparison.Ordinal)
            .Replace($"id=\"{independentId}\"", $"id=\"{independentId}\" Background=\"#087F62\"", StringComparison.Ordinal);
        var parsed = XDocument.Parse(source, LoadOptions.SetLineInfo);
        var location = (IXmlLineInfo)Find(parsed, badId).Attribute("Background")!;
        var mixed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source);
        Assert.Null(mixed.Failure);
        var problem = Assert.Single(mixed.Groups, group => !group.Outcome.Applicable);
        Assert.Equal(badId, problem.Id);
        Assert.Equal("LR004", problem.Outcome.DiagnosticId);
        Assert.StartsWith("LR004:", problem.Outcome.Diagnostic);
        Assert.Equal((location.LineNumber, location.LinePosition), (problem.Line, problem.Column));
        var independent = Assert.Single(mixed.Groups, group => group.Id == independentId);
        Assert.True(independent.Outcome.Applicable, independent.Outcome.Diagnostic);
        Assert.Equal("#087F62", independent.Outcome.Background);

        var corrected = ChangeLiteral(source, badId, "Background", "#6746BE");
        var recovered = DeveloperLandingLiveCompiler.CompileIndependent(baseline, corrected);
        Assert.Null(recovered.Failure);
        Assert.All(recovered.Groups, group =>
        {
            Assert.True(group.Outcome.Applicable, group.Outcome.Diagnostic);
            Assert.Null(group.Outcome.DiagnosticId);
        });
        Assert.Equal("#6746BE", Assert.Single(recovered.Groups, group => group.Id == badId).Outcome.Background);
        Assert.Equal("#087F62", Assert.Single(recovered.Groups, group => group.Id == independentId).Outcome.Background);
    }

    [Fact]
    public void SidebarBackgroundAndMalformedSharedDocumentNeverAdmitOtherGroups()
    {
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        var source = ChangeLiteral(baseline, DeveloperLandingLiveCompiler.SidebarProjectsButtonId, "Background", "#234567");
        source = ChangeLiteral(source, DeveloperLandingLiveCompiler.ButtonId, "Padding", "18 10");
        var forbidden = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source);
        var structural = Assert.IsType<DeveloperLandingLiveCompiler.DocumentFailure>(forbidden.Failure);
        Assert.Equal(("LR003", 0, 0), (structural.Code, structural.Line, structural.Column));
        Assert.Empty(forbidden.Groups);
        var brokenSaved = source.Remove(source.LastIndexOf('>'), 1);
        var expected = Assert.Throws<XmlException>(() => XDocument.Parse(brokenSaved));
        var malformed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, brokenSaved);
        var xml = Assert.IsType<DeveloperLandingLiveCompiler.DocumentFailure>(malformed.Failure);
        Assert.Equal(("LR006", expected.LineNumber, expected.LinePosition), (xml.Code, xml.Line, xml.Column));
        Assert.True(xml.Line > 0 && xml.Column > 0);
        Assert.Empty(malformed.Groups);
        var brokenBaseline = DeveloperLandingLiveCompiler.CompileIndependent(brokenSaved, baseline);
        var baselineError = Assert.IsType<DeveloperLandingLiveCompiler.DocumentFailure>(brokenBaseline.Failure);
        Assert.Equal(("LR006", 0, 0), (baselineError.Code, baselineError.Line, baselineError.Column));
        Assert.Null(DeveloperLandingLiveCompiler.CompileIndependent(baseline, baseline).Failure);
    }

    // Change exactly the existing fixture value, rather than reformatting the shared document.
    private static string ChangeLiteral(string source, string id, string property, string value)
    {
        var tag = Regex.Match(source, "<Button\\b[^>]*\\bid=\"" + Regex.Escape(id) + "\"[^>]*>");
        Assert.True(tag.Success);
        var attribute = Regex.Match(tag.Value, "\\s" + Regex.Escape(property) + "=\"([^\"]*)\"");
        Assert.True(attribute.Success);
        var previous = attribute.Groups[1];
        return source.Remove(tag.Index + previous.Index, previous.Length).Insert(tag.Index + previous.Index, value);
    }

    private static XElement Find(XDocument source, string id) =>
        source.Descendants("Button").Single(button => (string?)button.Attribute("id") == id);
}
#endif
