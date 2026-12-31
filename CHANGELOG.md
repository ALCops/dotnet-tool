# Changelog

Changes to the tool's public contracts ([D23](docs/adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)) and other changes that users notice. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- `tools/list` no longer has `execution.taskSupport`. ModelContextProtocol 2.0 moved tasks to a separate package. The server never declared the `tasks` capability, so no client could use it.
- `tools/list` lists the native tools in name order. The order used to depend on the compiler and the processor count.
- The server also speaks MCP protocol 2026-07-28, where `serverInfo` is in `_meta` under `io.modelcontextprotocol/serverInfo`. `initialize` asking for 2026-07-28, or for a version that sorts after it, now gets error -32022 instead of an answer with 2025-11-25. Apart from the two changes above, the answers to clients of older versions are unchanged.
