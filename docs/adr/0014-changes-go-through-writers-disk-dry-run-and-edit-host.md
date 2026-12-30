# D14. Changes go through writers: disk, dry run and edit host

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** the engine describes each change as edits (UTF-16 ranges) plus a hash of the original text, and writes it through one of three writers: disk, dry run, or the edit host of the process that started the tool.
- **Rationale:** in VS Code the extension must apply the edits itself (D17), while other agents keep 0.x's atomic, encoding-preserving disk writes. .NET and VS Code both count positions in UTF-16 code units, so the ranges map one to one.
- **Rejected:** disk writes only (they collide with unsaved editor changes and can't be undone in the editor, F3).
- **Consequences:** the edit host protocol is specified in `docs/edit-host-protocol.md`: a local pipe (a Windows named pipe, or a Unix socket given by its full path, because .NET maps a bare name to `/tmp/CoreFxPipe_<name>`), newline-delimited JSON-RPC 2.0, and a handshake with the protocol version and a token from an environment variable. A new conflict kind, `UnsavedChanges`, tells the agent that the user must save first. When the pipe is gone, writes fail as `Unavailable` and never fall back to disk. The transport is tested on all three operating systems (D7).
- **Affects:** WP09.
