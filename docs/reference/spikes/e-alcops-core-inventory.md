# Spike e. @alcops/core inventory

The specification WP11 ports `detect-tfm` and `download` from ([D5](../../adr/0005-the-tool-absorbs-detect-tfm-and-download-and-the-npm-package-is-retired.md), F23, F24), and the source of the differences WP12 puts in the migration guide. Run on 2026-12-30, issue #35.

## Question

What exactly does `@alcops/core` 0.2.0 do, for each of the four detectors behind `detect-tfm` and for `download`: inputs, network calls, parsing, JSON, exit codes and errors?

## Answer

**The port must reproduce exactly**, except where [D27](../../adr/0027-al-style-option-names-and-one-name-per-concept.md) and the proposed differences below say otherwise once WP11 decides them: the commands and what their options do, the JSON on stdout (keys, their order, `source` values and `details` texts, as UTF-8 with two-space indentation and LF), logs on stderr only, the order in which each detector looks, and the names and flat layout of the files `download` writes. How the options are spelled isn't fixed here (issue #47). The bytes don't come for free: .NET's default serializer writes `→` as `\u2192` and CRLF on Windows.

**It may differ** in exit codes, `toolVersion`, log and error texts, the `User-Agent`, time-outs and proxy use. The full list is under [Differences for the migration guide](#differences-for-the-migration-guide).

**It should not copy five results that are wrong or contradict the README.** Each changes the target framework or the files a user gets, so WP11 decides them one by one:

1. `nuget-devtools` answers `net8.0` for DevTools 18, where the README promises `net10.0` and `marketplace` answers `net10.0`.
2. AL 5 to 12 (tested: 5, 10, 11 and 12) is detected as `net4.8` since 0.2.0, where 0.1.2 said `netstandard2.0`. `download` then installs the `net8.0` analyzers.
3. `download` can pick analyzers for a newer framework than the target: `net10.0` for `net9.0`.
4. `download --detect-using <folder>` fails, although the README shows it.
5. For the sandbox artifacts of BC 24.5 and 26.5, the manifest gives `net8.0` and the compiler DLL in the same artifact `netstandard2.0`.

## Method

Every statement is one of these:

- **Measured**: run here, with the published package.
- **Code**: read in `../npm-package` at tag `v0.2.0`, with the file name. Nothing was run for it.
- **Read**: documentation, with its name or a link.

The published tarball ran with `node <package>/dist/cli.js` from an empty folder. A preload script outside the package logged each `https` request with its method, URL, headers and status. Where the command line can't show something, such as every DLL in a VSIX, a script called the functions that the package exports. Downloads went to a scratch folder.

**The tarball is what the tag builds** (Measured): `gitHead` on npm is the commit of `v0.2.0` (`fd2e113`), and `dist/cli.js` and `dist/index.js` are byte-identical to a local build of that commit. Only the source maps and the line endings of `README.md` differ. SHA-256 of the tarball: `db0d8a52810891725c2bc1acaf55b1de06af5a8927aa868328a8445785c051c1`.

## Versions

| | Version |
|---|---|
| `@alcops/core` | 0.2.0, published 2026-09-09; 0.1.2 to compare the VSIX layouts |
| Node | 26.15.1 (the package asks for 20 or newer) |
| .NET, for the serializer and proxy checks | 10.0.16; System.CommandLine 3.0.1 |
| DevTools from NuGet | 16.2.28.57946, 17.0.34.45391, 18.0.41.39415, 18.1.43.24897, 30.0.47.38153-beta |
| AL Language extension from the Marketplace | 12.7.964847, 13.1.1065068, 15.2.1630495, 16.10.2902954, 17.10.2902953, 18.1.2842859, 30.0.3128326 (pre-release) |
| BC artifacts | Sandbox 15.4 to 29.2 and on-premises 9.0 to 29.0, country `w1` |
| `ALCops.Analyzers` | 1.4.1, 1.5.0-beta.1 |
| VS Code extension, for F24 | commit `3e63a44` |
| OS | Windows 11, 10.0.26200 |

## The command line

```
alcops detect-tfm bc-artifact <url>
alcops detect-tfm marketplace [current | prerelease | <version>]      default: current
alcops detect-tfm nuget-devtools [latest | preview | <version>]       default: latest
alcops detect-tfm compiler-path <dir>
alcops download --output <dir> (--tfm <tfm> | --detect-using <input> [--detect-from <source>]) [--version <ver>]
```

`--verbose` and `--help` work in any position.

| Behaviour | Evidence |
|---|---|
| Success writes one JSON document to stdout. Everything else goes to stderr, the help text included | Measured |
| The JSON is UTF-8 without BOM, indented by two spaces, with LF on Windows too and one LF at the end. `→` is written as itself | Measured |
| Exit code 0 on success and for `--help`, 1 for everything else. There is no third code. With an error, stdout is empty | Measured |
| An error is one message, `Error: <message>`, which can span lines: `compiler-path` adds a line per DLL when their frameworks differ. The usage text follows it when the command or the subcommand is missing or unknown, or when `--output` is missing. No arguments at all prints only the usage | Measured |
| Log lines have no prefix. `[warn] ` marks a warning and `[debug] ` a line that only `--verbose` shows | Measured |
| Only `--option value` works. `--tfm=net8.0` is ignored, and the error is then that `--tfm` is missing | Measured |
| An option takes the next argument whatever it is: `--output --tfm net8.0` writes to a folder named `--tfm` | Measured |
| `download` ignores unknown options and extra arguments, and `detect-tfm` ignores whatever follows its input | Measured |
| Where `detect-tfm` expects its input, an unknown option is the input: `detect-tfm marketplace --foo` fails with `Version --foo not found on VS Marketplace`, and `compiler-path --foo` looks for a folder named `--foo` | Measured |
| Of a repeated option, the first counts | Measured |
| The package reads no environment variables of its own. The temporary folder comes from the OS | Code: `src/` |

## The network

These apply to every command.

| Behaviour | Evidence |
|---|---|
| HTTPS only. An `http://` URL fails with `Protocol "http:" not supported. Expected "https:"` | Measured |
| No authentication anywhere. For an artifact URL that needs a token, the token is in its query string | Code: all request functions |
| No time-out and no retry, so a connection that stalls hangs the command | Code: `http-client.ts`, `http-range.ts`, `bc-artifact-url.ts` |
| Redirects are followed at most five times, only to an absolute URL. The Marketplace query follows none, and its redirect is an error | Code: the same files, `detectors/marketplace.ts` |
| `User-Agent: ALCops/0.2.0 (Node.js <version>; <os type> <os release>)`, but only on the NuGet registration requests and the package download. All other requests send none | Measured |
| `HTTPS_PROXY` is not used: with a proxy that doesn't exist, the command still succeeds | Measured (Node 26) |
| Offline, the error is Node's own, such as `getaddrinfo ENOTFOUND <host>` | Measured |

### Reading one file from a remote ZIP

Three detectors read a file from a large ZIP without downloading all of it. A read takes five requests to the same URL (Measured; Code: `http-range.ts`):

1. `HEAD`, for the size from `Content-Length`.
2. `GET` with `Range`: the last 65,557 bytes, or the whole file if it's smaller, to find the end record.
3. `GET` with `Range`: the central directory.
4. `GET` with `Range`: 30 bytes, the local header of the entry.
5. `GET` with `Range`: the compressed data. Methods 0 (stored) and 8 (deflate) are supported.

- **The status of the `HEAD` isn't checked.** For a URL that doesn't exist, NuGet and the artifact host answer without a length, so the user reads `Server did not return Content-Length header` and not that the version is unknown (Measured for 400, 403 and 404).
- Any 2xx is accepted for a range request, also a 200 with the whole file. ZIP64 isn't supported (Code: `http-range.ts`).
- The other errors of these steps are `HTTP <status> for <url>`, `Too many redirects`, `ZIP EOCD signature not found`, `Invalid local file header signature` and `Unsupported compression method: <n>` (Code: `http-range.ts`). The tables per detector don't repeat them.
- With `HttpClient`, `ZipArchive` needs a seekable stream over range requests, or the same steps by hand.

### Reading the target framework from a DLL

All detectors except the manifest route of `bc-artifact` read `Microsoft.Dynamics.Nav.CodeAnalysis.dll`. They search its bytes and don't parse metadata (Code: `binary-tfm.ts`):

- **Target framework**: the text `TargetFrameworkAttribute` has to be there. Then the first of `.NETCoreApp,Version=v`, `.NETStandard,Version=v` and `.NETFramework,Version=v` that is found counts, in that order, with the digits and dots after it. They become `net8.0`, `netstandard2.1` and `net4.8`.
- **Assembly version**: the text `AssemblyFileVersionAttribute` has to be there. Then the first attribute value that looks like a four-part version counts. It is the file version, not the assembly version.

`System.Reflection.Metadata` can read both attributes directly. For the DLLs from NuGet, the file version is the package version.

## Detector: bc-artifact

**Input**: `https://<host>/<type>/<version>/<country>`, with an optional query string.

**Order** (Code: `detectors/bc-artifact.ts`; every step measured):

1. Read `manifest.json` from the artifact by range requests. If `dotNetVersion` has a value, its major gives the answer: 8 or higher is `net<major>.0`, anything else `netstandard2.1`. Five requests.
2. Otherwise download the whole `core` artifact, the same URL with `core` as the country, and read `ALLanguage.vsix` in it.
3. If that download fails, read `ALLanguage.vsix` from the `platform` artifact by range requests. The URL is `platformUrl` of the manifest when it has one (relative to the host, or absolute), and otherwise the same URL with `platform` as the country.

Details that a port can miss:

- `manifest.json` is UTF-16 LE with a BOM in older sandbox artifacts (16.0 to 23.5, Measured) and UTF-8 in the others.
- An entry is found by its exact name first, then by its file name behind `/` or `\`. In `platform`, the path has backslashes (Measured).
- In the VSIX, `extension/bin/` is tried first and `extension/bin/Analyzers/` second, by exact path.
- Any failure in step 1 leads to step 2, an unreachable host too. In step 2 only a failed download leads on. A `core` without the VSIX or the DLL is an error (Code).
- The query string goes along to `core` and to the built `platform` URL (Measured), but not to a `platformUrl` from the manifest, relative or absolute (Code: `resolvePlatformUrl` in `detectors/bc-artifact.ts` returns an `https://` value unchanged, and the package test "uses full https platformUrl from manifest as-is" confirms it).
- **A token in the URL ends up in the output**, because the full URL, query string included, is part of:
  - `details`, by every route except a `platformUrl` from the manifest, relative or absolute (Code: `detectors/bc-artifact.ts`). A port that appended it there could send the token to another host.
  - The log. `detect-tfm` shows it, and the targets of redirects, only with `--verbose`. `download` always logs the input of `--detect-using` (Code: `detectors/bc-artifact.ts`, `bc-artifact-url.ts`, `http-range.ts`, `download/download-command.ts`).
  - Errors and warnings: `Invalid BC artifact URL format: … URL: <url>` (Measured), and `HTTP <status> for <url>`, which is the error for `platform` and is inside the `[warn] Manifest not available (…)` line for the manifest (Code: `http-range.ts`). `bc-artifact-url.ts` builds the same message for `core`, but the detector drops it (Code).

**What the artifacts hold** (Measured, `w1`, for the minors 0 and 5 of each major, the newest build of each in Microsoft's index):

| Artifacts | `dotNetVersion` | `core` | Route |
|---|---|---|---|
| Sandbox 29.0 | Yes | Yes, 24.5 MB | 1: five small requests |
| Sandbox 24.5 to 28.5 | Yes | Yes, 273 to 330 MB | 1: five small requests |
| Sandbox 24.0 | Empty | Yes | 2: 277 MB |
| Sandbox 19.5 and 20.5 to 23.5 | No | Yes | 2: 122 to 168 MB |
| Sandbox 16.0 to 19.0, and 20.0 | No | No | 3: 111 MB for 16.0 |
| On-premises 9.0 to 29.0, all 36 | No | No | 3 |

So for on-premises artifacts the fast route never works.

The sizes of `core` are the `Content-Length` of a `HEAD` request, for the newest build of every minor from 19.5 to 29.2 that has one. From 24.5 on, the smallest are 29.0 to 29.2 (24.5 MB), then 26.4 (273.0 MB), and the largest are 28.0 to 28.5 (329.7 MB).

**Where the routes disagree** (Measured):

| Artifact | Manifest | `CodeAnalysis.dll` in the VSIX |
|---|---|---|
| Sandbox 24.5 and 26.5 | `net8.0` | `netstandard2.0`, in every folder |
| On-premises 26.5 | | `netstandard2.0`, which is the answer |
| Sandbox 27.0, 27.5, 28.5 and 29.0 | `net10.0` | `net10.0` |

`dotNetVersion` alone doesn't say which framework the compiler was built for. Whether the `net8.0` or the `netstandard2.1` analyzers work in that compiler wasn't tested.

**Output** (Measured), with `tfm`, `source` and `details` always there:

```json
{
  "tfm": "net10.0",
  "source": "bc-artifact",
  "details": "dotNetVersion=<version> from https://<host>/sandbox/<version>/w1"
}
```

By the other routes, `details` is `assemblyVersion=<version> from core artifact <url>` or `assemblyVersion=<version> from platform artifact <url>`. Without an assembly version, that first part is left out (Code).

**Errors**, exit code 1:

| Case | Message | Evidence |
|---|---|---|
| No URL | `bc-artifact requires a URL argument` | Measured |
| Fewer than six parts between slashes | `Invalid BC artifact URL format: expected at least 6 segments, got <n>. URL: <url>`, after a failed request | Measured |
| Unknown version, or a wrong token | `Server did not return Content-Length header`, after two `[warn]` lines | Measured |
| Host not found | `getaddrinfo ENOTFOUND <host>` | Measured |
| No VSIX in the artifact | `Entry not found in ZIP buffer: ALLanguage.vsix` for `core`, `Entry not found in ZIP: ALLanguage.vsix` for `platform` | Code: `zip-local.ts`, `http-range.ts` |
| DLL in neither folder of the VSIX | `Entry not found in ZIP buffer. Probed: <paths>` | Code: `zip-local.ts` |
| No framework in the DLL | `Could not detect target framework from CodeAnalysis DLL` | Code: `vsix-tfm.ts` |

The host in the README's examples, `bcartifacts.azureedge.net`, no longer resolves (Measured). The runs used `bcartifacts-exdbf9fwegejdqak.b02.azurefd.net`.

**Tests**: `tests/detectors/bc-artifact.test.ts` (14), `tests/shared/bc-artifact-url.test.ts` (7), `version-threshold.test.ts` (6), `vsix-tfm.test.ts` (6), `vsix-tfm.e2e.test.ts` (3), `zip-local.test.ts` (16).

## Detector: marketplace

**Input**: `current` (default), `prerelease`, or an exact extension version. `latest` and `preview` are taken as versions and fail (Measured).

**Network** (Measured), six requests:

1. `POST https://marketplace.visualstudio.com/_apis/public/gallery/extensionquery?api-version=3.0-preview.1`, with `Content-Type: application/json` and `Accept: application/json;api-version=3.0-preview.1`. The body asks for `ms-dynamics-smb.al` (filter type 7), target `Microsoft.VisualStudio.Code` (8), `4096` for filter type 12, asset type `Microsoft.VisualStudio.Services.VSIXPackage` and `flags` 147. There is no paging: one answer held all 201 versions.
2. The five range requests, to the `source` URL of that asset on `ms-dynamics-smb.gallerycdn.vsassets.io`.

**Parsing** (Code: `detectors/marketplace.ts`):

- Versions without a VSIX asset are skipped. A version is a pre-release when its property `Microsoft.VisualStudio.Code.PreRelease` is `true`.
- `current` is the first stable version in the order of the answer, and `prerelease` the first pre-release. Nothing is sorted. Without a pre-release, `prerelease` falls back to the first stable with a warning.
- The DLL is looked up as in `bc-artifact`: `extension/bin/` first, then `extension/bin/Analyzers/`.

**The flat folder isn't only AL 18** (Measured). The comment in `types.ts` says older VSIXs never have the DLL directly in `extension/bin/`. They do, up to AL 12:

| VSIX | `bin/` | `bin/Analyzers/`, `bin/win32/`, `bin/darwin/` | Answer in 0.2.0 |
|---|---|---|---|
| Artifacts BC 21.5, 22.5 and 23.5 (AL 10 to 12) | `net4.8` | `netstandard2.0` | `net4.8` |
| Artifact BC 15.4 (AL 4) | `net4.7.2` | none in `Analyzers/` | `net4.7.2`; 0.1.2 fails |
| Artifact BC 16.0 (AL 5) | `net4.8` | `netstandard2.0` in `Analyzers/` | `net4.8`; **0.1.2 says `netstandard2.0`** |
| Marketplace 12.7.964847 | `net4.8` | `netstandard2.0` in `Analyzers/` | `net4.8`; **0.1.2 says `netstandard2.0`** |
| Marketplace 13.1 and 15.2 | none | `netstandard2.0` in `Analyzers/` | `netstandard2.0` |
| Marketplace 16.10 and 17.10 | none | `net10.0` in `Analyzers/` | `net10.0` |
| Marketplace 18.1 and 30.0 | `net10.0` | none in `Analyzers/` | `net10.0`; 0.1.2 fails |

0.1.2 looks in `Analyzers/` only. 0.2.0 looks in `bin/` first, so the answer for AL 5 to 12 changed when AL 18 support came. Looking in `Analyzers/` first and in `bin/` second gives the 0.1.2 answers back and still finds AL 18, for the VSIXs listed here.

**Output** (Measured). This detector adds two fields, and its `source` is `vs-marketplace`, not `marketplace` as in the README. When the assembly version isn't found, `assemblyVersion` is `null` and `details` is only `extensionVersion=<version>`, without the second part (Code: `detectors/marketplace.ts`).

```json
{
  "tfm": "net10.0",
  "source": "vs-marketplace",
  "details": "extensionVersion=<version>, assemblyVersion=<version>",
  "extensionVersion": "<version>",
  "assemblyVersion": "<version>"
}
```

**Errors**, exit code 1:

| Case | Message | Evidence |
|---|---|---|
| Unknown version or channel | `Version <x> not found on VS Marketplace` | Measured |
| `current`, and no stable version in the answer | `No stable version found` | Code |
| `prerelease`, and no version at all in the answer | `No versions found` | Code |
| No framework in the DLL | `Could not detect target framework from CodeAnalysis DLL` | Code: `vsix-tfm.ts` |
| DLL in neither folder | `<dll> not found in AL Language VSIX <version>. Probed: <paths>. The VSIX layout may have changed; use --detect-from nuget-devtools or pass --tfm explicitly. (<reason>)` | Code |
| Not a 2xx | `HTTP <status> from VS Marketplace API` | Code |
| Not JSON | `Failed to parse VS Marketplace API response` | Code |
| Extension missing in the answer | `AL Language extension not found on VS Marketplace` | Code |

**Tests**: `tests/detectors/marketplace.test.ts` (14), `tests/shared/http-range.test.ts` (27).

## Detector: nuget-devtools

**Input**: `latest` (default), `preview`, or an exact version. `prerelease` is taken as a version and fails (Measured).

**Network** (Measured), without a `User-Agent`:

1. For `latest` and `preview`: `GET https://api.nuget.org/v3-flatcontainer/microsoft.dynamics.businesscentral.development.tools/index.json`.
2. The five range requests, to `https://api.nuget.org/v3-flatcontainer/<id>/<version>/<id>.<version>.nupkg`. The version is used as typed.

**Parsing** (Code: `detectors/nuget-devtools.ts`):

- `latest` is the last version in the index without a `-`, and `preview` the last one of all. The order is NuGet's. This index doesn't say whether a version is unlisted. None of the 49 was (Measured).
- Of all entries that end in the DLL name, the one whose parent folder ranks highest wins: `net10.0`, `net9.0`, `net8.0`, `netstandard2.1`, `netstandard2.0`.

**The ranking doesn't work on the real packages** (Measured). It expects `lib/<tfm>/<dll>`, but the path is `tools/<tfm>/any/<dll>`, so the parent folder is `any` and every entry ranks the same. The first in the ZIP wins:

| DevTools | DLLs in the package, in order | Answer |
|---|---|---|
| 16.2.28.57946 | `lib/net8.0/win-x64/`, `tools/net8.0/any/` | `net8.0` |
| 17.0.34.45391 | `tools/net8.0/any/` | `net8.0` |
| 18.0.41.39415, 18.1.43.24897 | `tools/net8.0/any/`, `tools/net10.0/any/` | **`net8.0`** |
| 30.0.47.38153-beta | `tools/net10.0/any/` | `net10.0` |

The README says that detection "prefers the newest TFM, so `nuget-devtools` reports `net10.0`". The unit tests pass because their entries are `lib/<tfm>/<dll>` (Code: `tests/detectors/nuget-devtools.test.ts`).

A correct ranking changes what `alcops download --detect-using latest` installs today, from the `net8.0` to the `net10.0` analyzers. A pipeline that runs the `net8.0` compiler of DevTools 18 would then need `--tfm net8.0`, which is what the README advises.

**Output** (Measured), with these three keys only:

```json
{
  "tfm": "net8.0",
  "source": "nuget-devtools",
  "details": "DevTools <version> → tools/net8.0/any/Microsoft.Dynamics.Nav.CodeAnalysis.dll"
}
```

**Errors**, exit code 1:

| Case | Message | Evidence |
|---|---|---|
| Unknown version | `Server did not return Content-Length header` | Measured |
| No such DLL in the package | `Microsoft.Dynamics.Nav.CodeAnalysis.dll not found in NuGet package` | Code |
| No framework in the DLL | `Could not detect TFM from <entry>` | Code |
| Index: 4xx or 5xx, or not JSON | `HTTP <status> for <url>`, `Invalid JSON from <url>` | Code |

**Tests**: `tests/detectors/nuget-devtools.test.ts` (11), `tests/shared/http-range.test.ts` (27).

## Detector: compiler-path

**Input**: a folder. No network (Measured).

**Order** (Code: `detectors/compiler-path.ts`; the first three measured):

1. The DLL in the folder itself: that one counts, and nothing else is searched.
2. Otherwise all subfolders are searched, without a depth limit. The file name has to match in case.
3. With several DLLs, all must have the same framework. The folder of DevTools 18 fails here, because it has a `net8.0` and a `net10.0` copy.
4. A DLL whose framework can't be read stops the command, even if others are fine.

**Output** (Measured):

```json
{
  "tfm": "net10.0",
  "source": "compiler-path",
  "details": "Microsoft.Dynamics.Nav.CodeAnalysis.dll v<version>"
}
```

- Several DLLs: `2 DLLs found, all v<version>, v<version>`, with one version per DLL, also when they differ (Measured). A version that isn't found shows as an empty version after the `v`: `2 DLLs found, all v, v` (Measured, with two files made for it).
- One DLL without a version: `Microsoft.Dynamics.Nav.CodeAnalysis.dll <tfm>` (Code).

**Errors**, exit code 1:

| Case | Message | Evidence |
|---|---|---|
| No folder given | `compiler-path requires a directory argument` | Measured |
| Doesn't exist | `Compiler path directory does not exist: <dir>` | Measured |
| Is a file | `Compiler path is not a directory: <dir>` | Measured |
| No DLL | `No Microsoft.Dynamics.Nav.CodeAnalysis.dll found in <dir> or any subdirectory` | Measured |
| Different frameworks | `Conflicting TFMs detected across multiple compiler DLLs:`, then a line per DLL: `  <path>  (v<version> → <tfm>)`, or `  <path>  (<tfm>)` without a version | Measured |
| No framework in the DLL | `Could not detect target framework: <path>` | Code |

**Tests**: `tests/download/compiler-path.test.ts` (15), `tests/shared/binary-tfm.test.ts` (17). Their fixtures are two DLLs of 3.5 KB with the name of Microsoft's, too small to be the real ones. WP11 builds its own, because nothing from the package is copied.

## download

### Options

| Option | Meaning |
|---|---|
| `--output <dir>` | Required. Created when it doesn't exist |
| `--tfm <tfm>` | The target framework. Wins over `--detect-using`, which is then not looked at (Measured) |
| `--detect-using <input>` | What to detect from. Required without `--tfm` |
| `--detect-from <source>` | `bc-artifact`, `marketplace`, `nuget-devtools` or `compiler-path`. The input then goes to that detector as it is |
| `--version <ver>` | `latest` (default, stable), `prerelease`, or an exact version |

### From input to detector

Without `--detect-from` (Code: `resolve-detect-source.ts`; Measured where marked):

1. `http://` or `https://` in front: `bc-artifact`.
2. A channel name, in any case: `nuget-devtools`. `latest`, `current` and `stable` mean `latest`. `preview`, `next`, `prerelease` and `beta` mean `preview` (Measured for `latest` and `NEXT`).
3. Anything else is a version. It's looked up in the NuGet registration of the DevTools, then on the Marketplace, and the first that has it wins (Measured for both). A lookup that fails is a warning.

- **A folder is never recognised** (Measured). The comment on the function and the README say it is. A folder is looked up as a version, and the error is `Version '<folder>' not found in NuGet DevTools or VS Marketplace. Use --detect-from to specify the source explicitly, or use --tfm to skip detection.`
- **The channel names aren't translated with `--detect-from`** (Measured): `--detect-from marketplace --detect-using latest` and `--detect-from nuget-devtools --detect-using prerelease` both fail.

| Channel | `detect-tfm marketplace` | `detect-tfm nuget-devtools` | `--detect-using` | `--version` |
|---|---|---|---|---|
| Newest stable | `current` | `latest` | `latest`, `current`, `stable` | `latest` |
| Newest of all, stable or not | | `preview` | `preview`, `next`, `prerelease`, `beta` | `prerelease` |
| Newest pre-release, and the newest stable when there is none | `prerelease` | | | |

So `prerelease` has two meanings. On the Marketplace it gives a pre-release even when a newer stable version exists. For `--detect-using` and `--version`, that stable version would win (Code: `detectors/marketplace.ts`, `detectors/nuget-devtools.ts`, `resolve-detect-source.ts`, `download/nuget-api.ts`).

### Choosing and downloading the version

- `GET https://api.nuget.org/v3/registration5-gz-semver2/alcops.analyzers/index.json`, answered with gzip (Measured). Pages without their versions inline are fetched in parallel from their `@id` (Code: `nuget-registration.ts`). Neither package needed that: 113 versions came in one answer (Measured).
- Unlisted versions and versions that aren't SemVer are left out. The highest by SemVer order wins. `prerelease` means highest of all, so it can be a stable version (Code: `download/nuget-api.ts`).
- The package comes from `packageContent` in that answer. An exact version isn't looked up. It comes from `https://api.nuget.org/v3-flatcontainer/alcops.analyzers/<version>/alcops.analyzers.<version>.nupkg` in lower case, so an unlisted version works (Code; the URL is Measured).
- The package is kept in a new `alcops-<random>` folder in the temporary folder, which is removed afterwards, also after an error. **Its hash isn't checked** (Code: `download/download-command.ts`).

### Choosing the folder in the package

ALCops 1.4.1 has `net10.0`, `net8.0` and `netstandard2.1` (Measured). Code: `download/nuget-extractor.ts`.

1. The exact folder.
2. For every other target that starts with `net` but not with `netstandard`:
   1. Only when it has two parts, `net<major>.<minor>`: `net<major+5>.0` down to `net6.0`, the first that exists.
   2. Otherwise, or when none of those exists: `netstandard2.1`.
3. For `netstandard<x>.<y>`: the lowest folder with the same major and at least that minor.

| Asked | Used (Measured) | |
|---|---|---|
| `net8.0`, `net10.0` | the same | |
| `net9.0` | `net10.0` | Higher than asked, while `net8.0` is there |
| `net3.1` | `net8.0` | Higher than asked. This is what detection gives for a .NET Core 3.1 DLL (Code: `binary-tfm.ts`) |
| `net4.8` | `net8.0` | For the .NET Framework |
| `net4.7.2` | `netstandard2.1` | Three parts, so only step 2.2 applies |
| `net48` | `netstandard2.1` | No dot, so step 2.2 too |
| `netcoreapp3.1` | `netstandard2.1` | Step 2.2 too |
| `netstandard2.0` | `netstandard2.1` | |
| `garbage` | error | |

Another folder than asked gives `[warn] Exact TFM '<asked>' not found in package, using fallback: <used>`, and no other sign than `tfm` in the output.

`TargetFrameworkMoniker.FindBestLibFolder` in this repository says that it ports this function "exactly". It doesn't. Both functions ran with the same targets and folders (Measured; `src/ALCops.Mcp/Services/TargetFrameworkMoniker.cs`):

| Target | Folders | `findMatchingTfmFolder` | `FindBestLibFolder` |
|---|---|---|---|
| `net9.0` | as in 1.4.1 | `net10.0` | `net8.0`: it only goes down |
| `net5.0`, `net6.0`, `net7.0` | as in 1.4.1 | `net10.0` | `netstandard2.1` |
| `net3.1` | as in 1.4.1 | `net8.0` | nothing |
| `netcoreapp3.1` | as in 1.4.1 | `netstandard2.1` | nothing |
| `net4.8` | as in 1.4.1 | `net8.0` | nothing |
| `net4.7.2` | as in 1.4.1 | `netstandard2.1` | nothing |
| `net48`, `net472` | as in 1.4.1 | `netstandard2.1` | `net10.0`: it reads 48 and 472 as the major |
| `netstandard2.0` | as in 1.4.1 | `netstandard2.1` | `netstandard2.1` |
| `netstandard2.0` | only `netstandard1.0` | nothing | `netstandard1.0`: it compares the minor and ignores the major |

So for `netstandard` it goes up as this function does only while all `netstandard` folders have the major of the target. That holds for `ALCops.Analyzers` 1.4.1. It also ignores case, which this function doesn't: it accepts `NET8.0` for `net8.0` (Measured).

### Files and output

Every `.dll` under the chosen folder is written straight into `--output`, without subfolders. A file with the same name is overwritten, and other files stay. The writes aren't atomic (Code).

```json
{
  "version": "<version>",
  "tfm": "net8.0",
  "outputDir": "<absolute path>",
  "files": [
    "<absolute path>/ALCops.ApplicationCop.dll",
    "<absolute path>/ALCops.Common.dll"
  ]
}
```

(Measured; 1.4.1 has seven files.) All four keys are always there. `tfm` is the folder that was **used**, not the one that was asked for. The detected framework and its source are only in the log. `files` is in the order of the package, with the separators of the system.

**Errors**, exit code 1:

| Case | Message | Evidence |
|---|---|---|
| No `--output` | `--output <dir> is required for the download command` | Measured |
| No `--tfm` and no `--detect-using` | `Either --tfm or --detect-using is required. Run "alcops download --help" for usage.` | Measured |
| Bad `--detect-from` | `Invalid --detect-from value: <x>. Valid values: bc-artifact, marketplace, nuget-devtools, compiler-path` | Measured |
| Unknown `--version` | `HTTP 404 for <url>` | Measured |
| No folder fits | `No compatible TFM folder found in package. Requested: <tfm>, available: <list>`, after the download | Measured |
| Nothing listed, or nothing stable | `No listed versions found for ALCops.Analyzers`, `No stable versions found for ALCops.Analyzers` | Code |

**Tests**: `tests/download/download-command.test.ts` (6), `nuget-api.test.ts` (13), `nuget-extractor.test.ts` (17), `tests/resolve-detect-source.test.ts` (14), `tests/shared/nuget-registration.test.ts` (13), `user-agent.test.ts` (4). With those above that is all 203 test cases in the package, counting a parameterised one once.

## Differences for the migration guide

WP12 takes a line for each. **Decided** follows from a record. **Proposed** is for WP11 to decide.

| # | `@alcops/core` 0.2.0 | `alcops` 1.0 | |
|---|---|---|---|
| 1 | Exit code 1 for every error | 2, 3 or 4 | Decided: D25 |
| 2 | No version in the output | `toolVersion` in every document | Decided: D23 |
| 3 | `Error: <message>` on stderr | The error envelope on stderr | Decided: D25 |
| 4 | Runs on Node 20 | Needs .NET 10 | Decided: D5 |
| 5 | `nuget-devtools` gives `net8.0` for DevTools 18 | `net10.0`, as documented | Proposed |
| 6 | AL 5 to 12 is `net4.8` | `netstandard2.0` where `Analyzers/` has it, as in 0.1.2 | Proposed, for the routes that read a VSIX: `bc-artifact` and `marketplace`. `compiler-path` reads the DLLs it is given, so a `bin/` folder of AL 5 to 12 stays `net4.8` there; whether 6 covers it is for WP11 |
| 7 | For a `net<major>.0` target and for `net3.1`, a higher framework can be chosen | The same or a lower one, then `netstandard2.1`. `FindBestLibFolder` does that from `net5.0` up, but not for `net3.1`. A `netstandard` target keeps the upward match within its major: `netstandard2.0` gets `netstandard2.1` | Proposed |
| 8 | `net4.x`, also typed as `net48`, gets `net8.0` or `netstandard2.1` analyzers | An error that says there are none for it | Proposed, together with 6: without 6, `download --detect-using` fails for every compiler of AL 5 to 12, an on-premises BC 23.5 artifact URL for example, where 0.2.0 installs `net8.0` analyzers today |
| 9 | `--detect-using <folder>` fails | Works, as documented | Proposed |
| 10 | Different channel names per command, and two meanings of `prerelease` | All names everywhere, the old ones included. WP11 decides whether Marketplace `prerelease` stays "newest pre-release" or becomes "newest of all" | Proposed |
| 11 | `Server did not return Content-Length header` for an unknown version | An error that names the version or the URL | Proposed |
| 12 | Loose parsing: `--option=value`, unknown options, extra arguments and repeated options are ignored | `--option=value` works, the others are errors, except where [a value is expected](#number-12-parsing) | Proposed: what System.CommandLine 3.0.1 does by default (Measured) |
| 13 | The query string of an artifact URL, with its token, is in `details`, the log, warnings and errors | Left out of every output: `details`, the log at every level, warnings and errors | Proposed |
| 14 | No time-out, no retry, no proxy | A time-out, and the proxy of the system | Proposed: `HttpClient` uses `HTTPS_PROXY` by default (Measured) |
| 15 | The package isn't verified | Its SHA-512 is checked, as the VS Code extension does | Proposed |
| 16 | `User-Agent` names Node, and only on some requests | Names the tool, on all requests | Proposed |
| 17 | Help on stderr | Help on stdout | Proposed: what System.CommandLine 3.0.1 does by default (Measured) |
| 18 | For the sandbox artifacts of BC 24.5 and 26.5, `bc-artifact` gives the `net8.0` of the manifest | `netstandard2.0`, the framework of the compiler DLL, if the VSIX is read first. No difference if the manifest stays first | Proposed: see the routes of `bc-artifact` under [For WP11](#for-wp11) |

Number 5 costs a pipeline on the `net8.0` compiler of DevTools 18 a `--tfm net8.0`. Copying 0.2.0 instead keeps that pipeline as it is, and keeps giving `net8.0` analyzers to those on the `net10.0` compiler.

### Number 12: parsing

Both sides Measured unless a cell says otherwise, System.CommandLine 3.0.1 with its default settings:

| Input | `@alcops/core` 0.2.0 | System.CommandLine |
|---|---|---|
| `--tfm=net8.0` | Ignored | Works |
| An unknown option or an extra argument, for `download` or after the input of `detect-tfm` | Ignored | Error |
| An unknown option where `detect-tfm` expects its input: `marketplace --foo`, `compiler-path --foo` | The input is `--foo` | **The same**, no error |
| A repeated option: `--output a --output b` | The first counts | Error: `expects a single argument` |
| A forgotten value: `--output --tfm net8.0` | The folder is `--tfm`, and the framework `net8.0` | Error, but only because `net8.0` is left over: `--tfm` is still taken as the folder |
| An unknown option as a value: `--output --foo --tfm net8.0` | The folder is `--foo` | **The same**, no error |
| A value that starts with `@`: `--output @nofile` | Taken literally (Code, not measured) | Error: `Response file not found 'nofile'`, because `@<file>` names a response file by default. WP11 decides whether response files stay or are disabled |

So the default doesn't reject an option name in the place of an input or a value. If WP11 wants an error there too, that takes a custom validator on those arguments and options, for example one that refuses a value starting with `--` (Measured: a validator sees the value and can refuse it). That is a choice of this tool and not the default.

## For WP11

- **Option names need a decision first.** D27 spells every option without separators, which makes `--detectusing` and `--detectfrom`. ARCHITECTURE section 4 says that the two commands keep the options of `@alcops/core` where possible, which is `--detect-using` and `--detect-from`. Keeping them costs an exception to D27. Renaming them breaks every existing `download` step.
- **Exit codes**: D25 has no row for a network failure or an unknown version. Recommended: 2 when the input is wrong or doesn't exist (a folder, a version, an artifact, a DLL that isn't there), 3 when a service can't be reached or answers with an error, 4 for the rest.
- **The bytes** (Measured with .NET 10.0.16): `JsonSerializerOptions` with `WriteIndented`, `NewLine = "\n"` and `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` gives the same text for ASCII without control characters, for `→` and for most letters, but not for everything. With only `WriteIndented`, `→` and `'` are escaped too and Windows gets CRLF. `assemblyVersion` has to be written when it's `null`.
  - **What still differs** (Measured): that encoder escapes 7,884 code points of the basic plane, U+007F to U+00A0 among them, and every character outside it: an emoji becomes `\uD83D\uDE00`. `JSON.stringify` writes those as they are, and its escapes for control characters are in lower case. So an `--output` path with such a character changes the bytes of `outputDir` and `files`.
  - **Proposed**: a `JavaScriptEncoder` of our own that escapes only `"`, `\` and the characters below U+0020, the way `JSON.stringify` does. A trial of it gave the same text for every Unicode code point (Measured; lone surrogates not tested). It costs a small class with `unsafe` code, because `FindFirstCharacterToEncode` takes a pointer. The alternative is to accept the difference and add it to the list above.
- **The routes of `bc-artifact`** can disagree (BC 24.5 and 26.5). Keeping the manifest first is cheap and matches 0.2.0. The VSIX first is consistent with on-premises, and costs a download of `core`: 273 to 330 MB for BC 24.5 to 28.5, and 24.5 MB for 29.0 to 29.2 (Measured, see [what the artifacts hold](#detector-bc-artifact)). Test which analyzers the compiler of BC 26 loads before choosing.
- **`FindBestLibFolder` isn't a port** of `findMatchingTfmFolder`, and differences 7 and 8 alone don't make them one function. [The table](#choosing-the-folder-in-the-package) has the gaps. Before `download` can use it, it has to:
  - give `netstandard2.1` for `netcoreapp3.1`, as 0.2.0 does, and for `net3.1` (difference 7), where it finds nothing now;
  - refuse `net48` and `net472` like `net4.8` (difference 8), where it gives `net10.0` now;
  - compare the major of `netstandard` too;
  - match case as 0.2.0 does, or at least return the folder's own name: `--tfm NET8.0` matches `net8.0` now and returns the requested spelling, where 0.2.0 reports no compatible folder.

  Otherwise `download` needs its own function.
- **Port the nuget-devtools tests with real paths** (`tools/<tfm>/any/`), or the wrong ranking passes again.

## The VS Code extension's copy (F24)

Input for ARCHITECTURE open question 6. Code: `../vscode-extension/src/`, not run.

| | `@alcops/core` | VS Code extension |
|---|---|---|
| Reading the framework from a DLL | `binary-tfm.ts` | `dotnet-parser.ts`: the same search. A file that can't be read gives no result instead of an error. No assembly version |
| Where it looks | Four detectors | Only the installed AL extension: `bin/`, then `bin/Analyzers/`, with the same comment about older versions |
| Choosing the folder | `nuget-extractor.ts` | `downloader.ts`: nearly the same. The major is read from any `net…`, so `net4.7.2` gets `net8.0` instead of `netstandard2.1` |
| Folders that count | Those with a `.dll` | Those with any file |
| Files | Every `.dll`, at any depth, into one folder | Every file directly in the folder, whatever its extension |
| Channels | `latest`, `prerelease` | `stable`, `beta`, `alpha` |
| Exact version | Taken as typed | Must be strict SemVer, and be published on NuGet |
| Checks on the package | None | SHA-512 from NuGet; at most 1,000 entries, 100 MB packed and 200 MB unpacked; safe entry names |
| Hosts | Any | `api.nuget.org` only |
| Time-outs | None | 30 seconds for the first answer, and 30 without data |
| Redirects | Any 3xx with an absolute URL | 301, 302, 303, 307 and 308, also relative ones, each checked |
| Writing | Straight into the folder | Through a staging step that rolls back, with a lock between windows and a manifest. Files of the previous version are moved away |
| Cancel and progress | No | Yes |
| `User-Agent` | `ALCops/<version> (…)` | `NuGet VS VSIX/<version> (…)` |

The search in the DLL is the same code twice, and so is the choice of the folder, almost. The download isn't: the extension's copy is the stricter one. What only `@alcops/core` has is the detection from a URL, the Marketplace, NuGet and any folder.

The extension looks in `bin/` first too, so an installed AL 5 to 12 would be read as `net4.8`.

## Not covered

- Which analyzers load in which compiler. The frameworks are compared by name only.
- Linux and macOS, Node 20 to 25, and an artifact URL with a working token.
- Paged NuGet registrations, redirects and time-outs against a real server.
- The package as a library, which is how the Azure DevOps extension uses it (F23).
