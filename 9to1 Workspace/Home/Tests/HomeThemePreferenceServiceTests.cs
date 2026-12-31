using HavenOS.Home.Core;
using Xunit;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HavenOS.Home.Tests;

public sealed class HomeThemePreferenceServiceTests
{
    private static readonly HomeThemeScope Device=new(HomeDataScope.DeviceLocal,"fixture-device");
    [Fact]
    public async Task Optional_appearance_round_trips_in_the_existing_revisioned_owner_and_invalid_values_preserve_saved_data()
    {
        var legacy = HomeThemePreference.Default(Device);
        Assert.Null(legacy.Appearance);
        var backend = new Backend { Value = legacy };
        using var service = new HomeThemePreferenceService(backend, new Authority(), new Catalog());
        Assert.Null((await service.GetAsync(Device)).Value!.Preference.Appearance);
        foreach (var mode in new[] { "SuperBright", "Bright", "Dark", "SuperDark" })
        {
            var result = await service.SetAsync(Device, "Glow", new(DisplayScale: 1.5), backend.Value!.Revision, appearance: mode);
            Assert.True(result.Succeeded);
            Assert.Equal(mode, result.Value!.Preference.Appearance);
            Assert.Equal(result.Value.Preference, backend.Value);
            Assert.Equal(Device, backend.Value!.Scope);
            Assert.Equal(1.5, backend.Value.Accessibility.DisplayScale);
        }
        var saved = backend.Value;
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetAsync(Device, "Glow", new(), saved!.Revision, appearance: "Unrecognised"));
        Assert.Equal(saved, backend.Value);
        Assert.Equal("RevisionConflict", (await service.SetAsync(Device, "Glow", new(), 0, appearance: "Bright")).Code);
        backend.OverrideRead = new(HomeThemeReadState.Available, saved! with { Appearance = "FutureMode" });
        Assert.True((await service.GetAsync(Device)).Value!.UsedFallback);
        Assert.Equal(saved, backend.Value);
    }
    [Fact]
    public async Task Authorised_revisioned_set_and_cache_preserve_exact_scope()
    {
        var backend=new Backend(); using var service=new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var first=await service.SetAsync(Device,"Glow",new(DisplayScale:1.5),0);
        Assert.True(first.Succeeded); Assert.Equal(1,first.Value!.Preference.Revision);
        var stale=await service.SetAsync(Device,"Bubble",new(),0); Assert.False(stale.Succeeded);Assert.Equal("RevisionConflict",stale.Code);
        backend.ReadState=HomeThemeReadState.Offline;
        var cached=await service.GetAsync(Device);Assert.True(cached.Value!.FromCache);Assert.Equal("Glow",cached.Value.EffectiveThemeName);
        backend.OverrideRead=new(HomeThemeReadState.Available,first.Value.Preference with { Scope=new(HomeDataScope.AccountSynchronized,"other") });
        Assert.Equal("ThemeScopeMismatch",(await service.GetAsync(Device)).Code);
    }
    [Fact]
    public async Task Permission_denial_never_falls_back_to_a_cached_account()
    {
        var backend=new Backend { ReadState=HomeThemeReadState.PermissionDenied,Cache=HomeThemePreference.Default(Device) };
        using var service=new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var result=await service.GetAsync(Device);Assert.Equal("PermissionDenied",result.Code);Assert.Null(result.Value);Assert.Equal(0,backend.CacheReads);
    }
    [Fact]
    public async Task Missing_custom_theme_falls_back_without_overwriting_original_record()
    {
        var saved=HomeThemePreference.Default(Device) with { ThemeName="Uninstalled",Revision=4 };
        var backend=new Backend { Value=saved };using var service=new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var result=await service.GetAsync(Device);Assert.True(result.Value!.UsedFallback);Assert.Equal("Professional",result.Value.EffectiveThemeName);
        Assert.Equal(saved,backend.Value);Assert.Equal("Uninstalled",result.Value.Preference.ThemeName);
        Assert.True(result.Value.CanEdit);
        Assert.True((await service.SetAsync(Device, "Glow", new(), result.Value.Preference.Revision)).Succeeded);
        Assert.Equal(5, backend.Value!.Revision);
    }
    [Fact]
    public async Task Only_a_confirmed_online_revision_or_a_verified_new_profile_can_be_edited()
    {
        var backend = new Backend();
        using var service = new HomeThemePreferenceService(backend, new Authority(), new Catalog());
        Assert.True((await service.GetAsync(Device)).Value!.CanEdit);
        var saved = HomeThemePreference.Default(Device) with { ThemeName = "Glow", Revision = 3 };
        backend.OverrideRead = new(HomeThemeReadState.Available, saved with { Revision = -1 });
        Assert.False((await service.GetAsync(Device)).Value!.CanEdit);
        backend.OverrideRead = new(HomeThemeReadState.InvalidData, saved);
        var invalid = (await service.GetAsync(Device)).Value!;
        Assert.False(invalid.CanEdit);
        Assert.True(invalid.UsedFallback);
        Assert.NotEqual(saved, invalid.Preference);
        backend.OverrideRead = new(HomeThemeReadState.Offline);
        backend.Cache = saved;
        var cached = (await service.GetAsync(Device)).Value!;
        Assert.True(cached.FromCache);
        Assert.False(cached.CanEdit);
        backend.Cache = null;
        Assert.False((await service.GetAsync(Device)).Value!.CanEdit);
        backend.OverrideRead = new(HomeThemeReadState.Available, saved);
        Assert.True((await service.GetAsync(Device)).Value!.CanEdit);
    }
    [Fact]
    public async Task Observer_failure_and_postcommit_cache_cancellation_keep_success_receipt()
    {
        var backend=new Backend { CacheFailure=new OperationCanceledException("after actual fixture CAS") };
        using var service=new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        service.Changed+=(_,_)=>throw new InvalidOperationException("observer fixture");
        var result=await service.SetAsync(Device,"Glow",new(),0);
        Assert.True(result.Succeeded);Assert.Equal("Succeeded",result.Code);Assert.Equal(backend.Value,result.Value!.Preference);
        Assert.NotNull(result.Diagnostic);Assert.NotEmpty(service.ObserverFailures);
        backend.Invalidate(Device);Assert.True(service.ObserverFailures.Count>=2);
    }
    [Fact]
    public async Task Scope_authority_is_rechecked_after_provider_read()
    {
        var authority=new Authority();var backend=new Backend { ReadAction=()=>authority.Allowed=false };
        using var service=new HomeThemePreferenceService(backend,authority,new Catalog());
        Assert.Equal("PermissionDenied",(await service.GetAsync(Device)).Code);
    }
    [Fact]
    public async Task Async_disposal_seals_admission_and_joins_the_original_held_CAS()
    {
        var backend=new Backend { HoldCommit=new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var service=new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var operation=service.SetAsync(Device,"Glow",new(),0);
        await backend.CommitEntered.Task;
        var close=service.DisposeAsync().AsTask();Assert.False(close.IsCompleted);
        Assert.Throws<ObjectDisposedException>(()=> { _=service.GetAsync(Device); });
        backend.HoldCommit.SetResult();
        Assert.True((await operation).Succeeded);await close;Assert.Equal(1,backend.Value!.Revision);
    }
    [Fact]
    public async Task Accent_choices_use_structural_JSON_receipts_and_theme_only_writes_preserve_them()
    {
        var choices = new Dictionary<string,string> { ["app.present"]="#db3545", ["app.write"]="#123abc" };
        var accent = new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.IndividualApps,"#6366f1",choices);
        choices["app.present"]="#FFFFFF";
        Assert.Equal("#DB3545",accent.ResolveColour("app.present"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string,string>)accent.IndividualApps).Add("app.wave","#000000"));
        var backend = new Backend { CloneReceipt=true };
        using var service = new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var saved = await service.SetAsync(Device,"Glow",new(),0,appearance:"Dark",accent:accent);
        Assert.True(saved.Succeeded); Assert.Equal(accent,saved.Value!.Preference.Accent);
        Assert.NotSame(accent,backend.Value!.Accent);
        Assert.Equal(saved.Value.Preference,backend.Value);
        var themeOnly = await service.SetAsync(Device,"Bubble",new(),1);
        Assert.True(themeOnly.Succeeded); Assert.Equal(accent,themeOnly.Value!.Preference.Accent);
        Assert.Equal("Dark",themeOnly.Value.Preference.Appearance);
        var reloaded = await service.GetAsync(Device);
        Assert.Equal(accent,reloaded.Value!.Preference.Accent);
        var none = await service.SetAsync(Device,"Professional",new(),2,accent:accent.WithMode(HomeThemeAccentOverrideMode.None));
        Assert.True(none.Succeeded); Assert.Null(none.Value!.Preference.Accent!.ResolveColour("app.present"));
        Assert.Equal("#DB3545",none.Value.Preference.Accent.IndividualApps["app.present"]);
    }
    [Fact]
    public void Legacy_v1_preferences_default_to_no_override_and_invalid_new_values_fail_without_mutation()
    {
        var legacy = JsonSerializer.Deserialize("{\"schemaVersion\":1,\"scope\":{\"scope\":0,\"ownerId\":\"fixture-device\"},\"themeName\":\"Professional\",\"revision\":0,\"accessibility\":{}}",AccentJsonContext.Default.HomeThemePreference)!;
        Assert.Null(legacy.Accent); legacy.Validate();
        Assert.Null(HomeThemeAccentPreference.Default.ResolveColour("app.present"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HomeThemeAccentPreference((HomeThemeAccentOverrideMode)19));
        Assert.Throws<ArgumentException>(() => new HomeThemeAccentPreference(allAppsColour:"red"));
        Assert.Throws<ArgumentException>(() => new HomeThemeAccentPreference(individualApps:new Dictionary<string,string>{{"../present","#123456"}}));
        Assert.Throws<ArgumentException>(() => new HomeThemeAccentPreference(individualApps:Enumerable.Range(0,33).ToDictionary(x=>"app.a"+x,_=>"#123456")));
        Assert.Equal("#6366F1",new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.AllApps).ResolveColour("app.wave"));
        var first = new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.IndividualApps,individualApps:new Dictionary<string,string>{{"app.wave","#112233"},{"app.present","#445566"}});
        var second = new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.IndividualApps,individualApps:new Dictionary<string,string>{{"app.present","#445566"},{"app.wave","#112233"}});
        Assert.Equal(first,second); Assert.Equal(first.GetHashCode(),second.GetHashCode());
    }
    [Fact]
    public async Task Concurrent_accent_and_theme_only_writes_do_not_erase_the_winner()
    {
        var backend = new Backend { HoldCommit=new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var first = new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        using var second = new HomeThemePreferenceService(backend,new Authority(),new Catalog());
        var accent = new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.AllApps,"#168B4F");
        var write = first.SetAsync(Device,"Glow",new(),0,accent:accent);
        await backend.CommitEntered.Task;
        var oldThemeWrite = second.SetAsync(Device,"Bubble",new(),0);
        backend.HoldCommit.SetResult();
        var results = await Task.WhenAll(write,oldThemeWrite);
        Assert.Single(results,result=>result.Succeeded);
        Assert.Single(results,result=>result.Code=="RevisionConflict");
        Assert.Equal(1,backend.Value!.Revision);
        if (results[0].Succeeded) Assert.Equal(accent,backend.Value.Accent);
        else Assert.Null(backend.Value.Accent);
    }
    [Fact]
    public async Task Custom_library_uses_the_same_revision_and_survives_theme_and_accent_only_updates()
    {
        const string library="[{\"id\":\"fixture\",\"name\":\"My theme\"}]";
        var backend=new Backend {CloneReceipt=true};
        using var service=new HomeThemePreferenceService(backend,new Authority(),new CustomCatalog(library));
        var saved=await service.SetAsync(Device,"My theme",new(),0,customThemesJson:library);
        Assert.True(saved.Succeeded); Assert.Equal(library,backend.Value!.CustomThemesJson);
        var themeOnly=await service.SetAsync(Device,"Glow",new(),1);
        Assert.True(themeOnly.Succeeded); Assert.Equal(library,themeOnly.Value!.Preference.CustomThemesJson);
        var accentOnly=await service.SetAsync(Device,"Glow",new(),2,accent:new(HomeThemeAccentOverrideMode.AllApps,"#123456"));
        Assert.True(accentOnly.Succeeded); Assert.Equal(library,accentOnly.Value!.Preference.CustomThemesJson);
        Assert.Equal("RevisionConflict",(await service.SetAsync(Device,"Professional",new(),1,customThemesJson:"[]")).Code);
        Assert.Equal(library,backend.Value!.CustomThemesJson);
        var clear=await service.SetAsync(Device,"Professional",new(),3,customThemesJson:"[]");
        Assert.True(clear.Succeeded); Assert.Equal("[]",clear.Value!.Preference.CustomThemesJson);
        Assert.Equal("#123456",clear.Value.Preference.Accent!.AllAppsColour);
    }
    [Fact]
    public async Task Unsupported_custom_libraries_and_denied_preservation_reads_do_not_change_the_owner()
    {
        const string library="[{\"id\":\"fixture\",\"name\":\"My theme\"}]";
        var backend=new Backend {Value=HomeThemePreference.Default(Device) with {Revision=5,CustomThemesJson=library}};
        using var service=new HomeThemePreferenceService(backend,new Authority(),new CustomCatalog(library));
        var before=backend.Value;
        Assert.Equal("ThemeUnavailable",(await service.SetAsync(Device,"Professional",new(),5,customThemesJson:"[{\"unknown\":true}]")).Code);
        Assert.Equal("ThemeUnavailable",(await service.SetAsync(Device,"Missing theme",new(),5,customThemesJson:library)).Code);
        Assert.Equal(before,backend.Value);
        backend.ReadState=HomeThemeReadState.PermissionDenied;
        Assert.Equal("PermissionDenied",(await service.SetAsync(Device,"Glow",new(),5)).Code);
        Assert.Equal(before,backend.Value);
    }
    [Fact]
    public async Task Exact_legacy_Comic_identity_is_preserved_after_an_authorised_display_write_and_theme_switch()
    {
        var original = HomeThemePreference.Default(Device) with
        {
            ThemeName = "CiNeMaTiC", Revision = 3, Appearance = "Dark", Display = new(HomeDisplayMode.Dark),
            Accent = new(HomeThemeAccentOverrideMode.AllApps, "#355BA8")
        };
        var backend = new Backend { Value = original, CloneReceipt = true };
        using var service = new HomeThemePreferenceService(backend, new Authority(), new ComicCatalog());
        var read = await service.GetAsync(Device);
        Assert.Equal("Comic", read.Value!.EffectiveThemeName);
        Assert.Equal(original, backend.Value);

        var changed = await service.SetDisplayAsync(original, new(HomeDisplayMode.Light, 54, 46), "Bright");
        Assert.True(changed.Succeeded);
        var migration = new HomeThemeIdentityMigration("CiNeMaTiC", "comic");
        Assert.Equal(migration, changed.Value!.Preference.ThemeMigration);
        Assert.Equal("Comic", changed.Value.Preference.ThemeName);
        Assert.Equal(original.Accent, changed.Value.Preference.Accent);
        var further = await service.SetAsync(Device, "Glow", new(), changed.Value.Preference.Revision);
        Assert.True(further.Succeeded);
        Assert.Equal(migration, further.Value!.Preference.ThemeMigration);
    }

    [Fact]
    public async Task First_display_write_uses_verified_defaults_and_rejects_invalid_appearance()
    {
        var backend = new Backend();
        using var service = new HomeThemePreferenceService(backend, new Authority(), new Catalog());
        var draft = HomeThemePreference.Default(Device) with
        {
            ThemeName = "Glow", Accessibility = new(InterfaceFontFamily: "Draft"),
            Accent = new(HomeThemeAccentOverrideMode.AllApps, "#123456")
        };
        var display = new HomeDisplaySettings(HomeDisplayMode.Light);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetDisplayAsync(draft, display, "Unknown"));
        Assert.Null(backend.Value);
        var receipt = await service.SetDisplayAsync(draft, display, null);
        Assert.True(receipt.Succeeded);
        var expected = HomeThemePreference.Default(Device) with { Revision = 1, Display = display, Appearance = "Bright" };
        Assert.Equal(expected, receipt.Value!.Preference);
        Assert.Equal(expected, backend.Value);
    }

    [Theory]
    [InlineData(HomeDisplayMode.Light, "Bright")]
    [InlineData(HomeDisplayMode.Dark, "Dark")]
    public async Task Display_edits_preserve_the_authoritative_theme_fonts_and_accent(HomeDisplayMode mode, string expected)
    {
        var saved = HomeThemePreference.Default(Device) with
        {
            ThemeName = "Glow", Revision = 7,
            Accessibility = new(HighContrast: true, InterfaceFontFamily: "Montserrat") { HeadingFontFamily = "Example" },
            Accent = new(HomeThemeAccentOverrideMode.AllApps, "#123456")
        };
        var backend = new Backend { Value = saved };
        using var service = new HomeThemePreferenceService(backend, new Authority(), new Catalog());
        var draft = HomeThemePreference.Default(Device) with { Revision = saved.Revision };
        var levels = new HomeDisplaySettings(mode, 51, 48) { BackgroundTint = 22 };
        var result = await service.SetDisplayAsync(draft, levels, null);
        Assert.True(result.Succeeded);
        Assert.Equal(saved with { Revision = 8, Appearance = expected, Display = levels }, backend.Value);
        Assert.Equal("RevisionConflict", (await service.SetDisplayAsync(draft, levels, null)).Code);
        Assert.Equal(8, backend.Value!.Revision);
    }

    [Fact]
    public async Task Missing_offline_data_is_a_temporary_fallback_and_an_unavailable_theme_cannot_replace_the_valid_cache()
    {
        var backend = new Backend { ReadState = HomeThemeReadState.Offline };
        using var service = new HomeThemePreferenceService(backend, new Authority(), new Catalog());
        var missing = await service.GetAsync(Device);
        Assert.Equal("ThemeFallback", missing.Code);
        Assert.True(missing.Value!.UsedFallback);
        Assert.False(missing.Value.FromCache);
        Assert.Null(backend.Cache);
        backend.ReadState = HomeThemeReadState.Available;
        var cached = backend.Cache = HomeThemePreference.Default(Device) with { ThemeName = "Glow", Revision = 3 };
        backend.Value = cached with { ThemeName = "Missing", Revision = 4 };
        Assert.True((await service.GetAsync(Device)).Value!.UsedFallback);
        Assert.Equal(cached, backend.Cache);
        backend.ReadState = HomeThemeReadState.Offline;
        Assert.Equal(cached, (await service.GetAsync(Device)).Value!.Preference);
    }

    [Fact]
    public async Task Losing_scope_during_an_offline_lookup_does_not_read_the_profile_cache()
    {
        var authority = new Authority();
        var backend = new Backend { ReadState = HomeThemeReadState.Offline, ReadAction = () => authority.Allowed = false };
        using var service = new HomeThemePreferenceService(backend, authority, new Catalog());
        Assert.Equal("PermissionDenied", (await service.GetAsync(Device)).Code);
        Assert.Equal(0, backend.CacheReads);
    }

    private sealed class ComicCatalog : IHomeThemeCatalog
    {
        public bool TryResolve(string name, out string canonicalName)
        {
            canonicalName = name.Equals("Cinematic", StringComparison.OrdinalIgnoreCase) ? "Comic" : name;
            return canonicalName is "Comic" or "Glow" or "Professional";
        }
    }

    private sealed class CustomCatalog(string validLibrary):IHomeCustomThemeCatalog
    {
        public bool TryResolve(string name,out string canonicalName) {canonicalName=name;return name is "Professional" or "Glow";}
        public bool TryResolve(string name,string library,out string canonicalName)
        {canonicalName=name;return (library==validLibrary||library=="[]") && (TryResolve(name,out canonicalName)||library==validLibrary&&name=="My theme");}
    }
    private sealed class Authority:IHomeThemeScopeAuthority
    { public bool Allowed=true;public ValueTask<bool> CanAccessAsync(HomeThemeScope scope,bool write,CancellationToken token=default)=>ValueTask.FromResult(Allowed&&scope==Device); }
    private sealed class Catalog:IHomeThemeCatalog
    { public bool TryResolve(string name,out string canonicalName) {canonicalName=name;return name is "Professional" or "Glow" or "Bubble";} }
    private sealed class Backend:IHomeThemePreferenceBackend
    {
        public HomeThemePreference? Value,Cache;public bool CloneReceipt;public int CacheReads;public HomeThemeReadState ReadState=HomeThemeReadState.Available;
        public HomeThemeReadResult? OverrideRead;public Exception? CacheFailure;public Action? ReadAction;
        public TaskCompletionSource? HoldCommit;public TaskCompletionSource CommitEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public event EventHandler<HomeThemeScope>? Changed;
        public bool Supports(HomeThemeScope scope)=>scope.Scope==HomeDataScope.DeviceLocal;
        public Task<HomeThemeReadResult> ReadAsync(HomeThemeScope scope,CancellationToken token=default)
        {ReadAction?.Invoke();return Task.FromResult(OverrideRead??new(ReadState,Value));}
        public Task<HomeThemeReadResult> ReadCacheAsync(HomeThemeScope scope,CancellationToken token=default)
        {CacheReads++;return Task.FromResult(new HomeThemeReadResult(HomeThemeReadState.Available,Cache));}
        public async Task<HomeThemeWriteResult> CompareExchangeAsync(HomeThemeScope scope,long expectedRevision,HomeThemePreference candidate,CancellationToken token=default)
        {
            CommitEntered.TrySetResult();if(HoldCommit is not null)await HoldCommit.Task;
            lock(this) {if((Value?.Revision??0)!=expectedRevision)return new(false,"RevisionConflict");Value=CloneReceipt ? JsonSerializer.Deserialize(JsonSerializer.Serialize(candidate,AccentJsonContext.Default.HomeThemePreference),AccentJsonContext.Default.HomeThemePreference) : candidate;return new(true,"Succeeded",Value);}
        }
        public Task WriteCacheAsync(HomeThemePreference preference,CancellationToken token=default)
        {if(CacheFailure is not null)throw CacheFailure;Cache=preference;return Task.CompletedTask;}
        public void Invalidate(HomeThemeScope scope)=>Changed?.Invoke(this,scope);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HomeThemePreference))]
internal sealed partial class AccentJsonContext : JsonSerializerContext;
