# Bicep configuration: implementation plan

Scope: everything under `src/Bicep.Core/Configuration`, plus the code that loads, caches and reads `bicepconfig.json`: the language server's config lifecycle, `BicepSourceFile.LoadConfiguration`, `FeatureProvider`, linter rules, and artifact and extension resolution.

The work is 10 PRs, plus one in a later release. Anything the [source graph redesign](https://github.com/Azure/bicep/blob/shenglol/source-graph-redesign/docs/design/source-graph-redesign.md) covers is left to it (see the end of section 1):

- **Fixes (PR 1)**: crashes and cache invalidation. Merged (#20561).
- **Loading (PRs 2–4)**: a loader pipeline that records which file set each value, so errors and relative paths use that file; the cache root moves to an environment variable.
- **Cache lifetimes (PR 13)**: `bicep jsonrpc` and the MCP server clear cached configuration at the start of each request and don't cache files read by `load*()` functions, so they see file edits. Longer term, the source graph redesign gives the caches explicit per-build lifetimes.
- **Models and validation (PRs 5–9)**: plain records, typed sections, warnings for unknown and ignored settings, per-section fallback.
- **Handed off to the source graph redesign**: one configuration snapshot per file (PR 10) and the explicit config path (PR 11).

PRs that change user-visible behavior are marked **(behavior change)**. Everything else keeps behavior.

---

## 1. Status

| PR | Summary | Files (product + test) | After | Status |
|---|---|---|---|---|
| 1 | Config errors become diagnostics; correct cache invalidation | ~9 + ~11 | – | Merged (#20561) |
| 2 | Loader pipeline: parse cache, one merge that records the declaring file, per-file diagnostics | ~13 + ~7 | 1 | Merged (#20582) |
| 3 | The declaring file is used everywhere: `bicep.version`, aliases, mocks, relative paths | ~12 + ~8 | 2 | Merged (#20653) |
| 4 | `BICEP_ARTIFACT_CACHE_DIR`; `cacheRootDirectory` deprecated | ~5 + ~5 | 2 | Merged (#20679) |
| 5 | Sections and `BicepConfiguration` become records; one source of defaults | ~18 + ~6 | 3 | Planned |
| 6 | Typed analyzer settings, with warnings for unknown rules and ignored values | ~9 + ~10 | 5 | Planned |
| 7 | Experimental features as a set; warnings for unknown settings and `null` | ~12 + ~8 | 5 | Planned |
| 8 | Typed extension sources and cloud profiles | ~13 + ~7 | 5 | Planned |
| 9 | Per-section fallback | ~5 + ~3 | 5 | Planned |
| 10 | One configuration snapshot per file | – | – | Handed off to the source graph redesign |
| 11 | Explicit config path passed in; `ExplicitConfigurationContext` removed | – | – | Handed off to the source graph redesign |
| 12 | Remove `cacheRootDirectory`; use a process-wide artifact cache root | Product consumers + test setup | 4 | Implemented |
| 13 | `bicep jsonrpc` and the MCP server clear cached configuration per request; `load*()` files aren't cached outside the language server | ~5 + ~2 | 1 | Merged (#20604) |

File counts are estimates from today's call sites. PR 5 is larger, but most of its edits are the same change repeated (noted in the PR).

```
1 ─┬─> 2 ─┬─> 3 -> 5 ─┬─> 6
   │      │           ├─> 7
   │      │           ├─> 8
   │      │           └─> 9
   │      └─> 4 -> 12
   └─> 13
```

After PR 2, two tracks can run side by side: PRs 3, 5 and 6–9 in order, and PR 4. PR 13 only depends on PR 1. PRs 6, 7, 8 and 9 only depend on PR 5.

**Related work: the [source graph redesign](https://github.com/Azure/bicep/blob/shenglol/source-graph-redesign/docs/design/source-graph-redesign.md)** (draft, not scheduled). What the redesign does as part of its own design is left to it; this plan doesn't build an interim version.

Handed off to the redesign:

- **PR 10, one configuration snapshot per file.** The redesign's `SourceNode` captures `Configuration` and `Features` when the node is built, replacing `BicepSourceFile.LoadConfiguration()` and `LoadFeatures()`. Its immutable nodes are recreated on configuration changes, which removes the reason a snapshot couldn't live with the file (3.6). Until then, the call sites keep querying the manager; in the language server a purge in the middle of a compile can still give one compilation two configs, as it can today.
- **PR 11, the explicit config path.** The graph build takes the config path as an input, replacing `ExplicitConfigurationContext`.
- **Cache lifetimes and how the language server reacts to file changes.** The graph builder owns the configuration and `load*()` caches for one build. Request hosts build a fresh graph per request, and the language server pushes changed files into its long-lived graph (`WithChangedFiles`), which recreates the affected nodes. That replaces PR 1's `InvalidateFile`, the language server's hand-trimmed `AuxiliaryFileCache` and PR 13's per-request clear, and it's where the two caches can converge into one.
- **A shared "diagnostics by file" type.** The redesign's `FileDiagnostics` replaces `GetAllDiagnosticsByBicepFile()`'s dictionary; the configuration chain follows it later (see the follow-ups).

Coordinate with the redesign:

| PR | What to agree on |
|---|---|
| 8 | Redesign step 4 takes built-in implicit extensions out of the graph, so `NamespaceProvider` reads them from configuration. Both edit `SourceFileGroupingBuilder` and `NamespaceProvider`; `ExtensionSource.BuiltIn` is the check step 4 needs. Whichever lands second adapts. |
---

## 2. Problems

Each item was confirmed with the Debug CLI built from `main`, or by reading the code where noted.

### 2.1 Bugs

| # | Problem | Evidence | Fixed in |
|---|---|---|---|
| B1 | Invalid values crash the compiler instead of producing a diagnostic (regression) | `{"experimentalFeaturesWarning": "yes"}`, `{"bicep": "1.0"}` and `{"extends": 5}` each make `bicep build` exit with an unhandled exception. `BuildChain` only catches `ConfigurationException`; before `d6d06cb66`, `ConfigurationManager` also caught `JsonException` and `Exception`. | PR 1 |
| B2 | Relative `extensions` and documentation paths resolve against the wrong file | (a) Inherited: a base config with `"extensions": {"foo": "./ext/foo.tgz"}` resolves the path from `child\ext\foo.tgz`. The same is true for documentation paths (`DocsGenerationOptionsResolver`). Only `moduleAliasesMock` uses the file that declared the value. (b) Implicit extensions, even with a single config: with `"implicitExtensions": ["foo"]`, `apps\web\main.bicep` reports BCP091 for `apps\web\ext\foo.tgz`. `SourceFileGroupingBuilder.GetImplicitExtension` passes the raw `extensions` value to the resolver, which resolves it against the referencing file; only `extension foo` goes through `ArtifactReferenceText`, which uses the config file. | PR 3 |
| B3 | Errors are blamed on the wrong file | An invalid `currentProfile` in a base config reports BCP273 against the child's `bicepconfig.json`. Module alias errors (`ModuleAliasesConfiguration.configFileUri`) also always name the leaf. | PRs 2, 3 |
| B4 | Per-file config diagnostics are always empty (code reading) | `BicepConfiguration.Bind` passes `diagnostics: null`, so every layer has none. `EnumerateDiagnosticsPerFile` only ever returns empty arrays. The doc comments on `IBicepConfiguration.GetDiagnostics` and `BicepConfigurationChain.GetEffectiveConfiguration` describe aggregation that doesn't happen. | PR 2 |
| B5 | A failed chain stays cached after the file is fixed (code reading) | `LoadChain` records a chain's files only when loading succeeds. After a parse error or a missing base file, `PurgeCacheForAffectedChains(base)` finds nothing to purge. In the language server this is hidden because the change event purges everything. | PR 1 |
| B6 | Long-running hosts other than the language server never see file changes (code reading) | `bicep jsonrpc` and the MCP server use the same singleton `BicepConfigurationManager` and `AuxiliaryFileCache`, and nothing in `Bicep.Cli` or `Bicep.McpServer*` ever invalidates or trims them. An edited `bicepconfig.json`, or a file read by a `load*()` function, isn't picked up until the process restarts, and `AuxiliaryFileCache` grows without limit. The configuration cache has been a singleton since #8301; `AuxiliaryFileCache` became one in #16557 (before that, `BicepCompiler` created one per compilation). | PR 13 |
| B7 | Config changes the language server missed | The watched-files handler only reacted to files named exactly `bicepconfig.json`, so editing an extended base config such as `bicepconfig.base.json` never refreshed anything. Clients may also report only the folder when a folder is deleted, which exact URI matching misses. | PR 1 |

### 2.2 Silent misconfiguration

| Input | Result | Fixed in |
|---|---|---|
| `"experimentalFeaturesEnabled": {"symbolicNameCodeGen": true}` (wrong casing) | Ignored | PR 7 |
| A misspelled top-level key such as `"analyzerz"` | Ignored | PR 7 |
| A rule with `"level": "eror"` | The rule's default level is used | PR 6 |
| A rule with `"maxAllowedAgeInDays": "abc"` | The default of 730 is used | PR 6 |
| A child with `"bicep": {"version": null}` | Silently ignored; the base's version still applies | PR 7 |

### 2.3 Design debt

- **Loader**
  - `LoadChain` and `BuildChain` read files, follow `extends`, merge, bind, check trust and record where each value came from, all at once.
  - Each step reports errors differently: some return diagnostics, some throw, some swallow the error.
  - A shared base config is re-parsed for every leaf that extends it.
  - `JsonElement.Merge` re-serializes the whole document for every layer.
  - Every layer is also merged with the built-in config and bound again, and the result is thrown away (B4).
- **"Which file set this?"** is handled three different ways: a per-alias `DeclaringConfigUri` for mocks, `CompilerConfiguration.WithDeclaringUri`, and the leaf URI for everything else.
- **Caches**
  - `PurgeCacheForAffectedChains` clears the entire file lookup cache.
  - `PurgeChainCache`, `PurgeCache` and `PurgeLookupCache` aren't used in product code.
  - `directoryHandleCache` grows without limit and caches a trivial `GetParent()`.
  - `HandleBicepConfigChangeEvent` purges everything and then does a targeted purge.
- **Models**
  - `ConfigurationSection<T>` plus nine `IBicep*Configuration` interfaces that each have exactly one implementation. Code keeps casting them back to the concrete classes: `ToUtf8Json`, `ModuleReferenceCompletionProvider`, `BuildChain` and the test helpers.
  - `BicepConfiguration` has a 14-parameter constructor plus a `With(...)` with 14 nullable parameters, so a value can't be set to `null`.
  - Only `Cloud` uses source-generated JSON; the other sections use reflection with trimming warnings (IL2026) suppressed.
  - `AnalyzersConfiguration` keeps the raw `JsonElement` and is looked up by path string on every call.
  - `ExperimentalFeaturesEnabled` is a record with 16 positional booleans, so adding a feature means editing four places.
  - `ExtensionConfigEntry` is a plain string checked against `"builtin:"`.
- **Defaults** are kept in four places: the built-in `bicepconfig.json`, C# property initializers (documentation example sources are written out in both), fallbacks hand-written in `Bind`, and the VS Code schema.
- **How code gets configuration**
  - `BicepSourceFile.LoadConfiguration()` goes through the manager on every call (about 10 call sites). In the language server, a purge in the middle of a compile can give one compilation two different configs.
  - `ExplicitConfigurationContext` is ambient `AsyncLocal` state.
- **Error messages**: BCP273 says "Failed to parse the contents" even when the JSON parsed but a value is invalid. The language server publishes every config diagnostic at `Range(0,0,0,0)`.

---

## 3. Target architecture

### 3.1 Loader pipeline

```
source file URI
  -> (1) Locate      explicit --config file, or nearest bicepconfig.json     -> leaf IOUri | none
  -> (2) Read        per file, cached by URI                                -> ConfigurationFile | diagnostic
  -> (3) Chain       follow "extends" (relative only, no cycles, depth <= 64) -> ImmutableArray<ConfigurationFile>
  -> (4) Merge       built-in + layers, recording where each value came from  -> MergedConfiguration
  -> (5) Bind        typed records, values checked, paths made absolute      -> BicepConfiguration + diagnostics
  -> (6) Policy      cloud trust and per-section fallback                    -> BicepConfigurationChain
```

Rules:

- **Every step returns a value or diagnostics. No step throws for user input.** An exception that reaches the manager is a Bicep bug. The manager reports it as a BCP272 diagnostic as a last resort, and a unit test enforces that no known kind of bad input gets that far.
- **A diagnostic names the file, and the property, that caused it.** Each config diagnostic is stored with the file it belongs to. A binding error carries the failing property as a `ConfigurationPropertyPath` (the list of property names), which is used to find the file that declared it; messages show the property as a dotted path such as `bicep.version`.
- **Steps don't share mutable state.** The manager only coordinates them and owns the caches.

Types:

| Type | Role |
|---|---|
| `ConfigurationFile` | `Uri` and the parsed `JsonElement` root (always an object), plus the raw `extends` value. Immutable. |
| `ConfigurationFileReader` | Reads and parses one file into `ResultWithDiagnostic<ConfigurationFile>`. Comments are allowed and trailing commas aren't, as today. Never throws. |
| `ConfigurationChainResolver` | Follows `extends` from a leaf, reading through a callback so the manager owns caching and dependency tracking. Owns the existence, cycle, depth, absolute-path and type checks. Reports a cycle in chain order. |
| `ConfigurationMerger` | Deep-merges the built-in config and the layers in one pass over `JsonNode`, producing `MergedConfiguration(JsonElement Root, ConfigurationProvenance Provenance)`. |
| `ConfigurationProvenance` | Maps a `ConfigurationPropertyPath` to the URI of the file that declared it (`null` means built-in). Lookup uses the longest matching prefix. Replaces the three existing mechanisms. |
| `ConfigurationBinder` *(PR 5)* | `MergedConfiguration` -> `BicepConfiguration` plus diagnostics. Each section has a binder; each binder gets the provenance so it can resolve paths and report against the right file. Until then, `BicepConfiguration.Bind` throws `ConfigurationException` with the failing property's path and the manager turns it into a diagnostic. |
| `ConfigurationDiagnostic` | `(IOUri? File, IDiagnostic Diagnostic)`: a diagnostic and the file it belongs to. `File` is `null` when no single file caused it, such as an invalid `BICEP_TRUSTED_CLOUDS` value. |

### 3.2 Caches and freshness

| Cache | Key | Value |
|---|---|---|
| Located leaf | directory | leaf `IOUri?` |
| Parsed file | file `IOUri` | `ConfigurationFile` |
| Chain | leaf `IOUri` | `BicepConfigurationChain` and its dependencies (one entry, so they can't get out of step) |

**After PR 1 (interim).** The configuration manager records which files each chain read, including failed chains (fixes B5). The language server forwards every watched-file event to `InvalidateFile(uri)`, which drops each chain that read the file or anything under it (a folder event covers its contents). An event on any `bicepconfig.json` also resets discovery, because clients don't reliably say whether a file was created or changed. This works for the language server only; other hosts never call it (B6).

**After PR 13 (interim).** Each host gives the caches a lifetime that matches how it compiles:

| Host | Configuration | Files read by `load*()` |
|---|---|---|
| Language server | Long-lived; `InvalidateFile` on watched-file events (PR 1) | Long-lived `AuxiliaryFileCache`, trimmed by `BicepCompilationManager` on file events |
| `bicep jsonrpc`, MCP server | Cleared with `InvalidateAll()` at the start of each request | Not cached (`NonCachingAuxiliaryFileCache`) |
| CLI commands | One process per command | Not cached |

- **Why configuration is still cached within a request.** `BicepSourceFile.LoadConfiguration()` and `LoadFeatures()` query the manager many times per file per compile. Loading a chain takes about 1.3 ms, so clearing per request costs a few milliseconds.
- **Why `load*()` files aren't cached at all.** Within a compilation, each `load*()` call reads its file once while it's type checked, and emit reuses that result. A cache only saves a read when two files load the same file in one request.
- **Why not a scoped DI registration.** The configuration manager and `AuxiliaryFileCache` are injected into singletons such as `SourceFileFactory`, which would capture the first scope's instance.

**Target (source graph redesign).** Caches get explicit lifetimes instead of being told what to invalidate. The graph builder owns the configuration and `load*()` caches for one build. Request hosts build a fresh graph per request, and the language server pushes changed files into its long-lived graph (`WithChangedFiles`). This replaces PR 1's `InvalidateFile`, the language server's hand-trimmed `AuxiliaryFileCache` and PR 13's clear.

### 3.3 Merge rules

- Objects merge deeply, property by property; the more specific (child) file wins.
- Arrays and plain values are replaced wholesale.
- **`null` is not allowed anywhere.** A `null` value gives an "ignored setting" warning (3.4) that names the file and property, and the value is ignored, so the inherited value stays. This is what already happens today, minus the warning, and it matches the schema, which allows `null` nowhere. A child changes an inherited value by setting a different one; nothing can be cleared or removed.
- `extends` is removed before merging, and `$schema` is ignored.
- These rules are documented on `ConfigurationMerger` and covered by tests. User-facing documentation lives in the separate docs repository.

### 3.4 Diagnostics

One code per category, with the message saying what's wrong and where:

| Category | Level | Code | Covers | Result |
|---|---|---|---|---|
| Invalid configuration | Error | BCP273 (reworded) | A value that prevents a section from binding: wrong type for a section, invalid cloud profile, invalid `bicep.version` range, invalid docs path, an absolute path (PR 3) | The section falls back to the built-in default (PR 9) |
| Unknown setting | Warning | new | An unknown top-level property, experimental feature name, analyzer namespace or rule name | Ignored |
| Ignored setting | Warning | new | `null`, an invalid rule `level`, a rule option of the wrong JSON type | Ignored; the inherited or default value stays |
| Deprecated setting | Warning | BCP468 | Settings that still work but are scheduled for removal | Still applied; follow the migration guidance |
| Removed setting | Warning | BCP476 | `cacheRootDirectory` | Ignored; use `BICEP_ARTIFACT_CACHE_DIR` instead |
| Chain errors | Error | BCP271, BCP272, BCP453–BCP455 (existing) | Unreadable or unparsable file, absolute `extends`, cycle, depth; plus a non-string `extends` (new message under BCP453) | The whole built-in config is used |

BCP273's new wording applies to values as well as JSON parsing: `"The Bicep configuration file "{uri}" is invalid: {message}."`

Every message includes the JSON path (for example `analyzers.core.rules.no-unused-params.level`) so the setting is easy to find. Warnings can fail CI pipelines that treat warnings as errors, so the release notes list the new warnings.

### 3.5 Models

```csharp
public sealed record BicepConfiguration(
    CloudConfiguration Cloud,
    ModuleAliasesConfiguration ModuleAliases,
    ModuleAliasesMockConfiguration ModuleAliasesMock,
    ExtensionsConfiguration Extensions,
    ImmutableArray<string> ImplicitExtensions,
    AnalyzersConfiguration Analyzers,
    FormattingConfiguration Formatting,
    DocumentationConfiguration Documentation,
    CompilerConfiguration Compiler,
    ExperimentalFeatures ExperimentalFeatures,
    bool ExperimentalFeaturesWarning,
    IOUri? ConfigFileUri,
    ImmutableArray<IDiagnostic> Diagnostics);
```

- Every section is a `sealed record` that holds data plus the methods that belong with it (alias lookups, `TryGetExtensionSource`). `ConfigurationSection<T>` and `IWritableConfigurationSection` are deleted. Tests change settings with `with`.
- Sections keep their current class names, so callers that already use a concrete class don't change.
- Interfaces: the section interfaces with few users are deleted. `IBicepCloudConfiguration` (51 files) and `IBicepConfiguration` (58 files) stay. `CloudConfiguration` and `BicepConfiguration` implement them, and the record properties use the concrete types, so the casts go away without touching every caller. Removing those two interfaces would be a separate rename-only PR, only worth doing if they cause confusion.
- The pretty printer uses `FormattingConfiguration` directly, so there is no separate options type or mapping layer.
- Paths are resolved when binding, so a record holds absolute `IOUri`s, never strings relative to some config file.
- Serialization to JSON (`ToUtf8Json`, which only tests use: `BicepConfigurationAssertions`, `BicepConfigSchemaTests`) goes through a source-generated `BicepConfigurationJsonContext`.
- Typed sections:
  - `AnalyzersConfiguration`: `Enabled`, `Verbose`, and `ImmutableDictionary<string, RuleConfiguration>`, where `RuleConfiguration(DiagnosticLevel? Level, JsonElement Options)` (PR 6).
  - `ExperimentalFeatures`: a set of enabled feature names, checked against `FeatureProvider` metadata, with typed properties for the features in use (PR 7).
  - `ExtensionsConfiguration`: `ImmutableDictionary<string, ExtensionSource>`, where `ExtensionSource` is `BuiltIn`, `LocalFile(IOUri)` or `Reference(string)` (`br:`, `ts:`, ...) (PR 8).
  - `CloudConfiguration`: profiles parsed to `Uri`, equality over every field (PR 8).

### 3.6 How code gets configuration

- **One configuration per file is handed off to the source graph redesign** (section 1). Today `BicepSourceFile.LoadConfiguration()` asks the manager on every call (about 10 call sites). A snapshot can't simply be stored on `BicepSourceFile`, because the language server reuses source file instances across config changes (`RefreshAllActiveCompilations` and the copy constructor keep the same file). The redesign's immutable `SourceNode` captures it when the node is built and is recreated when the configuration changes.
- `ExplicitConfigurationContext` is replaced by an explicit config path passed in. The CLI and JSON-RPC create a manager scoped to the explicit file for that operation, instead of using `AsyncLocal`.

---

## 4. PRs

Verify with `dotnet test --solution Bicep.slnx --no-build` (full suite). To update baselines, run `-- --filter "TestCategory=Baseline" --test-parameter SetBaseLine=true`, then run the tests again, and review every baseline diff.

### PR 1 – Config errors become diagnostics; correct cache invalidation **(behavior change: crashes become errors)**

Fixes B1, B5 and B7. Two independent fixes in the same files (`BicepConfigurationManager` and its tests), so they're reviewed together.

Errors:

1. `BuildChain`: wrap binding of the merged config in `catch (ConfigurationException)`, `catch (JsonException)` and `catch (InvalidOperationException)`, all mapped to BCP273. Add a last-resort `catch (Exception)` mapped to BCP272, matching the handling before `d6d06cb66`.
2. `LoadChain`: check that `extends` is a string. Any other non-null value reports an error: `"The "extends" value in the Bicep configuration file "{uri}" must be a string."`
3. `FindCompilerVersionDeclaringUri`: check that `bicep` is an object before reading from it.
4. Remove the per-layer binding in `BuildChain`: it never produces diagnostics (B4) and it swallows exceptions. Keep layer entries that only carry each file's URI, so the language server keeps clearing old squiggles until PR 2.
5. Build the cycle message from the ordered list of layers, not by enumerating the `HashSet`.
6. Reword BCP273 (3.4). Fix the doc comments on `IBicepConfiguration.GetDiagnostics` and `BicepConfigurationChain.GetEffectiveConfiguration`.

Caching:

7. Record the chain's files as soon as each file is read, before any early return, so failed chains are tracked too.
8. `PurgeCacheForAffectedChains` stops clearing the lookup cache on every match; only events on a `bicepconfig.json` reset discovery.
9. Remove `directoryHandleCache`: building a directory handle is in-memory string work, and handles compare by URI, so the lookup cache still hits.
10. Replace `PurgeCacheForAffectedChains`, `PurgeAllCaches` and `PurgeChainCache` with `InvalidateFile(uri)` (returns whether anything was dropped) and `InvalidateAll()`. Delete `PurgeCache`, `PurgeLookupCache`, `GetDependenciesForLeaf` and the unused `BicepConfigurationChain.GetAllDiagnostics`. Update `PatchingConfigurationManager` and the `ConstantBicepConfigurationManager` test fake.
11. The language server passes **every** watched-file event to `InvalidateFile` and refreshes compilations only if something was dropped. Before, only files named exactly `bicepconfig.json` were considered, so editing an extended base config such as `bicepconfig.base.json` never refreshed anything. Unsaved editor changes no longer purge anything, because configuration is read from disk.
12. A URI passed to `InvalidateFile` also covers everything under it, because clients may report only the folder when a folder is deleted. It uses `IOUri.IsBaseOf`, which compares whole path segments, so `base` covers `base/x.json` but not `base.json`. Cached lookups for directories under the folder are also dropped, so a folder recreated without its `bicepconfig.json` finds its parent's config. That cleanup doesn't count as an invalidation, so a folder reported as "changed" doesn't refresh every compilation.

Tests:

- A data-driven test over the inputs that crash today, plus a wrong-type value in each top-level section. Each asserts a diagnostic and no exception.
- The cycle message lists files in order.
- Fixing a broken base file, or creating a missing one, and calling `InvalidateFile(base)` reloads the chain.
- Editing one leaf leaves other chains cached; a file no chain read returns `false`.
- Creating a `bicepconfig.json` closer to a source file changes which leaf it finds.
- Deleting a folder that holds a base config, or recreating a folder without its config, when only the folder is reported; a path that only shares a prefix (`base` vs `base.json`) doesn't match.
- LangServer: editing an extended base config with another name refreshes the compilation (fails without the fix).
- Run `BicepConfigChangeHandlerTests` and the LangServer `BicepConfigTests`.

### PR 2 – Loader pipeline with declaring-file tracking **(behavior change: errors name the right file)**

Fixes B3 (for binding errors) and B4.

1. Add `ConfigurationFile`, `ConfigurationFileReader`, `ConfigurationChainResolver` and the per-file parse cache (3.1, 3.2), and move the `LoadChain` logic into them. A base config shared by several leaves is parsed once.
2. Add `ConfigurationMerger` and `ConfigurationProvenance`: one deep merge over `JsonNode` that replaces the repeated `JsonElement.Merge` calls and `StripExtendsProperty`. `null` is ignored everywhere (before, a `null` with nothing to inherit was kept); PR 7 adds the warning.
3. Binding errors carry the failing property as a `ConfigurationPropertyPath`, and the diagnostic goes to the file that declared it. `CloudConfiguration` errors go to the file that declared `cloud.currentProfile` or the profile. `JsonException.Path` is converted with `JsonPath.Net`, so names containing dots work.
   - Other errors: a read or parse error goes to that file; a bad `extends` value or a missing `extends` target goes to the file with the `extends`; a cycle or a chain that's too deep goes to the leaf, because the message describes the chain from there.
4. `BicepConfigurationChain` keeps a diagnostics list for each file, so `EnumerateDiagnosticsPerFile` returns real results and the language server stops publishing everything to the leaf. Diagnostics without a file, such as an invalid `BICEP_TRUSTED_CLOUDS` value, are only shown in Bicep files, because no config file caused them.
5. `BicepConfigurationManager` only coordinates: locate -> read -> chain -> merge -> bind -> policy.

Tests:

- The reader (comments, trailing commas rejected, non-object, unreadable file) and the chain resolver (which file each error is reported on).
- A counting `IFileExplorer` shows a shared base is read once for two leaves.
- A merge table: objects, arrays, `null`, `extends` removed, `$schema` ignored, and the declaring file recorded for each.
- An invalid `currentProfile` in a base config is reported against the base file, including in the language server; so is an invalid profile whose name contains a dot.

### PR 3 – The declaring file is used everywhere **(behavior change: relative paths resolve against the file that declares them; absolute paths are errors)**

Fixes B2 and the rest of B3.

`BicepConfiguration.Bind` takes the provenance and gives each section binder a `ConfigurationBindingContext` (the leaf URI plus the provenance), so the declaring file is recorded **when binding**. A path value carries the file that declared it, as `FileArtifactAlias` from `artifacts.aliases` (#20585) already does; PR 8 turns extension entries into absolute `ExtensionSource.LocalFile` URIs. A value from the built-in configuration is attributed to the leaf.

1. `bicep.version` (`CompilerConfiguration.DeclaringConfigUri`, used by BCP456 in `SemanticModel`), mock paths (`OciArtifactModuleAliasMock.DeclaringConfigUri`, used by `ModuleAliasMockRule`) and module alias errors are set from the provenance when binding. Delete `AnnotateDeclaringFiles` in the manager, `CompilerConfiguration.WithDeclaringUri`, `ModuleAliasesMockConfiguration.WithDeclaringUris` and `ArtifactsConfiguration.WithProvenance`. (`FindDeclaringUrisByKey` and `FindCompilerVersionDeclaringUri` were already removed in PR 2.)
2. Alias errors (`moduleAliases`, `moduleAliasesMock`) name the file that declared the alias, and BCP398 (an extension configured as `builtin:` that isn't one) names the file that declared the entry. A missing alias, or an `implicitExtensions` name missing from `extensions` (BCP397), still names the leaf, because that's where it would be added. BCP462 names the leaf even when it has no `artifacts` section (before, it named the built-in configuration).
3. Relative paths are resolved against the file that declared them:
   - `extensions` local paths (`ExtensionConfigEntry.DeclaringConfigUri`)
   - `documentation.template.file` and `includeRoot` (`DocumentationTemplate.FileDeclaringConfigUri`, `IncludeRootDeclaringConfigUri`)
   - `moduleAliasesMock.br.*.mapToFilePath`
4. `ArtifactReferenceText`, `SourceFileGroupingBuilder.GetImplicitExtension`, `ModuleAliasMockRule` and `DocsGenerationOptionsResolver` use the declaring file and stop using `ConfigFileUri`. `extension foo` and `implicitExtensions: ["foo"]` share `ArtifactReferenceText.TryGetConfiguredExtensionReferenceText`, so they can't disagree again. A local extension path in a configuration that wasn't loaded from a file is used as written instead of throwing.
5. **Absolute paths are rejected** (decision 7). An absolute `extensions` local path, `documentation.template.file`, `documentation.template.includeRoot` or `moduleAliasesMock.br.*.mapToFilePath` is an "invalid configuration" error (BCP273) on the file that declared it. Unix (`/x`), Windows (`C:\x`, `C:x`, `\x`) and UNC paths are rejected on every platform (`FilePathFacts.IsAbsoluteOnAnyPlatform`). Before, all four were accepted (`implicitExtensions` only after the shared helper in item 4). The absolute-path branches in `DocsGenerationOptionsResolver` and `ModuleAliasMockRule` are removed, and with them BCP451, whose code stays reserved. `file:` extension paths and `artifacts.aliases` file paths were already relative-only. `extends` was too, but only by the current platform's rules (`IOUri.IsAbsoluteFilePath`), so `C:\base.json` passed on Linux; it now uses the same check.

Tests:

- An extension (bare and `file:` paths, through `extension foo` and `implicitExtensions`) declared in a base config, used from a child folder (`ArtifactReferenceResolutionTests`).
- Docs template paths declared in different files of a chain (`BicepConfigurationManagerTests`), and `bicep docs generate` with a template inherited from a base config (`DocsCommandTests`).
- An implicit local extension used from a subfolder of the folder that holds `bicepconfig.json`: `ArtifactReferenceResolutionTests.Implicit_extension_with_a_bare_path_is_resolved_relative_to_the_referencing_file`, which pinned the old behavior, is flipped to `ImplicitExtension_BarePath_ResolvesRelativeToConfiguration`.
- Module alias errors for aliases declared in a base config name the base; a missing alias names the leaf.
- Absolute paths in each of the four settings, in Unix, Windows and UNC forms, report BCP273 on the declaring file; relative paths, registry references and `<alias>::` values are accepted. `DocsCommandTests.Config_AbsoluteTemplatePathIsSupported`, which pinned the old behavior, is flipped to `Config_AbsoluteTemplatePathIsRejected`.
- The existing mock-path and `bicep.version` tests (`ConfigurationInheritanceTests`, `BicepConfigurationManagerTests`, `CompilerVersionValidatorEndToEndTests`) cover the move from post-bind annotation to binding.

This is the only PR where a relative path can resolve to a different file than before: an inherited one, or an `extensions` entry used through `implicitExtensions` from a subfolder. It also turns absolute paths in those settings into errors. Mention both in the release notes. For anyone who copied files into the child folder to work around the bug, the declaring config's path now wins.

### PR 4 – `BICEP_ARTIFACT_CACHE_DIR` **(behavior change: deprecation warning)**

The cache root is a machine-wide choice, not a per-project one. Keeping it in `bicepconfig.json` means two projects on the same machine can silently use different caches, and a relative value depends on the working directory, which is unpredictable for the language server.

1. Add `BicepEnvironmentVariables.ArtifactCacheDir = "BICEP_ARTIFACT_CACHE_DIR"`. The name follows the "artifact cache" vocabulary in `rep-0022-implementation-plan.md`; `~/.bicep` holds only artifact cache entries (OCI, Template Spec and local extension).
2. Accepted values: an absolute path. Any other value is an error (BCP469). PR 4 initially fell back as if the variable weren't set; PR 12 removes that fallback and prevents cache access on an invalid value. `BicepEnvironmentSettings.ArtifactCacheDirectory` holds the parsed value or error; the configuration manager adds its error to every chain.
3. `FeatureProvider.CacheRootDirectory` precedence: the environment variable, then the deprecated `cacheRootDirectory` config value, then `~/.bicep`.
4. A `cacheRootDirectory` value in any config file gives a "deprecated setting" warning (BCP468, 3.4) on that file, naming the variable. Every file that sets it is reported, not only the one whose value wins. The schema marks the property `deprecated`. Relative config values keep today's behavior until PR 12 removes the property.
5. Each source resolves its own path, so `FeatureProvider` only applies the precedence. `IEnvironment` gets a `HomeDirectory` (a plain string, like `CurrentDirectory`, so fakes can set it), and a single `IEnvironment.ExpandPath` extension expands a leading `~`. The deprecated config value is stored as written: binding only resolves paths against the declaring file (3.5) and doesn't depend on the process, so `FeatureProvider`, which gets `IEnvironment` from `FeatureProviderFactory`, expands it, along with the `~/.bicep` default.

Tests: precedence; `~` expansion of the config value; non-absolute variable values rejected; the deprecation warning names the declaring file; the CLI fails with BCP469. Tests that used `cacheRootDirectory` as a generic inheritance example use other settings, and the CLI tests (`UseRecentModuleVersionsIntegrationTests`, the live `restore` e2e test) set the variable instead.

### PR 5 – Sections and `BicepConfiguration` become records; one source of defaults

No behavior change. Larger than the others, but most of the files outside `Configuration/` only change a type name.

1. Turn each section into a `sealed record` that keeps today's methods (3.5). Delete `ConfigurationSection<T>`, `IWritableConfigurationSection`, and the section interfaces except `IBicepCloudConfiguration`.
2. Make `BicepConfiguration` a `sealed record`. Move `With(...)` into `Bicep.Testing` as a thin wrapper over `with`, so the 25 test files that call it don't change.
3. Add `BicepConfigurationJsonContext` (source-generated) and replace `ToNonNullObject` and the IL2026 suppressions in configuration code. `ToUtf8Json` serializes through it.
4. Remove the casts in `ModuleReferenceCompletionProvider`, `CloudConfigurationTrustPolicy`, `BicepConfigurationManager` and the test helpers.
5. Defaults: the built-in `bicepconfig.json` is the only source. Remove the defaults written into C# records (documentation example sources, `DocumentationOutput.File`) and the `TryGetProperty` fallbacks in `Bind`; binding always runs over a merge that includes the built-in config.
6. Extend `BicepConfigSchemaTests`: every default in the built-in config equals the schema's `default` for that property, and every bound property appears in the schema.

Tests: existing tests; `BicepConfiguration.BuiltIn.ToUtf8Json()` gives the same output before and after.

### PR 6 – Typed analyzer settings **(behavior change: new warnings)**

1. `AnalyzersConfiguration` binds to `RuleConfiguration` for each rule (3.5).
2. `LinterRuleBase.GetDiagnosticLevel` reads `RuleConfiguration.Level`. `GetConfigurationValue<T>` deserializes from `RuleConfiguration.Options` once per rule per configuration, cached on the record. The rules with options (`no-hardcoded-env-urls`, `use-recent-api-versions`, `use-recent-az-powershell-version`) keep their call sites.
3. Warnings (3.4):
   - "Unknown setting" for an unknown analyzer namespace (only `core` exists today) and for an unknown rule name in any namespace.
   - "Ignored setting" for an invalid `level` and for a rule option of the wrong JSON type. The rule then uses its default, as today.

Tests: existing linter tests; each warning, naming the declaring file and the property.

### PR 7 – Experimental features as a set; unknown settings and `null` **(behavior change: new warnings)**

1. Replace the 16-boolean `ExperimentalFeaturesEnabled` with `ExperimentalFeatures` (3.5), backed by `FeatureProvider` metadata. `FeatureProvider` reads from it. Adding a feature means adding one metadata entry and one property.
2. Warnings (3.4):
   - "Unknown setting" for an unknown top-level property (`$schema` and `extends` are allowed) and for an unknown feature name.
   - "Deprecated setting" for a feature that has graduated or been removed, using a `RetiredFeatures` list.
   - "Ignored setting" for any `null` value (3.3).

Tests: existing `FeatureProvider` and `BicepConfigSchemaTests`; each warning; a `null` in a child config is ignored and the base value stays.

### PR 8 – Typed extension sources and cloud profiles

No behavior change.

1. Parse extension entries into `ExtensionSource` when binding. `IsSysOrBuiltIn`, `TryGetExtensionSource` and `ArtifactReferenceText` switch on the variant instead of checking strings.
2. Parse cloud profile URIs when binding. `CloudConfigurationTrustPolicy.CreateBuiltInPairs` reads the `Uri`s. `CloudConfiguration` equality covers every field.

Tests: unit tests for each `ExtensionSource` kind and for cloud parsing; existing extension and trust-policy tests.

### PR 9 – Per-section fallback **(behavior change)**

When one section is invalid, keep the valid sections and fall back to the built-in value only for that section, with an error that names the file and property. A bad `documentation` section no longer throws away the user's analyzer rules and module aliases.

1. Each section's binder returns `(section, diagnostics)`. When a section has errors, the built-in section is used and the errors are kept.
2. Cloud stays strict. If `cloud` is invalid or untrusted, compilation reports the error, and restoring artifacts doesn't run while it's present, so tokens are never sent to the built-in cloud by accident. Check the restore path (`RemoteArtifactRestorer`) explicitly.
3. Chain errors (cycle, depth, a missing or unparsable file) still use the whole built-in config: there's no merged document to take sections from.

Tests: an invalid section next to a valid one keeps the valid one; an invalid cloud blocks restore; chain errors still fall back completely.

### PR 10 – One configuration snapshot per file *(handed off)*

Done by the source graph redesign: `SourceNode` captures `Configuration` and `Features` when it's built, and `BicepSourceFile.LoadConfiguration()` and `LoadFeatures()` are deleted, so a missed call site fails to compile. Carry over this test: in the language server, changing the config during a compile still gives each compilation one config.

### PR 11 – Explicit config path passed in *(handed off)*

Done by the source graph redesign: the graph build takes the explicit config path (the `--config` CLI option and the JSON-RPC requests that accept a config path) as an input, and `ExplicitConfigurationContext` is removed. Carry over the existing `--config` CLI and JSON-RPC tests.

### PR 12 - Remove `cacheRootDirectory`

This step only depends on PR 4, not PRs 5-11. Bring removal forward rather than waiting a release: the artifact cache location is a process setting and must not be selected by repository configuration.

Remove the property from `BicepConfiguration`, its binding and serialization, and the schema. Until PR 7 adds general unknown-setting diagnostics, BCP476 explicitly reports that this property is no longer supported and is ignored. Keep BCP468 and its deprecation message for settings that still work but are scheduled for removal. Report every declaring file, including inherited settings and values of any JSON type; the rest of the configuration is unchanged.

The cache root moves off `IFeatureProvider` into `BicepEnvironmentSettings.ArtifactCacheDirectory`, a `ResultWithDiagnostic<IDirectoryHandle>`. Settings use `IEnvironment` and `IFileExplorer` to resolve a handle without creating the directory. All consumers (OCI and Template Spec contexts, local extension loading, source archives, visualization, and the MCP extension loader) use the same root: `BICEP_ARTIFACT_CACHE_DIR`, or `.bicep` under `IEnvironment.HomeDirectory` (from `Environment.SpecialFolder.UserProfile`) when the variable is unset. An invalid environment value produces BCP469 and no directory; cache-dependent operations propagate the error without accessing a fallback cache. Settings construction does not throw for an invalid variable, so unrelated commands such as `--version` still work. Tests select isolated caches through the environment rather than feature overrides.

If the user-profile API returns an empty or invalid path and no cache override is set, cache resolution returns BCP477 with guidance to set `BICEP_ARTIFACT_CACHE_DIR`; it does not throw during settings construction or substitute a filesystem-root cache. A valid absolute override works without a user profile. A valid `/` returned by the runtime is still honored, preserving its existing root-cache behavior.

Migration: remove `cacheRootDirectory` from `bicepconfig.json`. To keep using an existing cache, set `BICEP_ARTIFACT_CACHE_DIR` to its absolute path in the environment that launches Bicep or the editor. Otherwise Bicep uses `~/.bicep` and restores missing artifacts there; it does not migrate or delete the old cache.

Tests: local extension binaries, registry modules/extensions, and Template Specs use the process cache even when leaf and base configurations select other directories. Cover the default root, the environment override, invalid values without fallback writes, removal warnings, unchanged source archive paths, and commands that do not need the cache.

### PR 13 – Request-scoped caches for `bicep jsonrpc` and the MCP server **(behavior change: they see config and `load*()` edits)**

Fixes B6 (3.2).

1. Add `NonCachingAuxiliaryFileCache`, which reads the file on every call. The CLI (including `bicep jsonrpc`) and the MCP server register it before `AddBicepCore()`, which keeps the first registration. The language server, the WebAssembly host and the library keep the caching `AuxiliaryFileCache`.
2. `CliJsonRpcServer` calls `IBicepConfigurationManager.InvalidateAll()` at the start of each request.
3. The MCP server's call-tool filter calls `InvalidateAll()` before each tool call.

Tests:

- CLI JSON-RPC: compile, edit `bicepconfig.json`, compile again and see the new setting; the same for a file read by `loadTextContent`.
- MCP server: `build_bicep`, edit `bicepconfig.json` and a file read by `loadTextContent`, then `build_bicep` again and see both edits.

### Optional follow-ups

- **Diagnostics at the property's position.** Today every config diagnostic is at offset 0, so the language server publishes it at `Range(0,0,0,0)`.
  - **Positions: a positioned JSON tree.** `JsonElement` and `JsonNode` have no position API. Instead of a second `Utf8JsonReader` pass next to the parse, `ConfigurationFileReader` reads each file once with `Utf8JsonReader` into a small tree of our own in which every value records its file and byte offset (`TokenStartIndex`). Line starts and character positions are computed from the file text only when a diagnostic is published.
    - `ConfigurationMerger` merges these trees, so every merged value still knows where it came from. `ConfigurationProvenance` and its longest-prefix lookup go away, along with the descendant-path scan on every replaced value.
    - Binding is unchanged: the merged tree is written to JSON once and bound with source-generated deserialization; a binding error's `JsonException.Path` leads to the value in the tree, giving the declaring file and position.
    - Keep numbers as their raw text, decode strings with `GetString()`, keep today's reader options (comments skipped, trailing commas rejected, default depth limit), and parse the built-in config into a tree once.
    - Expected cost is about today's: one read pass per file (cached), and the merge replaces today's copy into `JsonNode`. Measure a chain load before and after (`bicep-perf-profiling` skill).
  - **One diagnostic per destination.** A config error is shown in two places: on the config file in the editor, and on every `.bicep` file that uses it. The `.bicep` copy is the only one the CLI, JSON-RPC and MCP report (it fails the build), and the only one the editor shows when the config file isn't open. A diagnostic has a single span, so the two can't share one object: the config file gets the positioned diagnostic, and each `.bicep` file gets one at its start that names the config file and property (as BCP273 already does). `ConfigurationDiagnostic` carries the config-file position next to `File`.
  - **Diagnostics by file.** With line starts on both sides, source files and config files can share one small "URI + line starts" abstraction. The source graph redesign's `FileDiagnostics` (an ordered list of per-file records) replaces `GetAllDiagnosticsByBicepFile()`'s dictionary, because no caller looks diagnostics up by file and the dictionary enumerates in hash order. Replace `DiagnosticsPerFile` with the same kind of list.
- **Remove `IBicepCloudConfiguration` and `IBicepConfiguration`.** Rename-only changes over 51 and 58 files. Only worth doing if the extra names cause confusion.
- **Bicep environment settings.** `BicepEnvironmentSettings` reads the cache directory, tracing settings and parameter overrides at construction. Only `build-params` consumes the override JSON, parsed on first use. Remaining migration:
  - `BICEP_TRUSTED_CLOUDS` and `BICEP_TRUSTED_REGISTRIES`: `CloudConfigurationTrustPolicy` and `RegistryConfiguration` take the parsed values instead of raw strings, and their registration lambdas in `AddBicepCore` go away. An invalid `BICEP_TRUSTED_CLOUDS` then means "no custom clouds trusted" instead of a `JsonException` thrown from `IsTrusted`, which today only the configuration manager catches (`TryGetIsTrusted`); the other callers are only safe because the manager falls back to the built-in cloud first. `RegistryConfiguration` becomes `RegistryTrustPolicy`, since it's a trust policy, not configuration.
  - `Bicep.MSBuild` and `Bicep.Local.Extension` don't use Bicep.Core's services and keep reading directly.
- **Environment types (completed).** `IEnvironment`, `BicepEnvironment` and `IEnvironmentExtensions` live in `Bicep.Core` for process access. `BicepEnvironmentVariables` and `BicepEnvironmentSettings` live in `Bicep.Core.Configuration` for Bicep-specific settings. Compiler version metadata is separate (`BicepVersionInfo`).

---

## 5. Decisions

1. **`null`**: not allowed anywhere; it gives an "ignored setting" warning and the inherited value stays (3.3).
2. **Fallback**: per section, with cloud kept strict (PR 9).
3. **Cache root**: moves to `BICEP_ARTIFACT_CACHE_DIR`, which accepts only an absolute path. The config property was deprecated in PR 4 and is ignored in PR 12; the planned release delay is removed.
4. **Diagnostic codes**: one code per category (3.4).
5. **Unknown rule names**: checked in every analyzer namespace, and unknown namespaces are reported too (PR 6).
6. **Cache freshness**: caches get explicit lifetimes instead of checking file versions. Until the source graph redesign, `bicep jsonrpc` and the MCP server clear configuration per request and don't cache `load*()` files (PR 13); the language server keeps PR 1's `InvalidateFile`. In the redesign, the graph builder owns both caches for one build (3.2).
7. **No absolute paths in `bicepconfig.json`**: every path is relative to the file that declares it, so a configuration works wherever it's checked out and on every machine. Absolute paths are errors right away, without a deprecation period (PR 3). The cache root, which is machine-specific by nature, moves out of the configuration into `BICEP_ARTIFACT_CACHE_DIR` (PRs 4 and 12).
8. **Each setting has one source**: settings that belong to the project are in `bicepconfig.json`; settings that are specific to the machine or grant trust are environment variables, parsed only in `BicepEnvironmentSettings`. No setting is read from both; PR 12 removes the transitional `cacheRootDirectory` exception. Where both inputs are involved they play different roles, and one policy type combines the typed values: `bicepconfig.json` selects a cloud, `BICEP_TRUSTED_CLOUDS` approves it, so a cloned repository can't grant itself trust.

### Still open

1. **Should `bicep.version` be inherited?** Today it is: a base config's constraint applies to every child that extends it (`GetConfigurationChain_VersionInBaseOnly_DeclaringConfigUriIsBase`), and PR 3 keeps that. With `null` disallowed, a child can replace an inherited constraint but can't remove it. If `bicep.version` should be allowed only in the leaf file, that's a separate change: an "invalid configuration" error when a base config sets it.

---

## 6. Risks

| Risk | Mitigation |
|---|---|
| PR 3 changes which file a relative path points to | Release notes; a test for each kind of path value; only inherited values and implicit extensions used from subfolders change, and both currently point to the wrong file |
| PR 3 makes absolute paths errors without a deprecation period, and until PR 9 the whole configuration falls back to the built-in one | Release notes; the error names the file and property; the fix is to make the path relative |
| New warnings (PRs 4, 6, 7) break CI pipelines that treat warnings as errors | Warnings only; JSON paths in messages; release notes |
| Per-section fallback (PR 9) could restore artifacts with the built-in cloud when the user's cloud config is invalid | Cloud stays strict: an invalid or untrusted cloud is an error, and restore doesn't run while it's present |
| Removing `cacheRootDirectory` (PR 12) moves caches for users who set it | BCP476 explains that the setting is ignored and names the replacement variable; setting it to the old absolute cache path preserves the cache location |
| PRs 5 and 10 are large | Most files only swap a type name or a call; `With(...)` kept in `Bicep.Testing` so test files don't churn; baselines and `ToUtf8Json` output checked |
| Concurrent `bicep jsonrpc` requests: one request clears the configuration while another compiles (PR 13) | The running compile reloads the same files, so its result only changes if a file was edited in between, as can already happen in the language server |

---

## 7. Tests

- **Unit** (`Bicep.Core.UnitTests/Configuration`): reader, chain resolver, merger and provenance, each section's binder, cache invalidation, and the "no exception for bad input" test.
- **Integration** (`Bicep.Core.IntegrationTests/ConfigurationInheritanceTests`): an inheritance scenario for each section that has paths or errors (PRs 2–3).
- **Language server** (`Bicep.LangServer.IntegrationTests/BicepConfigTests`, `Bicep.LangServer.UnitTests/Configuration`): per-file squiggles and invalidation on file events. (One configuration per compilation is tested by the source graph redesign.)
- **CLI JSON-RPC and MCP** (`Bicep.Cli.IntegrationTests`, `Bicep.McpServer.UnitTests`): edits to `bicepconfig.json` and to files read by `load*()` functions are seen between requests (PR 13).
- **Schema** (`BicepConfigSchemaTests`): defaults and properties match the schema (PR 5).
- **Baselines**: PRs 1, 2, 6 and 7 change diagnostic text. Update the baselines and review every diff.
