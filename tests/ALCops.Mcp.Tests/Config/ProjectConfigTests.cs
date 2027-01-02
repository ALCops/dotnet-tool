using ALCops.Engine.Config;
using Xunit;
using static ALCops.Mcp.Tests.Config.ConfigTestFolder;

namespace ALCops.Mcp.Tests.Config;

/// <summary>The effective configuration of a project (D9): the sources, which one wins, and what a value stands for.</summary>
public sealed class ProjectConfigTests : IDisposable
{
    private readonly ConfigTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string InProject(params string[] segments) => Path.Combine([_folder.Project, .. segments]);

    private static IEnumerable<string> Specs(ProjectConfig config) => config.Analyzers.Value.Select(a => a.Spec);

    // ---- No source ------------------------------------------------------------------------------------------------

    [Fact]
    public void WithoutSources_TheDefaultsApply()
    {
        var config = _folder.Resolve(new ConfigOptions());

        Assert.Equal(_folder.Project, config.ProjectPath);
        AssertDefaults(config);
    }

    private void AssertDefaults(ProjectConfig config)
    {
        Assert.Empty(config.Analyzers.Value);
        Assert.Null(config.RulesetPath.Value);
        Assert.True(config.EnableExternalRulesets.Value);
        Assert.Equal([InProject(".alpackages")], config.PackageCachePaths.Value);
        Assert.Empty(config.AssemblyProbingPaths.Value);
        Assert.Equal(
            Enumerable.Repeat(ConfigSource.Default, 5),
            [
                config.Analyzers.Source, config.RulesetPath.Source, config.EnableExternalRulesets.Source,
                config.PackageCachePaths.Source, config.AssemblyProbingPaths.Source,
            ]);
    }

    /// <summary>What 0.x discovered: none of it is a source anymore.</summary>
    [Fact]
    public void FilesThatNoOptionNames_AreNotRead()
    {
        const string Settings = """
            { "al.codeAnalyzers": ["${CodeCop}"], "al.ruleSetPath": "a.json", "al.enableExternalRulesets": false,
              "al.packageCachePath": "b", "al.assemblyProbingPaths": ["c"] }
            """;
        _folder.Write("App/.vscode/settings.json", Settings);
        _folder.Write(".vscode/settings.json", Settings);
        _folder.Write("App/.AL-Go/settings.json", """{ "rulesetFile": "a.json", "enableExternalRulesets": false }""");
        _folder.Write("App/a.json", "{}");
        _folder.Write("App/custom.ruleset.json", "{}");

        AssertDefaults(_folder.Resolve(new ConfigOptions()));

        // Not through a workspace file that has the folder either.
        var workspace = _folder.WriteWorkspace("""{ "folders": [{ "path": "App" }] }""");
        AssertDefaults(_folder.Resolve(new ConfigOptions { WorkspaceFile = workspace }));
    }

    // ---- One test per source --------------------------------------------------------------------------------------

    [Fact]
    public void Flags_SetFourValues_EachWithItsOptionAsTheSource()
    {
        var config = _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = ["${CodeCop}", "${UICop}"],
            Ruleset = "my.ruleset.json",
            PackageCachePath = ["packages", "more"],
            AssemblyProbingPaths = ["dlls"],
        });

        Assert.Equal(["${CodeCop}", "${UICop}"], Specs(config));
        Assert.Equal(new ConfigSource("--codeanalyzers"), config.Analyzers.Source);
        Assert.Equal(new(InProject("my.ruleset.json"), new("--ruleset")), config.RulesetPath);
        Assert.Equal([InProject("packages"), InProject("more")], config.PackageCachePaths.Value);
        Assert.Equal(new ConfigSource("--packagecachepath"), config.PackageCachePaths.Source);
        Assert.Equal([InProject("dlls")], config.AssemblyProbingPaths.Value);
        Assert.Equal(new ConfigSource("--assemblyprobingpaths"), config.AssemblyProbingPaths.Source);
        Assert.Equal(new(true, ConfigSource.Default), config.EnableExternalRulesets);
    }

    [Fact]
    public void SettingsFile_SetsTheFiveValues_WithCommentsTrailingCommasAndOtherSettings()
    {
        var settings = _folder.WriteSettings("""
            {
                // The cops
                "al.codeAnalyzers": ["${CodeCop}",],
                "al.ruleSetPath": "my.ruleset.json", /* ours */
                "al.enableExternalRulesets": false,
                "al.packageCachePath": ["packages"],
                "al.assemblyProbingPaths": ["dlls"],
                "al.enableCodeAnalysis": true,
                "editor.fontSize": 12,
            }
            """);

        AssertFiveValues(
            _folder.Resolve(new ConfigOptions { SettingsPath = settings }), new ConfigSource("--settingspath", settings));
    }

    [Fact]
    public void WorkspaceFile_SetsTheFiveValues_FromItsInlineSettings()
    {
        var workspace = _folder.WriteWorkspace("""
            {
                "folders": [{ "path": "App" }], // one app
                "settings": {
                    "al.codeAnalyzers": ["${CodeCop}"],
                    "al.ruleSetPath": "my.ruleset.json",
                    "al.enableExternalRulesets": false,
                    "al.packageCachePath": ["packages"],
                    "al.assemblyProbingPaths": ["dlls"],
                },
                "extensions": {},
            }
            """);

        AssertFiveValues(
            _folder.Resolve(new ConfigOptions { WorkspaceFile = workspace }), new ConfigSource("--workspacefile", workspace));
    }

    [Fact]
    public void ConfigFile_SetsTheFiveValuesOfAProject()
    {
        var file = _folder.WriteConfig("""
            {
                "codeAnalyzers": ["${CodeCop}"], // the cops
                "ruleSetPath": "my.ruleset.json",
                "enableExternalRulesets": false,
                "packageCachePaths": ["packages"],
                "assemblyProbingPaths": ["dlls"],
            }
            """);

        AssertFiveValues(_folder.Resolve(new ConfigOptions { ConfigFile = file }), new ConfigSource("--config", file));
    }

    private void AssertFiveValues(ProjectConfig config, ConfigSource source)
    {
        Assert.Equal(["${CodeCop}"], Specs(config));
        Assert.Equal(source, config.Analyzers.Source);
        Assert.Equal(new(InProject("my.ruleset.json"), source), config.RulesetPath);
        Assert.Equal(new(false, source), config.EnableExternalRulesets);
        Assert.Equal([InProject("packages")], config.PackageCachePaths.Value);
        Assert.Equal(source, config.PackageCachePaths.Source);
        Assert.Equal([InProject("dlls")], config.AssemblyProbingPaths.Value);
        Assert.Equal(source, config.AssemblyProbingPaths.Source);
    }

    [Fact]
    public void APathOfAFile_IsRelativeToTheWorkingDirectory()
    {
        var settings = _folder.WriteSettings("""{ "al.ruleSetPath": "my.ruleset.json" }""");
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), settings);

        var config = _folder.Resolve(new ConfigOptions { SettingsPath = relative });

        Assert.Equal(new ConfigSource("--settingspath", settings), config.RulesetPath.Source);
    }

    // ---- The folders of a workspace file ---------------------------------------------------------------------------

    /// <summary>A folder with a <c>uri</c> is a remote one. Which folders are projects is for the caller (WP06.4).</summary>
    [Fact]
    public void WorkspaceFolders_AreAbsoluteAgainstTheFolderOfTheFile_EachOnce()
    {
        var elsewhere = Path.Combine(_folder.Root, "elsewhere");
        var workspace = _folder.Write("workspaces/all.code-workspace", $$"""
            {
                "folders": [
                    { "path": "../App", "name": "The app" },
                    { "path": "." },
                    { "path": {{Json(elsewhere)}} },
                    { "path": "../App/" },
                    { "uri": "vscode-remote://host/folder" },
                ],
            }
            """);

        Assert.Equal(
            [_folder.Project, Path.Combine(_folder.Repo, "workspaces"), elsewhere],
            ConfigSources.Read(new ConfigOptions { WorkspaceFile = workspace }).WorkspaceFolders);
    }

    [Fact]
    public void WorkspaceFolders_AreEmpty_WithoutAWorkspaceFileOrFolders()
    {
        Assert.Empty(ConfigSources.Read(new ConfigOptions()).WorkspaceFolders);
        Assert.Empty(ConfigSources.Read(new ConfigOptions { WorkspaceFile = _folder.WriteWorkspace("{}") }).WorkspaceFolders);
    }

    // ---- Precedence -----------------------------------------------------------------------------------------------

    /// <summary>Unlike Microsoft's agentic language server, where the settings file wins (F7).</summary>
    [Fact]
    public void AFlag_WinsOverTheSettingsFile()
    {
        var settings = _folder.WriteSettings("""
            { "al.codeAnalyzers": ["${CodeCop}"], "al.ruleSetPath": "settings.json",
              "al.packageCachePath": "settings", "al.assemblyProbingPaths": ["settings"] }
            """);

        var config = _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = ["${UICop}"],
            Ruleset = "flag.json",
            PackageCachePath = ["flag"],
            AssemblyProbingPaths = ["flag"],
            SettingsPath = settings,
        });

        Assert.Equal(["${UICop}"], Specs(config));
        Assert.Equal(InProject("flag.json"), config.RulesetPath.Value);
        Assert.Equal([InProject("flag")], config.PackageCachePaths.Value);
        Assert.Equal([InProject("flag")], config.AssemblyProbingPaths.Value);
    }

    [Fact]
    public void TheSettingsFile_WinsOverTheWorkspaceFile()
    {
        var settings = _folder.WriteSettings("""
            { "al.codeAnalyzers": ["${UICop}"], "al.ruleSetPath": "settings.json", "al.enableExternalRulesets": true,
              "al.packageCachePath": "settings", "al.assemblyProbingPaths": ["settings"] }
            """);
        var workspace = _folder.WriteWorkspace("""
            { "settings": { "al.codeAnalyzers": ["${CodeCop}"], "al.ruleSetPath": "workspace.json",
              "al.enableExternalRulesets": false, "al.packageCachePath": "workspace",
              "al.assemblyProbingPaths": ["workspace"] } }
            """);

        var config = _folder.Resolve(new ConfigOptions { SettingsPath = settings, WorkspaceFile = workspace });

        Assert.Equal(["${UICop}"], Specs(config));
        Assert.Equal(InProject("settings.json"), config.RulesetPath.Value);
        Assert.Equal(new(true, new("--settingspath", settings)), config.EnableExternalRulesets);
        Assert.Equal([InProject("settings")], config.PackageCachePaths.Value);
        Assert.Equal([InProject("settings")], config.AssemblyProbingPaths.Value);
    }

    [Fact]
    public void EveryValue_ComesFromTheFirstSourceThatSetsIt()
    {
        var settings = _folder.WriteSettings("""{ "al.codeAnalyzers": ["${CodeCop}"], "al.ruleSetPath": "settings.json" }""");
        var workspace = _folder.WriteWorkspace("""
            { "settings": { "al.ruleSetPath": "workspace.json", "al.enableExternalRulesets": false } }
            """);

        var config = _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = ["${UICop}"],
            SettingsPath = settings,
            WorkspaceFile = workspace,
        });

        Assert.Equal(new ConfigSource("--codeanalyzers"), config.Analyzers.Source);
        Assert.Equal(new ConfigSource("--settingspath", settings), config.RulesetPath.Source);
        Assert.Equal(new ConfigSource("--workspacefile", workspace), config.EnableExternalRulesets.Source);
        Assert.Equal(ConfigSource.Default, config.PackageCachePaths.Source);
    }

    /// <summary>As in Microsoft's agentic language server.</summary>
    [Fact]
    public void AnEmptyOrBlankValue_SetsNothing()
    {
        var settings = _folder.WriteSettings("""
            { "al.codeAnalyzers": [], "al.ruleSetPath": " ", "al.enableExternalRulesets": null, "al.packageCachePath": "",
              "al.assemblyProbingPaths": [""] }
            """);
        var workspace = _folder.WriteWorkspace("""
            { "settings": { "al.codeAnalyzers": ["${CodeCop}"], "al.ruleSetPath": "workspace.json",
              "al.enableExternalRulesets": false, "al.packageCachePath": "workspace",
              "al.assemblyProbingPaths": ["workspace"] } }
            """);

        var config = _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = [],
            Ruleset = "",
            PackageCachePath = [" "],
            SettingsPath = settings,
            WorkspaceFile = workspace,
        });

        var source = new ConfigSource("--workspacefile", workspace);
        Assert.Equal(source, config.Analyzers.Source);
        Assert.Equal(source, config.RulesetPath.Source);
        Assert.Equal(source, config.EnableExternalRulesets.Source);
        Assert.Equal(source, config.PackageCachePaths.Source);
        Assert.Equal(source, config.AssemblyProbingPaths.Source);
    }

    [Fact]
    public void ConfigFile_AppliesPerProject_AndAProjectWithoutAnEntryGetsTheRest()
    {
        string second = _folder.AddProject("Second"), third = _folder.AddProject("Third");
        var file = _folder.Write("alcops.json", """
            {
                "$schema": "./alcops-config.v1.json",
                "version": 1,
                "projects": {
                    "App": { "ruleSetPath": "first.json" },
                    "Second": { "ruleSetPath": "second.json", "enableExternalRulesets": false },
                },
            }
            """);
        var options = new ConfigOptions { ConfigFile = file, CodeAnalyzers = ["${CodeCop}"] };

        var configs = new[] { _folder.Project, second, third }.Select(project => _folder.Resolve(options, project)).ToList();

        Assert.Equal(
            [InProject("first.json"), Path.Combine(second, "second.json"), null], configs.Select(c => c.RulesetPath.Value));
        Assert.Equal([true, false, true], configs.Select(c => c.EnableExternalRulesets.Value));
        Assert.All(configs, config => Assert.Equal(["${CodeCop}"], Specs(config)));
    }

    [Fact]
    public void AFlag_WinsOverTheConfigFile()
    {
        var file = _folder.WriteConfig("""{ "codeAnalyzers": ["${CodeCop}"], "ruleSetPath": "config.json" }""");

        var config = _folder.Resolve(new ConfigOptions { ConfigFile = file, CodeAnalyzers = ["${UICop}"] });

        Assert.Equal(["${UICop}"], Specs(config));
        Assert.Equal(new ConfigSource("--codeanalyzers"), config.Analyzers.Source);
        Assert.Equal(new ConfigSource("--config", file), config.RulesetPath.Source);
    }

    [Fact]
    public void ServerWideSources_ApplyToEveryProject_WithPathsPerProject()
    {
        var second = _folder.AddProject("Second");
        var options = new ConfigOptions
        {
            PackageCachePath = ["../shared", "own"],
            SettingsPath = _folder.WriteSettings("""{ "al.ruleSetPath": "my.ruleset.json" }"""),
        };

        var (first, other) = (_folder.Resolve(options), _folder.Resolve(options, second));

        Assert.Equal([Path.Combine(_folder.Repo, "shared"), InProject("own")], first.PackageCachePaths.Value);
        Assert.Equal([Path.Combine(_folder.Repo, "shared"), Path.Combine(second, "own")], other.PackageCachePaths.Value);
        Assert.Equal(InProject("my.ruleset.json"), first.RulesetPath.Value);
        Assert.Equal(Path.Combine(second, "my.ruleset.json"), other.RulesetPath.Value);
    }

    // ---- Paths and variables ---------------------------------------------------------------------------------------

    [Fact]
    public void AProjectKey_IsRelativeToTheConfigFile_AndThePathsInItToTheProject()
    {
        var second = _folder.AddProject("Second");
        var file = _folder.Write("config/alcops.json", $$"""
            {
                "version": 1,
                "projects": {
                    "../App/": { "ruleSetPath": "../my.ruleset.json", "packageCachePaths": ["./.packages"] },
                    {{Json(second)}}: { "ruleSetPath": "second.json" }
                }
            }
            """);
        var options = new ConfigOptions { ConfigFile = file };

        var first = _folder.Resolve(options, _folder.Project + Path.DirectorySeparatorChar);

        Assert.Equal(_folder.Project, first.ProjectPath);
        Assert.Equal(Path.Combine(_folder.Repo, "my.ruleset.json"), first.RulesetPath.Value);
        Assert.Equal([InProject(".packages")], first.PackageCachePaths.Value);
        Assert.Equal(Path.Combine(second, "second.json"), _folder.Resolve(options, second).RulesetPath.Value);
    }

    [CaseSensitivityFact(caseSensitive: false)]
    public void AProjectKeyInAnotherCasing_IsTheSameProject_WhereCasingDoesNotCount()
    {
        var file = _folder.Write("alcops.json", """{ "version": 1, "projects": { "APP": { "ruleSetPath": "a.json" } } }""");

        Assert.Equal(new ConfigSource("--config", file), _folder.Resolve(new ConfigOptions { ConfigFile = file }).RulesetPath.Source);
    }

    [Fact]
    public void AnAbsolutePath_StaysAsItIs()
    {
        var elsewhere = Path.Combine(_folder.Root, "elsewhere");

        var config = _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = [Path.Combine(elsewhere, "My.dll")],
            Ruleset = Path.Combine(elsewhere, "my.ruleset.json"),
            PackageCachePath = [elsewhere],
            AssemblyProbingPaths = [elsewhere],
        });

        Assert.Equal(Path.Combine(elsewhere, "My.dll"), Assert.Single(config.Analyzers.Value).DllPath);
        Assert.Equal(Path.Combine(elsewhere, "my.ruleset.json"), config.RulesetPath.Value);
        Assert.Equal([elsewhere], config.PackageCachePaths.Value);
        Assert.Equal([elsewhere], config.AssemblyProbingPaths.Value);
    }

    /// <summary>As almcp does: it is not a path in the project folder.</summary>
    [Fact]
    public void ARulesetUrl_StaysAsItIs()
    {
        const string Url = "https://example.com/my.ruleset.json";

        Assert.Equal(Url, _folder.Resolve(new ConfigOptions { Ruleset = Url }).RulesetPath.Value);
    }

    [Theory]
    [InlineData("""["a", "../b"]""", new[] { "App/a", "b" })]
    [InlineData("\"a\"", new[] { "App/a" })]
    public void PackageCachePath_IsAStringOrAnArray(string json, string[] expected)
    {
        var settings = _folder.WriteSettings($$"""{ "al.packageCachePath": {{json}} }""");

        Assert.Equal(
            expected.Select(path => Path.GetFullPath(path, _folder.Repo)),
            _folder.Resolve(new ConfigOptions { SettingsPath = settings }).PackageCachePaths.Value);
    }

    /// <summary>VS Code only knows the array, but Microsoft's hosts that read the file take the string too.</summary>
    [Fact]
    public void AssemblyProbingPaths_MayBeAString()
    {
        var settings = _folder.WriteSettings("""{ "al.assemblyProbingPaths": "a" }""");

        Assert.Equal([InProject("a")], _folder.Resolve(new ConfigOptions { SettingsPath = settings }).AssemblyProbingPaths.Value);
    }

    [Theory]
    [InlineData("CodeCop")]
    [InlineData("UICop")]
    [InlineData("PerTenantExtensionCop")]
    [InlineData("AppSourceCop")]
    public void ACopVariable_StandsForTheMicrosoftCopInTheDevTools(string cop)
    {
        var spec = $"${{{cop}}}";

        Assert.Equal(
            [new ConfiguredAnalyzer(spec, _folder.MicrosoftCop(cop))],
            _folder.Resolve(new ConfigOptions { CodeAnalyzers = [spec] }).Analyzers.Value);
    }

    [Fact]
    public void AnalyzerFolder_StandsForTheProvisionedFolder()
    {
        const string Spec = "${analyzerFolder}ALCops.LinterCop.dll";

        Assert.Equal(
            [new ConfiguredAnalyzer(Spec, _folder.ProvisionedCop)],
            _folder.Resolve(new ConfigOptions { CodeAnalyzers = [Spec] }).Analyzers.Value);
    }

    [Fact]
    public void AnAnalyzerPath_IsRelativeToTheProject_AndAVariableWithoutADllHasNone()
    {
        string[] specs = ["../cops/My.dll", "${analyzerFolder}Nope.dll"];

        Assert.Equal(
            [new ConfiguredAnalyzer(specs[0], Path.Combine(_folder.Repo, "cops", "My.dll")), new ConfiguredAnalyzer(specs[1], null)],
            _folder.Resolve(new ConfigOptions { CodeAnalyzers = specs }).Analyzers.Value);
    }

    /// <summary>A path without a drive gets the one of the project, not the one of the working directory.</summary>
    [WindowsFact]
    public void APathWithoutADrive_IsOnTheDriveOfTheProject()
    {
        var drive = Directory.GetCurrentDirectory().StartsWith("Q:", StringComparison.OrdinalIgnoreCase) ? "R:" : "Q:";

        var config = _folder.Resolve(
            new ConfigOptions
            {
                CodeAnalyzers = [@"\cops\My.dll"],
                Ruleset = @"\my.ruleset.json",
                PackageCachePath = [@"\packages"],
                AssemblyProbingPaths = [@"\dlls"],
            },
            $@"{drive}\repo\App");

        Assert.Equal($@"{drive}\cops\My.dll", Assert.Single(config.Analyzers.Value).DllPath);
        Assert.Equal($@"{drive}\my.ruleset.json", config.RulesetPath.Value);
        Assert.Equal([$@"{drive}\packages"], config.PackageCachePaths.Value);
        Assert.Equal([$@"{drive}\dlls"], config.AssemblyProbingPaths.Value);
    }

    /// <summary><c>ALCOPS_ANALYZERS_CACHE</c> can be relative, and is then relative to the working directory.</summary>
    [Fact]
    public void ARelativeProvisionedFolder_IsNotRelativeToTheProject()
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.GetDirectoryName(_folder.ProvisionedCop)!);

        var config = _folder.Resolve(
            new ConfigOptions { CodeAnalyzers = ["${analyzerFolder}ALCops.LinterCop.dll"] }, provisionedFolder: relative);

        Assert.Equal(_folder.ProvisionedCop, Assert.Single(config.Analyzers.Value).DllPath);
    }

    [Fact]
    public void AFolderWithAndWithoutATrailingSeparator_IsListedOnce()
    {
        var config = _folder.Resolve(new ConfigOptions
        {
            PackageCachePath = ["packages", "packages/"],
            AssemblyProbingPaths = ["dlls/", "./dlls"],
        });

        Assert.Equal([InProject("packages")], config.PackageCachePaths.Value);
        Assert.Equal([InProject("dlls")], config.AssemblyProbingPaths.Value);
    }

    // ---- The log --------------------------------------------------------------------------------------------------

    [Fact]
    public void LogTo_WritesOneLineWithEveryValueAndItsSource()
    {
        var ruleset = _folder.Write("App/my.ruleset.json", "{}");
        var settings = _folder.WriteSettings("""{ "al.ruleSetPath": "my.ruleset.json", "al.enableExternalRulesets": false }""");
        var logger = new CapturingLogger<ProjectConfig>();

        _folder.Resolve(new ConfigOptions
        {
            CodeAnalyzers = ["${CodeCop}", "${analyzerFolder}Nope.dll"],
            PackageCachePath = ["a", "b"],
            SettingsPath = settings,
        }).LogTo(logger);

        Assert.Equal(
            $"Configuration of {_folder.Project}: "
            + $"analyzers ${{CodeCop}} -> {_folder.MicrosoftCop("CodeCop")}, ${{analyzerFolder}}Nope.dll (not found) [--codeanalyzers]; "
            + $"ruleset {ruleset} [--settingspath {settings}]; "
            + $"external rulesets off [--settingspath {settings}]; "
            + $"package cache paths {InProject("a")}, {InProject("b")} [--packagecachepath]; "
            + "assembly probing paths none [default]",
            Assert.Single(logger.Lines));
    }

    [Fact]
    public void LogTo_MarksAnAnalyzerAndARulesetThatAreNotThere_ButNotAUrl()
    {
        var logger = new CapturingLogger<ProjectConfig>();

        _folder.Resolve(new ConfigOptions { CodeAnalyzers = ["My.dll"], Ruleset = "my.json" }).LogTo(logger);
        _folder.Resolve(new ConfigOptions { Ruleset = "https://example.com/my.json" }).LogTo(logger);

        Assert.Collection(
            logger.Lines,
            line =>
            {
                Assert.Contains($"My.dll -> {InProject("My.dll")} (not found) [--codeanalyzers]", line);
                Assert.Contains($"ruleset {InProject("my.json")} (not found) [--ruleset]", line);
            },
            line => Assert.Contains("ruleset https://example.com/my.json [--ruleset]", line));
    }
}

/// <summary>Skips on Linux and macOS, where a path has no drive.</summary>
internal sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Only on Windows: a path has no drive elsewhere.";
    }
}
