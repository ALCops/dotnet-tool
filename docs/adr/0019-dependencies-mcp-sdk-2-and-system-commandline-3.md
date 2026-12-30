# D19. Dependencies: MCP SDK 2.x and System.CommandLine 3.x

- **Status:** Accepted
- **Date:** 2026-12-23

- **Decision:** the tool moves from MCP SDK 0.9.0-preview.2 to a stable 2.x release, and builds its command line on System.CommandLine 3.x.
- **Rationale:** a 1.0 shouldn't depend on a preview SDK (F18). System.CommandLine is what Microsoft's `al` command is built on (F8), and it replaces 0.x's hand-written argument parsing.
- **Rejected:** stay on the preview SDK; keep the hand-written parser.
- **Consequences:** the DevTools folder ships older copies of both libraries (F18). The tool's own copies must keep winning, which works today because its DevTools resolver is only a fallback; a test pins it.
- **Affects:** WP03, WP10.
