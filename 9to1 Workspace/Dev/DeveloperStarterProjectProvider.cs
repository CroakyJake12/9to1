namespace HavenOS.Apps.Dev;

/// <summary>Built-in source starters, all materialized by the existing reviewed project owner.</summary>
public sealed class DeveloperStarterProjectProvider : IDeveloperProjectTemplateContentProvider
{
    public string ProviderId => "9to1.starters";
    private static DeveloperProjectTemplate Make(string id, string title, string[] languages, string[] frameworks, string[] surfaces) =>
        new(id, title, id, languages, frameworks, [], surfaces, [], "9to1.starters", true);
    private static readonly DeveloperProjectTemplate[] Templates =
    [
        Make("blank", "Blank", [], [], ["Dev"]),
        Make("start-ai", "Start with AI", [], [], ["Dev"]),
        Make("csharp-console", "C# Console", ["C#"], [".NET"], ["Dev"]),
        Make("csharp-cui", "C# (CUI)", ["C#", "CUI"], [".NET", "CUI"], ["Dev"]),
        Make("python", "Python", ["Python"], [], ["Dev"]),
        Make("website-html", "Website (HTML)", ["HTML", "CSS"], [], ["Dev"]),
        Make("godot-game", "Game (Godot)", ["GDScript"], ["Godot"], ["Dev", "Games"])
    ];
    public Task<IReadOnlyList<DeveloperProjectTemplate>> GetTemplatesAsync(CancellationToken token)
    { token.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyList<DeveloperProjectTemplate>>(Templates); }
    public Task<IReadOnlyList<DeveloperToolchainReadiness>> GetReadinessAsync(DeveloperProjectTemplate template, CancellationToken token)
    { token.ThrowIfCancellationRequested(); Demand(template); return Task.FromResult<IReadOnlyList<DeveloperToolchainReadiness>>([]); }
    private void Demand(DeveloperProjectTemplate template)
    { if (template.ProviderId != ProviderId || !Templates.Any(x => x.TemplateId == template.TemplateId)) throw new ArgumentException("Unknown starter"); }
    private const string ConsoleProject = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n";
    private static string CuiProject()
    {
        var sdk = System.Security.SecurityElement.Escape(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        return $$"""
            <Project Sdk="Microsoft.NET.Sdk">
            <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><CuiSdkDirectory Condition="'$(CuiSdkDirectory)' == ''">{{sdk}}</CuiSdkDirectory></PropertyGroup>
            <ItemGroup>
            <Reference Include="$(CuiSdkDirectory)/Avalonia*.dll;$(CuiSdkDirectory)/CakeOS.Cui*.dll;$(CuiSdkDirectory)/SkiaSharp.dll;$(CuiSdkDirectory)/HarfBuzzSharp.dll;$(CuiSdkDirectory)/MicroCom.Runtime.dll;$(CuiSdkDirectory)/Tmds.DBus.Protocol.dll" />
            <None Include="$(CuiSdkDirectory)/libSkiaSharp.so;$(CuiSdkDirectory)/libHarfBuzzSharp.so" Link="%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" Condition="$([MSBuild]::IsOSPlatform('Linux'))" />
            <None Include="$(CuiSdkDirectory)/libSkiaSharp.dll;$(CuiSdkDirectory)/libHarfBuzzSharp.dll" Link="%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" Condition="$([MSBuild]::IsOSPlatform('Windows'))" />
            <None Update="Main.cui" CopyToOutputDirectory="PreserveNewest" />
            </ItemGroup></Project>
            """;
    }
    private const string CuiProgram = """
        using Avalonia;
        using Avalonia.Controls;
        using Avalonia.Controls.ApplicationLifetimes;
        using CakeOS.Cui.Language;
        using CakeOS.Cui.Runtime;

        CuiNativeHost.ConfigureFonts(AppBuilder.Configure<StarterApplication>()).UsePlatformDetect().StartWithClassicDesktopLifetime(args);

        public sealed class StarterApplication : Application
        {
            private CuiControlLoader? loader;
            public override void OnFrameworkInitializationCompleted()
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Main.cui"));
                    var document = new CuiRichParser().Parse(source, "Main.cui");
                    loader = new CuiControlLoader();
                    var result = loader.TryLoad(document);
                    var root = result.Root ?? throw new InvalidDataException("Main.cui could not be rendered.");
                    loader.WireBindings(root);
                    desktop.MainWindow = new Window { Title = "CUI application", Content = root, Width = 900, Height = 600 };
                    desktop.Exit += (_, _) => loader.Dispose();
                }
                base.OnFrameworkInitializationCompleted();
            }
        }
        """;
    public async Task<IReadOnlyList<DeveloperProjectTemplateFile>> GetFilesAsync(DeveloperProjectTemplate template, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Demand(template);
        switch (template.TemplateId)
        {
            case "blank": return [new("README.md", "# Project\n")];
            case "start-ai": return [new("README.md", "# AI-assisted project\n")];
            case "csharp-console": return [new("App.csproj", ConsoleProject), new("Program.cs", "Console.WriteLine(\"Hello, world!\");\n")];
            case "csharp-cui":
                var cui = new DeveloperCuiProjectTemplateProvider();
                var source = await cui.GetFilesAsync((await cui.GetTemplatesAsync(token))[0], token);
                return [new("App.csproj", CuiProject()), new("Program.cs", CuiProgram), source[0], new("README.md", "# C# (CUI) application\n\nRun with dotnet run. Main.cui is rendered by the actual CUI runtime. The starter references this installed 9to1 SDK; override CuiSdkDirectory if you move the project or upgrade 9to1.\n")];
            case "python": return [new("main.py", "if __name__ == '__main__':\n    print('Hello, world!')\n")];
            case "godot-game": return [new("project.godot", "; Engine configuration file.\nconfig_version=5\n\n[application]\nconfig/name=\"New game\"\nrun/main_scene=\"res://main.tscn\"\nconfig/features=PackedStringArray(\"4.3\", \"GL Compatibility\")\n\n[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\nrenderer/rendering_method.mobile=\"gl_compatibility\"\n"), new("main.tscn", "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"), new("README.md", "# Godot game\n\nOpen project.godot in 9to1 Games.\n")];
            case "website-html": return [new("index.html", "<!doctype html>\n<html lang=\"en\">\n<head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>New website</title><link rel=\"stylesheet\" href=\"style.css\"></head>\n<body><main><h1>Hello, world!</h1></main></body>\n</html>\n"), new("style.css", "body { margin: 2rem; font-family: system-ui, sans-serif; }\n")];
            default: throw new ArgumentException("Unknown starter");
        }
    }
}
