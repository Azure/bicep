# Issue labels and triage

This page records the labels used in the Bicep repository and the issue-management automation defined in `.github/policies`.

Label descriptions below come from the repository's current GitHub label metadata. Where no description is configured, the table marks it **No description set**; maintainers can clarify those entries as part of triage maintenance.

## Triage automation

- New issues receive `Needs: Triage :mag:`.
- After 7 days without activity, an issue labeled `Needs: Author Feedback` receives `Status: No Recent Activity` and an explanatory comment.
- An issue with both `Needs: Author Feedback` and `Status: No Recent Activity` is closed after another 3 days without activity.
- When the issue author comments, `Needs: Author Feedback` is replaced with `Needs: Triage :mag:`.
- Any comment on an issue labeled `Status: No Recent Activity` removes that label.

## Label reference

| Label | Description |
| --- | --- |
| `.NET` | Pull requests that update .net code |
| `1.0 - Consider` | **No description set** |
| `accessibility` | **No description set** |
| `AI Triaged` | Label for successful automated AI triage |
| `arm-ttk-parity` | **No description set** |
| `auto-merge` | Automatically merge this PR |
| `Bicep Snapshot` | **No description set** |
| `bpa-parity` | **No description set** |
| `breaking change` | **No description set** |
| `bug` | Something isn't working |
| `bug bash` | **No description set** |
| `cli` | Affects command line experience |
| `code-formatting-automation` | **No description set** |
| `Community Call` | **No description set** |
| `Contribution Wanted` | This item is up for grabs |
| `dependencies` | Pull requests that update a dependency file |
| `Deployment Scripts` | **No description set** |
| `design approved` | The team has reviewed and signed off on this design |
| `devcontainers_package_manager` | Pull requests that update devcontainers_package_manager code |
| `devdiv` | Related to Bicep tooling efforts in DevDiv |
| `discussion` | This is a discussion issue and not a change proposal. |
| `do not merge` | Do not merge this pull request yet. |
| `documentation` | Improvements or additions to documentation |
| `dotnet_sdk_package_manager` | Pull requests that update dotnet_sdk_package_manager code |
| `DSC V3` | **No description set** |
| `duplicate` | This issue or pull request already exists |
| `enhancement` | New feature or request |
| `Error Handling` | **No description set** |
| `error-message` | **No description set** |
| `example-request` | **No description set** |
| `extensibility: general availability` | **No description set** |
| `extensibility: public preview` | **No description set** |
| `feature: desiredStateConfiguration` | Issues relating to the "desiredStateConfiguration" experimental feature |
| `FY25Q4` | **No description set** |
| `github_actions` | Pull requests that update GitHub Actions code |
| `good first issue` | Good for newcomers |
| `help wanted` | Extra attention is needed |
| `housekeeping` | Things that we do to make the codebase easier to maintain |
| `intermediate language` | Related to the intermediate language |
| `investigate` | **No description set** |
| `javascript` | Pull requests that update Javascript code |
| `linter-false-positive` | **No description set** |
| `Local Deploy` | **No description set** |
| `Local Extension` | **No description set** |
| `Needs: Attention :wave:` | **No description set** |
| `Needs: Author Feedback` | Awaiting feedback from the author of the issue |
| `Needs: Design` | **No description set** |
| `Needs: Discussion` | **No description set** |
| `Needs: Triage :mag:` | **No description set** |
| `Needs: Upvote` | This issue requires more votes to be considered |
| `new function` | **No description set** |
| `OnlyifNotExists` | **No description set** |
| `P1` | This is planned to be completed before the end of a release |
| `P2` | This is important to be completed, but you may not get to it |
| `P3` | If you have extra time in the release cycle, tackle this |
| `performance` | Relates to improving or profiling performance of the Bicep C# code |
| `proposal` | **No description set** |
| `provider bug` | **No description set** |
| `provider improvement` | **No description set** |
| `QS 2026` | **No description set** |
| `Quality Sprint` | **No description set** |
| `question` | Further information is requested |
| `regression` | **No description set** |
| `revisit` | **No description set** |
| `Role Definitions` | **No description set** |
| `Runtime` | **No description set** |
| `size: extra large` | **No description set** |
| `size: large` | **No description set** |
| `size: medium` | **No description set** |
| `size: small` | **No description set** |
| `Status: No Recent Activity` | **No description set** |
| `story: bicep console` | **No description set** |
| `story: bicep deploy` | **No description set** |
| `story: bicep MCP` | Bicep MCP server & associated tools offered in the Bicep VS Code extension |
| `story: bicep parameters` | **No description set** |
| `story: decompiler` | **No description set** |
| `story: deploy pane` | **No description set** |
| `story: dynamic type loading` | Collects all work items related to decoupling of Bicep types from compiler |
| `story: extensibility` | **No description set** |
| `story: linter` | **No description set** |
| `story: linter rules` | **No description set** |
| `story: list processing` | **No description set** |
| `story: quickstarts` | **No description set** |
| `story: refactoring` | **No description set** |
| `story: registry` | **No description set** |
| `story: resource typed params` | **No description set** |
| `story: scopes` | **No description set** |
| `story: snippets and scaffolding` | **No description set** |
| `story: symbolic names` | **No description set** |
| `story: test-framework` | **No description set** |
| `story: visualizer` | **No description set** |
| `syntax` | Related to language syntax |
| `tech debt` | Fixing this issue will pay down technical debt we have accumulated. |
| `top 10 committed` | **No description set** |
| `troubleshooting` | **No description set** |
| `type system` | **No description set** |
| `type system: control flow` | **No description set** |
| `types: swagger inaccuracy` | **No description set** |
| `V1` | This is seen as a primary to-do to consider the feature completed |
| `V2` | This is seen as necessary, but only covering all V1s of the initial feature |
| `VisualStudio` | **No description set** |
| `VS Code Extension` | **No description set** |
| `vs-bicep-dependencies` | dependabot PRs created for the Bicep VS extension  code |
| `won't fix` | **No description set** |
| `📘 Docs Completed` | **No description set** |
| `📘 Docs In Progress` | Docs PR is open and not merged yet |
| `📘 Docs Needed` | **No description set** |
| `📘 Docs Not Needed` | **No description set** |

## Maintaining this reference

When adding or renaming a triage label, update its GitHub description and the corresponding policy or documentation entry. The label table is a snapshot of the repository metadata; use `gh label list --repo Azure/bicep` to inspect the current values.
