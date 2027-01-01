using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Sites.Application;
using HavenOS.Apps.Sites.Domain;
using HavenOS.Apps.Sites.Infrastructure;
using HavenOS.Apps.Sites.NativeUI;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Tests;

/// <summary>Actual persistent Home/Files/Sites owners and their real review/commit flow.
/// These controls do not certify native rendering, installed bootstrap or cloud deployment.</summary>
public sealed class SitesNativeAuthoringSessionTests
{
    [Fact]
    public async Task Original_Home_review_creates_edits_previews_and_reopens_the_same_persisted_site()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var original = await h.Session.ReadAsync(h.Actor, token);
        Assert.Empty(original.Projects);
        var create = await h.Session.PrepareAsync(original, null, null, null, h.Actor, "create",
            "Friday site", "friday-site", "", () => true, "sites-workflow", token);
        Assert.Equal(HomePermissionRequestState.PendingApproval, create.Approval.State);
        var waiting = await h.Session.ApplyAsync(create, token);
        Assert.True(waiting.AwaitingHomeReview); Assert.Null(waiting.Result);
        Assert.Empty((await h.Session.ReadAsync(h.Actor, token)).Projects);
        await h.ApproveAsync(create, token);
        var actual = h.Session.ApplyAsync(create, token);
        Assert.Same(actual, h.Session.ApplyAsync(create, token));
        var created = await actual;
        Assert.True(created.AuditRecorded); Assert.True(created.Result!.IsSuccess);
        var first = created.Result.Value!;
        Assert.Equal("9to1-native", first.Source.FrameworkId);
        Assert.Equal("friday-site", first.Source.RelativeProjectPath);
        Assert.Equal(1, first.Revision);
        Assert.Same(actual, h.Session.ApplyAsync(create, token));

        var observed = await h.Session.ReadAsync(h.Actor, token);
        var project = Assert.Single(observed.Projects);
        var pageEdit = await h.Session.PrepareAsync(observed, project, null, null, h.Actor, "page",
            "Home", "/", "", () => true, "sites-workflow", token);
        await h.ApproveAsync(pageEdit, token);
        Assert.True((await h.Session.ApplyAsync(pageEdit, token)).Result!.IsSuccess);
        observed = await h.Session.ReadAsync(h.Actor, token); project = Assert.Single(observed.Projects);
        var page = Assert.Single(project.Pages);
        Assert.Equal(2, project.Revision); Assert.Equal("/", Assert.Single(project.Routes).Pattern);

        var headingEdit = await h.Session.PrepareAsync(observed, project, page, null, h.Actor, "heading",
            "", "", "Initial heading", () => true, "sites-workflow", token);
        await h.ApproveAsync(headingEdit, token);
        Assert.True((await h.Session.ApplyAsync(headingEdit, token)).Result!.IsSuccess);
        observed = await h.Session.ReadAsync(h.Actor, token); project = Assert.Single(observed.Projects);
        page = Assert.Single(project.Pages); var component = Assert.Single(project.Components);
        var componentId = component.ComponentId; var componentRevision = component.Revision;
        Assert.Equal(3, project.Revision); Assert.Equal("heading", component.ComponentType);
        Assert.Equal(2, component.Properties["level"].GetInt32());

        var textEdit = await h.Session.PrepareAsync(observed, project, page, component, h.Actor, "save-text",
            "", "", "Saved <Friday> & footage", () => true, "sites-workflow", token);
        await h.ApproveAsync(textEdit, token);
        Assert.True((await h.Session.ApplyAsync(textEdit, token)).Result!.IsSuccess);
        observed = await h.Session.ReadAsync(h.Actor, token); project = Assert.Single(observed.Projects);
        page = Assert.Single(project.Pages); component = Assert.Single(project.Components);
        Assert.Equal(4, project.Revision); Assert.Equal(componentId, component.ComponentId);
        Assert.Equal(componentRevision + 1, component.Revision);
        Assert.Equal(2, component.Properties["level"].GetInt32());
        var preview = await h.Session.PreviewAsync(observed, project, page, h.Actor, token);
        Assert.DoesNotContain(preview.Diagnostics, item => item.IsError);
        Assert.Contains("<h2", preview.Document);
        Assert.Contains("Saved &lt;Friday&gt; &amp; footage", preview.Document);
        Assert.DoesNotContain("Saved <Friday>", preview.Document);

        // A new native session rereads the maintained store; no view cache supplies this result.
        var reopened = h.NewSession();
        var sameSaved = Assert.Single((await reopened.ReadAsync(h.Actor, token)).Projects);
        Assert.Equal(first.SiteId, sameSaved.SiteId); Assert.Equal(first.ProjectId, sameSaved.ProjectId);
        Assert.Equal(page.PageId, Assert.Single(sameSaved.Pages).PageId);
        Assert.Equal(componentId, Assert.Single(sameSaved.Components).ComponentId);
        Assert.Equal("Saved <Friday> & footage", sameSaved.Components[0].Properties["text"].GetString());
        Assert.Equal(JsonSerializer.Serialize(project), JsonSerializer.Serialize(sameSaved));
        foreach (var edit in new[] { create, pageEdit, headingEdit, textEdit })
            Assert.Equal(HomePermissionRequestState.Succeeded,
                (await h.Permissions.GetAuthorizationAsync(edit.Approval.RequestId, token)).State);
    }

    [Fact]
    public async Task Copied_observations_edits_and_retired_original_views_cannot_write_a_project()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var page = await h.Session.ReadAsync(h.Actor, token);
        var copiedPageFailure = await Assert.ThrowsAnyAsync<Exception>(() => h.Session.PrepareAsync(page with { },
            null, null, null, h.Actor, "create", "Copied", "copied", "", () => true, "sites-refusal", token));
        Assert.Contains(Causes(copiedPageFailure), cause => cause is UnauthorizedAccessException);
        var live = true;
        var edit = await h.Session.PrepareAsync(page, null, null, null, h.Actor, "create",
            "Retired original", "retired", "", () => live, "sites-refusal", token);
        var copy = (SiteNativeAuthoringSession.PreparedEdit)typeof(object).GetMethod("MemberwiseClone",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(edit, null)!;
        Assert.Throws<UnauthorizedAccessException>(() => { _ = h.Session.ApplyAsync(copy, token); });
        await h.ApproveAsync(edit, token); live = false;
        var retiredFailure = await Assert.ThrowsAnyAsync<Exception>(() => h.Session.ApplyAsync(edit, token));
        Assert.Contains(Causes(retiredFailure), cause => cause is ObjectDisposedException);
        Assert.Empty((await h.Session.ReadAsync(h.Actor, token)).Projects);
        var cancellation = await h.Session.PrepareAsync(page, null, null, null, h.Actor, "create",
            "Cancelled", "cancelled", "", () => true, "sites-refusal", token);
        await h.ApproveAsync(cancellation, token); h.Session.RetireReview(cancellation);
        Assert.Throws<InvalidOperationException>(() => { _ = h.Session.ApplyAsync(cancellation, token); });
        Assert.Empty((await h.Session.ReadAsync(h.Actor, token)).Projects);
    }

    [Fact]
    public async Task A_changed_saved_revision_refuses_the_stale_Home_review_without_another_effect()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var empty = await h.Session.ReadAsync(h.Actor, token);
        var create = await h.Session.PrepareAsync(empty, null, null, null, h.Actor, "create",
            "Revision control", "revision-control", "", () => true, "sites-revisions", token);
        await h.ApproveAsync(create, token); Assert.True((await h.Session.ApplyAsync(create, token)).Result!.IsSuccess);
        var page = await h.Session.ReadAsync(h.Actor, token); var project = Assert.Single(page.Projects);
        var stale = await h.Session.PrepareAsync(page, project, null, null, h.Actor, "page",
            "Stale page", "/stale", "", () => true, "sites-revisions", token);
        var concurrent = await h.Session.PrepareAsync(page, project, null, null, h.Actor, "page",
            "Actual page", "/actual", "", () => true, "sites-revisions", token);
        await h.ApproveAsync(stale, token); await h.ApproveAsync(concurrent, token);
        var accepted = h.Session.ApplyAsync(concurrent, token);
        Assert.True((await accepted).Result!.IsSuccess);
        var rejected = h.Session.ApplyAsync(stale, token);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => rejected);
        Assert.Contains(Causes(failure), cause => cause is InvalidOperationException);
        Assert.Same(rejected, h.Session.ApplyAsync(stale, token));
        Assert.Same(accepted, h.Session.ApplyAsync(concurrent, token));
        var final = Assert.Single((await h.Session.ReadAsync(h.Actor, token)).Projects);
        Assert.Equal(project.Revision + 1, final.Revision);
        Assert.Equal("Actual page", Assert.Single(final.Pages).Name);
        Assert.Equal("/actual", Assert.Single(final.Routes).Pattern);
    }

    [AvaloniaFact]
    public async Task Native_source_cannot_join_itself_and_external_close_waits_for_the_actual_held_source()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var empty = await h.Session.ReadAsync(h.Actor, token);
        var create = await h.Session.PrepareAsync(empty, null, null, null, h.Actor, "create",
            "Native lifecycle", "native-lifecycle", "", () => true, "sites-native-lifetime", token);
        await h.ApproveAsync(create, token);
        Assert.True((await h.Session.ApplyAsync(create, token)).Result!.IsSuccess);
        var saved = JsonSerializer.Serialize(Assert.Single((await h.NewSession().ReadAsync(h.Actor, token)).Projects));
        using var host = new CancellationTokenSource();
        var readiness = new NativeUnitReadiness(h);
        var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, readiness, host.Token);
        var outside = ExecutionContext.Capture()!;
        var originalCallbacks = 0;
        surface.PropertyChanged += (_, _) => ExecutionContext.Run(outside.CreateCopy(), _ =>
        {
            originalCallbacks++;
            Assert.Throws<InvalidOperationException>((Action)(() => { _ = surface.CloseAndDrainAsync(); }));
        }, null);
        var window = new Window { Content = surface, Width = 800, Height = 600 };
        Task? refresh = null; Task? close = null;
        window.Show();
        try
        {
            await surface.InitializeAsync(token);
            Assert.True(originalCallbacks > 0);
            readiness.HoldNext = true;
            refresh = surface.DispatchAsync("9to1.Sites.Refresh", null, token).AsTask();
            await readiness.Entered.Task.WaitAsync(token);
            var actualSource = readiness.ActualHeldSource!;
            Assert.False(actualSource.IsCompleted);
            close = surface.CloseAndDrainAsync();
            Assert.Same(close, surface.CloseAndDrainAsync());
            Assert.False(close.IsCompleted);
            Assert.False(refresh.IsCompleted);
            readiness.Release.TrySetResult();
            var sourceFailure = await Assert.ThrowsAnyAsync<Exception>(() => refresh);
            var closeFailure = await Assert.ThrowsAnyAsync<Exception>(() => close);
            Assert.True(actualSource.IsCompleted);
            Assert.Contains(Causes(sourceFailure), cause => cause is OperationCanceledException);
            Assert.Contains(Causes(closeFailure), cause => cause is OperationCanceledException);
            Assert.Same(close, surface.CloseAndDrainAsync());
            Assert.Equal(saved, JsonSerializer.Serialize(Assert.Single((await h.NewSession().ReadAsync(h.Actor, token)).Projects)));
        }
        finally
        {
            readiness.Release.TrySetResult();
            if (refresh is not null) try { await refresh; } catch { }
            close ??= surface.CloseAndDrainAsync();
            try { await close; } catch { }
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Native_initialize_and_cleanup_faults_keep_the_original_causes_and_one_terminal_close()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        using var host = new CancellationTokenSource();
        var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), host.Token);
        var sourceFailure = new InvalidOperationException("Original Sites initialization callback failed.");
        var cleanupFailure = new IOException("Original Sites native cleanup callback failed.");
        var cleanup = false;
        var window = new Window { Content = surface, Width = 800, Height = 600 };
        Task? close = null;
        window.Show();
        surface.PropertyChanged += (_, _) => { if (cleanup) throw cleanupFailure; throw sourceFailure; };
        try
        {
            var initialize = surface.InitializeAsync(token);
            var failedInitialize = await Assert.ThrowsAnyAsync<Exception>(() => initialize);
            Assert.Contains(Causes(failedInitialize), cause => ReferenceEquals(cause, sourceFailure));
            cleanup = true;
            close = surface.CloseAndDrainAsync();
            Assert.Same(close, surface.CloseAndDrainAsync());
            var terminal = await Assert.ThrowsAnyAsync<Exception>(() => close);
            Assert.Contains(Causes(terminal), cause => ReferenceEquals(cause, sourceFailure));
            Assert.Contains(Causes(terminal), cause => ReferenceEquals(cause, cleanupFailure));
            Assert.Same(close, surface.CloseAndDrainAsync());
            Assert.Throws<ObjectDisposedException>((Action)(() => { _ = surface.InitializeAsync(token); }));
            Assert.Empty((await h.NewSession().ReadAsync(h.Actor, token)).Projects);
        }
        finally
        {
            cleanup = true;
            close ??= surface.CloseAndDrainAsync();
            try { await close; } catch { }
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Native_outline_traverses_real_children_and_named_slots_without_substituting_source_components()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        var observed = SelectedProject(surface);
        var rows = OutlineRows(surface);

        Assert.Equal(new[] { seeded.SectionId, seeded.HeadingId, seeded.RuntimeId, seeded.SlotId }, rows.Select(row => row.Component!.ComponentId));
        Assert.Equal(new[] { 0, 1, 1, 1 }, rows.Select(row => row.Depth));
        foreach (var row in rows) Assert.Same(observed.Components.Single(component => component.ComponentId == row.Component!.ComponentId), row.Component);
        Assert.Contains("Slot caption", rows[^1].Label, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => row.Component?.ComponentId == seeded.OtherPageComponentId);
        await SelectRowAsync(surface, rows[0], token);
        Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText"));
        Assert.True(surface.IsActionAvailable("9to1.Sites.InspectMobile"));
        Assert.Equal(rows[0].Breadcrumb, BindingText(surface, "SelectedComponent"));

        await SelectRowAsync(surface, rows[1], token);
        Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText")); // No text changed yet.
        Assert.Equal("Nested heading", BindingText(surface, "ContentDraft"));
        Assert.Contains("pages/home.tsx", BindingText(surface, "ComponentSource"), StringComparison.Ordinal);
        Assert.Contains("line 12", BindingText(surface, "ComponentSource"), StringComparison.Ordinal);
        await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
        await surface.DispatchAsync("9to1.Sites.Preview", null, token);
        Assert.Same(rows[1], SelectedRow(surface));
        Assert.Contains("mobile", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        // The unresolved runtime component blocks publishing the preview. The
        // editor may still display saved source on the 9UI canvas.
        Assert.Empty(BindingText(surface, "Markup"));
        Assert.Contains(Rows(surface, "Canvas"), item => Equals(item["Label"], "Nested heading"));
        Assert.Contains("registered runtime provider", BindingText(surface, "Status"), StringComparison.Ordinal);
        var stored = Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token));
        Assert.Equal(seeded.Project.Revision, stored.Revision);
        Assert.Empty(await seeded.Store.ReadAsync(state => state.Deployments, token));
    }

    [AvaloniaFact]
    public async Task Native_responsive_review_apply_reset_and_refresh_keep_the_same_nested_component_and_breakpoint()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        var oldRow = OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId);
        await SelectRowAsync(surface, oldRow, token);
        await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
        Assert.Contains("inherited from tablet", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        Assert.True(surface.TrySetValue("WidthDraft", "36rem"));
        await surface.DispatchAsync("9to1.Sites.SetMaximumWidth", null, token);
        var prepared = NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending");
        Assert.Contains("Nested heading", BindingText(surface, "PendingChange"), StringComparison.Ordinal);
        Assert.Equal(seeded.HeadingId, SelectedRow(surface)?.Component?.ComponentId);
        Assert.Equal(seeded.Project.Revision, Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token)).Revision);
        await surface.DispatchAsync("9to1.Sites.Apply", null, token);
        Assert.Same(prepared, NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"));
        await h.ApproveAsync(prepared, token);
        await surface.DispatchAsync("9to1.Sites.Apply", null, token);

        var savedRow = Assert.IsType<SitesComponentOutlineRow>(SelectedRow(surface));
        Assert.Equal(seeded.HeadingId, savedRow.Component!.ComponentId);
        Assert.NotSame(oldRow.Component, savedRow.Component);
        Assert.Equal(seeded.PageId, SelectedPage(surface).PageId);
        Assert.Equal("36rem", BindingText(surface, "WidthDraft"));
        Assert.Contains("mobile", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        Assert.Contains("36rem (override)", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        Assert.Equal("100%", savedRow.Component.Layout.BreakpointOverrides["tablet"].ChangedProperties["max-width"].GetString());

        await surface.DispatchAsync("9to1.Sites.ResetMaximumWidth", null, token);
        await h.ApproveAsync(NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"), token);
        await surface.DispatchAsync("9to1.Sites.Apply", null, token);
        await surface.DispatchAsync("9to1.Sites.Refresh", null, token);

        var retained = Assert.IsType<SitesComponentOutlineRow>(SelectedRow(surface));
        Assert.Equal(seeded.HeadingId, retained.Component!.ComponentId);
        Assert.False(retained.Component.Layout.BreakpointOverrides.ContainsKey("mobile"));
        Assert.Equal("", BindingText(surface, "WidthDraft"));
        Assert.Contains("inherited from tablet", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        Assert.Contains("mobile", BindingText(surface, "ResponsiveLayout"), StringComparison.Ordinal);
        var stored = Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token));
        Assert.Equal(seeded.Project.Revision + 2, stored.Revision);
        Assert.Equal(seeded.Project.ProjectId, stored.ProjectId);
        Assert.Equal(seeded.Project.Source.SourceRevision, stored.Source.SourceRevision);
        Assert.All(stored.Routes, route => Assert.False(route.IsPublished));
        Assert.Empty(await seeded.Store.ReadAsync(state => state.Deployments, token));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_refresh_clears_a_removed_selected_component_without_retargeting_the_inspector(bool hasTextDraft)
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        if (hasTextDraft) Assert.True(surface.TrySetValue("ContentDraft", "Draft for the removed source"));
        await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
        Good(await seeded.Projects.UpdateProjectAsync(seeded.Project.SiteId, seeded.Project.Revision, project => project with
        {
            Components = project.Components.Where(component => component.ComponentId != seeded.HeadingId).Select(component => component with
            { ChildIds = component.ChildIds.Where(child => child != seeded.HeadingId).ToArray() }).ToArray()
        }, token));

        await surface.DispatchAsync("9to1.Sites.Refresh", null, token);

        Assert.Null(SelectedRow(surface));
        Assert.Equal(seeded.PageId, SelectedPage(surface).PageId);
        // Viewport inspection remains available even without an editable selection.
        Assert.True(surface.IsActionAvailable("9to1.Sites.InspectMobile"));
        Assert.False(surface.IsActionAvailable("9to1.Sites.SetMaximumWidth"));
        Assert.Equal("", BindingText(surface, "WidthDraft"));
        Assert.Equal(hasTextDraft ? "Draft for the removed source" : "", BindingText(surface, "ContentDraft"));
        Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText"));
        if (hasTextDraft) Assert.Contains("Your unsaved text draft is retained", BindingText(surface, "TextDraftStatus"), StringComparison.Ordinal);
        Assert.Contains("no longer on this page", BindingText(surface, "Status"), StringComparison.Ordinal);
        Assert.DoesNotContain(OutlineRows(surface), row => row.Component?.ComponentId == seeded.HeadingId);
    }

    [AvaloniaFact]
    public async Task Native_pending_review_freezes_the_component_and_refuses_late_selection()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        AssertEditing(surface, true);
        Assert.False(Flag(surface, "CanEditResponsiveWidth"));
        await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
        Assert.True(Flag(surface, "CanEditResponsiveWidth"));
        Assert.True(surface.TrySetValue("WidthDraft", "36rem"));
        await surface.DispatchAsync("9to1.Sites.SetMaximumWidth", null, token);
        var pending = NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending");
        AssertEditing(surface, false);
        Assert.False(Flag(surface, "CanEditResponsiveWidth"));
        await h.ApproveAsync(pending, token);
        AssertEditing(surface, false);
        // A late selection must not move the approved operation to another component.
        var slot = OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.SlotId);
        await SelectRowAsync(surface, slot, token);
        Assert.Equal(seeded.HeadingId, SelectedRow(surface)?.Component?.ComponentId);
        Assert.Same(pending, NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"));
        AssertEditing(surface, false);
        Assert.False(surface.TrySetValue("ContentDraft", "Cannot overwrite during review"));
        Assert.Contains("Nested heading", BindingText(surface, "PendingChange"), StringComparison.Ordinal);
        Assert.Equal(seeded.HeadingId, SelectedRow(surface)?.Component?.ComponentId);
        Assert.Equal(seeded.Project.Revision, Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token)).Revision);
        await surface.DispatchAsync("9to1.Sites.CancelReview", null, token);
        AssertEditing(surface, true);
        await SelectRowAsync(surface, slot, token);
        Assert.Equal(seeded.SlotId, SelectedRow(surface)?.Component?.ComponentId);
        Assert.Equal("Caption from a named slot", BindingText(surface, "ContentDraft"));
        Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText"));
    }

    [AvaloniaFact]
    public async Task Native_outline_reports_missing_and_cyclic_references_as_uneditable_diagnostics()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        var missing = Guid.NewGuid();
        Good(await seeded.Projects.UpdateProjectAsync(seeded.Project.SiteId, seeded.Project.Revision, project => project with
        {
            Components = project.Components.Select(component => component.ComponentId == seeded.SectionId
                ? component with { ChildIds = [.. component.ChildIds, seeded.SectionId, missing] } : component).ToArray()
        }, token));
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);

        var diagnostics = OutlineRows(surface).Where(row => row.Issue is not null).ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, row => row.Issue!.Contains("Cyclic", StringComparison.Ordinal));
        Assert.Contains(diagnostics, row => row.Issue!.Contains(missing.ToString("N"), StringComparison.Ordinal));
        foreach (var row in diagnostics)
        {
            Assert.Null(row.Component);
            await SelectRowAsync(surface, row, token);
            Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText"));
            Assert.False(surface.IsActionAvailable("9to1.Sites.SetMaximumWidth"));
            Assert.Equal(row.Issue, BindingText(surface, "SelectedComponent"));
        }
        Assert.Contains("Missing source component", BindingText(surface, "OutlineStatus"), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Native_apply_settles_the_exact_committed_receipt_after_a_late_selection_callback()
    {
        var token = TestContext.Current.CancellationToken;
        var completion = new SitesCompletionObserver();
        await using var h = await Harness.CreateAsync(token, completion);
        completion.Store = h.Home;
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
        Assert.True(surface.TrySetValue("WidthDraft", "36rem"));
        await surface.DispatchAsync("9to1.Sites.SetMaximumWidth", null, token);
        await h.ApproveAsync(NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"), token);
        completion.Armed = true;
        var apply = surface.DispatchAsync("9to1.Sites.Apply", null, token).AsTask();
        try
        {
            await Task.WhenAny(completion.Entered.Task, apply).WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.True(completion.Entered.Task.IsCompleted, "The actual persisted Sites completion was not observed.");
            Assert.False(apply.IsCompleted);
            AssertEditing(surface, false);
            Assert.False(Flag(surface, "CanEditResponsiveWidth"));
            var committed = Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token));
            Assert.Equal(seeded.Project.Revision + 1, committed.Revision);
            Assert.Equal("36rem", committed.Components.Single(component => component.ComponentId == seeded.HeadingId)
                .Layout.BreakpointOverrides["mobile"].ChangedProperties["max-width"].GetString());
            await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.SlotId), token);
            completion.Release.TrySetResult();
            await apply;

            Assert.Null(typeof(SitesNativeAuthoringSurface).GetField("_pending", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface));
            Assert.True(Flag(surface, "CanEdit"));
            Assert.True(surface.IsActionAvailable("9to1.Sites.Refresh"));
            Assert.False(surface.IsActionAvailable("9to1.Sites.Apply"));
            Assert.Equal(seeded.HeadingId, Assert.IsType<SitesComponentOutlineRow>(SelectedRow(surface)).Component!.ComponentId);
            await surface.DispatchAsync("9to1.Sites.Apply", null, token);
            await surface.DispatchAsync("9to1.Sites.Refresh", null, token);
            Assert.Equal(committed.Revision, Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token)).Revision);
        }
        finally { completion.Release.TrySetResult(); await apply; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_text_draft_survives_refresh_or_an_unrelated_responsive_save(bool saveResponsive)
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        Assert.True(surface.TrySetValue("ContentDraft", "An authored unsaved heading"));
        if (saveResponsive)
        {
            await surface.DispatchAsync("9to1.Sites.InspectMobile", null, token);
            Assert.True(surface.TrySetValue("WidthDraft", "36rem"));
            await surface.DispatchAsync("9to1.Sites.SetMaximumWidth", null, token);
            await h.ApproveAsync(NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"), token);
            await surface.DispatchAsync("9to1.Sites.Apply", null, token);
        }
        else await surface.DispatchAsync("9to1.Sites.Refresh", null, token);

        Assert.Equal(seeded.HeadingId, Assert.IsType<SitesComponentOutlineRow>(SelectedRow(surface)).Component!.ComponentId);
        Assert.Equal("An authored unsaved heading", BindingText(surface, "ContentDraft"));
        Assert.Contains("Unsaved text draft retained", BindingText(surface, "TextDraftStatus"), StringComparison.Ordinal);
        Assert.Equal("", BindingText(surface, "SavedTextForReview"));
        var stored = Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token));
        Assert.Equal("Nested heading", stored.Components.Single(component => component.ComponentId == seeded.HeadingId).Properties["text"].GetString());
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.SlotId), token);
        Assert.Equal("Caption from a named slot", BindingText(surface, "ContentDraft"));
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        Assert.Equal("An authored unsaved heading", BindingText(surface, "ContentDraft"));

        await surface.DispatchAsync("9to1.Sites.SaveText", null, token);
        await h.ApproveAsync(NativeField<SiteNativeAuthoringSession.PreparedEdit>(surface, "_pending"), token);
        await surface.DispatchAsync("9to1.Sites.Apply", null, token);
        Assert.Equal("", BindingText(surface, "TextDraftStatus"));
        var saved = Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token));
        Assert.Equal("An authored unsaved heading", saved.Components.Single(component => component.ComponentId == seeded.HeadingId).Properties["text"].GetString());
    }

    [AvaloniaFact]
    public async Task Native_text_draft_remains_visible_with_stale_source_evidence_after_concurrent_text_changes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var seeded = await SeedOutlineAsync(h, token);
        await using var surface = new SitesNativeAuthoringSurface(h.Session, h.Actor, new NativeUnitReadiness(h), token);
        await surface.InitializeAsync(token);
        await SelectSourcePageAsync(surface, seeded.Project.SiteId, seeded.PageId, token);
        await SelectRowAsync(surface, OutlineRows(surface).Single(row => row.Component?.ComponentId == seeded.HeadingId), token);
        Assert.True(surface.TrySetValue("ContentDraft", "My retained draft"));
        var changed = Good(await new SiteAuthoringService(seeded.Projects).UpdateComponentAsync(seeded.Project.SiteId,
            seeded.Project.Revision, seeded.HeadingId, component => component with { Properties = TextProperties("Newly saved source text") }, token));

        await surface.DispatchAsync("9to1.Sites.Refresh", null, token);

        Assert.Equal("My retained draft", BindingText(surface, "ContentDraft"));
        Assert.Contains("Saved text changed", BindingText(surface, "TextDraftStatus"), StringComparison.Ordinal);
        Assert.Contains("Newly saved source text", BindingText(surface, "SavedTextForReview"), StringComparison.Ordinal);
        Assert.Equal(changed.Revision, Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token)).Revision);
        await surface.DispatchAsync("9to1.Sites.SaveText", null, token);
        Assert.False(surface.IsActionAvailable("9to1.Sites.SaveText"));
        Assert.Empty(BindingText(surface, "PendingChange"));
        Assert.Equal("My retained draft", BindingText(surface, "ContentDraft"));
        Assert.Equal(changed.Revision, Good(await seeded.Projects.GetProjectAsync(seeded.Project.SiteId, token)).Revision);
    }

    private static T NativeField<T>(SitesNativeAuthoringSurface surface, string name) where T : class =>
        Assert.IsAssignableFrom<T>(typeof(SitesNativeAuthoringSurface).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface));
    private static SitesComponentOutlineRow[] OutlineRows(SitesNativeAuthoringSurface surface) =>
        NativeField<IReadOnlyList<SitesComponentOutlineRow>>(surface, "_outline").ToArray();

    private static Dictionary<string, object?>[] Rows(SitesNativeAuthoringSurface surface, string path)
    {
        Assert.True(surface.TryGetValue(path, out var value));
        return Assert.IsType<Dictionary<string, object?>[]>(value);
    }

    private static string BindingText(SitesNativeAuthoringSurface surface, string path)
    { Assert.True(surface.TryGetValue(path, out var value)); return Assert.IsType<string>(value); }

    private static bool Flag(SitesNativeAuthoringSurface surface, string path)
    { Assert.True(surface.TryGetValue(path, out var value)); return Assert.IsType<bool>(value); }

    private static void AssertEditing(SitesNativeAuthoringSurface surface, bool enabled)
    {
        Assert.Equal(enabled, Flag(surface, "CanEdit"));
        foreach (var key in new[] { "Projects", "Pages", "Outline" })
            Assert.All(Rows(surface, key), row => Assert.Equal(enabled, row["Enabled"]));
        foreach (var action in new[] { "SelectProject", "SelectPage", "SelectComponent" })
            Assert.Equal(enabled, surface.IsActionAvailable("9to1.Sites." + action));
    }

    private static int SelectedIndex(SitesNativeAuthoringSurface surface, string list)
    {
        var rows = Rows(surface, list);
        Assert.True(rows.Count(row => row["Selected"] is true) <= 1);
        return Array.FindIndex(rows, row => row["Selected"] is true);
    }

    private static SiteProject SelectedProject(SitesNativeAuthoringSurface surface) =>
        NativeField<SiteNativeAuthoringPage>(surface, "_page").Projects[SelectedIndex(surface, "Projects")];

    private static SitePage SelectedPage(SitesNativeAuthoringSurface surface) =>
        SelectedProject(surface).Pages[SelectedIndex(surface, "Pages")];

    private static SitesComponentOutlineRow? SelectedRow(SitesNativeAuthoringSurface surface) =>
        OutlineRows(surface).ElementAtOrDefault(SelectedIndex(surface, "Outline"));

    private static ValueTask SelectRowAsync(SitesNativeAuthoringSurface surface, SitesComponentOutlineRow row, CancellationToken token)
    {
        var index = Array.FindIndex(OutlineRows(surface), candidate => ReferenceEquals(candidate, row));
        Assert.True(index >= 0);
        return surface.DispatchAsync("9to1.Sites.SelectComponent", Rows(surface, "Outline")[index]["Key"], token);
    }

    private static async Task SelectSourcePageAsync(SitesNativeAuthoringSurface surface, Guid siteId, Guid pageId, CancellationToken token)
    {
        var source = NativeField<SiteNativeAuthoringPage>(surface, "_page");
        var project = Array.FindIndex(source.Projects.ToArray(), value => value.SiteId == siteId);
        Assert.True(project >= 0);
        await surface.DispatchAsync("9to1.Sites.SelectProject", Rows(surface, "Projects")[project]["Key"], token);
        var page = Array.FindIndex(SelectedProject(surface).Pages.ToArray(), value => value.PageId == pageId);
        Assert.True(page >= 0);
        await surface.DispatchAsync("9to1.Sites.SelectPage", Rows(surface, "Pages")[page]["Key"], token);
        Assert.Equal(pageId, SelectedPage(surface).PageId);
    }
    private static SiteProject Good(SiteApiResult<SiteProject> result) => result.Value ?? throw new InvalidOperationException(result.Error?.Message);
    private sealed record OutlineFixture(FileSiteWorkspaceStore Store, SiteProjectService Projects, SiteProject Project,
        Guid PageId, Guid SectionId, Guid HeadingId, Guid SlotId, Guid RuntimeId, Guid OtherPageComponentId);
    private static async Task<OutlineFixture> SeedOutlineAsync(Harness h, CancellationToken token)
    {
        var binding = await h.Graph.GetRequiredService<ISiteNativeWorkspaceAuthority>().GetCurrentAsync(token)
            ?? throw new InvalidOperationException("The original Sites source is unavailable.");
        var store = new FileSiteWorkspaceStore(binding.RootDirectory);
        var projects = new SiteProjectService(store); var authoring = new SiteAuthoringService(projects);
        // Seed actual persisted source before the native session observes it. UI edits below
        // still require the existing original session, Home review and maintained coordinator.
        var project = Good(await projects.CreateProjectAsync(new(binding.FilesFolderId, null, null, binding.FolderRevision,
            "Nested source", "9to1-native", "nested-source"), token));
        project = Good(await authoring.CreatePageAsync(project.SiteId, project.Revision, "Home", "/", token));
        var pageId = project.Pages.Single().PageId;
        project = Good(await authoring.AddComponentAsync(project.SiteId, project.Revision, pageId, null, "section", TextProperties("Hero"), token));
        var section = project.Components.Last().ComponentId;
        project = Good(await authoring.AddComponentAsync(project.SiteId, project.Revision, pageId, section, "heading", TextProperties("Nested heading"), token));
        var heading = project.Components.Last().ComponentId;
        project = Good(await authoring.AddComponentAsync(project.SiteId, project.Revision, pageId, section, "custom-runtime-widget", TextProperties("Runtime component"), token));
        var runtime = project.Components.Last().ComponentId;
        project = Good(await authoring.AddComponentAsync(project.SiteId, project.Revision, pageId, null, "text", TextProperties("Caption from a named slot"), token));
        var slot = project.Components.Last().ComponentId;
        project = Good(await projects.UpdateProjectAsync(project.SiteId, project.Revision, source => source with
        {
            Pages = source.Pages.Select(page => page with { RootComponentIds = page.RootComponentIds.Where(id => id != slot).ToArray() }).ToArray(),
            Components = source.Components.Select(component => component.ComponentId == section
                ? component with { Slots = new Dictionary<string, IReadOnlyList<Guid>> { ["caption"] = new[] { slot } } }
                : component.ComponentId == heading ? component with { SourceMapping = new("pages/home.tsx", "HeroTitle", 12, 14, false) } : component).ToArray()
        }, token));
        project = Good(await authoring.SetResponsiveOverrideAsync(project.SiteId, project.Revision, heading, "tablet",
            new Dictionary<string, JsonElement> { ["max-width"] = JsonSerializer.SerializeToElement("100%") }, token));
        project = Good(await authoring.CreatePageAsync(project.SiteId, project.Revision, "Other page", "/other", token));
        project = Good(await authoring.AddComponentAsync(project.SiteId, project.Revision, project.Pages.Last().PageId, null,
            "text", TextProperties("Not in Home"), token));
        return new(store, projects, project, pageId, section, heading, slot, runtime, project.Components.Last().ComponentId);
    }
    private static IReadOnlyDictionary<string, JsonElement> TextProperties(string text) =>
        new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement(text) };

    private sealed class SitesCompletionObserver : IHomePersistedWriteObserver
    {
        internal FileHomeCoreStateStore? Store;
        internal bool Armed;
        private int _held;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task OnPersistedWriteAsync(string id, long revision, CancellationToken token)
        {
            if (!Armed || Store is null) return;
            var observed = await Store.ReadAsync(token);
            var record = observed.State?.Records.SingleOrDefault(item => item.RecordId == id && item.Revision == revision);
            if (record?.RecordType != "home.permissions-trust" ||
                !record.Payload.GetRawText().Contains("SitesWriteCommitted", StringComparison.Ordinal) ||
                Interlocked.CompareExchange(ref _held, 1, 0) != 0) return;
            // The real source mutation and Home atomic audit are persisted; only acknowledgement
            // is held. Releasing continues the SAME original session Apply task and receipt.
            Entered.TrySetResult(); await Release.Task;
        }
    }

    // This unit-only scene observation uses the real persistent session/actor.
    // It is not a Windows Home bootstrap observation or an authorization grant.
    private sealed class NativeUnitReadiness(Harness original) : ICuiSceneReadiness
    {
        internal bool HoldNext { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<CuiSceneAvailability>? ActualHeldSource { get; private set; }
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            var actual = ObserveAsync(token);
            if (HoldNext) ActualHeldSource = actual;
            return new(actual);
        }
        private async Task<CuiSceneAvailability> ObserveAsync(CancellationToken token)
        {
            var page = await original.Session.ReadAsync(original.Actor, token);
            await original.Session.RevalidateAsync(page, original.Actor, token);
            if (HoldNext)
            {
                Entered.TrySetResult();
                await Release.Task; // The real acquired task settles before close can finish.
            }
            token.ThrowIfCancellationRequested();
            return new(CuiSceneAvailabilityState.Ready, "sites-unit-source", "Persistent Sites fixture observed.");
        }
    }

    private static IEnumerable<Exception> Causes(Exception error) =>
        error is AggregateException group ? group.Flatten().InnerExceptions : [error];

    private sealed class Harness : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required ServiceProvider Graph { get; init; }
        public required HomePermissionTrustService Permissions { get; init; }
        public required FileHomeCoreStateStore Home { get; init; }
        public required AuthenticatedResourceActor Actor { get; init; }
        public required SiteNativeAuthoringSession Session { get; init; }
        public SiteNativeAuthoringSession NewSession() => new(Graph.GetRequiredService<ISiteNativeWorkspaceAuthority>(),
            Graph.GetRequiredService<IAuthenticatedResourceActorSource>(), Graph.GetRequiredService<ResourceAuthorizationService>(),
            Graph.GetRequiredService<HomeResourceOperationBroker>());
        public async Task ApproveAsync(SiteNativeAuthoringSession.PreparedEdit sameOriginal, CancellationToken token) =>
            Assert.True((await Permissions.DecideAsync(sameOriginal.Approval.RequestId, HomeApprovalChoice.Accept,
                cancellationToken: token)).Succeeded);
        public static async Task<Harness> CreateAsync(CancellationToken token, IHomePersistedWriteObserver? observer = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "astra-sites-native-authoring-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var home = observer is null ? new FileHomeCoreStateStore(Path.Combine(root, "home.json"))
                    : new FileHomeCoreStateStore(Path.Combine(root, "home.json"), observer);
                var profiles = new HomeLocalProfileIdentity(home, new OperatingSystemPrincipalSource());
                var policy = new SiteNativeActionPolicies();
                var permissions = new HomePermissionTrustService(home, policy.TryGet);
                var services = new ServiceCollection();
                services.AddSingleton<IHomeCoreStateStore>(home); services.AddSingleton(profiles);
                services.AddSingleton<IAuthenticatedResourceActorSource>(profiles); services.AddSingleton(permissions);
                services.AddSingleton<IHomeLocalStoreEvidenceSource, HomeLocalStoreEvidenceRegistry>();
                services.AddSingleton<HomeLocalStoreOwnership>();
                services.AddSingleton<IResourceStoreOwnershipAuthority, HomeResourceStoreOwnershipAuthority>();
                services.AddFilesNativeHost();
                services.AddSingleton<ISiteNativeWorkspaceAuthority>(provider => new SitesNativeWorkspaceAuthority(
                    provider.GetRequiredService<NativeFilesWorkspaceAuthority>()));
                services.AddSingleton<ICanonicalResourceAccessResolver>(provider => new SiteNativeProjectAccessResolver(
                    provider.GetRequiredService<ISiteNativeWorkspaceAuthority>()));
                services.AddSingleton<ResourceAuthorizationService>(); services.AddSingleton<HomeResourceOperationBroker>();
                var graph = services.BuildServiceProvider();
                try
                {
                    var chosen = Path.Combine(root, "chosen"); Directory.CreateDirectory(chosen);
                    await graph.GetRequiredService<NativeFilesWorkspaceService>().ConfigureNewAsync(chosen,
                        graph.GetRequiredService<HomeLocalStoreOwnership>(), token);
                    var workspace = await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token)
                        ?? throw new InvalidOperationException("The actual Home/Files setup has no original workspace.");
                    var session = new SiteNativeAuthoringSession(graph.GetRequiredService<ISiteNativeWorkspaceAuthority>(),
                        profiles, graph.GetRequiredService<ResourceAuthorizationService>(), graph.GetRequiredService<HomeResourceOperationBroker>());
                    return new() { Root = root, Graph = graph, Permissions = permissions, Home = home, Actor = workspace.Actor, Session = session };
                }
                catch { await graph.DisposeAsync(); throw; }
            }
            catch { Directory.Delete(root, true); throw; }
        }
        public async ValueTask DisposeAsync() { await Graph.DisposeAsync(); Directory.Delete(Root, true); }
    }
}
