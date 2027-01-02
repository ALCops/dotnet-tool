# Tests

Run them with `dotnet test --configuration Release`; the build and the BC DevTools are described in [AGENTS.md](../AGENTS.md).

`ALCops.Mcp.Tests` tests both projects in `src/`: the engine (`ALCops.Engine`) and the executable (`ALCops`). Their types are internal and visible to the tests through `InternalsVisibleTo`. An xunit test class is public, so a member of it that has such a type in its signature is `internal`, and a `[Theory]` takes an engine enum by name (`nameof`). `Architecture/EngineBoundaryTests.cs` checks that the engine references neither the MCP SDK nor System.CommandLine and has no public types. The build copies the output of the executable, with the engine and without the BC DevTools DLLs, to `built-tool/` in the test output; `BuiltTool` starts it from there as a process. `ALCops.Mcp.LoadProbe` is the startup hook that reports what that process loads.

## Another BC DevTools version

```sh
dotnet test --configuration Release -p:BcDevToolsVersion=30.0.47.38153-beta
```

Everything in this run is of that version: the DLLs that the tool and the tests are compiled against and run on, `alc` and almcp. The restore that is part of the command downloads the version from NuGet when the packages folder does not have it. Leave out `--no-build` and `--no-restore`: with `--no-build` the property does nothing, and the run uses the version of the last build. The next build without the property goes back to the floor.

What it does not cover is what the CI version matrix tests: a build against the floor that runs on a newer version. An API that the newer version removed is a compile error here and a `MissingMethodException` there. To do what the matrix does, build without the property, copy the three DLLs of the other version over those in the test output, where the engine and the tests both load them from, and name its folder (Git Bash, after `dotnet restore -p:BcDevToolsVersion=30.0.47.38153-beta`; stop if `cp` fails, because the tests would then run on the floor and can pass):

```sh
dotnet build --configuration Release
tools="$HOME/.nuget/packages/microsoft.dynamics.businesscentral.development.tools/30.0.47.38153-beta/tools/net10.0/any"
cp "$tools"/Microsoft.Dynamics.Nav.{CodeAnalysis,CodeAnalysis.Workspaces,Analyzers.Common}.dll tests/ALCops.Mcp.Tests/bin/Release/net10.0/
BCDEVELOPMENTTOOLSPATH="$tools" dotnet test --configuration Release --no-build
```

`DevToolsFolderTests` fails when `alc` and almcp are of another version than the compiler in the test output, for example after a copy without `BCDEVELOPMENTTOOLSPATH`. To see which version and folder a run uses, add `--filter DevToolsFolderTests --logger "console;verbosity=detailed"`.

## Snapshot tests

The tool's public contracts ([D23](../docs/adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)) are pinned with [Verify](https://github.com/VerifyTests/Verify). A snapshot is a `<TestClass>.<TestMethod>.verified.txt` file next to its test, committed to the repository. The shared settings are in `ALCops.Mcp.Tests/VerifySetup.cs`.

| Snapshot | Pins |
|---|---|
| `Contracts/ToolsListWireTests.ToolsList.verified.txt` | The native tools' `tools/list` answer (`--no-proxy`): names, titles, descriptions, input schemas, annotations and the order. The proxied `al_*` tools are not pinned (WP08 removes them) |
| `Contracts/ConfigSchemaTests.ConfigSchemaV1.verified.txt` | The published JSON schema of the `--config` file, version 1 ([D31](../docs/adr/0031-version-1-of-the-config-file-has-five-settings-per-project.md)): `src/ALCops/schemas/alcops-config.v1.json`, word for word |

### When a snapshot test fails

The failure message shows the received and the verified text, and the test writes a `.received.txt` file next to the `.verified.txt` file. `.received.*` files are ignored by git.

1. Compare the two files, for example with `git diff --no-index <name>.verified.txt <name>.received.txt`.
2. If you did not mean to change the contract, fix the code.
3. If you did, rename the `.received.txt` file to `.verified.txt`, or run `dotnet verify accept` ([Verify.Tool](https://github.com/VerifyTests/Verify.Terminal), `dotnet tool install -g verify.tool`). Then run the test again.

### A changed snapshot is a contract change

The same pull request contains the changed `.verified.txt` file and a line under `[Unreleased]` in [CHANGELOG.md](../CHANGELOG.md), and the change stays additive within 1.x (D23).

## Parity tests

`ALCops.Mcp.Tests/Parity/ParityTests.cs` compiles each parity fixture with the tool and with `alc`, the compiler that `al compile` runs, and compares every diagnostic ([D12](../docs/adr/0012-build-parity-with-the-real-compiler-comes-first.md)). A failure lists what only one of the two reports.

The fixture `MicrosoftSymbolsProject` depends on Microsoft's apps. The first test run downloads their symbols, about 7 MB, from Microsoft's public NuGet feeds to `~/.alcops/test-symbols/<BC version>/` ([D28](../docs/adr/0028-parity-fixtures-declare-dependencies-and-ci-downloads-symbols.md)). Delete the folder to download them again, and also after you change a version in the fixture's `app.json` without changing `application`. The download starts when the test runs, not when the tests are discovered. When it fails or takes longer than a minute, its test is skipped and says why. `ALCOPS_TESTS_REQUIRE_PARITY=1` makes the parity tests fail instead of skip; CI sets it on every leg.

To move to another BC version, change `application`, `platform` and the version of the dependency in the fixture's `app.json` to versions that the feeds have. `application` is also the version of everything that Microsoft's apps depend on. CI's cache key follows from the file.
