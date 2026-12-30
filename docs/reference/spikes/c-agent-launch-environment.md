# Spike c. Agent launch environment

Measures what agents give a stdio MCP server, for [D7](../../adr/0007-windows-linux-and-macos-are-first-class-platforms.md) and [D24](../../adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md). Run on 2026-12-30, issue #33.

## Question

Which working directory and PATH do GitHub Copilot CLI, Claude Code and Codex give a stdio MCP server? Does `alcops` start when the registration names it bare and it lives in `~/.dotnet/tools`? Does `dnx <package>` work as the launch line (F22)?

## Answer

- **The full path is the registration that always works.** It started in both measured agents, also with a PATH without `~/.dotnet/tools` and without `dotnet`. The agent's own `mcp add` command with `"$HOME/.dotnet/tools/alcops"` stores it: the shell fills in `$HOME`, in bash and in PowerShell.
- **The bare name works only when the agent's PATH has `~/.dotnet/tools`.** The agent passes on the PATH it was started with. On this Windows machine the folder is in the user's PATH, so programs started from the desktop should have it too. On macOS, .NET doesn't add the folder to PATH.
- **`dnx` works, but it's no way out for a poor PATH.** It needs `dotnet` on PATH, and NuGet at every start: offline it fails, even with a pinned version that's already downloaded. It saves the installation, nothing else.
- **The working directory is the folder the session was started in**, which can be a subfolder of the project. D24 is right not to rely on it.

Codex wasn't measured; its rows come from its documentation and source. Nor were Linux, macOS and agents started from the desktop: issue #41 has the steps.

## What the README has to say

For all three agents, after `dotnet tool install -g ALCops`:

| Agent | Registration for the user |
|---|---|
| Claude Code | `claude mcp add --scope user alcops -- "$HOME/.dotnet/tools/alcops" mcp` |
| GitHub Copilot CLI | `copilot mcp add alcops -- "$HOME/.dotnet/tools/alcops" mcp` |
| Codex (not measured) | `codex mcp add alcops -- "$HOME/.dotnet/tools/alcops" mcp` |

With these notes:

- **In a configuration file, write the path out.** `~` doesn't work there. `${USERPROFILE}/.dotnet/tools/alcops` works in Claude Code and Copilot CLI on Windows; `${HOME}` on Linux and macOS wasn't measured. A bare `$HOME` is for the shell only.
- **In a file that's shared through the repository, use the bare name `alcops`**, because a full path is personal. Whoever gets "failed" there adds `~/.dotnet/tools` to PATH, or registers the tool for themselves.
- **Without installing:** command `dnx`, arguments `ALCops --yes -- mcp`. It needs the .NET 10 SDK, `dotnet` on PATH and a connection. Without a version it runs the newest stable release at each start; a prerelease needs `ALCops@<version>`.
- **Codex passes on few variables.** Someone who relies on `DOTNET_ROOT` (an SDK in another location) or `BCDEVELOPMENTTOOLSPATH` has to list it in `env_vars`.

## Method

[`c/probe.cjs`](c/probe.cjs) is a stdio MCP server with one tool. It returns its working directory, PATH, the `DOTNET_*` variables and the names of all variables, and it logs them when it starts.

- **The registrations:** the probe, the probe with a `cwd` field, and `ALCops.Mcp` (command `alcops-mcp`) by its bare name, by its full path, through `${USERPROFILE}`, through `~`, and through `dnx`, `cmd /c dnx` and `dotnet dnx`. `alcops` itself doesn't exist yet.
- **Claude Code** ran with `claude -p` in a temporary project, with the registrations in its `.mcp.json`. What `claude mcp add --scope user` stored was started through `--mcp-config`, so the working directory of a user registration wasn't measured apart.
- **Copilot CLI** ran with `copilot -p`, with the registrations once in the user's `mcp-config.json` and once in the project's `.mcp.json`. `COPILOT_HOME` pointed to a temporary folder, so no configuration of the user was changed.
- **A poor PATH** was imitated by starting the agent without `~/.dotnet/tools` on PATH, and then also without the folder of `dotnet`.
- **`dnx`** was also started from Node with an `initialize` request, to see its arguments, prompts and errors.

## Versions

| | Version |
|---|---|
| Windows 11 | 10.0.26200 |
| .NET SDK | 10.0.405 |
| Node | 26.15.1 |
| Claude Code | 2.1.358 |
| GitHub Copilot CLI | 1.0.129 |
| Codex | not installed; source read at `rust-v0.180.0` |
| `ALCops.Mcp` | 0.3.0-alpha.4 installed, 0.3.0-alpha.5 with `dnx` |

## Observations

### What the server gets

| | Claude Code | GitHub Copilot CLI | Codex (documented, not measured) |
|---|---|---|---|
| Working directory | The folder where the session starts, also when `.mcp.json` is in a folder above it | The same | The session's folder (source) |
| `cwd` field | Ignored without a message | Works | Works |
| PATH | The agent's own | The agent's own | The agent's own (source) |
| Other variables | Passed on | Passed on, although the documentation says "`PATH` and a small set" | A fixed list, without `DOTNET_*` (source) |
| `env` field | Works | Works | Works |
| `${VAR}` in `command` | Works | Works | Not documented |
| Time to start | 30 s, `MCP_TIMEOUT` | Not measured | 10 s, `startup_timeout_sec` |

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
- **It's a script, not a program.** Node's `spawn` without a shell doesn't find it on Windows (`ENOENT`). Claude Code and Copilot CLI do, and Codex's source looks it up through `PATHEXT`. `dotnet dnx` works everywhere, but Microsoft calls it a hidden alias.
- **No prompt:** with a pipe as input it downloads and starts without asking, with or without `--yes`. SDK 10.0.405 accepts `--yes` but leaves it out of its help, and the documentation says it's new in .NET 11.
- **It takes its own options from the tool's arguments.** `dnx ALCops.Mcp mcp --configfile x.json` fails, because `--configfile` belongs to `dnx`. After `--`, everything reaches the tool.
- **The version:** `dnx ALCops.Mcp` ran 0.2.0, the newest stable. `--prerelease` or `@<version>` gives an alpha.
- **Offline:** "Unable to load the service index", after 13 to 18 seconds, also for `ALCops.Mcp@0.3.0-alpha.5` that was already downloaded. The installed tool started offline as usual.
- **The first start** with a download took 3 seconds here. A slow connection can go past Codex's 10 seconds.

### PATH when the agent isn't started from a terminal

- **Windows:** `~/.dotnet/tools` is in the user's PATH and the folder of `dotnet` in the machine's. Programs started from the desktop should get both; only the two PATH values were measured, not such a start. An agent that was already open when .NET added the folder needs a restart.
- **macOS and Linux, documented:** .NET doesn't add `~/.dotnet/tools` to PATH on macOS 10.15 and later, nor on Linux when the SDK came from a `.tar.gz` ([troubleshooting .NET tools](https://learn.microsoft.com/dotnet/core/tools/troubleshoot-usage-issues)).
- **VS Code, documented:** started from the desktop on macOS or Linux, it reads the environment of the user's shell first, and goes on without it when that takes more than 10 seconds ([FAQ](https://code.visualstudio.com/docs/supporting/faq)). Its `mcp.json` has a `cwd` field, by default the workspace folder ([reference](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)).
- **The Claude desktop app, documented:** on Windows it uses the user's and the machine's PATH, not the PowerShell profile. Elsewhere, the shell profile has to set PATH ([desktop](https://code.claude.com/docs/en/desktop)).
- **The ChatGPT desktop app and Codex's IDE extension** share `config.toml` with the CLI ([MCP](https://learn.chatgpt.com/docs/extend/mcp)). Which PATH they have isn't documented.

The other sources: [Claude Code, MCP](https://code.claude.com/docs/en/mcp), [Copilot CLI, MCP servers](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-mcp-servers), [`dotnet tool exec`](https://learn.microsoft.com/dotnet/core/tools/dotnet-tool-exec), and Codex's [`rmcp-client`](https://github.com/openai/codex/tree/rust-v0.180.0/codex-rs/rmcp-client/src) (`utils.rs`, `program_resolver.rs`, `stdio_server_launcher.rs`).

## For WP10 and WP12

- **WP10:** the launch line works from any working directory. A relative path in `--projects` or `--config` would follow the folder where the session was started, so a registration has to use full paths, or `add_project`.
- **WP10:** `dnx ALCops@<version> --yes -- mcp` belongs in the check of the first alpha, next to the installed tool. No option of `alcops` needs another name for `dnx`, as long as `--` is there.
- **WP12:** the Quick Start uses the table and notes above, with the full path first and `dnx` as the way to try the tool. The configuration that nuget.org generates from `.mcp/server.json` has to be checked for the `--`.
- **WP12:** D7 names `dnx` as a way out when `~/.dotnet/tools` isn't on PATH. That holds only when `dotnet` is on PATH.
