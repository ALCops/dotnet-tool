---
name: wp-loop
description: Run one iteration of the ALCops .NET tool work-package loop. Picks the next unblocked item on the "ALCops .NET tool 1.0" board, implements it on a branch with tests, reviews it, gets CI green, merges the pull request, and files every doubt as an issue instead of asking. Use when asked to work the board or continue the work packages, and as the prompt of /loop (/loop /wp-loop).
argument-hint: "[WPnn]"
---

# One iteration of the work-package loop

You work one item to completion and never wait for a human. A doubt becomes an issue labeled `needs-review`; a decision the docs leave open is taken as the recommended option and filed for review; publishing is never done by you. State lives on GitHub (the board, issues, pull requests), so start by reading it, not by remembering.

Repository: `ALCops/dotnet-tool`. Board: project 2 of the `ALCops` organization.

- Project id `PVT_kwDODVKWvs4Bxpjp`
- Status field `PVTSSF_lADODVKWvs4Bxpjpzhvguf0`: Todo `f75ad846`, In Progress `47fc9ee4`, Done `98236657`
- Size field `PVTSSF_lADODVKWvs4Bxpjpzhvgu8A`: S `0eb8a66f`, M `caf8b194`, L `7ed7708d`
- Order field (number) `PVTF_lADODVKWvs4Bxpjpzhvgu98`: packages are spaced by ten (WP00 0, WP01 10, WP02 20, ... WP13 130); a sub-issue k of a package gets package order + k (1 to 9); a spin-off or needs-review item gets the owning package's order + 9. Use whole numbers only. Ties: lowest issue number first.

Argument: `$ARGUMENTS` may name one package (`WP06`); then only that package is considered.

## 0. Preconditions

```
git status --short          # must be empty; otherwise stop and report, this is not your branch
git checkout main && git pull --ff-only origin main
gh auth status
```

Read `AGENTS.md` ("House rules", "Source references") and the "How the work is done" section of `docs/work-packages.md` before anything else.

## 1. Pick the item

```
gh project item-list 2 --owner ALCops --format json --limit 200
```

Candidates are items whose content is an open issue and whose Status is not Done. Take an item that is In Progress first (resume it), else the Todo item with the lowest Order. Skip an item whose "Depends on" issues are not all closed (`gh issue view <n> --json state`). Skip `needs-review` issues: they are for the human. If `$ARGUMENTS` names a package, take that package.

- A work package (title `WPnn.`): list its sub-issues with `gh api repos/ALCops/dotnet-tool/issues/<n>/sub_issues`. No sub-issues yet: go to step 2. Otherwise take the lowest-numbered open sub-issue and go to step 3.
- A sub-issue or spin-off (type Task): go to step 3.
- Nothing unblocked is left: report "board exhausted" and, when running under /loop, end the loop.

Never take these yourself; file them as `needs-review` (step 8) and move to the next item: the release workflow and the first alpha of WP10, all of WP13, and anything that would push to `main` or publish a package.

## 2. Split a package into PR-sized tasks

Read the package issue and its section in `docs/work-packages.md`. Write 3 to 8 sub-issues (S: 1 to 3, M: 3 to 6, L: 5 to 10), each one pull request of at most a day, each naming its tests. Spikes of WP01 are one sub-issue each (a to f). For every sub-issue:

```
gh api -X POST repos/ALCops/dotnet-tool/issues -f title="WPnn.k: <task>" -f body="<What, Tests, Acceptance>" -f type=Task -f 'labels[]=size:S'
gh api -X POST repos/ALCops/dotnet-tool/issues/<package>/sub_issues -F sub_issue_id=<id of the new issue>
gh project item-add 2 --owner ALCops --url <issue url> --format json --jq .id
gh project item-edit --project-id PVT_kwDODVKWvs4Bxpjp --id <item> --field-id PVTSSF_lADODVKWvs4Bxpjpzhvguf0 --single-select-option-id f75ad846
gh project item-edit --project-id PVT_kwDODVKWvs4Bxpjp --id <item> --field-id PVTF_lADODVKWvs4Bxpjpzhvgu98 --number <package order + k>
```

If the package starts with an open question (its section says "decided at the start (open question k)"), decide it now as section 16 of `docs/ARCHITECTURE.md` recommends: the first sub-issue adds the decision record under `docs/adr/` with status "Proposed, taken by the loop, needs review", and you file a `needs-review` issue labeled `decision` that lists the alternatives and their costs. Then set the package to In Progress and continue with its first sub-issue.

## 3. Implement on a branch

Branch name: `wpNN/k-<slug>` for a sub-issue, `spin-off/<n>-<slug>` for a spin-off. Spawn the `wp-implementer` agent (Agent tool, `subagent_type: "wp-implementer"`) with one prompt that holds: the issue number, title and body; the package goal and inputs; the branch name; the house rules in one paragraph; the report format. The implementer writes the failing test first, then the code, runs `dotnet build`, `dotnet test` and `dotnet format --verify-no-changes`, commits in conventional-commit style, pushes the branch and opens the pull request with `Closes #<issue>` in the body. Its report names the pull request number, the test counts and any doubt.

Verify: `gh pr list --head <branch> --json number,url`. No pull request and a doubt in the report: file the doubt (step 8), leave the branch, take the next item.

## 4. Review, at most three rounds

Spawn the `wp-reviewer` agent (`subagent_type: "wp-reviewer"`) with the pull request number. It runs the `code-review` skill at high effort and reports confirmed findings. No findings: go on. Findings: spawn a fresh `wp-implementer` with the findings and the branch, which fixes them and pushes; then review again. After the third round, remaining findings become one `needs-review` issue; a remaining confirmed correctness bug also turns the pull request into a draft (`gh pr ready <n> --undo`) and you skip the merge. Exception: when everything that remains is a wording fix with a stated replacement (a sentence in a note or a doc comment, a changelog line), apply the replacements yourself on the branch, commit them (`docs:` or `test:`), push, and go on to step 5; a third round that ends that way is not a draft and needs no issue.

## 5. Wait for CI

```
gh pr checks <n> --watch --interval 60
```

Run it in the background and continue when it finishes; the `CI result` check is the one the ruleset requires. A draft that you make ready is made ready before its last push (`gh pr ready <n>`, then `git push`): pushing and marking ready within seconds starts two runs on one commit, the newer cancels the older, and when the draft-named run is the newer one the required `CI result` check is missing although a green run exists. If that happened, `gh pr ready <n> --undo` followed by `gh pr ready <n>` starts a fresh run. Red: read `gh run view <run> --log-failed`, give the implementer the failure, at most two attempts. Still red: draft the pull request, file a `needs-review` issue that names the pull request and the failure, take the next item.

## 6. Merge

```
gh pr merge <n> --squash --delete-branch
```

Only when `CI result` is green and no correctness finding is open; the ruleset refuses otherwise. The squash title is the pull request title, so keep it in conventional-commit form.

## 7. Bookkeeping

- The merge closes the sub-issue. Put a two-line comment on the package issue: what merged, what is next.
- All sub-issues of the package closed: walk its acceptance criteria; lift design notes from the sub-issues into `docs/` in a last `docs:` pull request if needed; close the package with a comment; set its board Status to Done. Otherwise leave it In Progress.
- A finished spike (WP01) closes with its note in `docs/reference/spikes/` and updates the work packages that depend on the answer.

## 8. Doubts and spin-offs

Never ask. File an issue and continue:

```
gh api -X POST repos/ALCops/dotnet-tool/issues -f title="Review: <topic>" -f body="<context with links, the doubt, the options with their costs, what the loop did meanwhile>" -f type=Task -f 'labels[]=needs-review'
```

Add `decision` for a design question, `spin-off` for work found along the way. Put it on the board (Todo, Size S). A `needs-review` issue blocks nothing unless its body says which item it blocks.

## 9. End of the iteration

Report in five lines: the item, the pull request and its state, what was filed, what comes next. Under /loop: schedule the next iteration right away when an unblocked item remains; when the board is exhausted or every remaining item waits for a human, end the loop.

## Rules that always hold

- Never push to `main`, never force-push, never publish a package, never delete anything on GitHub.
- Never copy code from `../nav-sdk-source/` or the Business Central source into this repository; write fixtures yourself.
- A contract (command line, MCP tools, `--config` schema, edit host protocol, launch line) changes only together with its snapshot and a changelog line (D23).
- One pull request per task, tests included. Anything out of scope is an issue, not extra work in the pull request.
- Dependabot pull requests are left to the human.
