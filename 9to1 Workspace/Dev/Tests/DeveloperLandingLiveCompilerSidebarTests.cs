#if HAVEN_OPERATION_LIVE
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
        var source = XDocument.Parse(baseline);
        var sidebar = Find(source, DeveloperLandingLiveCompiler.SidebarProjectsButtonId);
        var heading = Find(source, DeveloperLandingLiveCompiler.ButtonId);
        sidebar.SetAttributeValue("Padding", "-1");
        heading.SetAttributeValue("Background", "#234567");
        var serialized = source.ToString();
        var parsed = XDocument.Parse(serialized, LoadOptions.SetLineInfo);
        var location = (IXmlLineInfo)Find(parsed, DeveloperLandingLiveCompiler.SidebarProjectsButtonId).Attribute("Padding")!;
        var mixed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, serialized);
        Assert.Null(mixed.DocumentDiagnostic);
        var error = Assert.Single(mixed.Groups, group => group.Id == DeveloperLandingLiveCompiler.SidebarProjectsButtonId);
        Assert.False(error.Outcome.Applicable);
        Assert.False(error.AllowsBackground);
        Assert.StartsWith("LR010:", error.Outcome.Diagnostic);
        Assert.Equal((location.LineNumber, location.LinePosition), (error.Line, error.Column));
        var valid = Assert.Single(mixed.Groups, group => group.Id == DeveloperLandingLiveCompiler.ButtonId);
        Assert.True(valid.Outcome.Applicable);
        Assert.Equal("#234567", valid.Outcome.Background);

        sidebar.SetAttributeValue("Padding", "22 11");
        var recovered = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source.ToString());
        Assert.Null(recovered.DocumentDiagnostic);
        var ready = Assert.Single(recovered.Groups, group => group.Id == DeveloperLandingLiveCompiler.SidebarProjectsButtonId);
        Assert.True(ready.Outcome.Applicable);
        Assert.Null(ready.Outcome.Background);
        Assert.Equal(new Thickness(22, 11), ready.Outcome.Padding);
    }

    [Fact]
    public void SidebarBackgroundAndMalformedSharedDocumentNeverAdmitOtherGroups()
    {
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        var source = XDocument.Parse(baseline);
        Find(source, DeveloperLandingLiveCompiler.SidebarProjectsButtonId).SetAttributeValue("Background", "#234567");
        Find(source, DeveloperLandingLiveCompiler.ButtonId).SetAttributeValue("Padding", "18 10");
        var forbidden = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source.ToString());
        Assert.StartsWith("LR003:", forbidden.DocumentDiagnostic);
        Assert.Empty(forbidden.Groups);
        var malformed = DeveloperLandingLiveCompiler.CompileIndependent(baseline, source.ToString()[..^1]);
        Assert.StartsWith("LR006", malformed.DocumentDiagnostic);
        Assert.Empty(malformed.Groups);
    }

    private static XElement Find(XDocument source, string id) =>
        source.Descendants("Button").Single(button => (string?)button.Attribute("id") == id);
}
#endif
