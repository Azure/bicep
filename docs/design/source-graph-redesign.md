# Source graph redesign

Status: draft, not scheduled. Follows REP 0022 Phase 0.9c (#20575) and is not part of the artifact aliases and redirects effort.

This note records a design discussion so it isn't lost. It describes what's wrong with how the compiler models "what does this file depend on?", the target design (immutable, versioned source files that own their dependencies and semantic model, borrowed from Roslyn, under the existing `SourceFileGrouping` and `Compilation`), the decisions made so far, and a migration path.

Revised after review: an earlier draft proposed one workspace-wide, multi-root graph replacing `SourceFileGrouping`, and a new `SourceNode` type. Section 4 ("Alternatives considered", and the naming decision) explains why both were dropped.

---

## 1. Problem

The source graph has no object for "this file, within this build". Facts about one file are spread across global maps, and every consumer reassembles them.

| Symptom | Where |
|---|---|
| A file's declared dependencies live in a global map keyed by syntax (`SourceFileGrouping.ArtifactLookup`), so consumers filter it by file. This is why every `ArtifactDependency` carries `ReferencingFile`. | `UseRecentModuleVersionsRule`, `ModuleReferenceEnumeration`, `SourceArchive` |
| Implicit extensions (from `bicepconfig.json`) live in a second structure keyed by file (`ImplicitExtensions`). `ArtifactDependency.Syntax` is nullable only to fit them in, and restore and `Rebuild` loop over both structures. | `SourceFileGrouping`, `SourceFileGroupingBuilder` |
| The built-in decision is made in three places: the builder (`extensionEntry.BuiltIn`), `NamespaceProvider` ("no dependency means built-in"), and `NamespaceProvider` again, which fabricates `new ImplicitExtension("sys", null)`. | `SourceFileGroupingBuilder`, `NamespaceProvider` |
| `IArtifactFileLookup` mixes a module-to-file query (`TryGetSourceFile`), the global dependency map and the implicit extensions. Its only implementation is `SourceFileGrouping`. | `IArtifactFileLookup.cs` |
| A file that can't be read is recorded in `SourceFileLookup` (`IOUri -> ResultWithDiagnosticBuilder<ISourceFile>`) while its dependency says `Loaded`, so "the module's file is missing" isn't a dependency state. | `LocalArtifactLoader.TryOpen`, `SourceFileGroupingBuilder` |
| `BicepSourceFile`, a shared parse object, holds `referencedAuxiliaryFileUris`, a mutable bag appended to during semantic analysis. | `BicepSourceFile.cs` |
| The language server reuses semantic models across compilations by hand: `BicepCompilationManager` builds a `modelLookup` (`ISourceFile -> ISemanticModel`) and copies over models of files that don't depend on the changed file. Because the key is object identity, it forces a recompilation with `EntryPoint.ShallowClone()` "so it counts as a different file even though all the content is identical". | `BicepCompilationManager` |
| Some per-file analysis depends on the entry point: `NoConflictingVersionConstraintsRule` and `NoIncompatibleEntrypointVersionRule` only run when `model.SourceFile == model.SourceFileGrouping.EntryPoint`. A reused model keeps the grouping of the compilation that created it. | Linter rules |

### Bug found along the way

For an implicit extension with no `extensions` entry, the builder used to store the configuration's error while `NamespaceProvider` reported BCP397 from its own `Config is null` check, so the stored error was never read. Verified with the CLI:

| `implicitExtensions` | Reported | Stored and never shown |
|---|---|---|
| `["notConfigured"]` | BCP397 | BCP204 "Extension is not recognized" |
| `["microsoftGraph"]` | BCP397 | `MicrosoftGraphBuiltinRetired`, with its migration code fix |

0.9c makes the builder store BCP397 itself, so nothing is computed only to be dropped. An explicit `extension microsoftGraph` still reports the retired message, so the two paths disagree (section 7).

---

## 2. How Roslyn models this

Three layers, each immutable, each rebuilt only when its own inputs change.

| Layer | Types | Depends on | Shared across |
|---|---|---|---|
| Syntax | `SourceText`, `SyntaxTree` (red/green trees) | One file's text | Every compilation and snapshot |
| Semantics | `Compilation`, `SemanticModel` (compilation, tree) | Trees, references, options | One snapshot |
| Workspace | `Solution` -> `Project` -> `Document` (`DocumentId`) | Everything; carries identity | One snapshot |

- A `SyntaxTree` never refers to a compilation, so one tree object sits in any number of compilations.
- A `Document` owns its text and lazily parsed tree, and reaches the semantic model through its snapshot. `Document.GetSemanticModelAsync()` is roughly `document.Project.GetCompilationAsync()` then `compilation.GetSemanticModel(tree)`.
- `solution.WithDocumentText(id, text)` creates a new snapshot; unchanged documents keep their trees, unaffected projects keep their compilations.
- Roslyn splits `DocumentState` (shared across snapshots) from `Document` (state + `Solution` back-reference), because a document's semantics depend on its whole project and solution.

### Mapping to Bicep

C# files in a project share one declaration space; Bicep files don't. Each Bicep file has its own scope and semantic model, and every cross-file link is an explicit, one-way reference. So a Bicep file plays the role of a whole Roslyn project.

| Roslyn | Bicep |
|---|---|
| `Solution` | The language server's workspace (`ActiveSourceFileSet`) |
| Project-reference graph | `SourceFileGrouping`, one per entry point, built from immutable source files in this design |
| `Project` + its `Compilation` | One Bicep file and its `SemanticModel` |
| `ProjectReference` | A local `module` / `import` / `using` / `extends` of a `.bicep` file |
| Metadata reference (compiled DLL) | A local ARM template `.json` module |
| `PackageReference` + NuGet restore | A registry module (`br:`, `ts:`) + restore into `~/.bicep` |
| Unresolved package reference | `ArtifactDependency.NotRestored` |
| Source Link | `source.tgz` (`Bicep.Core.SourceLink`) |
| `Document` | `ISourceFile` in this design (today it's only the parse) |
| `SyntaxTree` | `BicepSyntaxTree` |

One difference shapes the design: Roslyn knows a solution's structure from project files without parsing anything, so it parses on demand. Bicep discovers its graph from syntax (the `module`, `import`, `using` and `extends` declarations), so every file in the closure is parsed while the closure is built.

Roslyn's `DocumentState` (shared across snapshots) maps to `ISourceFile`. Roslyn also keeps a whole-solution snapshot that's swapped atomically; this design doesn't, because Bicep's entry points don't need a consistent view of each other (section 4, "Alternatives considered").

---

## 3. Target design

### Overview

The core of the design is a change in what a source file object is: one immutable version of a file that points to the files it depends on and caches its own semantic model. The types that hold files stay, built on top of it.

- **`ISourceFile`** (`BicepSourceFile`, `ArmTemplateFile`, `TemplateSpecFile`) is one version of one file: its text, the configuration captured when it was built, its resolved dependencies pointing to their target files, and its semantic model, computed on first use and cached. Files never point to a grouping, a compilation or a workspace, so every compilation that reaches a file shares it. The same URI can have many file objects over time; a change to any input produces a new one.
- **`BicepSyntaxTree`** is what the parser produces for a `.bicep` or `.bicepparam` file, and nothing else. A `BicepSourceFile` holds one, and passes it unchanged to the new version when the file is recreated because a dependency or its configuration changed. JSON files have no syntax tree; their semantic models parse the JSON.
- **`SourceFileGrouping`** stays, as a per-entry-point view: the entry point and its closure, found by walking dependencies. It's cheap to build because the files already hold their resolved dependencies.
- **`Compilation`** stays, scoped to one entry point's closure. Its models come from files, and it takes over the two entry-point-only linter rules.
- **`SourceFileGroupingBuilder`** builds the files reachable from an entry point, bottom-up, reusing files that are still valid.
- **`ActiveSourceFileSet`** (language server) maps each URI to its latest file, as it does today. An invalidated file stays in the map, marked stale, so the next build can reuse its syntax tree.

```mermaid
flowchart TB
    subgraph FILES["Immutable source files (shared)"]
        F1["BicepSourceFile main.bicep"]
        F2["BicepSourceFile storage.bicep"]
        F3["ArmTemplateFile br:...vnet:1.0 (main.json)"]
        F1 -->|"Loaded(..., Target)"| F2
        F1 -->|"Loaded(..., Target)"| F3
    end
    G["SourceFileGrouping (entry point = main.bicep)"] --> F1
    C["Compilation"] --> G
    W["ActiveSourceFileSet (language server): URI -> latest file, stale or current"] -.-> F1 & F2 & F3
    F1 -. "GetSyntaxTree()" .-> T1["BicepSyntaxTree"]
    F1 -. "GetSemanticModel(), cached" .-> SM["SemanticModel"]
    SM --> F1
```

### Why immutable source files

A CLI build has one entry point. The language server has many: every open document is an entry point, and entry points share modules. Today it keeps one `SourceFileGrouping` per open document and connects them by hand:

- `ActiveSourceFileSet` is a shared pool of parsed files. After each compilation, every file in the grouping is upserted into it, so a module that isn't open is parsed once and found there by the next grouping.
- `modelLookup` (`ISourceFile -> ISemanticModel`) passes semantic models from one compilation to the next, but only within one update.
- `CloseCompilationInternal` drops the files that no remaining grouping contains.

Parsing is shared well. Semantic models aren't, because the reuse key, an `ISourceFile` object, captures a file's text but not its dependencies or its configuration. A model built against old inputs can't be told apart from a current one, so reuse is limited to what the manager can prove safe within one update, and the proof has gaps. The examples below use this workspace, with `app1/main.bicep`, `app2/main.bicep` and `modules/naming.bicep` open:

```
infra/
├─ app1/main.bicep        module st '../modules/storage.bicep'
│                         module net 'br/public:avm/res/network/virtual-network:0.5.0'
├─ app2/main.bicep        module st '../modules/storage.bicep'
│                         module kv '../modules/keyvault.bicep'
└─ modules/
   ├─ storage.bicep       module n 'naming.bicep'
   ├─ keyvault.bicep      module n 'naming.bicep'
   └─ naming.bicep
```

```mermaid
flowchart LR
    A1["app1/main (open)"] --> ST[storage] --> N["naming (open)"]
    A1 --> V["vnet (main.json)"]
    A2["app2/main (open)"] --> ST
    A2 --> KV[keyvault] --> N
```

The behavior described under "Today" in examples 1 to 3 was checked with scratch `BicepCompilationManager` tests over in-memory files (local modules only).

#### Example 1: opening a second entry point

`app1/main.bicep` is open, and the user opens `app2/main.bicep`.

**Today.** The new grouping finds `storage` and `naming` in `ActiveSourceFileSet`, so nothing is reparsed. But the update's `modelLookup` starts empty and no file was replaced, so no models are passed in: `app2`'s compilation binds `storage` and `naming` again. Each file now has two semantic models, one per entry point, until a later edit replaces a file both groupings contain.

**Proposed.** `app2`'s build finds the current files for `storage` and `naming` and reuses them, because their targets are still current. Only `app2/main` and `keyvault` get new file objects. `app2`'s compilation gets the cached models of `storage` and `naming`.

#### Example 2: editing a shared module

The user types in `naming.bicep`.

**Today.**

1. The new `naming` file replaces the old one in `ActiveSourceFileSet`.
2. The manager recompiles `naming`'s own context, then every context whose `SourceFiles` contains the old file: `app1` and `app2`. Each runs `SourceFileGroupingBuilder.Build` over its closure, so `storage`'s declarations are resolved once per entry point. Files come from the pool, so nothing else is reparsed.
3. `modelLookup` is shared across these recompilations, so whichever context compiles `storage` first supplies the model the others reuse. That depends on the enumeration order of the active contexts; across runs of the same test, the shared model came from `app1` in some and from `app2` in others. The model keeps the `SourceFileGrouping` of the compilation that created it, so `app1` can hold a `storage` model whose `SourceFileGrouping.EntryPoint` is `app2/main.bicep`. This is why the entry-point-only rules (section 1) can't safely run in per-file models.

**Proposed.** The same loop over affected contexts, with immutable files underneath:

1. The new text for `naming` is parsed, and `naming`'s own context is rebuilt first with that tree as its entry point, creating `naming'`.
2. `app1`'s build finds `naming'` current. `storage`'s target is no longer the current file, so `storage'` is created from the same syntax tree (not reparsed), then `app1/main'`. `vnet` is reused.
3. `app2`'s build finds `storage'` already current and reuses it. Only `keyvault'` and `app2/main'` are new.
4. `storage'.GetSemanticModel()` runs once, whichever entry point gets there first, and the model refers to no entry point.

| Edit `naming.bicep` | Today | Proposed |
|---|---|---|
| Groupings rebuilt | 3 (one per affected entry point) | 3, each a walk over files |
| `storage` dependency resolution | Once per affected entry point | Once |
| `storage` semantic model | One, carrying the grouping of whichever entry point compiled first | One, independent of entry points |

#### Example 3: changing `bicepconfig.json`

The user creates `infra/bicepconfig.json`.

**Today.** `BicepConfigLifecycleManager` purges the configuration cache and calls `RefreshAllActiveCompilations`, which upserts a `ShallowClone()` of each entry point to force a recompile. Only the entry file counts as changed, so the reuse check copies every other model from the previous compilation. A `SemanticModel` captures its configuration when it's built, so the copied models keep the old one. In the scratch test, after the refresh, `app1/main`'s model used the new `bicepconfig.json`, while the `storage` model in the same compilation still used the built-in configuration, even though `storage.bicep` itself now resolved to the new file.

**Proposed.** Files capture their configuration, so a configuration change invalidates the files whose configuration inputs match: every file under `infra/`. The next build recreates them from their existing syntax trees with the new configuration, and their dependents follow because their targets changed. No compilation can mix configurations, and there's no `ShallowClone()`.

#### Example 4: closing an entry point

The user closes `app2/main.bicep`.

**Today and proposed.** `CloseCompilationInternal` removes `app2`'s context, then drops from `ActiveSourceFileSet` the files that no remaining grouping contains: `app2/main` and `keyvault`. `storage` stays because `app1`'s grouping contains it, and keeps its cached model.

#### What makes sharing safe

A file's model can serve every entry point only if it doesn't depend on which entry point reached it. A file's inputs are its text, its configuration, the restore state and its dependencies' files; none of them is the entry point. The two exceptions today, `NoConflictingVersionConstraintsRule` and `NoIncompatibleEntrypointVersionRule`, move to `Compilation` (decision R1). Without that move, a shared model would carry the entry-point diagnostics of whichever entry point built it, which is example 2's problem made permanent.

Every input change produces a new file object, so a cached model is never stale and nothing evicts models. What remains is deciding which files to invalidate when an input changes outside the editor (section 5), which every design needs.

### Source files

```csharp
/// One version of a source file: its text, the configuration it was built with, and its resolved
/// dependencies. Immutable; a change to any input produces a new object for the same URI.
public interface ISourceFile
{
    IFileHandle FileHandle { get; }
    IOUri Uri => this.FileHandle.Uri;

    // Captured when the file is built (replacing BicepSourceFile.LoadConfiguration/LoadFeatures, which
    // query the configuration manager on every call). The builder needs them to resolve dependencies,
    // so they can't belong to the semantic model. See "Configuration" below.
    IBicepConfiguration Configuration { get; }
    IFeatureProvider Features { get; }

    // What the configuration was built from: the configuration files in its chain (leaf first), and the
    // bicepconfig.json paths searched without finding one. Changed URIs map to the files to invalidate through these.
    ConfigurationInputs ConfigurationInputs { get; }

    ISemanticModel GetSemanticModel();   // computed on first call, cached on the file
}

// .bicep and .bicepparam (BicepFile and BicepParamFile stay as subclasses)
public abstract class BicepSourceFile : ISourceFile
{
    public BicepSyntaxTree GetSyntaxTree();              // parser output, shared by every version with the same text

    // Declared dependencies in declaration order, then implicit extensions in configuration order.
    public ImmutableArray<ArtifactDependency> Dependencies { get; }

    public ArtifactDependency? TryGetDependency(IArtifactReferenceSyntax declaration);
    public ArtifactDependency? TryGetImplicitExtension(string name);

    public SemanticModel GetSemanticModel();
}

public sealed class ArmTemplateFile : ISourceFile
{
    public string Text { get; }
    public ArmTemplateSemanticModel GetSemanticModel();  // parses the JSON; owns Template, TemplateObject
}

public sealed class TemplateSpecFile : ISourceFile
{
    public string Text { get; }
    public TemplateSpecSemanticModel GetSemanticModel();
}

// Only what the parser produced: no file handle, no services.
public sealed class BicepSyntaxTree
{
    public BicepSourceFileKind Kind { get; }
    public string Text { get; }
    public ProgramSyntax Root { get; }
    public ImmutableArray<int> LineStarts { get; }
    public IDiagnosticLookup LexingErrors { get; }
    public IDiagnosticLookup ParsingErrors { get; }
    public ISyntaxHierarchy Hierarchy { get; }
    public DisabledDiagnosticsCache DisabledDiagnostics { get; }
}
```

- **Properties** are the file's inputs (`FileHandle`, `Configuration`) and what the builder resolved from them (`Dependencies`). **Methods** are derived and cached (`GetSyntaxTree()`, `GetSemanticModel()`).
- `GetSemanticModel()` is a method because the first call can bind the file, load extension types and build its dependencies' models.
- Covariant return types narrow `GetSemanticModel()` per file type, so a `BicepSourceFile` caller gets a `SemanticModel` without casting.
- The parse is its own type so that it can outlive a file version. `SourceFileFactory` produces `BicepSyntaxTree`s; only the builder produces `BicepSourceFile`s, so a file without resolved dependencies can't exist. Today the parse fields live on `BicepSourceFile`, and the copy constructor behind `ShallowClone()` already shares them by reference; `BicepSyntaxTree` names that shared part.
- Files replace `SourceFileGrouping` and `ModelLookup` as the way a `SemanticModel` reaches its dependencies; `model.SourceFile` is the file. The binder only needs `IArtifactFileLookup` and `ISemanticModelLookup`, which the file can serve for its own dependencies, so `Binder`, `SymbolContext` and `DeclarationVisitor` don't change. About a dozen call sites read `model.SourceFileGrouping`; they move to file data or, for the entry-point-only rules, to `Compilation`.
- Code that compares files by identity within one closure (per-compilation caches in linter rules and `SourceArchive`, `ISemanticModelLookup.Excluding`, the `ReferenceEquals` checks in `ParameterAssignmentEvaluator`) keeps working: a closure has one version of each file. Code that compares versions across updates, like `ActiveSourceFileSet.UpsertSourceFiles`, has to compare syntax trees instead, since a recreated file with the same text is a different object.

### Building and reusing files

```csharp
public sealed class SourceFileGroupingBuilder
{
    // Builds the files reachable from the entry point, bottom-up, and returns the entry point's grouping.
    // explicitConfigUri is the --config file or the JSON-RPC configPath, or null to discover bicepconfig.json.
    public Task<SourceFileGrouping> BuildAsync(IOUri entryUri, IActiveSourceFileLookup current, IOUri? explicitConfigUri);

    // Same, with the entry point's new text already parsed (didOpen / didChange).
    public Task<SourceFileGrouping> BuildAsync(BicepSyntaxTree entry, IActiveSourceFileLookup current, IOUri? explicitConfigUri);
}

// Today's interface, extended. Empty for the CLI; ActiveSourceFileSet in the language server.
public interface IActiveSourceFileLookup
{
    ISourceFile? TryGetSourceFile(IOUri uri);   // the latest version; after invalidation it's stale but still has its syntax tree
    bool IsStale(ISourceFile file);
}
```

For each file it reaches, the builder applies one rule, memoized for the build:

1. If `current` has a file for the URI that isn't stale, and every `Loaded` target is the file this build returns for that target, reuse the file.
2. Otherwise, create a new file. Its syntax tree is the entry tree passed to `BuildAsync` for the entry point, the stale file's `GetSyntaxTree()` if there is one, or the file is read and parsed. The configuration is captured, the declarations are resolved, and `Loaded` dependencies point to the target files built in this walk.

Rule 1 is what makes dependents follow a change: once a target is new, everything that reaches it is new too, and everything else is the same object with its cached model. Invalidation (section 5) only marks a file stale, or removes it when its text changed on disk; it never touches a model. A cyclic edge can't be built bottom-up, so it becomes a `Failed` dependency (BCP094/BCP095), detected while walking.

A parse can exist before its dependencies are resolved, but a file can't, so a new tree from the editor has nowhere to live until a build turns it into a file. The language server doesn't store it: it rebuilds the edited document's own context first, passing the tree as the entry point. Every open Bicep document has its own context, so that build always exists, and it upserts the new file for the contexts rebuilt after it. An open JSON document (an ARM template) has no syntax tree or dependencies; its `ArmTemplateFile` is created from the text and upserted directly.

### Dependencies

```csharp
// Why the file has this dependency.
public abstract record DependencyOrigin
{
    public sealed record Declaration(IArtifactReferenceSyntax Syntax) : DependencyOrigin;   // module, import, using, extends, extension, test
    public sealed record ImplicitExtension(string Name) : DependencyOrigin;                 // "implicitExtensions" in bicepconfig.json
}

public abstract record ArtifactDependency(DependencyOrigin Origin)
{
    // Target is the file of a loaded module; null for extensions.
    public sealed record Loaded(DependencyOrigin Origin, Artifact Artifact, ISourceFile? Target) : ArtifactDependency(Origin);
    public sealed record NotRestored(DependencyOrigin Origin, RemoteArtifactReference Reference) : ArtifactDependency(Origin);
    // Reference is null when the text didn't resolve.
    public sealed record Failed(DependencyOrigin Origin, ArtifactReference? Reference, DiagnosticBuilderDelegate Error) : ArtifactDependency(Origin);
}
```

- `ReferencingFile` is gone: the owning file is the referencing file.
- The origin replaces `Syntax?` (where `null` meant implicit) with two explicit cases. It isn't a duplicated key: the lookup indexes are private to the file and built from it.
- The two lookups stay separate. Every caller knows which kind it has, and the keys differ in kind: a place in source (compared by reference) and a configured name (compared case-insensitively with `LanguageConstants.IdentifierComparer`). Unifying them behind `TryGetDependency(DependencyOrigin)` would need a custom comparer and help no caller.
- Built-in implicit extensions aren't dependencies; `NamespaceProvider` reads their names from configuration. `ImplicitExtension` and the fabricated `sys` entry go away.
- A target that can't be read (missing local file) is a `Failed` dependency, not a file. The builder reads the target before choosing the state.

### Configuration

Each file captures `Configuration` and `Features` when it's built, so one compilation sees one configuration even if it changes partway through (today a purge in the middle of a compile can give one compilation two). Two inputs decide which configuration that is:

- **The explicit configuration file, if any.** The CLI `--config` option and the JSON-RPC `configPath` field replace `bicepconfig.json` discovery for every file in the build. It becomes a build input (`BuildAsync(entryUri, current, explicitConfigUri)`), and every file in that build captures it. This replaces `ExplicitConfigurationContext`, which carries the path as ambient `AsyncLocal` state, so work done after the scope ends silently falls back to discovery (configuration plan PR 11, handed off here). The language server never sets it.
- **Otherwise, discovery** through `IBicepConfigurationManager`, as today.

The services the builder calls to resolve a dependency (`ArtifactReferenceResolver`, `RemoteArtifactContextFactory`, `ModuleAliasMockRule`, `FeatureProviderFactory`) take the referencing file's configuration instead of looking it up by URI, so the explicit configuration reaches them without ambient state.

**Configuration files are versioned the same way.** Each `bicepconfig.json` is parsed once into an immutable `ConfigurationFile` (URI, text, parsed content), shared by every source file whose chain includes it and reused until it changes. Each source file records its `ConfigurationInputs`: the configuration files in its chain, and the paths where discovery looked for a `bicepconfig.json` and found none, like TypeScript's "failed lookup locations". The effective configuration is computed from the chain, so it changes exactly when one of its files does.

```csharp
public sealed record ConfigurationInputs(
    ImmutableArray<ConfigurationFile> Chain,         // leaf first, then each file it extends; empty for the built-in configuration
    ImmutableArray<IOUri> MissingLookupPaths);       // bicepconfig.json paths checked between the file's folder and the leaf
```

How a host learns that configuration changed:

| Host | Model | How it works |
|---|---|---|
| Language server | Push | A batch of watched-file events invalidates the source files whose configuration chain or missing lookup paths match a changed URI (or a folder containing one). The compilations containing them are rebuilt, which recreates those files and their dependents. Nothing is checked against the file system and nothing else is rebuilt. This is how Roslyn (analyzer config documents in the `Solution`) and gopls (snapshots invalidated by watched files) handle it. |
| `bicep jsonrpc`, MCP server | Fresh files per request | No watcher and no workspace root, so nothing pushes changes. Each request builds with an empty `current` lookup and caches that live for that build only, so every request sees the current files. Reusing files across requests would need a pull check of each file's recorded inputs; that's only worth adding if profiling shows per-request builds are too slow. |
| One-shot CLI | Neither | One build. |

**Caches have explicit lifetimes.** The builder owns the configuration and `load*()` caches for one build, instead of the DI singletons they are today; the language server's `ActiveSourceFileSet` carries them across updates. It's also the place to converge the two into one cache of file contents (suggested in Azure/bicep#20587's review).

**Until then (configuration plan PR 13).** `bicep jsonrpc` and the MCP server clear the configuration manager at the start of each request and don't cache files read by `load*()` functions. The language server invalidates configuration on watched-file events (`InvalidateFile`) and trims `AuxiliaryFileCache` by hand. Migration step 6 replaces the configuration part.

### Grouping and compilation

`SourceFileGrouping` keeps the members consumers use today, derived from the files instead of filled in by the builder:

```csharp
public sealed class SourceFileGrouping
{
    public BicepSourceFile EntryPoint { get; }
    public ImmutableArray<ISourceFile> SourceFiles { get; }                 // entry point first, then dependency order
    public ISourceFile? TryGetSourceFile(IOUri uri);                        // within this closure
    public FrozenSet<ISourceFile> GetSourceFilesDependingOn(ISourceFile file);   // within this closure

    // ArtifactLookup, ImplicitExtensions and SourceFileLookup stay during migration, derived from
    // the files' dependencies, and are removed as consumers move to BicepSourceFile.Dependencies.
}

public sealed record FileDiagnostics(BicepSourceFile File, ImmutableArray<IDiagnostic> Diagnostics);

public class Compilation
{
    public SourceFileGrouping SourceFileGrouping { get; }   // one entry point's closure; nothing outside it

    public ISemanticModel GetSemanticModel(ISourceFile file);   // file.GetSemanticModel()
    public SemanticModel GetEntrypointSemanticModel();

    // True if any file in the closure has an error. Checking the entry point is enough (see section 4).
    public bool HasErrors();
    // Every Bicep file in the closure, entry point first, then in dependency order: emit gating, CLI and
    // JSON-RPC builds, language server build commands. Replaces GetAllDiagnosticsByBicepFile(), whose
    // dictionary no caller used for lookups and which enumerated in hash order. JSON files have no entries:
    // their problems are reported on the Bicep declaration that references them.
    public ImmutableArray<FileDiagnostics> GetDiagnostics();

    // One file, as seen from this compilation: its model diagnostics, plus the entry-point-only
    // rules when the file is the entry point. Replaces GetSourceFileDiagnostics(...).
    public ImmutableArray<IDiagnostic> GetDiagnostics(ISourceFile file);
}
```

| Today's `Compilation` member | After |
|---|---|
| `SourceFileGrouping` | Stays, built from the entry point's file |
| Model cache (`Lazy<ISemanticModel>` by URI, seeded from `modelLookup`) | On each file; the `modelLookup` constructor parameter goes away |
| Services (namespace provider, environment, linter, factory) | With the builder; files receive what their models need |
| `GetEntrypointSemanticModel()`, `GetSemanticModel(file)`, `Emitter`, `HasErrors()` | Stay |
| `GetAllDiagnosticsByBicepFile()`, `GetSourceFileDiagnostics(...)` | `GetDiagnostics()` (closure, ordered list of `FileDiagnostics`) and `GetDiagnostics(file)` |
| Entry-point-only linter rules | Move here from per-file models; their diagnostics are part of `GetDiagnostics(EntryPoint)` |

### Usage

```csharp
// CLI: one build, one compilation.
var grouping = await groupingBuilder.BuildAsync(entryUri, ActiveSourceFileLookup.Empty, explicitConfigUri);   // resolve, restore, re-resolve
var compilation = compilationFactory.Create(grouping);
var template = compilation.Emitter.Template();

// Language server: the same loop over affected contexts as today, without modelLookup.
async Task OnDidChange(IOUri uri, BicepSyntaxTree newTree)
{
    // The edited document's own context first: its build turns the new tree into the current file.
    await Rebuild(uri, groupingBuilder.BuildAsync(newTree, this.workspace, explicitConfigUri: null));

    foreach (var (entryUri, context) in this.activeContexts.Where(x => x.Key != uri && x.Value.Compilation.SourceFileGrouping.TryGetSourceFile(uri) is not null))
    {
        await Rebuild(entryUri, groupingBuilder.BuildAsync(entryUri, this.workspace, explicitConfigUri: null));
    }
}

async Task Rebuild(IOUri entryUri, Task<SourceFileGrouping> build)
{
    var compilation = compilationFactory.Create(await build);
    this.workspace.UpsertSourceFiles(compilation.SourceFileGrouping.SourceFiles);
    Publish(entryUri, compilation.GetDiagnostics(compilation.SourceFileGrouping.EntryPoint));
}

// Linter: this file's module declarations in declaration order; no global scan, no file filter.
foreach (var dependency in model.SourceFile.Dependencies)
{
    if (dependency.Origin is DependencyOrigin.Declaration { Syntax: ModuleDeclarationSyntax } &&
        dependency.Reference is IOciArtifactReference oci) { /* ... */ }
}

// Hover / go to definition on a declaration.
var reference = file.TryGetDependency(moduleSyntax)?.Reference;

// Restore: one collection covers declared and implicit dependencies.
var toRestore = compilation.SourceFileGrouping.SourceFiles.OfType<BicepSourceFile>()
    .SelectMany(file => file.Dependencies)
    .OfType<ArtifactDependency.NotRestored>()
    .Select(x => x.Reference);
```

### Reuse across updates (path copying)

A file points to the files it depends on, never to a grouping. When a file changes, the next build replaces it and every file that reaches it, and reuses every other file with its cached semantic model. Recreated dependents keep their syntax trees; nothing is reparsed.

```mermaid
flowchart LR
    subgraph v1["Before"]
        M1["main"] --> S1["storage"] --> N1["vnet"]
        O1["other"]
    end
    subgraph v2["After vnet is edited"]
        M2["main'"] --> S2["storage'"] --> N2["vnet' (new text)"]
        O2["other"]
    end
    O1 -. same object .- O2
```

| Change | Reparsed | New file objects | Semantic models rebuilt |
|---|---|---|---|
| Edit a leaf module | That file | It and its dependents | It and its dependents |
| Restore finishes | Nothing | Files with matching `NotRestored` dependencies, and their dependents | Same |
| `bicepconfig.json` (or a file it `extends`) edited | Nothing | Files using that configuration, and their dependents | Same |
| `bicepconfig.json` created or deleted | Nothing | Files in folders at or below it, and their dependents | Same |
| Same module in two open entry points | Once | One file, shared | One model, shared |

The objects recreated are exactly those whose models are invalid. This replaces the language server's hand-written `modelLookup` and `ShallowClone()`.

### Language server

The structure of `BicepCompilationManager` stays: one `CompilationContext` per open document, and a loop that rebuilds the contexts a change affects. What changes is underneath it.

- `ActiveSourceFileSet` keeps the latest file per URI, as today. Invalidating a URI marks its file stale, keeping its syntax tree, or removes it if its text changed on disk.
- An edit rebuilds the edited document's own context first, with the new tree as its entry point. Then every other context whose grouping contains a changed or invalidated URI is rebuilt, which is today's check. A rebuild is `BuildAsync`, a walk that reuses every file that's still valid.
- `modelLookup`, the reuse check in `UpdateCompilationInternal` and `ShallowClone()` go away. A configuration refresh invalidates the files whose `ConfigurationInputs` match instead of cloning entry points.
- Closing a document keeps today's `CloseCompilationInternal` logic.

#### A file change, end to end

The user edits `vnet.bicep` (open in the editor), which `storage.bicep` references, which `main.bicep` (also open) references. `other.bicep` is open too and doesn't depend on `vnet.bicep`.

```mermaid
sequenceDiagram
    autonumber
    participant Ed as Editor
    participant LS as Language server
    participant W as ActiveSourceFileSet
    participant B as SourceFileGroupingBuilder
    participant R as Restorer
    participant C as Compilation (per affected entry point)

    Ed->>LS: didChange(vnet.bicep, text)
    LS->>LS: parse text into a new syntax tree
    LS->>B: BuildAsync(new vnet tree, W)
    Note over B: vnet' is new (new syntax tree, declarations resolved)
    B-->>LS: grouping for vnet.bicep
    LS->>W: upsert the grouping's files (vnet' is now current)
    LS-->>Ed: publishDiagnostics(vnet.bicep)
    loop other contexts whose grouping contains vnet.bicep (main.bicep)
        LS->>B: BuildAsync(entry, W)
        B->>W: latest files
        Note over B: vnet' is reused<br/>storage' and main' are new because a target changed (syntax trees reused, not reparsed)<br/>every other file is reused with its cached model
        B-->>LS: grouping
        LS->>C: new Compilation(grouping)
        C->>C: GetDiagnostics(entry)
        Note over C: main'.GetSemanticModel() -> storage'.GetSemanticModel() -> vnet'.GetSemanticModel()<br/>vnet' already has its model from the first build
        LS->>W: upsert the grouping's files
        LS-->>Ed: publishDiagnostics(entry)
    end
    Note over LS: other.bicep is not affected: no rebuild, no new diagnostics

    opt NotRestored dependencies
        LS->>R: restore (background)
        R-->>LS: done
        LS->>W: mark files with matching NotRestored dependencies stale
        Note over LS: same loop for the contexts containing them
    end
```

1. Only the changed file is reparsed. Its dependents are recreated because they point to it, but they keep their syntax trees.
2. A file rebuilt for one entry point is current for the next, so shared modules are resolved and bound once per change.
3. Each compilation is internally consistent. Compilations are updated one at a time, as today, so between two of them a request can see different versions of a shared file from different entry points (see "Alternatives considered").

---

## 4. Decisions

- **Immutable source files, shared across compilations (R1).** A file's dependencies and model depend on its text, configuration and restore state, not on which entry point reached it, so one file object serves every compilation that reaches it. The two entry-point-only linter rules move to `Compilation`, making per-file models independent of the entry point. "Why immutable source files" (section 3) walks through examples.
- **`SourceFileGrouping` and `Compilation` stay, scoped to one entry point.** A compilation can't reach anything outside its closure. The workspace-wide state (the latest file per URI, stale or current) belongs to the language server's `ActiveSourceFileSet`, as the file pool does today.
- **No back-reference from files.** Bicep semantics depend only on a file's text, configuration and explicit references, so a file points to its dependency files instead of to a grouping. Immutable files are then shareable by construction.
- **Files are built bottom-up, and reused only if every target is reused.** This one rule makes dependents follow a change and keeps everything else, without a reverse index. Invalidation marks files stale or removes them; it never evicts models.
- **Semantic models are cached per file** (`Lazy`). Building a model can request its dependencies' models, which is safe because the dependency graph has no cycles and a model excludes its own file from lookups (`ISemanticModelLookup.Excluding`). Per-file caches make "no cycles" load-bearing.
- **The parse is `BicepSyntaxTree`, separate from the file.** It holds only parser output, so a file can be recreated without reparsing, and `SourceFileFactory` produces trees, not files, so a `BicepSourceFile` always has resolved dependencies. "Syntax tree" fits because the type is Bicep-only and holds only parser output.
- **JSON is parsed inside its semantic model.** `ArmTemplateFile` and `TemplateSpecFile` are leaves with no syntax tree. Direct uses of their parsed content outside models are few (the definition handler, `SourceArchive`, completion, `IArtifactReferenceSyntaxExtensions`) and move to the model.
- **Names: keep `ISourceFile`, `BicepSourceFile`, `BicepFile`, `BicepParamFile`, `ArmTemplateFile`, `TemplateSpecFile`, `SourceFileGrouping`, `SourceFileGroupingBuilder` and `Compilation`; add `BicepSyntaxTree`, `ConfigurationFile`, `ArtifactDependency`, `DependencyOrigin`.** The meaning of `ISourceFile` changes from "a parse" to "one version of a file with its dependencies and model", like Roslyn's `Document`, so its doc comment says so. Alternatives considered: `SourceNode` (in this codebase `node` almost always means a syntax node, on about 500 lines of product code, and there's no graph type for it to be a node of); `Document` (collides with LSP's `TextDocument` and `DocumentUri` throughout the language server); `CompilationUnit` (suggests part of one `Compilation`, but the file is shared across compilations).
- **No `SourceText` type.** Bicep has no incremental parsing; the syntax tree holds the text.
- **Keep the name `ArtifactDependency`.** Not every target is source (extensions, compiled registry modules, Template Specs), and `SourceDependency` would read as "a dependency on source".
- **Loading isn't duplicated.** Each declaration opens its target once; parsing is deduplicated by URI and restore by reference. If opening ever matters (a local extension `.tgz` is hashed per declaration), add a per-build `ArtifactReference -> Artifact` cache. Dependencies are edges; artifacts and files are what they point to.
- **`Compilation.HasErrors()` means "any error in the closure", and checking the entry point is enough.** Errors cascade up every edge: a referenced file with errors puts BCP104 (`ReferencedModuleHasErrors`) or BCP188 (`ReferencedArmTemplateHasErrors`) on the `module`, `test`, `import` and `using` declaration that references it, and an `extends`ed parameters file's errors are re-reported in the extending file (verified with the CLI). So the entry point's model has an error whenever any file in its closure does. `CompilerVersionCheckTests` pins the BCP104 cascade. `CliJsonRpcServer` and `DiagnosticLogger`, which flatten every file's diagnostics to answer the same question, can call `HasErrors()` instead.
- **Referenced auxiliary files belong to the semantic model.** A `load*()` path argument must have a string literal *type*, not literal syntax, so a variable, an interpolation of literals or a variable imported from another file all work (verified with the CLI). Finding the file therefore needs type checking, sometimes of another file's model, and can't happen while files are built. That's why `BicepSourceFile.referencedAuxiliaryFileUris` is a mutable bag filled during analysis, and why the MCP server's `get_file_references` calls `GetAllDiagnosticsByBicepFile()` only to force that analysis before reading the bag. The model exposes `GetReferencedAuxiliaryFiles()`, which runs the type checking it needs, so the result is complete whenever it's read. A file whose model was never built has read nothing, so there's nothing to invalidate for it. Consumers walk the closure:

  ```csharp
  // MCP get_file_references, and the language server's auxiliary-file watching.
  foreach (var file in compilation.SourceFileGrouping.SourceFiles.OfType<BicepSourceFile>())
  {
      fileUris.Add(file.Uri);
      fileUris.UnionWith(file.GetSemanticModel().GetReferencedAuxiliaryFiles());
      if (file.Configuration.ConfigFileUri is { } configUri) { fileUris.Add(configUri); }
  }
  ```

### Alternatives considered

**One workspace-wide, multi-root graph.** An earlier draft replaced `SourceFileGrouping` with a single immutable `SourceGraph` snapshot for the whole workspace: every open document a root, a URI index and reverse edges in the graph, `With*` update operations, and an atomic swap of the snapshot on every change, like Roslyn's `Solution`. It was dropped:

- The correctness fixes come from immutable files, not from the shared graph. With immutable files, per-entry-point groupings get the same sharing.
- The performance difference is small. Parsing is already shared, and with immutable files, models and dependency resolution are too. What's left is walking each affected entry point's closure, which reuses files and doesn't parse or resolve. Most users have a few files open.
- It adds Core API surface (roots, update operations, affected-root queries) that only the language server needs, and a `Compilation` that holds the graph can reach files outside its closure.
- Its one remaining advantage is an atomic view across entry points: no request could see one entry point at a newer version of a shared file than another. Each compilation is consistent either way, almost every LSP request reads one compilation, and no current feature reads several. If one ever does, the language server can make its file map immutable and swap it, without changing Core.

**A separate node type wrapping today's `ISourceFile`.** Keeps the parse types untouched, but leaves two "file" concepts (`node.File` and the node), and `BicepSourceFile` would still hold services and configuration lookups that belong to the node. Once those move out, what's left of today's `BicepSourceFile` is a syntax tree.

**Keeping unreachable files as a cache.** When a document closes, files no other document reaches could be kept to make reopening it faster. Not worth it: it saves rebinding only that entry point's private modules, and every workspace-wide query would have to skip the cached files. Revisit only if profiling shows reopening is slow.

## 5. Invalidation (R3)

Invalidation marks a file in `ActiveSourceFileSet` stale, so the next build recreates it from the same syntax tree, or removes it when its text changed on disk, so the next build rereads it. The contexts whose groupings contain the URI are rebuilt, and rule 1 of the builder recreates everything that reaches it.

| Trigger | Files affected | How |
|---|---|---|
| `didChange` / `didOpen` | The document's file | Not invalidated: the document's own context is rebuilt with the new tree as its entry point (section 3, "Building and reusing files") |
| `didClose` of a document still reached by another | The document's file | Removed, so it's reread from disk |
| A watched file changes or is deleted (not open) | Its file; for a folder, every file under it | Removed, so it's reread |
| A watched file is created | Files with a `Failed` dependency on that URI | Marked stale |
| A configuration file, or a missing lookup path, changes | Files whose `ConfigurationInputs` match | Marked stale |
| A restore finishes | Files with matching `NotRestored` dependencies | Marked stale |
| A file read by `load*()` changes | Files whose model's `GetReferencedAuxiliaryFiles()` contains it | Marked stale |

Pushing changes only works if every file a source file depends on is recorded: its own file, its configuration chain, its missing lookup paths, and the files its model read through `load*()`. Anything read outside these has to be invalidated by hand, as the language server does today.

## 6. Migration (R4)

Each step leaves a working build.

1. **Per-file dependency view.** Add `BicepSourceFile.Dependencies`, built from today's `ArtifactLookup` (grouped by `ReferencingFile`) plus `ImplicitExtensions`, and move consumers to it. The builder doesn't change.
2. **The builder resolves files bottom-up.** `SourceFileGrouping` is derived from the entry point's file. `ReferencingFile` and `Syntax` leave `ArtifactDependency`; `DependencyOrigin` arrives. Files capture their configuration when they're built; the builder takes the explicit configuration file as an input and passes each file's configuration to the services it calls, and `ExplicitConfigurationContext` is deleted.
3. **Unreadable targets become `Failed`.** `SourceFileLookup` maps URIs to files.
4. **Built-in implicit extensions leave the dependencies.** `ImplicitExtension` is deleted.
5. **Files own their models.** `file.GetSemanticModel()`; `SemanticModel` reaches dependencies through its file instead of `SourceFileGrouping` and `ModelLookup`; `referencedAuxiliaryFileUris` moves from `BicepSourceFile` to `SemanticModel.GetReferencedAuxiliaryFiles()`; `Compilation` takes the entry-point-only rules and drops its `modelLookup` parameter.
6. **Split out the syntax tree, and the language server reuses files.** The parse fields move from `BicepSourceFile` to `BicepSyntaxTree` (forwarding properties such as `ProgramSyntax` and `LineStarts` can stay until callers move), and `SourceFileFactory` produces trees. `ActiveSourceFileSet` stores the latest file per URI, with a stale flag, and builds pass it as `current`. `modelLookup`, the reuse check in `UpdateCompilationInternal` and `ShallowClone()` retire. `ConfigurationFile` and `ConfigurationInputs` arrive in this step, replacing `InvalidateFile` and the configuration refresh (until then, files capture `Configuration` from the configuration manager, and a configuration change invalidates every file).
7. **JSON parsing moves into the JSON semantic models.** `ArmTemplateFile` and `TemplateSpecFile` keep their text; their parsed content moves to `ArmTemplateSemanticModel` and `TemplateSpecSemanticModel`.

The types involved are used on about 250 to 300 lines of product code (`ISourceFile` 83, `BicepSourceFile` 94, `BicepFile` 40, `ArmTemplateFile` 30, `TemplateSpecFile` 11, counted as whole words), and none of them is renamed.

## 7. Open questions

- Which error does an unconfigured implicit `microsoftGraph` report: BCP397, or the retired message with its code fix, as the explicit declaration does?
- Does namespace order (declared, implicit, built-in) affect diagnostics or the emitted `imports`? The file's ordered `Dependencies` should preserve it.
- REP 0022 PR 6 sends data-file loads through the resolver. Data files are found by the model, not the builder (section 4), so they aren't file dependencies. Should the builder's `load*()` cache move to `ActiveSourceFileSet` so the language server keeps one cache of file contents?
- How services reach files and models without a back-reference: passed when the builder creates the file, or held by a small shared context object.
- How diagnostics for restore failures are reported per file (today `BicepCompiler` uses `ReferencingFile` and `Syntax`; after step 2, the file plus `DependencyOrigin`).

## 8. Already done (REP 0022 Phase 0.9c, #20575)

- The compiler gets an `Artifact` (`ModuleArtifact`, `ExtensionArtifact`) instead of a file; `ArtifactCacheEntry.EntryPoint` and `TryLoadSourceArchive` removed.
- `ArtifactResolutionInfo` replaced by `ArtifactDependency` (`Loaded` / `NotRestored` / `Failed`), removing `RequiresRestore` and the duplicate `Reference`. The states carry over to this design unchanged.
- `ImplicitExtension.Config` removed: an implicit extension without an `extensions` entry is a `Failed` dependency carrying BCP397. `ExtensionRegistryTests` pins it.
