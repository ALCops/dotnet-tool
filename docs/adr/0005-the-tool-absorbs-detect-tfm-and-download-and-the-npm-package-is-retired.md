# D5. The tool absorbs `detect-tfm` and `download`, and the npm package is retired

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** `alcops` gains `detect-tfm` (from a BC artifact URL, the VS Marketplace, the NuGet DevTools or a compiler folder) and `download`, ported from `@alcops/core` 0.2.0; `@alcops/core` is deprecated on npm, and its code moves into the Azure DevOps extension, which keeps bundling it.
- **Rationale:** one ALCops command line for every job, and one owner of the command name `alcops`, which both packages install today (F23). The tool already detects a DevTools folder's target framework and downloads the ALCops analyzers for itself, and .NET reads assembly metadata and zip archives natively.
- **Rejected:** split the two by purpose, with npm installing analyzers on Node alone and its command renamed (two command lines to document and maintain); keep npm as a library without a command (a published package for a single consumer). Both need less software on the machine; that cost is accepted here.
- **Consequences:** pipelines need .NET 10 to run `alcops download`, also when they build an older BC version whose compiler targets `net8.0` or `netstandard2.0`; the documentation shows how to install it in Azure DevOps and GitHub Actions. `detect-tfm` and `download` start without BC DevTools (D2). Their JSON output matches `@alcops/core` 0.2.0 where possible, and every difference is in the migration guide. Users who installed `@alcops/core` globally must uninstall it, or its `alcops` command shadows the tool's. Three copies of the detection and download logic remain, two in TypeScript in the Azure DevOps and VS Code extensions (F24) and one in C# in the tool; consolidating them is follow-up work.
- **Affects:** WP01, WP11, WP12, WP13; azure-devops-extension and npm-package work.
