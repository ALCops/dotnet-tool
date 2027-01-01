# Spike d. MCP SDK 2.x

Measures the upgrade that [D19](../../adr/0019-dependencies-mcp-sdk-2-and-system-commandline-3.md) decides. Run on 2026-12-30, issue #34.

## Question

What changes between ModelContextProtocol 0.9.0-preview.2 and the current stable 2.x for the parts the tool uses: tool registration, schema generation, the list and call handlers, `CallToolResult`, `list_changed`, the stdio transport and the client of `AlMcpProxy`? And do the tool's own copies of its libraries still win over those in the DevTools folder?

## Answer

Little changes in the code, and a bit more on the wire.

- **One API change breaks the build**: `CallToolResult.StructuredContent` is a `JsonElement?` instead of a `JsonNode?`. It gives one compile error in `src` and one in `tests`. Registration, schema options, handlers, transport and client compile as they are, without warnings.
- **No test fails** after those two edits. The tests don't catch what changes on the wire, though.
- **`tools/list` changes in two ways**: `execution.taskSupport` is gone from the tools, and the five native tools come in another order. Names, titles, descriptions, hints and input schemas are the same text as before.
- **The server also speaks protocol 2026-07-28**, next to the older versions. Clients of the older versions get the same answers as before, apart from the two changes above. `initialize` asking for 2026-07-28 or a later version now gets error -32022 instead of an answer with 2025-11-25.
- **The tool's own copies still win**, but no test pins that. WP03 has to add one.

D19 stands. The list for WP03 is under [For WP03](#for-wp03).

## Method

Every statement below has one of these sources:

- **Measured**: built or run on a throwaway worktree of `main` (9516022), which is deleted. The package was bumped, each compile error got the smallest edit that fixes it, and the test suite ran before and after. A script then started both builds as a client does, over stdio, and compared the raw JSON-RPC answers, with `--no-proxy` and with the real almcp.
- **Probe**: measured on a build with temporary extra code, which logs the assemblies that load and the HTTP requests to almcp, and can shorten the 10 seconds that `tools/list` waits for almcp.
- **Read**: from the SDK's release notes or documentation, or the MCP specification, with a link.
- **Code**: from source code that was read and not run. That is this repository at 9516022, with the file or member named, or the SDK at the tag `v0.9.0-preview.2` or `v2.5.0`, with a link.

**PR #9** (Dependabot's bump to 2.5.0, at ef5fa6a) gives no evidence. Its only workflow run, [52795977074](https://github.com/ALCops/dotnet-tool/actions/runs/52795977074), ended in `startup_failure` with no jobs, so nothing was built. Its diff is the same version bump as here, which doesn't compile on its own (measured).

## Versions

| | Version |
|---|---|
| SDK before | ModelContextProtocol 0.9.0-preview.2 |
| SDK after | ModelContextProtocol 2.5.0, the newest stable on NuGet on 2026-12-30 |
| .NET | SDK 10.0.405, runtime 10.0.16 |
| DevTools | 18.0.41.39415 (the compile floor) for the build and the tests; also 18.1.43.24897 and 30.0.47.38153-beta for the runs with almcp |
| OS | Windows 11, 10.0.26200. Linux and macOS weren't run |

## Observations

### API changes

Compile errors (measured):

| Where | Error | Replacement | Source of the change |
|---|---|---|---|
| `src/ALCops.Mcp/Services/CompileDiagnosticsParser.cs`, line 27 | CS8121: `JsonElement?` can't be handled by a pattern of type `JsonNode` | `is JsonElement structured`, and `GetRawText()` instead of `ToJsonString()` | [1.0.0-rc.1](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v1.0.0-rc.1), breaking change 6 |
| `tests/ALCops.Mcp.Tests/CompileDiagnosticsParserTests.cs`, line 173 | CS0029: no conversion from `JsonNode` to `JsonElement?` | `JsonSerializer.SerializeToElement(...)` | The same |

The second error only shows once the first is fixed. The build then has 0 errors and 0 warnings, so nothing the tool uses is marked obsolete or experimental.

The parts the issue asks about:

| Part | Result with 2.5.0 | Source |
|---|---|---|
| `McpServerTool.Create` with `Services`, `McpServerToolCreateOptions`, `SchemaCreateOptions` | Unchanged. DI parameters stay out of the schema | Measured |
| `NativeToolSchemaOptions` and its `TransformSchemaNode` | Unchanged. No `default` keyword in `tools/list` | Measured |
| `WithListToolsHandler`, `WithCallToolHandler` | Unchanged. The `al_*` tools are listed and called as before | Measured |
| `McpJsonUtilities.DefaultOptions` | Compiles. Since 2.4.1 it writes `null` members that it used to omit. The results of the native tools don't use it (`JsonDefaults.Options`), so they stay the same | Read ([2.4.1](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.4.1)); code (`ToolResults`, `ToolErrors`); an answer of `list_rules` and an error of `analyze` measured |
| `CallToolResult`, `IsError` | Only `StructuredContent` changed | Measured |
| `notifications/tools/list_changed` | Still sent. See [below](#list_changed) for clients of 2026-07-28 | Probe |
| Stdio transport | Unchanged, exit code 0 when stdin closes | Measured |
| `McpClient` and `HttpClientTransport` in `AlMcpProxy` | Compiles and works. One extra request per connection, see [below](#the-client-of-almcp) | Measured, probe |

### Tests

| | Passed | Failed | Skipped |
|---|---|---|---|
| 0.9.0-preview.2 | 441 | 0 | 11 |
| 2.5.0 with the two edits | 441 | 0 | 11 |

Measured. Each of the 452 tests has the same outcome in both runs. The 11 skipped ones are tests of spike b for Linux and macOS. The tests with the real almcp ran, `ForwardAsync_SessionEvicted_ReconnectsAndRetries` included.

`ToolContractTests` pass because of what they check: they sort the names before they compare them, and they don't look at `execution`. They also serialize the registered tools, not the answer of the server, so they can't see the order that a client gets (code, `ToolContractTests`).

### `tools/list` on the wire

Measured, with protocol 2025-11-25:

| | 0.9.0-preview.2 | 2.5.0 |
|---|---|---|
| `execution` on the native tools | `{"taskSupport":"optional"}` | Absent |
| `execution` on the `al_*` tools | The same, on 15 of the 16 | Absent |
| Order of the native tools | `apply_fix`, `get_fixes`, `list_rules`, `analyze`, `apply_fix_all` | `analyze`, `apply_fix_all`, `apply_fix`, `get_fixes`, `list_rules` |
| Everything else in the tools | | Identical text, key order included |

The comparison of the 21 tools gave the same result on all three DevTools versions.

- **`execution`** belonged to the experimental Tasks API, which [2.0.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.0.0) moved to a package of its own (read, breaking change 3). Its loss has no effect on clients: the server never declared the `tasks` capability (measured), and without it a client must not use tasks, whatever `taskSupport` says (read, [specification 2025-11-25](https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/tasks)).
- **The order** is now the order of registration, since [2.3.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.3.0) (read, #1924). Four starts of each build gave the same order each time (measured). `McpHost.NativeToolMethods` takes that order from reflection, so it follows from how the assembly was compiled (code). Whether a build on Linux gives the same order wasn't measured. The specification asks for a deterministic order (read, [tools](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)).

These answers are the same in both builds (measured): `initialize` with the four older protocol versions and with an unknown earlier one (`1999-01-01`), a call of an unknown tool, a missing argument, an argument of the wrong type, an unknown argument, an error of the tool itself, an unknown method, and `ping`.

### Protocol 2026-07-28

[2.0.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.0.0) adds this version, which has no `initialize`: a client asks `server/discover` and then sends its version with each request (read). Measured on the bumped server, which needed no code for it:

| Request | 0.9.0-preview.2 | 2.5.0 |
|---|---|---|
| `server/discover` | Error -32601 | `supportedVersions: ["2026-07-28"]` and the capabilities |
| `tools/list` with the new version | The same answer as for an older version | Adds `resultType`, `ttlMs: 0`, `cacheScope: "private"` and `_meta` with `serverInfo` |
| `tools/call` with the new version | The same answer as for an older version | Adds `resultType` and `_meta` with `serverInfo` |
| `initialize` that asks for 2026-07-28 (later versions: see below) | Answers with 2025-11-25 | Error -32022, with the versions that `initialize` supports |

In `initialize`, 2.5.0 refuses every version from 2026-07-28 on and answers other unknown versions with 2025-11-25 (code, [`ConfigureInitialize` in 2.5.0](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/src/ModelContextProtocol.Core/Server/McpServerImpl.cs#L707)). It compares the versions as text, so an unknown version that sorts from 2026-07-28 on, such as `2027-01-01` or `latest`, also changes: from an answer with 2025-11-25 to error -32022. 0.9.0-preview.2 answered every version that it didn't support with 2025-11-25 (code, [the same method in 0.9.0-preview.2](https://github.com/modelcontextprotocol/csharp-sdk/blob/v0.9.0-preview.2/src/ModelContextProtocol.Core/Server/McpServerImpl.cs#L228-L231)).

`serverInfo.version`, which D23 names as a contract, moves for these clients: it's in `_meta` under `io.modelcontextprotocol/serverInfo`. For older clients it stays in the answer to `initialize`.

### `list_changed`

Probe, with the wait for almcp shortened to 1 ms. The first `tools/list` has the 5 native tools, then the notification comes, and the second list has 21 tools. That is the same with both builds for a client of 2025-11-25, and with 2.5.0 also for a client of 2026-07-28.

For 2026-07-28 it isn't according to the [specification](https://modelcontextprotocol.io/specification/2026-07-28/basic/patterns/subscriptions) (read). A server must not send a notification that the client didn't ask for with `subscriptions/listen`, and the notification has to carry the ID of that subscription. `AlMcpProxy.SendToolListChangedWhenReadyAsync` sends it without a subscription, and without the ID when there is one (probe).

### The client of almcp

Probe. The client of 2.5.0 first sends `server/discover`. almcp answers 400, because it runs on SDK 1.0.0, and the client falls back to `initialize` with 2025-11-25. That took 6 ms, once per connection, on DevTools 18.0.41.39415 and 30.0.47.38153-beta. After that, the requests are the same as before, session ID included. With `McpClientOptions.ProtocolVersion = "2025-11-25"` the extra request is gone.

### The copies in the DevTools folder

F18 looked at the AL extension. The DevTools package has the same two libraries and three related ones (measured in its `net10.0` folder; the versions are the same at the floor, in 18.1.43.24897 and in 30.0.47.38153-beta):

| Assembly | DevTools | The tool, before | The tool, after |
|---|---|---|---|
| `ModelContextProtocol.Core`, `ModelContextProtocol` | 1.0.0 | 0.9.0 | 2.5.0 |
| `ModelContextProtocol.AspNetCore` | 1.0.0 | Not shipped | Not shipped |
| `Microsoft.Extensions.AI.Abstractions` | 10.2.0 | 10.3.0 | 11.1.0 |
| `System.CommandLine` | 2.0.0 | Not used yet | 3.0.1, added for the probe |

**The tool's copy wins for every assembly that it ships** (probe), before and after the bump, at the floor and with 30.0.47.38153-beta. An assembly that it doesn't ship comes from the DevTools folder without a message: `ModelContextProtocol.AspNetCore` did when the probe asked for it. So the copies win for as long as they're in the package. A package made from the bumped build has both `ModelContextProtocol` assemblies and `Microsoft.Extensions.AI.Abstractions` (measured).

**No test pins this.** `BcToolsLocator.ResolveAndRegister`, which registers the fallback, is called only from `Program.cs` and by no test (code). A test inside the test process would prove little, because the output folder of the tests isn't what a user installs.

### Dependencies

- **The MSB3277 suppression in both project files isn't needed any more** (measured). Without it, 0.9.0-preview.2 gives two warnings at the floor, and 2.5.0 gives none, at the floor and with both newer DevTools versions.
- **`Microsoft.Extensions.*` stays a mix** (measured): the abstractions go from 10.0.3 to 11.0.1, while `Microsoft.Extensions.Hosting` 9.0.0 keeps the implementations at 9.0.0. It is a mix before the bump too: the 0.9.0-preview.2 build ships `Logging.Abstractions` and `DependencyInjection.Abstractions` 10.0.3 next to the 9.0.0 implementations, because `ModelContextProtocol.Core` 0.9.0-preview.2 depends on `Logging.Abstractions` 10.0.3. The tests pass with that mix, and with `Microsoft.Extensions.Hosting` 11.0.1 as well (441 passed, 0 failed, 11 skipped).

## For WP03

| Change | Public contract (D23) |
|---|---|
| Bump `ModelContextProtocol` to 2.5.0 or a later stable 2.x | Yes, through the next three rows |
| Accept that `execution.taskSupport` is gone from `tools/list` | Yes: snapshot and changelog line. A documented SDK change |
| Order the native tools by name in `McpHost.NativeToolMethods`, so that the order doesn't depend on the compiler | Yes: snapshot and changelog line. That the order changes is a documented SDK change; the order by name is our choice |
| Mention protocol 2026-07-28, where `serverInfo.version` is for its clients, and that `initialize` asking for 2026-07-28 or a later version now gets error -32022 instead of an answer with 2025-11-25 | Yes: changelog line. The answers to clients that ask for an older version stay the same |
| `CompileDiagnosticsParser` and its test: `JsonElement` instead of `JsonNode` | No |
| Add a test that pins the tool's own copies: start the built tool as a process against a DevTools folder, and check where `ModelContextProtocol.Core`, `ModelContextProtocol` and `Microsoft.Extensions.AI.Abstractions` come from. WP10 adds `System.CommandLine` to it | No |
| Remove the MSB3277 suppression and its comment from both project files | No |
| Bump `Microsoft.Extensions.Hosting` to 11.0.1 in the same change | No |

- **The snapshot has to come from the server's answer to `tools/list`**, over stdio or an in-memory transport, and that is easiest when WP02 makes the first one. A snapshot of the registered tools, which is how `ToolContractTests` works, shows the loss of `execution` but not the change of the order.
- **The proxy needs nothing.** WP08 removes the client and the `list_changed` notification. Until then, the notification breaks a rule of 2026-07-28 for clients of that version, and the extra request to almcp costs a few milliseconds.
- **PR #9 can't be merged as it is**: the bump alone doesn't compile.

## Worth knowing

Not tried, and not needed for the answer.

- **Structured results.** `UseStructuredContent` and, since [1.2.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v1.2.0), `McpServerToolCreateOptions.OutputSchema` publish an output schema, also for a tool that returns a `CallToolResult`, as ours do (read). `OutputSchema` only works together with `UseStructuredContent` (code, [`McpServerToolCreateOptions`](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/src/ModelContextProtocol.Core/Server/McpServerToolCreateOptions.cs#L130-L150)). Using them would add an `outputSchema` to the contract, so it's a decision and not part of the upgrade.
- **Caching.** The new `ttlMs` and `cacheScope` of list results tell a client how long it may keep `tools/list`. The SDK sends 0 unless the handler or a filter sets a value (code, [`ICacheableResult`](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/src/ModelContextProtocol.Core/Protocol/ICacheableResult.cs) and [`McpServerImpl.SetHandler`](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/src/ModelContextProtocol.Core/Server/McpServerImpl.cs#L1935)). After WP08 the list is static, so a longer time is possible.
- **Tasks** are in a separate package, `ModelContextProtocol.Extensions.Tasks` (read, [Tasks](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/docs/concepts/tasks/tasks.md)). The tool doesn't need it.
- **Roots, Sampling and Logging** are deprecated, with diagnostic `MCP9005` (read, [list of diagnostics](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.5.0/docs/list-of-diagnostics.md#obsolete-apis)). The tool uses none of them: the build gives no such warning (measured).
- **`Title`, the hints, `Icons` and `Meta`** on `McpServerToolCreateOptions` existed in 0.9.0-preview.2 already (code, [`McpServerToolCreateOptions`](https://github.com/modelcontextprotocol/csharp-sdk/blob/v0.9.0-preview.2/src/ModelContextProtocol.Core/Server/McpServerToolCreateOptions.cs#L67-L178)).
- **Support.** 2.5.0 drops .NET 8 and .NET 9 and says that 2.4.x gets no more fixes (read, [2.5.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.5.0)). The tool targets .NET 10, which stays supported (code, `ALCops.Mcp.csproj`).
