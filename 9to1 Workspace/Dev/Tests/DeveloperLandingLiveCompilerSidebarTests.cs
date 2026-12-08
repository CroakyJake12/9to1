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
    public void SidebarBackgroundAndMalformedSharedDocumentNeverAdmitOtherGroups()
    {
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        var source = ChangeLiteral(baseline, DeveloperLandingLiveCompiler.SidebarProjectsButtonId, "Background", "#234567");
        source = ChangeLiteral(source, DeveloperLandingLiveCompiler.ButtonId, "Padding", "18 10");
        var forbidden = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source);
        Assert.StartsWith("LR003:", forbidden.DocumentDiagnostic);
        Assert.Empty(forbidden.Groups);
        var malformed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source.Remove(source.LastIndexOf('>'), 1));
        Assert.StartsWith("LR006", malformed.DocumentDiagnostic);
        Assert.Empty(malformed.Groups);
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
