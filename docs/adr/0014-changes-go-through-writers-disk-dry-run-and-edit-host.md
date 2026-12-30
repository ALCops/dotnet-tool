# D14. Changes go through writers: disk, dry run and edit host

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** the engine describes each change as edits (UTF-16 ranges) plus a hash of the original text, and writes it through one of three writers: disk, dry run, or the edit host of the process that started the tool.
- **Rationale:** in VS Code the extension must apply the edits itself (D17), while other agents keep 0.x's atomic, encoding-preserving disk writes. .NET and VS Code both count positions in UTF-16 code units, so the ranges map one to one.
- **Rejected:** disk writes only (they collide with unsaved editor changes and can't be undone in the editor, F3).
- **Consequences:** the edit host protocol is specified in `docs/edit-host-protocol.md`: a local pipe (a Windows named pipe, or a Unix socket given by its full path, because .NET maps a bare name to `/tmp/CoreFxPipe_<name>`), newline-delimited JSON-RPC 2.0, and a handshake with the protocol version and a token from an environment variable. A new conflict kind, `UnsavedChanges`, tells the agent that the user must save first. When the pipe is gone, writes fail as `Unavailable` and never fall back to disk. The transport is tested on all three operating systems (D7).
- **Affects:** WP09.

> **Clarification (2026-12-30):** [spike b](../reference/spikes/b-edit-host-transport.md) tested the transport on all three operating systems, and the decision stands. Three details. .NET maps a bare name to `CoreFxPipe_<name>` in the temporary folder, which is `/tmp` only when `TMPDIR` isn't set, so not on macOS. The full path of the socket is at most 103 bytes on macOS and 107 on Linux, and the host checks that, because Node also listens on longer paths. The host uses a new name for each session, because a crash leaves the socket file behind and that blocks the next server on the same path. The pipe is gone when a read returns 0 bytes before the reply is complete, when reading or writing fails, or when connecting fails or times out. After the request was sent, `Unavailable` doesn't tell whether the host applied the edits.
