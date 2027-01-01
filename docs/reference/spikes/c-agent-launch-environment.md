# Spike c. Agent launch environment

Measures what agents give a stdio MCP server, for [D7](../../adr/0007-windows-linux-and-macos-are-first-class-platforms.md) and [D24](../../adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md). Run on 2026-12-30, issue #33.

## Question

Which working directory and PATH do GitHub Copilot CLI, Claude Code and Codex give a stdio MCP server? Does `alcops` start when the registration names it bare and it lives in `~/.dotnet/tools`? Does `dnx <package>` work as the launch line (F22)?

## Answer

- **Register the full path.** It started in every case measured: both agents, on Windows with .NET in its default location, also with a PATH without `~/.dotnet/tools` and without `dotnet`. With .NET in another location, the tool may need `DOTNET_ROOT` to find the runtime ([documented](https://learn.microsoft.com/dotnet/core/tools/troubleshoot-usage-issues), not measured). The agent's own `mcp add` command with `"$HOME/.dotnet/tools/alcops"` stores the full path: the shell fills in `$HOME`, in bash and in PowerShell.
- **The bare name works only when the agent's PATH has `~/.dotnet/tools`.** The agent passes on the PATH it was started with. On this Windows machine the folder is in the user's PATH, so programs started from the desktop should have it too. On macOS, .NET doesn't add the folder to PATH.
- **`dnx` helps only when `dotnet` is on PATH and NuGet can be reached.** Then it also starts without `~/.dotnet/tools` on PATH. It asks NuGet at every start: offline it failed, even with a pinned version that was already downloaded.
- **The working directory is the folder the session was started in**, which can be a subfolder of the project. D24 is right not to rely on it.

Codex wasn't measured; its rows come from its documentation and source. Nor were Linux, macOS and agents started from the desktop: issue #41 has the steps.

## What the README has to say

For all three agents, after `dotnet tool install -g ALCops`. The commands are for bash or PowerShell. `cmd` doesn't fill in `$HOME`: there, the path is `"%USERPROFILE%\.dotnet\tools\alcops"` (not measured).

| Agent | Registration for the user |
|---|---|
| Claude Code | `claude mcp add --scope user alcops -- "$HOME/.dotnet/tools/alcops" mcp` |
| GitHub Copilot CLI | `copilot mcp add alcops -- "$HOME/.dotnet/tools/alcops" mcp` |
| Codex (not measured) | `codex mcp add alcops -- "$HOME/.dotnet/tools/alcops" mcp` |

With these notes:

- **In a configuration file, write the path out.** In Claude Code and Copilot CLI on Windows, `~` doesn't work there and `${USERPROFILE}/.dotnet/tools/alcops` does. Not measured: Codex, `${HOME}` on Linux and macOS, and a bare `$HOME`. Claude Code documents only `${VAR}` and `${VAR:-default}`; Copilot CLI documents `$VAR` for `env` and says nothing about `command`.
- **In a file that's shared through the repository, use the bare name `alcops`**, because a full path is personal. Whoever gets "failed" there adds `~/.dotnet/tools` to PATH and restarts the agent. The commands in the table don't help: they write the user's configuration, and a project's entry with the same name goes before it in both agents (documented). What does go before the shared entry, documented but not measured: in Claude Code, the same command with `--scope local`; in Copilot CLI, `--additional-mcp-config`, for one session.
- **Without installing:** command `dnx`, arguments `ALCops --yes -- mcp`. It needs the .NET 10 SDK, `dotnet` on PATH and a connection. Without a version it runs the newest stable release at each start; a prerelease needs `ALCops@<version>` or `--prerelease` before the `--`.
- **With .NET in a location that isn't the default**, the tool may need `DOTNET_ROOT`. An agent that was started without it, for example from the desktop, can get it from the registration's `env` field (documented, not measured).
- **Codex passes on few variables.** Someone who relies on `DOTNET_ROOT`, `BCDEVELOPMENTTOOLSPATH`, `ALCOPS_ANALYZERS` or `ALCOPS_ANALYZERS_CACHE`, or on a proxy set through the proxy variables (`HTTPS_PROXY`, `https_proxy`, `ALL_PROXY`, `NO_PROXY`), has to list those variables in `env_vars`. Behind such a proxy, the tool can't download the analyzers without them. This was read from Codex's source, not measured.

## Method

[`c/probe.cjs`](c/probe.cjs) is a stdio MCP server with one tool. It returns its working directory, PATH, the `DOTNET_*` variables, `CLAUDE_PROJECT_DIR`, the names of all variables, its executable and its arguments, and it logs them when it starts. It also logs the name and version of the client and its protocol version.

- **The registrations:** the probe, the probe with a `cwd` field, and `ALCops.Mcp` (command `alcops-mcp`) by its bare name, by its full path, through `${USERPROFILE}`, through `~`, and through `dnx`. `alcops` itself doesn't exist yet.
- **The `dnx` registrations** were `dnx ALCops.Mcp@0.3.0-alpha.5 --yes`, `cmd /c dnx ALCops.Mcp@0.3.0-alpha.5 --yes` and `dotnet dnx ALCops.Mcp@0.3.0-alpha.5 --yes`.
- **Claude Code** ran with `claude -p` in a temporary project, with the registrations in its `.mcp.json`. What `claude mcp add --scope user` stored was started through `--mcp-config`, so the working directory of a user registration wasn't measured apart.
- **Copilot CLI** ran with `copilot -p`, with the registrations once in the user's `mcp-config.json` and once in the project's `.mcp.json`. `COPILOT_HOME` pointed to a temporary folder, so no configuration of the user was changed.
- **A poor PATH** was imitated by starting the agent without `~/.dotnet/tools` on PATH, and then also without the folder of `dotnet`.
- **`dnx`** was also started from Node with an `initialize` request, to see its arguments, prompts and errors.
- **Offline** was imitated with a proxy address where nothing listens: `HTTPS_PROXY` and `HTTP_PROXY` set to `http://127.0.0.1:9`, only for the commands under test. The spike ran `dotnet dnx ALCops.Mcp@0.3.0-alpha.5 --yes` and `alcops-mcp` that way. The review of this note (pull request #42, 2026-12-30) repeated it with `dotnetsay`, which downloads nothing itself, on the same SDK. From an empty folder, with `NUGET_PACKAGES` and `NUGET_HTTP_CACHE_PATH` set to empty folders:

  ```sh
  dotnet dnx dotnetsay@2.1.7 --yes --allow-roll-forward --source https://api.nuget.org/v3/index.json -- hello
  ```

  It ran once online, then with `HTTPS_PROXY`, `HTTP_PROXY` and `ALL_PROXY` set to `http://127.0.0.1:9`, first with the HTTP cache of the online run and then with an empty one.

## Versions

| | Version |
|---|---|
| Windows 11 | 10.0.26200 |
| .NET SDK | 10.0.405 |
| Node | 26.15.1 |
| Claude Code | 2.1.358 |
| GitHub Copilot CLI | 1.0.129 |
| Codex | not installed; source read at `rust-v0.180.0` |
| `ALCops.Mcp` | 0.3.0-alpha.4 installed, 0.3.0-alpha.5 in the `dnx` registrations |

## Observations

### What the server gets

| | Claude Code | GitHub Copilot CLI | Codex (documented, not measured) |
|---|---|---|---|
| Working directory | The folder where the session starts, also when `.mcp.json` is in a folder above it | The same | The session's folder (source) |
| `cwd` field | Ignored without a message | Works | Works |
| PATH | The agent's own | The agent's own | The agent's own (source) |
| Other variables | Passed on | Passed on, although the documentation says "`PATH` and a small set" | A fixed list, without `DOTNET_*` (source) |
| `env` field | (documented) | (documented) | Works |
| `${VAR}` in `command` | Works | Works | Not documented |
| Time to start | 30 s, `MCP_TIMEOUT` (documented) | `timeout`, 30 s by default, but at least 60 s to connect (documented) | 10 s, `startup_timeout_sec` |

- Claude Code sets `CLAUDE_PROJECT_DIR` for the server. It was the folder where the session started, not the folder of `.mcp.json`. In `args`, `${CLAUDE_PROJECT_DIR:-.}` became `.`, as documented.
- `claude -p` loads the servers of a project's `.mcp.json` without asking.
- `copilot -p` skips a project's `.mcp.json` when the folder isn't trusted, with a warning. With `GITHUB_COPILOT_PROMPT_MODE_WORKSPACE_MCP=true` it loaded them from the project folder, but not from a subfolder, and then without a warning (three runs). With the folder in `trustedFolders`, it loaded them from the subfolder too.

### Which registration starts

The results were the same in Claude Code and Copilot CLI:

| Command | The user's PATH | Without `~/.dotnet/tools` | Also without `dotnet` |
|---|---|---|---|
| `alcops-mcp` | Starts | **Fails** | **Fails** |
| Full path, with or without `.exe` | Starts | Starts | Starts |
| `${USERPROFILE}/.dotnet/tools/alcops-mcp` | Starts | Starts | Starts |
| `~/.dotnet/tools/alcops-mcp` | **Fails** | **Fails** | **Fails** |
| `dnx`, `cmd /c dnx`, `dotnet dnx` | Starts | Starts | **Fails** |

- Claude Code connected to the installed tool in 0.5 to 0.7 seconds, and through `dnx` in 1.4 to 2.3 seconds.
- Claude Code says "Connection closed" for a command it can't find. Copilot CLI says "program not found".
- `claude mcp add` and `copilot mcp add` with `"$HOME/.dotnet/tools/alcops-mcp"` stored the full path, from Git Bash and from Windows PowerShell 5.1. The stored registrations start.

### `dnx`

- **Where it is:** the SDK installs `dnx.cmd` next to `dotnet.exe`, so it's on PATH when `dotnet` is. It runs `dotnet dnx`.
- **It's a script, not a program.** Node's `spawn` without a shell doesn't find it on Windows (`ENOENT`). Claude Code and Copilot CLI do, and Codex's source looks it up through `PATHEXT`. `dotnet dnx` avoids the script lookup, because `dotnet` is a program, but Microsoft calls it a hidden alias.
- **No prompt:** with a pipe as input it downloads and starts without asking, with or without `--yes`. SDK 10.0.405 accepts `--yes` but leaves it out of its help, and the documentation says it's new in .NET 11.
- **It takes its own options from the tool's arguments.** `dnx ALCops.Mcp mcp --configfile x.json` fails, because `--configfile` belongs to `dnx`. After `--`, everything reaches the tool.
- **The version:** `dnx ALCops.Mcp`, without a version, ran 0.2.0, the newest stable. `--prerelease` or `@<version>` gives an alpha.
- **It needs a connection at every start.** The [documentation](https://learn.microsoft.com/dotnet/core/tools/dotnet-tool-exec) says it checks the version you specify, or the latest if you specify none, against the configured feeds, and only then downloads the package if it isn't in the cache. The SDK's source has no shortcut for an exact version (`ToolExecuteCommand`, `GetNuGetVersion`; read in the review). The runs agree ([Method](#method)). The package was already downloaded in every offline run:

  | Run | HTTP cache | Result |
  |---|---|---|
  | `dotnetsay@2.1.7`, online | Empty | Exit code 0 |
  | `dotnetsay@2.1.7`, offline | From the online run | Exit code 1, connection refused at `127.0.0.1:9` |
  | `dotnetsay@2.1.7`, offline | Empty | Exit code 1, "Unable to load the service index for source" |
  | `ALCops.Mcp@0.3.0-alpha.5`, offline | The user's | Exit code 1 after 13 seconds, connection refused at `127.0.0.1:9` |
  | `ALCops.Mcp@0.3.0-alpha.5`, offline | Empty | Exit code 1 after 18 seconds, "Unable to load the service index for source" |

  The installed `alcops-mcp` started offline as usual.
- **The first start** with a download took 3 seconds here. A slow connection can go past Codex's 10 seconds.

### PATH when the agent isn't started from a terminal

- **Windows:** `~/.dotnet/tools` is in the user's PATH and the folder of `dotnet` in the machine's. Programs started from the desktop should get both; only the two PATH values were measured, not such a start. An agent that was already open when .NET added the folder needs a restart.
- **macOS and Linux, documented:** .NET doesn't add `~/.dotnet/tools` to PATH on macOS 10.15 and later, nor on Linux when the SDK came from a `.tar.gz` ([troubleshooting .NET tools](https://learn.microsoft.com/dotnet/core/tools/troubleshoot-usage-issues)).
- **VS Code, documented:** started from the desktop on macOS or Linux, it reads the environment of the user's shell first, and goes on without it when that takes more than 10 seconds ([FAQ](https://code.visualstudio.com/docs/supporting/faq)). Its `mcp.json` has a `cwd` field, by default the workspace folder ([reference](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)).
- **The Claude desktop app, documented:** on Windows it uses the user's and the machine's PATH, not the PowerShell profile. Elsewhere, the shell profile has to set PATH ([desktop](https://code.claude.com/docs/en/desktop)).
- **The ChatGPT desktop app and Codex's IDE extension** share `config.toml` with the CLI ([MCP](https://learn.chatgpt.com/docs/extend/mcp)). Which PATH they have isn't documented.

The other sources: [Claude Code, MCP](https://code.claude.com/docs/en/mcp), [Copilot CLI, MCP servers](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-mcp-servers) and its [command reference](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-command-reference), [`dotnet tool exec`](https://learn.microsoft.com/dotnet/core/tools/dotnet-tool-exec), and Codex's [`rmcp-client`](https://github.com/openai/codex/tree/rust-v0.180.0/codex-rs/rmcp-client/src) (`utils.rs`, `program_resolver.rs`, `stdio_server_launcher.rs`).

## For WP10 and WP12

- **WP10:** the launch line works from any working directory. A relative path in `--projects` or `--config` would follow the folder where the session was started, so a registration has to use full paths, or `add_project`.
- **WP10:** `dnx ALCops@<version> --yes -- mcp` belongs in the check of the first alpha, next to the installed tool. No option of `alcops` needs another name for `dnx`, as long as `--` is there.
- **WP12:** the Quick Start uses the table and notes above, with the full path first and `dnx` as the way to try the tool. The configuration that nuget.org generates from `.mcp/server.json` has to be checked for the `--`. Until the first stable release, `dnx ALCops` without a version has nothing to run: WP12 checks `dnx ALCops@<version> --yes -- mcp`, and WP13 checks the line as the README shows it.
- **WP12:** D7 names `dnx` as a way out when `~/.dotnet/tools` isn't on PATH. That holds only when `dotnet` is on PATH, so D7 has a clarification.
