# REP 0022 – Artifact aliases and redirects: implementation plan

Source: Azure/bicep-reps `active/0022-artifact-aliases-and-redirects.md`. Tracking issue: #19883.

Phase 0 refactored how Bicep resolves, restores, stores and loads artifacts, and PRs 1–3 added `oci:`, `file:`, `<alias>::`, `artifacts.aliases` and auxiliary-file loads, and PR 4a made auxiliary files an artifact type. What remains: redirects and the `artifact-redirect` rule (PR 4), CLI and language server UX (PR 5), and docs plus removing the experimental flag (PR 6).

---

## 1. Status

| Phase | Summary | PR | Status |
|---|---|---|---|
| 0 | Resolution, restore, cache and artifact-model refactoring | #20496–#20575 | Done |
| 1 | `oci:`, `file:` and `<alias>::` parsing | #20580 | Done |
| 2 | `artifacts.aliases` | #20585 | Done |
| 3 | Auxiliary-file loads through `file:` and file aliases; `bicep console` uses the current directory's configuration | #20658 | Done |
| 4a | Resolver refactor: auxiliary files as artifacts, `LocalPathResolver`, typed resolver methods | – | In review |
| 4–6 | Redirects, UX, docs and removing the flag (section 5.7) | – | Planned |

---

## 2. Vocabulary

Unqualified "artifact" always means a **Bicep artifact**: a module, an extension or an auxiliary file, the thing an `ArtifactReference` names and an `ArtifactType` classifies. `ArtifactType` is the *role* a reference gives a file, so the same JSON file can be a module for one reference and an auxiliary file for another.

An **auxiliary file** is a file a load function reads (`loadTextContent`, `loadJsonContent`, `loadYamlContent`, `loadFileAsBase64`); REP 0022 calls it a "data file". It's always local, resolved during type checking, and read as bytes rather than loaded into the source graph. A directory named by `loadDirectoryFileInfo` is **not** an artifact: it's a location, resolved by `LocalPathResolver` and never redirected. Other artifact-related types name their role with a suffix: `[Location][Kind]Artifact[Role]`. A location prefix (`Oci`, `TemplateSpec`, `Local`) says where the artifact lives; generic remote-only types start with `Remote`; types that handle both have no prefix. This is a review convention, not an architecture test.

| Term | Means | Types |
|---|---|---|
| **Artifact** | A module or extension, as the compiler, language server and local deploy use it (an auxiliary file has a reference but is read directly, not opened as an `Artifact`) | `Artifact`, `ModuleArtifact`, `ExtensionArtifact` |
| **Artifact reference** | Which artifact, and where it lives. Identity only, no I/O | `ArtifactReference`, `RemoteArtifactReference`, `OciArtifactReference`, `TemplateSpecArtifactReference`, `LocalArtifactReference` |
| **Artifact package** | An artifact's content in memory, independent of any container | `ModuleArtifactPackage`, `ExtensionArtifactPackage` |
| **Artifact codec** | Converts a package to and from one container (OCI payload, `.tgz`) | `OciModuleArtifactCodec`, `OciExtensionArtifactCodec`, `LocalExtensionArtifactCodec` |
| **Artifact payload** | An OCI manifest and the blobs it references | `OciArtifactPayload` |
| **Artifact cache entry** | Where an artifact is stored on this machine; owns the on-disk layout | `ArtifactCacheEntry`, `OciModuleArtifactCacheEntry`, `OciExtensionArtifactCacheEntry`, `TemplateSpecArtifactCacheEntry`, `LocalExtensionArtifactCacheEntry`, `ExtensionArtifactCacheLayout` |
| **Remote artifact registry** | Restores remote artifacts; the OCI registry also publishes | `IRemoteArtifactRegistry`, `RemoteArtifactRegistry<TReference>`, `OciArtifactRegistry`, `TemplateSpecArtifactRegistry` |
| **Remote artifact restorer** | Restores across registries and remembers recent failures | `IRemoteArtifactRestorer`, `RemoteArtifactRestorer`, `RemoteArtifactRestoreState` |

The user-facing term "artifact" (diagnostics, docs, `artifacts`, `artifact-redirect`) agrees with this meaning.

---

## 3. Architecture

### 3.1 Resolution pipeline

Every artifact reference the compiler loads goes through this pipeline: declarations, `extensions` configuration values, implicit extensions and auxiliary files (5.3). Local spellings (relative paths, `file:`, file aliases) resolve through `LocalPathResolver`, which `loadDirectoryFileInfo` uses directly.

**Create, resolve, load.** None of these read content until loading: `IArtifactReferenceFactory` creates the reference that text names; `LocalPathResolver` resolves a local spelling to a location; `ArtifactDependencyResolver` resolves what a file depends on (the named reference, or a redirect target). Loading reads content: `LocalArtifactLoader` and `IRemoteArtifactRestorer` for modules and extensions, `BicepSourceFile.TryLoadAuxiliaryFile` and `TryListFilesInAuxiliaryDirectory` for load functions. The language server reads the results from the source graph (`SourceFileGrouping`) instead of resolving again.

```
reference text
  -> ArtifactAddress.Parse
       Path | SchemeQualified(scheme, body) | SchemeAndAliasQualified(scheme, alias, body) | AliasQualified(alias, body)
  -> (1) redirect: exact match on the source spelling
  -> (2) redirect: capture match on the source spelling (most literal characters wins; a tie is an error)
  -> (3) br/<alias> with a moduleAliasesMock.br entry -> ModuleAliasMockRule -> local file (stop)
  -> (4) AliasQualified -> expand through artifacts.aliases and the predefined mar/avm (no I/O)
  ->     resolve through the scheme's parser (OCI, Template Spec) -> remote reference
  -> (5) redirect: exact match on the reference's normalized text
  -> (6) redirect: capture match on the reference's normalized text
  -> (7) no redirect -> ArtifactReference (OciArtifactReference, TemplateSpecArtifactReference, LocalArtifactReference)
```

- **`IArtifactReferenceFactory`** parses, expands aliases and creates the reference (steps 4 and 7): `TryCreateModuleReference`, `TryCreateExtensionReference`, `TryCreateAuxiliaryFileReference`.
- **`ArtifactDependencyResolver`** (compiler only) uses it and applies redirects and the legacy mock (steps 1–3, 5, 6): `TryResolveModule`, `TryResolveExtension`, `TryResolveAuxiliaryFile`. It doesn't implement `IArtifactReferenceFactory`: a publish target isn't a dependency, so it must never be resolved through redirects.

Publish targets go straight to the resolver, so redirects can never apply to them. The one exception: `bicep publish` applies `ModuleAliasMockRule` to its target only so that a mocked alias stays an invalid target. Stored ext-src references are fully qualified and are parsed, not resolved.

Steps 5 and 6 match the REP's *canonical identity*: `oci:` or `ts:` text that the redirect engine (PR 4) builds privately from the reference's parts. It isn't a property of `ArtifactReference`. Local references have none; `file:` and file-alias spellings are matched at steps 1 and 2.

**Redirect provenance (PR 4).** The artifact-redirect rule, `--verbose` and hover need to know which redirect selected a local file. Until PR 4, `ArtifactDependencyResolver` returns an `ArtifactReference`. PR 4 changes it to return an `ArtifactResolution`:

```csharp
public enum RedirectPhase { Source, Canonical }

public sealed record ArtifactRedirect(
    string MatchedKey,           // the key in artifacts.redirects
    string MatchedText,          // the text it matched: the source spelling or the canonical identity
    RedirectPhase Phase,
    IOUri DeclaringConfigUri);   // the bicepconfig.json that declared the redirect

public sealed record ArtifactResolution(ArtifactReference Reference, ArtifactRedirect? Redirect);
```

- The target isn't a field: a redirect always produces a `LocalArtifactReference`, whose `File.Uri` is the target.
- A `moduleAliasesMock` hit isn't a redirect and has no `ArtifactRedirect`, so the rule never reports it.
- **Modules and extensions:** `ArtifactDependency` gets `ArtifactRedirect? Redirect` on its base type, because both `Loaded` and `Failed` (missing or invalid target, cycle) can be redirected; `NotRestored` never is. `SourceFileGroupingBuilder` passes `resolution.Redirect` into the dependency, and `ReportFailuresForCycles` carries it over when it replaces a dependency with `Failed`. Implicit extensions get it through their `ArtifactDependency`.
- **Auxiliary-file loads** aren't in the source graph: `SystemNamespaceType` resolves them during type checking. Their redirects are recorded per compilation in `SemanticModel.AuxiliaryFileRedirects` (`FunctionCallSyntaxBase -> ArtifactRedirect`), written by the load result builders. Not on `BicepSourceFile`: a redirect depends on configuration, and a source file can outlive a configuration change.
- **Readers:** the `artifact-redirect` rule reads `ArtifactLookup`, `ImplicitExtensions` and `AuxiliaryFileRedirects` for its file (forcing the load calls to be type-checked first, since type checking is lazy). Hover reads `ArtifactLookup[syntax].Redirect`. `--verbose` reads every redirected dependency in the grouping.

`ArtifactAddress.Parse` never fails. It checks `<alias>::` first (so `br::x` is the alias `br`, rejected because scheme names are reserved), then `<scheme>/<alias>:`, then `<scheme>:`; anything else is a path.

**Reference types**

| Spelling | Reference type | Restored? | Canonical identity for redirects (PR 4) |
|---|---|---|---|
| `oci:`, `br:`, `br/alias:`, OCI alias | `OciArtifactReference` | Yes, into `~/.bicep/br/…` | `oci:<registry>/<repo>(:<tag>|@<digest>)`, registry lowercase |
| `ts:`, `ts/alias:`, Template Spec alias | `TemplateSpecArtifactReference` | Yes | `ts:<sub>/<rg>/<name>:<version>`, lowercase |
| Relative path, `file:`, file alias, redirect target, mock hit | `LocalArtifactReference` | Never | – |

- Every local file uses one reference type, however it's spelled; redirects are provenance on `ArtifactDependency` (above), not reference types. `LocalArtifactReference` equality is `(File, Type)`.
- `OciArtifactReference.FullyQualifiedReference` stays `br:…`: it's persisted in source archives, ext-src URIs and cache paths that older Bicep versions read.
- Diagnostics that print a reference prefer the user's spelling (`LocalArtifactReference.SourceText`, or the text from `ArtifactDependency.Syntax`).

### 3.2 Services

| Question | Owner | Callers |
|---|---|---|
| What location on disk does a local spelling name? | `LocalPathResolver` | `ArtifactReferenceFactory`, `BicepSourceFile.TryListFilesInAuxiliaryDirectory` |
| What reference does this text name? | `IArtifactReferenceFactory` (`TryCreateModuleReference`, `TryCreateExtensionReference`, `TryCreateAuxiliaryFileReference`) | The redirect layer, CLI publish commands, test helpers |
| What does this file depend on? | `ArtifactDependencyResolver` (`TryResolveModule`, `TryResolveExtension`, `TryResolveAuxiliaryFile`) | `SourceFileGroupingBuilder`, `BicepSourceFile.TryLoadAuxiliaryFile` |
| Is this remote artifact cached, and can we download it? | `IRemoteArtifactRestorer` over `IEnumerable<IRemoteArtifactRegistry>` | Compiler, source graph, language server, MCP |
| Can we push it? | `OciArtifactRegistry` (`CheckArtifactExists`, `PublishModule`, `PublishExtension`) | CLI publish commands, test helpers |
| What's in the cache, and where? | Artifact cache entries | Registries, `LocalArtifactLoader` |

- Only `RemoteArtifactReference`s are restored; local references go through `LocalArtifactLoader` (a local extension `.tgz` is extracted into the cache on first use).
- `IRemoteArtifactRegistry` has `Schemes`, `CanHandle` (routes by reference type), `TryOpen` and `RestoreAsync(references, RestoreMode)`.
- The source graph stores each dependency as an `ArtifactDependency`: `Loaded(Artifact)`, `NotRestored(RemoteArtifactReference)` or `Failed(ArtifactReference?, Error)`. It picks the parser from `ModuleArtifact.Kind`.
- Redirect rules are subclasses of one type; the legacy mock is one of them, so deleting the mock means deleting one class.

### 3.3 File structure

- **`Bicep.Core/Artifacts/`**: the artifact model and services (`References`, `Resolution`, `Redirects`, `LegacyModuleAliasMocks`, `Restore`, `Registries`, `Packages`, `Codecs`, `Cache`, `Catalog`).
- **`Bicep.Core/RegistryClients/`**: OCI distribution protocol (`Oci`, `Oci/AzureSdk`, `Oci/Oras`) and the Template Spec client. Knows nothing about Bicep artifacts, except a few remaining exceptions (`OciArtifactReferenceFacts` grammar, `BicepMediaTypes`, client exceptions deriving from `ArtifactException`).
- New feature code goes in `Artifacts/Redirects/PatternRedirectRule.cs`, `Artifacts/Redirects/ArtifactRedirectMatcher.cs` and `Analyzers/Linter/Rules/ArtifactRedirectRule.cs` (PR 4). The cache layout is pinned by `ArtifactCacheLayoutTests` and must not change.

Tests mirror the product folders under `Bicep.Core.UnitTests/Artifacts/` and `Bicep.Core.UnitTests/RegistryClients/`.

### 3.4 Preferred, legacy and deprecated reference formats

Every reference syntax customers have written is supported forever. Only `moduleAliasesMock` may be removed. The REP uses three terms:

| Format or feature | Status |
|---|---|
| `oci:`, `ts:<sub>/<rg>/<name>:<version>`, `file:`, `<alias>::`, `artifacts.*` | Preferred: what docs, samples and completions lead with. |
| `br:<registry>/<repo>:<tag>` | Legacy, supported forever; another spelling of `oci:`. |
| `br/public:`, `br/<alias>:`, `ts/<alias>:` with `moduleAliases` | Legacy, supported forever: scheme-qualified aliases. |
| Relative paths; `extensions` values | Supported forever. |
| `moduleAliasesMock` | Deprecated; superseded by `artifacts.redirects`, may be removed. |
| `br-mock:` | Removed; still rejected (BCP449). |

"Legacy" means older but permanent: legacy forms never produce migration or deprecation warnings. A future REP can deprecate the `moduleAliases` configuration, but not the reference syntax. The two alias namespaces stay independent: scheme-qualified aliases resolve through `moduleAliases`; artifact aliases (`<alias>::`) through `artifacts.aliases` and the predefined `mar`/`avm`. The resolver never falls back from one to the other.

`ModuleAliasMockRule` owns all mock behavior, and `ModuleAliasMockIsolationTests` enforces where it's referenced. The deletion checklist is in a comment on `ModuleAliasMockRule`.

---

## 4. Conventions and notes

- Existing baselines stay byte-identical through PRs 1–4. Diagnostic text isn't frozen: when touching an error, make it clear to users and list the reworded messages in the PR.
- `Azure.Bicep.Core` is published but unsupported, so public API renames are fine. Bicep.Core types stay `public`.
- Full validation: `dotnet build Bicep.slnx --no-restore`, then `dotnet test --solution Bicep.slnx --no-build` (~16,500 tests). Don't pass `--blame-hang-timeout` or `--output Minimal` (zero tests run). Integration tests leave ~18 GB in `bin/Debug/net10.0/TestOutput`; delete those folders if the disk fills.
- Wasm: `AddBicepDecompiler` calls `AddBicepCore` again, so Wasm removes the default registries after both calls.

---

## 5. REP 0022 features

### 5.1 Configuration model (done in PR 2)

`Configuration/ArtifactsConfiguration.cs` binds the top-level `artifacts` key; `IBicepArtifactsConfiguration.TryGetAlias(name)` returns an `OciArtifactAlias`, `TemplateSpecArtifactAlias` or `FileArtifactAlias`, or a diagnostic. PR 4 adds `artifacts.redirects` to the same section, following the same rules:

- **Binding never throws**, and an invalid entry is only reported when a reference uses it. Configuration diagnostics are copied into every Bicep file that uses the configuration, so a load-time warning would reach files the entry can't affect. The schema flags bad definitions while the configuration is edited.
- **Relative paths** (file alias roots, redirect targets) resolve against the `bicepconfig.json` that declares the entry, and errors name that file; a missing entry names the leaf, where it would be added.
- **The predefined `mar`/`avm` are defined in code**, so an override replaces the whole entry instead of deep-merging with the built-in one.
- `artifacts` is serialized only when a file declares it, so existing configuration dumps are unchanged.

### 5.2 Redirect engine (PR 4)

- **Compiling keys.** Each key is compiled once (lazily, cached on the configuration object) into a literal-character count, a list of captures, and a generated regex. Keys are templates, never user regexes:
  - `{name}` matches `(?<name>[^/:@]+)`: one segment, which also must not be `.` or `..`.
  - `{...name}` matches `(?<name>[^/:@]+(?:/[^/:@]+)*)`.
  - Literal text is escaped.
- **Validating keys.** Capture names match `^[A-Za-z_][A-Za-z0-9_]*$` and are unique; there is at most one multi-segment capture; `*`, `?`, `**` and `[` aren't allowed. The key itself must parse, with its captures replaced by placeholders, as a non-relative reference.
- **Validating targets.**
  - A target starts with `./` or `../`. It isn't an absolute path or an artifact reference, and every `{x}` it uses is declared in the key.
  - After substitution, it's checked with the same rules as relative paths (allowing a leading `../`). Each captured segment must not be `.` or `..`, and must contain no `\` and no forbidden characters.
  - It resolves against `DeclaringConfigUri` and must be an existing file, not a directory. Otherwise it's "redirect target not found"; there's no fallback search.
- **Matching** happens per phase: exact keys first, then capture keys, where the most literal characters wins. A tie gives an "ambiguous artifact redirect" error listing the keys. The REP says "configuration validation fails"; static overlap detection is non-trivial, so this is a resolution-time error (to confirm with the REP author, question 5).
- **At most one redirect per reference.** References inside the target file are resolved fresh, using that file's own configuration, and cycles are caught by the existing cycle detection.
- **One matcher, two consumers.** Matching lives in an `ArtifactRedirectMatcher` service (`TryMatch(referencingUri, address)` -> target file and `ArtifactRedirect`), not in a resolver wrapper. `ArtifactDependencyResolver` wraps a hit in a `LocalArtifactReference`; `ArtifactDependencyResolver.TryResolveAuxiliaryFile` does the same for auxiliary files. Auxiliary files only use the source-spelling phase, because a local file has no canonical identity. `ArtifactRedirectRule` is reshaped accordingly.

### 5.3 Auxiliary-file loads (PR 3, reshaped in PR 4a)

An auxiliary file is spelled, addressed and (from PR 4) redirected like a module; only loading differs. So it's an artifact type (`ArtifactType.AuxiliaryFile`), created by `IArtifactReferenceFactory.TryCreateAuxiliaryFileReference` to a `LocalArtifactReference`. `loadDirectoryFileInfo` names a directory, which isn't an artifact, so it uses `LocalPathResolver` directly.

- **`LocalPathResolver`** turns a local spelling into an **`AnchoredPath(Directory, Path)`**: a bare path or `file:` anchored at the referencing file's directory, a file alias at its root (relative to the configuration that declared it). `TryResolve(uri, address)` returns null for anything that isn't local, so `ArtifactReferenceFactory` falls through to registries. `TryResolveAuxiliaryPath(uri, text)` holds the load-function policy, shared by files and directories: with the flag off or for an unknown scheme, the text is a relative path (unchanged messages); registry references get BCP466.
- **PR 4** adds redirects for auxiliary files in `ArtifactDependencyResolver.TryResolveAuxiliaryFile`. `loadDirectoryFileInfo` is never redirected, since a target must be a file; a key that matches its argument is an error (BCP472).
- **`bicep console`** places its session file (never written to disk) in the current directory, so it uses that directory's configuration and resolves load paths from there, like a Bicep file in that directory.

### 5.4 `artifact-redirect` linter rule

- `Analyzers/Linter/Rules/ArtifactRedirectRule.cs`, code `artifact-redirect`, default level `Warning`.
- **Sources:** the source graph's `ArtifactDependency.Redirect` for the model's file (modules, `using`, `extends`, imports, explicit, config-named and implicit extensions), plus `SemanticModel.AuxiliaryFileRedirects`.
- **Span:** the reference string, or the identifier for `extension foo`. **Message:** `"<source>" was redirected to local file "<path>" by "<config>"`.
- **Emitted once per (file, `Redirect.MatchedText`)**, at the first occurrence (question 6). **Not** emitted for `moduleAliasesMock` hits.
- **`UseRecentModuleVersionsRule`** skips redirected references and recognizes `avm::`/`mar::`; its code fix keeps the source spelling.

### 5.5 CLI

- Add `--verbose` (or reuse logging) to `build`, `build-params`, `lint`, `restore`, `publish` and `generate-params`. It prints one stderr line per applied redirect, whatever the analyzer level (question 2).
- `publish` and `publish-extension` accept `oci:` and `alias::` targets and reject `file:` for modules. Targets go through `IArtifactReferenceFactory`, so redirects can't apply. Update `publish-extension`'s `br:`/`ts:` prefix check.
- `restore`: redirected references are local, so there's nothing to restore.
- The MCP extension tools accept `oci:` as well as `br:` once the experimental flag is removed (PR 6): the MCP server has no `bicepconfig.json` to read the flag from. `Bicep.Wasm/Interop.cs` already skips every scheme-qualified module path, so it needs no change.

### 5.6 Language server and VS Code

- **Completion:**
  - Top-level items for `oci:`, `file:`, each `artifacts.aliases` entry, and `mar::`/`avm::`.
  - Registry, module and version completion works through expanded aliases, and file-path completion after `file:` and `<fileAlias>::`.
  - The same applies to extension declarations and load-function arguments.
  - `IArtifactAliasCatalog`: one catalog lists both kinds of alias prefix (`br/x:`, `ts/x:`, `x::`) with their expanded locations.
- **Definition, hover and document links:** local references open the file; a redirected OCI reference opens the local file and shows "redirected from …" in hover. Ext-src `br:` URIs are unchanged.
- **File watching:** redirect targets and alias roots are ordinary source or auxiliary files, and a `bicepconfig.json` change already triggers recompilation.
- **Schema:**
  - `artifacts.aliases` gets a name pattern and a `oneOf` on `type` (oci/ts/file, each with its required properties); `mar`/`avm` must be `oci`.
  - `artifacts.redirects` values must match `^\.\.?/`.
  - Add `analyzers.core.rules.artifact-redirect`.

### 5.7 PR sequence

Each PR is complete when it ships: new syntax lands together with its resolution path. All of it is gated behind the `artifactAliasesAndRedirects` experimental feature, so users can try it and give feedback before it becomes the default (question 1). With the flag off, behavior and messages match the release before REP 0022; PR 6 removes the flag.

| # | PR | Main files | Tests |
|---|---|---|---|
| 1 | **`oci:`, `file:` and `<alias>::` parsing** (#20580), and the `artifactAliasesAndRedirects` experimental feature. | – | – |
| 2 | **`artifacts.aliases`** (#20585): OCI, Template Spec and file aliases, and the predefined `mar`/`avm` (5.1). | – | – |
| 3 | **Auxiliary-file loads** through `file:` and file aliases, including `loadDirectoryFileInfo` (5.3), and `bicep console` using the current directory's configuration. | – | – |
| 4a | **Resolver refactor** (no behavior change): `LocalPathResolver` (absorbs `FileArtifactAliasExpander`), `ArtifactType.AuxiliaryFile`, `IArtifactReferenceResolver` renamed `IArtifactReferenceFactory` with typed `TryCreate…Reference` methods, `RedirectingArtifactResolver` renamed `ArtifactDependencyResolver` (moved to `Artifacts/Resolution`), delete `DataFileReferenceResolver`, "auxiliary file" naming. | `LocalPathResolver`, `ArtifactReferenceFactory`, `ArtifactDependencyResolver`, `BicepSourceFile` | Existing resolution tests and baselines, unchanged. |
| 4 | **Redirects with disclosure** (5.2, 5.4): `artifacts.redirects` and its schema, the redirect engine for modules, extensions, Template Specs and auxiliary files, redirect provenance (3.1), and the `artifact-redirect` rule. Shipped together so a redirect is never applied without the diagnostic. | `PatternRedirectRule`, `ArtifactRedirectMatcher`, `ArtifactDependencyResolver`, `ArtifactDependency`, `SourceFileGroupingBuilder`, `SemanticModel`, `ArtifactRedirectRule`, schema | Precedence matrix including mock vs. redirect; tags, digests and nested paths; `{...path}`; rejecting a captured `..`; missing target; path normalization on Windows and Linux; publish ignores redirects; provenance kept on `Failed` and cycle dependencies; rule levels (an error blocks emit); suppression; no diagnostic for mocks. |
| 5 | **`--verbose` and language server UX** (5.5, 5.6). `ModuleReferenceCompletionProvider` builds its items from `ArtifactSchemes` instead of `"br:"`/`"ts:"` literals. | CLI, completion, hover and definition handlers | Verbose output even when the rule is `off`; language server unit and integration tests. |
| 6 | **Docs, samples and removing the flag**: drop `artifactAliasesAndRedirects` (its schema entry and docs), accept `oci:` in the MCP extension tools, baseline datasets, Learn docs, linter rule docs, changelog. | `Bicep.Core.Samples/Files/baselines/ArtifactAliases_*`, docs | Baselines for alias, redirect and file scenarios. |

Each PR depends on the one before it, except PR 5, which needs only PRs 2 and 4.

### 5.8 Diagnostics

Added in PRs 1–3: BCP460 (scheme-qualified alias form not supported), BCP461 (a `file:` module or file alias must be a Bicep file or an ARM template), BCP462 (unknown artifact alias), BCP463 (invalid alias definition), BCP464 (missing artifact path after an alias), BCP465 (alias name reserved for a scheme) and BCP466 (registry reference used in a load function).

To add in PR 4, with the next free codes:

- Invalid redirect key (capture syntax, duplicate or invalid capture names, more than one `{...}`, glob characters).
- Invalid redirect target (not `./` or `../`, absolute, an artifact reference, an undeclared placeholder, a captured `.` or `..`).
- Ambiguous redirect (equally specific patterns).
- Redirect target not found, or is a directory.
- Linter rule `artifact-redirect`.

### 5.9 Backward-compatibility checklist (each needs an explicit test)

- `br/public:`, `br:`, `br/<alias>:` and `ts/<alias>:` are unchanged and get no new warnings.
- `moduleAliases` and `moduleAliasesMock` are unchanged, including absolute `mapToFilePath`, digest references, inherited relative roots and existing diagnostics.
- `artifacts.aliases` is never used for the `br/`/`ts/` forms, and vice versa.
- Persisted `br:` strings and the cache layout are unchanged (`ArtifactCacheLayoutTests`).
- All existing baselines are byte-identical after PRs 1–4.

---

## 6. Open questions

1. **A temporary experimental flag** *(decided)*: `artifactAliasesAndRedirects`, so the feature can collect feedback before it becomes the default. The REP's rollout plan says "no flag"; update it when PR 6 removes the flag.
2. **`--verbose` doesn't exist.** Add a global option, or use a log level?
3. **`file:` and bare paths in the `extensions` map** *(decided)*: relative to the `bicepconfig.json` that declares the entry, for both `extension foo` and `implicitExtensions`. Fixed by configuration plan PR 3 (#20653).
4. **Absolute `file:` paths** *(decided)*: rejected, with the same error as other absolute paths.
5. **Ambiguous redirect detection:** an error at resolution time, or static configuration validation?
6. **Rule granularity:** once per redirected artifact per compilation, or per occurrence (for `#disable-next-line`)?
7. **Registry references in auxiliary-file loads** *(decided)*: an error (BCP466). Redirecting a registry identity used in a `load*()` call is out of scope.
8. **Alias names equal to scheme names** *(decided)*: `br`, `oci`, `ts`, `file` and `br-mock` are reserved, compared case-insensitively (BCP465), because `br::x` is almost certainly a mistyped `br:x`.
9. **Diagnostic display:** in existing restore-failure messages for `oci:` and alias references, show the source spelling or the fully qualified `br:` reference?
10. **Legacy reference forms** *(decided)*: `br:`, `br/public:`, `br/<alias>:` and `ts/<alias>:` are called legacy and supported forever; only `moduleAliasesMock` may be removed. The REP states this in its backward compatibility guarantees and its "Future deprecation of `moduleAliases`" section.
