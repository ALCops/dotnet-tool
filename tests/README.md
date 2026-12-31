# Tests

Run them with `dotnet test --configuration Release`; the build and the BC DevTools are described in [AGENTS.md](../AGENTS.md).

## Snapshot tests

The tool's public contracts ([D23](../docs/adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)) are pinned with [Verify](https://github.com/VerifyTests/Verify). A snapshot is a `<TestClass>.<TestMethod>.verified.txt` file next to its test, committed to the repository. The shared settings are in `ALCops.Mcp.Tests/VerifySetup.cs`.

| Snapshot | Pins |
|---|---|
| `Contracts/ToolsListWireTests.ToolsList.verified.txt` | The native tools' `tools/list` answer (`--no-proxy`): names, titles, descriptions, input schemas, annotations and the order. The proxied `al_*` tools are not pinned (WP08 removes them) |

### When a snapshot test fails

The failure message shows the received and the verified text, and the test writes a `.received.txt` file next to the `.verified.txt` file. `.received.*` files are ignored by git.

1. Compare the two files, for example with `git diff --no-index <name>.verified.txt <name>.received.txt`.
2. If you did not mean to change the contract, fix the code.
3. If you did, rename the `.received.txt` file to `.verified.txt`, or run `dotnet verify accept` ([Verify.Tool](https://github.com/VerifyTests/Verify.Terminal), `dotnet tool install -g verify.tool`). Then run the test again.

### A changed snapshot is a contract change

The same pull request contains the changed `.verified.txt` file and a line in the changelog, and the change stays additive within 1.x (D23). There is no changelog yet: the first pull request that needs a line creates `CHANGELOG.md` in the root of the repository.
