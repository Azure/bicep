# REP 0022 – Artifact aliases and redirects: implementation plan

Source: Azure/bicep-reps `active/0022-artifact-aliases-and-redirects.md`. Tracking issue: #19883.

Phase 0 refactored how Bicep resolves, restores, stores and loads artifacts, and PRs 1–3 added `oci:`, `file:`, `<alias>::`, `artifacts.aliases` and auxiliary-file loads. PR 4a made auxiliary files an artifact type, and PR 4 adds redirects and the `artifact-redirect` rule. What remains: CLI and language server UX (PR 5), and docs plus removing the experimental flag (PR 6).

---

## 1. Status

| Phase | Summary | PR | Status |
|---|---|---|---|
| 0 | Resolution, restore, cache and artifact-model refactoring | #20496–#20575 | Done |
| 1 | `oci:`, `file:` and `<alias>::` parsing | #20580 | Done |
| 2 | `artifacts.aliases` | #20585 | Done |
| 3 | Auxiliary-file loads through `file:` and file aliases; `bicep console` uses the current directory's configuration | #20658 | Done |
| 4a | Resolver refactor: auxiliary files as artifacts, `LocalPathResolver`, typed resolver methods | #20693 | Done |
| 4 | `artifacts.redirects` and the `artifact-redirect` rule | – | In progress |
| 5–6 | UX, docs and removing the flag (section 5.7) | – | Planned |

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

**Create, resolve, load.** None of these read content until loading: `IArtifactReferenceFactory` creates the reference that text names; `LocalPathResolver` resolves a local spelling to a location; `ArtifactReferenceResolver` resolves what a file depends on (the named reference, or a redirect target). Loading reads content: `LocalArtifactLoader` and `IRemoteArtifactRestorer` for modules and extensions, `BicepSourceFile.TryLoadAuxiliaryFile` and `TryListFilesInAuxiliaryDirectory` for load functions. The language server reads the results from the source graph (`SourceFileGrouping`) instead of resolving again.

```
reference text
  -> ArtifactAddress.Parse
       Path | SchemeQualified(scheme, body) | SchemeAndAliasQualified(scheme, alias, body) | AliasQualified(alias, body)
  -> (1) redirect: exact match on the source spelling
  -> (2) redirect: capture match on the source spelling (most literal characters wins; a tie is an error)
  -> (3) br/<alias> with a moduleAliasesMock.br entry -> ModuleAliasMockRule -> local file (stop)
  -> (4) expand aliases (moduleAliases, or artifacts.aliases and the predefined mar/avm; no I/O)
  ->     resolve through the scheme's parser (OCI, Template Spec) -> remote reference
  -> (5) redirect: exact match on the reference's canonical identity
  -> (6) redirect: capture match on the canonical identity
  -> (7) no redirect -> ArtifactReference (OciArtifactReference, TemplateSpecArtifactReference, LocalArtifactReference)
```

- **`IArtifactReferenceFactory`** parses, expands aliases and creates the reference (steps 4 and 7): `TryCreateModuleReference`, `TryCreateExtensionReference`, `TryCreateAuxiliaryFileReference`.
- **`ArtifactReferenceResolver`** (compiler only) uses it and applies redirects and the legacy mock (steps 1–3, 5, 6): `TryResolveModule`, `TryResolveExtension`, `TryResolveAuxiliaryFile`. It doesn't implement `IArtifactReferenceFactory`: a publish target isn't a dependency, so it must never be resolved through redirects.

Publish targets go straight to `IArtifactReferenceFactory`, so redirects can never apply to them. `bicep publish` also fails if any *dependency* of the module was redirected, whatever the `artifact-redirect` level, so redirected content never reaches a registry (it reads `SemanticModel.RedirectedReferences` of every model; `publish-extension` doesn't compile Bicep). The error suggests `--config` with a configuration that declares no redirects: because `extends` merges objects deeply and ignores `null`, a child configuration can't remove inherited redirects, so the redirect-free configuration has to be the base that `bicepconfig.json` extends. The one exception: `bicep publish` applies `ModuleAliasMockRule` to its target only so that a mocked alias stays an invalid target. Stored ext-src references are fully qualified and are parsed, not resolved.

Steps 5 and 6 match the REP's *canonical identity*: `oci:` or `ts:` text that the redirect engine (PR 4) builds privately from the reference's parts. It isn't a property of `ArtifactReference`. Local references have none; `file:` and file-alias spellings are matched at steps 1 and 2.

**Keys in any spelling, legacy included.** A key matches references written the same way, so `br/public:…` and `br/<alias>:…` keys work, and a `br/<alias>:` key wins over a `moduleAliasesMock` entry for the same alias. An `oci:`, `br:` or `ts:` key also matches the canonical identity of every spelling; a `br:` key is normalized to its `oci:` form, the literal registry of an `oci:` or `br:` key and the literals of a `ts:` key to lowercase, as in the canonical identity (`ArtifactRedirectKey.MatchText`), so it never silently misses `br/public:` or `<alias>::` references, or a registry spelled in a different case. `br:x` and `oci:x` exact keys are the same key and report BCP471 if both exist. Only `<scheme>/<alias>:` forms other than `br`/`ts` are rejected (BCP470).

**Redirect provenance (PR 4).** The artifact-redirect rule, `--verbose` and hover need to know which redirect selected a local file, so `ArtifactReferenceResolver` returns an `ArtifactResolution`:

```csharp
public sealed record ArtifactRedirect(
    string SourceText,           // the reference as written, which diagnostics show
    string MatchedKey,           // the key in artifacts.redirects; it matched the source spelling or the canonical identity
    IOUri DeclaringConfigUri,    // the bicepconfig.json that declared the redirect
    IOUri TargetUri);            // the local file it selected

public readonly record struct ArtifactResolution<TReference>(TReference Reference, ArtifactRedirect? Redirect)
    where TReference : ArtifactReference;
```

- For artifacts, `TargetUri` is also the `File.Uri` of the `LocalArtifactReference`; it's a field so that the matcher and the rule message don't need the reference.
- A `moduleAliasesMock` hit isn't a redirect and has no `ArtifactRedirect`, so the rule never reports it.
- **Modules and extensions:** `ArtifactDependency` gets `ArtifactRedirect? Redirect` on its base type, because both `Loaded` and `Failed` (a cycle, or a target that can't be loaded) can be redirected; `NotRestored` never is. A redirect that can't be applied (a missing or invalid target, an ambiguous match) is a resolution error with no provenance; its message names the redirect. `SourceFileGroupingBuilder` passes `resolution.Redirect` into the dependency, and `ReportFailuresForCycles` carries it over when it replaces a dependency with `Failed`. Implicit extensions get it through their `ArtifactDependency`.
- **Auxiliary files** aren't in the source graph: `SystemNamespaceType` loads them during type checking, through `BicepSourceFile.TryLoadAuxiliaryFile`, which resolves with `ArtifactReferenceResolver.TryResolveAuxiliaryFile` (an `ArtifactResolution<LocalArtifactReference>`) and reads the bytes. Their provenance is computed separately and read-only: `SemanticModel` finds calls bound to the system `loadTextContent`, `loadJsonContent`, `loadYamlContent` and `loadFileAsBase64`, reads the path argument's literal type, and asks `BicepSourceFile.TryGetAuxiliaryFileRedirect`. Type checking has no side effects, and nothing depends on evaluation order.
- **Readers:** `SemanticModel.RedirectedReferences` (lazy, in source order) lists every `RedirectedReference(Span, ArtifactRedirect)` in a file: artifact declarations, implicit extensions (at the start of the file) and auxiliary files. The `artifact-redirect` rule and the publish check read it; `--verbose` will too. Hover reads `ArtifactLookup[syntax].Redirect`.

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
| What does this file depend on? | `ArtifactReferenceResolver` (`TryResolveModule`, `TryResolveExtension`, `TryResolveAuxiliaryFile`) | `SourceFileGroupingBuilder`, `BicepSourceFile.TryLoadAuxiliaryFile` |
| Is this remote artifact cached, and can we download it? | `IRemoteArtifactRestorer` over `IEnumerable<IRemoteArtifactRegistry>` | Compiler, source graph, language server, MCP |
| Can we push it? | `OciArtifactRegistry` (`CheckArtifactExists`, `PublishModule`, `PublishExtension`) | CLI publish commands, test helpers |
| What's in the cache, and where? | Artifact cache entries | Registries, `LocalArtifactLoader` |

- Only `RemoteArtifactReference`s are restored; local references go through `LocalArtifactLoader` (a local extension `.tgz` is extracted into the cache on first use).
- `IRemoteArtifactRegistry` has `Schemes`, `CanHandle` (routes by reference type), `TryOpen` and `RestoreAsync(references, RestoreMode)`.
- The source graph stores each dependency as an `ArtifactDependency`: `Loaded(Artifact)`, `NotRestored(RemoteArtifactReference)` or `Failed(ArtifactReference?, Error)`. It picks the parser from `ModuleArtifact.Kind`.
- `ArtifactReferenceResolver` takes an `ArtifactRedirectMatcher` and a `ModuleAliasMockRule` (both required; `Create` builds the mock rule so DI registration doesn't name it); deleting the mock means deleting one class and one parameter.

### 3.3 File structure

- **`Bicep.Core/Artifacts/`**: the artifact model and services (`References`, `Resolution`, `Redirects`, `LegacyModuleAliasMocks`, `Restore`, `Registries`, `Packages`, `Codecs`, `Cache`, `Catalog`).
- **`Bicep.Core/RegistryClients/`**: OCI distribution protocol (`Oci`, `Oci/AzureSdk`, `Oci/Oras`) and the Template Spec client. Knows nothing about Bicep artifacts, except a few remaining exceptions (`OciArtifactReferenceFacts` grammar, `BicepMediaTypes`, client exceptions deriving from `ArtifactException`).
- Redirects live in `Artifacts/Redirects/`, by stage:
  - **Configuration:** `ArtifactRedirectTemplate` (the `{name}`/`{...name}` brace syntax, parsed into segments for both keys and targets), `ArtifactRedirectKey`, `ArtifactRedirectTarget`, `ArtifactRedirectEntry` (key, target or its error, declaring file) and `ArtifactRedirectTable` (a configuration's entries, plus errors for left-out keys). `Table.Match(text)` returns a closed `ArtifactRedirectLookup`: `None`, `Selected(entry, captures)` or `Ambiguous(entries)`.
  - **Matching:** `ArtifactRedirectMatcher`, the only part that touches the file system, returning an `ArtifactRedirect`.
  - **Provenance:** `ArtifactRedirect` and `RedirectedReference` (a redirect plus the span it's reported at); `ArtifactResolution<TReference>` lives alongside `ArtifactReferenceResolver` in `Artifacts/Resolution/`.
  - **Reporting:** the rule is `Analyzers/Linter/Rules/ArtifactRedirectRule.cs`. The old abstract `ArtifactRedirectRule` base class was removed, so the name now belongs to the linter rule. The cache layout is pinned by `ArtifactCacheLayoutTests` and must not change.

Tests mirror the product folders under `Bicep.Core.UnitTests/Artifacts/` and `Bicep.Core.UnitTests/RegistryClients/`.

### 3.4 Preferred, legacy and deprecated reference formats

Every reference syntax customers have written is supported forever. Only `moduleAliasesMock` may be removed. The REP uses three terms:

| Format or feature | Status |
|---|---|
| `oci:`, `ts:<sub>/<rg>/<name>:<version>`, `file:`, `<alias>::`, `artifacts.*` | Preferred: what docs, samples and completions lead with. |
| `br:<registry>/<repo>:<tag>` | Legacy, supported forever; another spelling of `oci:`. |
| `br/public:`, `br/<alias>:`, `ts/<alias>:` | Legacy, supported forever: scheme-qualified aliases. The syntax is permanent; the `moduleAliases` configuration they read may be deprecated by a future REP. |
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
  - `{name}` matches `(?<name>[^/:@]+)`: one non-empty segment.
  - `{...name}` matches `(?<name>[^/:@]+(?:/[^/:@]+)*)`.
  - Literal text is escaped.
- **Validating keys.** Capture names match `^[A-Za-z_][A-Za-z0-9_]*$` and are unique; there is at most one multi-segment capture; `*`, `?`, `**` and `[` aren't allowed. The key itself must parse, with its captures replaced by placeholders, as a non-relative reference in any spelling, legacy included (`br:`, `br/public:`, `br/<alias>:`, `ts/<alias>:`; see 3.1). Only `<scheme>/<alias>:` forms other than `br`/`ts` are rejected.
- **Validating targets.**
  - A target starts with `./` or `../`. It isn't an absolute path or an artifact reference, and every `{x}` it uses is declared in the key.
  - After substitution, it's checked with the same rules as relative paths (allowing a leading `../`). Each captured value that the target substitutes must not have a `.` or `..` segment, and must contain no `\` and no forbidden characters (BCP470 when the key is selected).
  - A capture the target doesn't use isn't validated *(decided)*: it can't change the target path, so rejecting it would only stop a key such as `file:{...path}` from matching `file:../shared/mod.bicep` when the target is a fixed file. The REP's "A single-segment capture must not be empty, `.`, or `..`" should say that this applies to captures the target substitutes; a capture can't be empty, and a single-segment capture can't contain `/`, because of how keys match.
  - It resolves against `DeclaringConfigUri` and must be an existing file, not a directory. Otherwise it's "redirect target not found"; there's no fallback search.
- **Matching** happens per phase: exact keys first, then capture keys, where the most literal characters wins. A tie gives an "ambiguous artifact redirect" error (BCP471) listing the keys, when the reference is resolved (question 5).
- **Reporting invalid entries.** A malformed key, or a `redirects` value that isn't an object, is left out of the table and reported once per file (at its start) by `SemanticModel`, as an error that fails the build. The other entries still apply, so references keep resolving instead of each reporting the same error. A target error is only reported when its key is selected. An `artifacts` value that isn't an object is only reported when an alias is used, as before.
- **At most one redirect per reference.** References inside the target file are resolved fresh, using that file's own configuration, and cycles are caught by the existing cycle detection.
- **One matcher, two consumers.** Matching lives in an `ArtifactRedirectMatcher` service, not in a resolver wrapper. `TryMatch(referencingUri, referenceText)` matches keys against the reference as written; `TryMatchCanonical(referencingUri, referenceText, RemoteArtifactReference)` against the canonical identity, which the matcher builds privately. Both return an `ArtifactRedirect` whose `TargetUri` is an existing file, null for no match, or an error. `TryMatch` returns null for a relative path without reading the configuration, since a key is never a relative path. A source key and a canonical key that both fit a reference never conflict: the source key wins, and the canonical pass doesn't run. `ArtifactReferenceResolver` is the only consumer: it wraps a hit in a `LocalArtifactReference` (checking that a module target is a Bicep file or an ARM template, BCP461), for modules, extensions and auxiliary files alike. Auxiliary files only use the as-written phase, because a local file has no canonical identity, and only after `IArtifactReferenceFactory.TryCreateAuxiliaryFileReference` succeeds (it doesn't read the file): a registry reference or an OCI or Template Spec alias is BCP466 even if a key matches it (question 7). `loadDirectoryFileInfo` never uses redirects, since a target must be a file; once `LocalPathResolver.TryResolveAuxiliaryPath` succeeds, `ArtifactReferenceResolver.MatchesRedirect` lets it report a matching key as BCP473 instead of ignoring it.

### 5.3 Auxiliary-file loads (PR 3, reshaped in PR 4a)

An auxiliary file is spelled, addressed and (from PR 4) redirected like a module; only loading differs. So it's an artifact type (`ArtifactType.AuxiliaryFile`), created by `IArtifactReferenceFactory.TryCreateAuxiliaryFileReference` to a `LocalArtifactReference`. `loadDirectoryFileInfo` names a directory, which isn't an artifact, so it uses `LocalPathResolver` directly.

- **`LocalPathResolver`** turns a local spelling into an **`AnchoredPath(Directory, Path)`**: a bare path or `file:` anchored at the referencing file's directory, a file alias at its root (relative to the configuration that declared it). `TryResolve(uri, address)` returns null for anything that isn't local, so `ArtifactReferenceFactory` falls through to registries. `TryResolveAuxiliaryPath(uri, text)` holds the load-function policy, shared by files and directories: with the flag off or for an unknown scheme, the text is a relative path (unchanged messages); registry references get BCP466.
- **PR 4** adds redirects for auxiliary files in `ArtifactReferenceResolver.TryResolveAuxiliaryFile`, for local spellings only; a registry reference stays BCP466 even if a key matches it. `loadDirectoryFileInfo` is never redirected, since a target must be a file; a key that matches its (local) argument is an error (BCP473).
- **`bicep console`** places its session file (never written to disk) in the current directory, so it uses that directory's configuration and resolves load paths from there, like a Bicep file in that directory.

### 5.4 `artifact-redirect` linter rule

- `Analyzers/Linter/Rules/ArtifactRedirectRule.cs`, code `artifact-redirect`, category `Security` (default level `Warning`). It only runs with the experimental feature.
- **Sources:** the source graph's `ArtifactDependency.Redirect` for the model's file (modules, `using`, `extends`, imports, explicit, config-named and implicit extensions), plus auxiliary-file redirects, all through `SemanticModel.RedirectedReferences`.
- **Span:** the reference string, or the identifier for `extension foo`. **Message:** `"<source>" was redirected to the local file "<path>" by "<key>" in "<config>".`, with paths relative to the file. It shows the reference as written, even for a canonical redirect, and the key so the user knows which entry to edit. An implicit extension is reported at the start of the file.
- **Emitted on each redirected reference** (question 6), so `#disable-next-line` suppresses exactly one reference. Deduplicating would hide later references when the first is suppressed, and would merge different spellings matched by one canonical key. The once-per-compilation disclosure the REP asks for is `--verbose` (PR 5). **Not** emitted for `moduleAliasesMock` hits.
- **`UseRecentModuleVersionsRule`** needed no change: it only checks `IOciArtifactReference`s, so redirected (local) references are skipped; `avm::`/`mar::` resolve to MCR references, and its code fix only replaces the tag, so it keeps the source spelling.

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
| 4 | **Redirects with disclosure** (5.2, 5.4): `artifacts.redirects` and its schema, the redirect engine for modules, extensions, Template Specs and auxiliary files, redirect provenance (3.1), and the `artifact-redirect` rule. Shipped together so a redirect is never applied without the diagnostic. | `ArtifactRedirectTable`, `ArtifactRedirectMatcher`, `ArtifactReferenceResolver`, `ArtifactDependency`, `SourceFileGroupingBuilder`, `SemanticModel`, `ArtifactRedirectRule`, schema | Precedence matrix including mock vs. redirect; tags, digests and nested paths; `{...path}`; rejecting a captured `..`; missing target; path normalization on Windows and Linux; publish ignores redirects; provenance kept on `Failed` and cycle dependencies; rule levels (an error blocks emit); suppression; no diagnostic for mocks. |
| 5 | **`--verbose` and language server UX** (5.5, 5.6). `ModuleReferenceCompletionProvider` builds its items from `ArtifactSchemes` instead of `"br:"`/`"ts:"` literals. | CLI, completion, hover and definition handlers | Verbose output even when the rule is `off`; language server unit and integration tests. |
| 6 | **Docs, samples and removing the flag**: drop `artifactAliasesAndRedirects` (its schema entry and docs), accept `oci:` in the MCP extension tools, baseline datasets, Learn docs, linter rule docs, changelog. | `Bicep.Core.Samples/Files/baselines/ArtifactAliases_*`, docs | Baselines for alias, redirect and file scenarios. |

Each PR depends on the one before it, except PR 5, which needs only PRs 2 and 4.

### 5.8 Diagnostics

Added in PRs 1–3: BCP460 (scheme-qualified alias form not supported), BCP461 (a `file:` module or file alias must be a Bicep file or an ARM template), BCP462 (unknown artifact alias), BCP463 (invalid alias definition), BCP464 (missing artifact path after an alias), BCP465 (alias name reserved for a scheme) and BCP466 (registry reference used in a load function).

Added in PR 4 (BCP467 is taken by #20607, BCP468 and BCP469 by #20679): BCP470 (invalid redirect: key syntax, or a target that isn't `./`/`../`, uses an undeclared placeholder, or substitutes a captured `.` or `..`, each with a reason), BCP471 (ambiguous redirect) and BCP472 (redirect target not found, or is a directory), BCP473 (a key matches a `loadDirectoryFileInfo` argument), plus the linter rule `artifact-redirect`. BCP461 now also covers redirect targets, and its message says so.

### 5.9 Backward-compatibility checklist (each needs an explicit test)

- `br/public:`, `br:`, `br/<alias>:` and `ts/<alias>:` are unchanged and get no new warnings.
- `moduleAliases` and `moduleAliasesMock` are unchanged, including digest references, inherited relative roots and existing diagnostics. The one exception: an absolute `mapToFilePath` is rejected, like every absolute path in `bicepconfig.json` (#20653), whether or not the experimental feature is enabled.
- `artifacts.aliases` is never used for the `br/`/`ts/` forms, and vice versa.
- Persisted `br:` strings and the cache layout are unchanged (`ArtifactCacheLayoutTests`).
- All existing baselines are byte-identical after PRs 1–4.

---

## 6. Open questions

1. **A temporary experimental flag** *(decided)*: `artifactAliasesAndRedirects`, so the feature can collect feedback before it becomes the default. PR 6 removes the flag.
2. **`--verbose` doesn't exist.** Add a global option, or use a log level?
3. **`file:` and bare paths in the `extensions` map** *(decided)*: relative to the `bicepconfig.json` that declares the entry, for both `extension foo` and `implicitExtensions`. Fixed by configuration plan PR 3 (#20653).
4. **Absolute `file:` paths** *(decided)*: rejected, with the same error as other absolute paths.
5. **Ambiguous redirect detection** *(decided)*: an error when a reference is resolved (BCP471), naming the reference and the keys. A configuration-level error would be copied into every file that uses the configuration, and most overlaps never match a real reference; static detection may later be an editor warning.
6. **Rule granularity** *(decided)*: a diagnostic on each redirected reference, showing its spelling and the matching key; `--verbose` lists each applied redirect once per compilation.
7. **Registry references in auxiliary-file loads** *(decided)*: an error (BCP466), even if an `artifacts.redirects` key matches the reference. Redirecting a registry identity used in a `load*()` call is out of scope.
8. **Alias names equal to scheme names** *(decided)*: `br`, `oci`, `ts`, `file` and `br-mock` are reserved, compared case-insensitively (BCP465), because `br::x` is almost certainly a mistyped `br:x`.
9. **Diagnostic display** *(decided)*: redirect errors (BCP471, BCP472) and the `artifact-redirect` rule show the reference as written. With the flag on, restore messages (BCP190, BCP191, BCP192) show the reference as written followed by its canonical identity in parentheses when they differ, such as `"avm::res/storage/storage-account:0.32.1" ("oci:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.32.1")`; a `br:` reference and every message with the flag off are unchanged. `FullyQualifiedReference` stays `br:`. BCP191 and BCP192 are cached per reference by the registry, so the source graph formats them per dependency (PR 5).
10. **Legacy reference forms** *(decided)*: `br:`, `br/public:`, `br/<alias>:` and `ts/<alias>:` are called legacy and supported forever; only `moduleAliasesMock` may be removed. The REP states this in its backward compatibility guarantees and its "Future deprecation of `moduleAliases`" section.
11. **Redirects for legacy references** *(decided)*: applied, as the REP originally specified. Many customers use `br:` and `br/<alias>:` today, so redirects must work with their source unchanged: keys can be written in legacy spellings, and canonical keys match legacy references. A `br:` key is treated as its `oci:` form.
