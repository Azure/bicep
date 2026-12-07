# Source graph redesign

Status: draft, not scheduled. Follows REP 0022 Phase 0.9c (#20575) and is not part of the artifact aliases and redirects effort.

This note records a design discussion so it isn't lost. It describes what's wrong with how the compiler models "what does this file depend on?", the target design (immutable per-file nodes, borrowed from Roslyn, under the existing `SourceFileGrouping` and `Compilation`), the decisions made so far, and a migration path.

Revised after review: an earlier draft proposed one workspace-wide, multi-root graph replacing `SourceFileGrouping`. Section 4 ("Alternatives considered") explains why it was dropped.

---

## 1. Problem

The source graph has no node for "this file, within this build". Facts about one file are spread across global maps, and every consumer reassembles them.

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
| Project-reference graph | `SourceFileGrouping`, one per entry point, built from nodes in this design |
| `Project` + its `Compilation` | One Bicep file and its `SemanticModel` |
| `ProjectReference` | A local `module` / `import` / `using` / `extends` of a `.bicep` file |
| Metadata reference (compiled DLL) | A local ARM template `.json` module |
| `PackageReference` + NuGet restore | A registry module (`br:`, `ts:`) + restore into `~/.bicep` |
| Unresolved package reference | `ArtifactDependency.NotRestored` |
| Source Link | `source.tgz` (`Bicep.Core.SourceLink`) |
| `Document` | Missing today: `SourceNode` in this design |

One difference shapes the design: Roslyn knows a solution's structure from project files without parsing anything, so it parses on demand. Bicep discovers its graph from syntax (the `module`, `import`, `using` and `extends` declarations), so every file in the closure is parsed while its nodes are built.

Roslyn's `DocumentState` (shared across snapshots) maps to `SourceNode`. Roslyn also keeps a whole-solution snapshot that's swapped atomically; this design doesn't, because Bicep's entry points don't need a consistent view of each other (section 4, "Alternatives considered").

---

## 3. Target design

### Overview

The core of the design is one new type: an immutable node per version of a file, which points to the nodes it depends on and caches its own semantic model. The existing types stay, built on top of it.

- **`SourceNode`** is one version of one file: the existing `ISourceFile` (the parse), the configuration captured when the node was built, its resolved dependencies pointing to their target nodes, and its semantic model, computed on first use and cached. Nodes never point to a grouping, a compilation or a workspace, so every compilation that reaches a node shares it.
- **`SourceFileGrouping`** stays, as a per-entry-point view: the entry point's node and its closure, found by walking dependencies. It's cheap to build because the nodes already hold their resolved dependencies.
- **`Compilation`** stays, scoped to one entry point's closure. Its models come from nodes, and it takes over the two entry-point-only linter rules.
- **`SourceNodeBuilder`** replaces `SourceFileGroupingBuilder`. It builds the nodes reachable from an entry point, bottom-up, reusing nodes that are still valid.
- **`ActiveSourceFileSet`** (language server) maps each URI to its latest `ISourceFile`, as it does today, and also to its current node.

```mermaid
flowchart TB
    subgraph NODES["Immutable nodes (shared)"]
        N1["BicepSourceNode main.bicep"]
        N2["BicepSourceNode storage.bicep"]
        N3["ArmTemplateNode br:...vnet:1.0 (main.json)"]
        N1 -->|"Loaded(..., Target)"| N2
        N1 -->|"Loaded(..., Target)"| N3
    end
    G["SourceFileGrouping (entry point = main.bicep)"] --> N1
    C["Compilation"] --> G
    W["ActiveSourceFileSet (language server): URI -> latest file, current node"] -.-> N1 & N2 & N3
    N1 -. "File" .-> F1["BicepSourceFile (parse)"]
    N1 -. "GetSemanticModel(), cached" .-> SM["SemanticModel"]
    SM --> N1
```

### Why immutable nodes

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

**Proposed.** `app2`'s build finds the current nodes for `storage` and `naming` and reuses them, because their targets are still current. Only `app2/main` and `keyvault` get new nodes. `app2`'s compilation gets the cached models of `storage` and `naming`.

#### Example 2: editing a shared module

The user types in `naming.bicep`.

**Today.**

1. The new `naming` file replaces the old one in `ActiveSourceFileSet`.
2. The manager recompiles `naming`'s own context, then every context whose `SourceFiles` contains the old file: `app1` and `app2`. Each runs `SourceFileGroupingBuilder.Build` over its closure, so `storage`'s declarations are resolved once per entry point. Files come from the pool, so nothing else is reparsed.
3. `modelLookup` is shared across these recompilations, so whichever context compiles `storage` first supplies the model the others reuse. That depends on the enumeration order of the active contexts; across runs of the same test, the shared model came from `app1` in some and from `app2` in others. The model keeps the `SourceFileGrouping` of the compilation that created it, so `app1` can hold a `storage` model whose `SourceFileGrouping.EntryPoint` is `app2/main.bicep`. This is why the entry-point-only rules (section 1) can't safely run in per-file models.

**Proposed.** The same loop over affected contexts, with nodes underneath:

1. The new `naming` file replaces the old one, and its node is invalidated.
2. `app1`'s build creates a new `naming'` node. `storage`'s target is no longer current, so `storage'` is created from the same `ISourceFile` (not reparsed), then `app1/main'`. `vnet` is reused.
3. `app2`'s build finds `storage'` already current and reuses it. Only `keyvault'` and `app2/main'` are new.
4. `storage'.GetSemanticModel()` runs once, whichever entry point gets there first, and the model refers to no entry point.

| Edit `naming.bicep` | Today | Proposed |
|---|---|---|
| Groupings rebuilt | 3 (one per affected entry point) | 3, each a walk over nodes |
| `storage` dependency resolution | Once per affected entry point | Once |
| `storage` semantic model | One, carrying the grouping of whichever entry point compiled first | One, independent of entry points |

#### Example 3: changing `bicepconfig.json`

The user creates `infra/bicepconfig.json`.

**Today.** `BicepConfigLifecycleManager` purges the configuration cache and calls `RefreshAllActiveCompilations`, which upserts a `ShallowClone()` of each entry point to force a recompile. Only the entry file counts as changed, so the reuse check copies every other model from the previous compilation. A `SemanticModel` captures its configuration when it's built, so the copied models keep the old one. In the scratch test, after the refresh, `app1/main`'s model used the new `bicepconfig.json`, while the `storage` model in the same compilation still used the built-in configuration, even though `storage.bicep` itself now resolved to the new file.

**Proposed.** Nodes capture their configuration, so a configuration change invalidates the nodes whose configuration inputs match: every node under `infra/`. The next build recreates them from their existing `ISourceFile`s with the new configuration, and their dependents follow because their targets changed. No compilation can mix configurations, and there's no `ShallowClone()`.

#### Example 4: closing an entry point

The user closes `app2/main.bicep`.

**Today and proposed.** `CloseCompilationInternal` removes `app2`'s context, then drops from `ActiveSourceFileSet` the files and nodes that no remaining grouping contains: `app2/main` and `keyvault`. `storage` stays because `app1`'s grouping contains it, and keeps its cached model.

#### What makes sharing safe

A node's model can serve every entry point only if it doesn't depend on which entry point reached it. A node's inputs are its text, its configuration, the restore state and its dependencies' nodes; none of them is the entry point. The two exceptions today, `NoConflictingVersionConstraintsRule` and `NoIncompatibleEntrypointVersionRule`, move to `Compilation` (decision R1). Without that move, a shared model would carry the entry-point diagnostics of whichever entry point built it, which is example 2's problem made permanent.

Every input change produces a new node, so a cached model is never stale and nothing evicts models. What remains is deciding which nodes to invalidate when an input changes outside the editor (section 5), which every design needs.

### Nodes

```csharp
public abstract class SourceNode
{
    public ISourceFile File { get; }                     // existing parse object; reused by later versions of the node with the same text
    public IOUri Uri => this.File.FileHandle.Uri;

    // Captured when the node is built (replacing BicepSourceFile.LoadConfiguration/LoadFeatures, which
    // query the configuration manager on every call). The builder needs them to resolve dependencies,
    // so they can't belong to the semantic model. See "Configuration" below.
    public IBicepConfiguration Configuration { get; }
    public IFeatureProvider Features { get; }

    // What the configuration was built from: the configuration files in its chain (leaf first), and the
    // bicepconfig.json paths searched without finding one. Changed URIs map to the nodes to invalidate through these.
    public ConfigurationInputs ConfigurationInputs { get; }

    public abstract ISemanticModel GetSemanticModel();   // computed on first call, cached on the node
}

// .bicep and .bicepparam
public sealed class BicepSourceNode : SourceNode
{
    public new BicepSourceFile File { get; }

    // Declared dependencies in declaration order, then implicit extensions in configuration order.
    public ImmutableArray<ArtifactDependency> Dependencies { get; }

    public ArtifactDependency? TryGetDependency(IArtifactReferenceSyntax declaration);
    public ArtifactDependency? TryGetImplicitExtension(string name);

    public override SemanticModel GetSemanticModel();
}

public sealed class ArmTemplateNode : SourceNode
{
    public new ArmTemplateFile File { get; }
    public override ArmTemplateSemanticModel GetSemanticModel();
}

public sealed class TemplateSpecNode : SourceNode
{
    public new TemplateSpecFile File { get; }
    public override TemplateSpecSemanticModel GetSemanticModel();
}
```

- **Properties** are the node's inputs (`File`, `Configuration`) and what the builder resolved from them (`Dependencies`). **Methods** are derived and cached (`GetSemanticModel()`).
- `GetSemanticModel()` is a method because the first call can bind the file, load extension types and build its dependencies' models.
- Covariant overrides narrow `GetSemanticModel()` per node type, so a `BicepSourceNode` caller gets a `SemanticModel` without casting.
- A node recreated because a dependency or its configuration changed keeps its `File`, so nothing is reparsed.
- The node replaces `SourceFileGrouping` and `ModelLookup` as the way a `SemanticModel` reaches its dependencies, and `SemanticModel.Node` points back to it. The binder only needs `IArtifactFileLookup` and `ISemanticModelLookup`, which the node can serve for its own dependencies, so `Binder`, `SymbolContext` and `DeclarationVisitor` don't change. About a dozen call sites read `model.SourceFileGrouping`; they move to node data or, for the entry-point-only rules, to `Compilation`.

### Building and reusing nodes

```csharp
public sealed class SourceNodeBuilder
{
    // Builds the nodes reachable from entryUri, bottom-up, and returns the entry point's node.
    // explicitConfigUri is the --config file or the JSON-RPC configPath, or null to discover bicepconfig.json.
    public Task<BicepSourceNode> BuildAsync(IOUri entryUri, ISourceNodeLookup current, IOUri? explicitConfigUri);
}

// Extends today's IActiveSourceFileLookup. Empty for the CLI; ActiveSourceFileSet in the language server.
public interface ISourceNodeLookup : IActiveSourceFileLookup
{
    SourceNode? TryGetNode(IOUri uri);   // the current node for the file, unless it was invalidated
}
```

For each file it reaches, the builder applies one rule, memoized for the build:

1. If `current` has a node for the URI and every `Loaded` target is the node this build returns for that target, reuse the node.
2. Otherwise, create a new node. Its `File` is the existing `ISourceFile` from `current` if there is one (the editor buffer for open documents, or the last parse), or the file is read and parsed. The configuration is captured, the declarations are resolved, and `Loaded` dependencies point to the target nodes built in this walk.

Rule 1 is what makes dependents follow a change: once a target is new, everything that reaches it is new too, and everything else is the same object with its cached model. Invalidation (section 5) only ever removes a node from `current`; it never touches a model. A cyclic edge can't be built bottom-up, so it becomes a `Failed` dependency (BCP094/BCP095), detected while walking.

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
    // Target is the node of a loaded module; null for extensions.
    public sealed record Loaded(DependencyOrigin Origin, Artifact Artifact, SourceNode? Target) : ArtifactDependency(Origin);
    public sealed record NotRestored(DependencyOrigin Origin, RemoteArtifactReference Reference) : ArtifactDependency(Origin);
    // Reference is null when the text didn't resolve.
    public sealed record Failed(DependencyOrigin Origin, ArtifactReference? Reference, DiagnosticBuilderDelegate Error) : ArtifactDependency(Origin);
}
```

- `ReferencingFile` is gone: the owning node is the file.
- The origin replaces `Syntax?` (where `null` meant implicit) with two explicit cases. It isn't a duplicated key: the lookup indexes are private to the node and built from it.
- The two lookups stay separate. Every caller knows which kind it has, and the keys differ in kind: a place in source (compared by reference) and a configured name (compared case-insensitively with `LanguageConstants.IdentifierComparer`). Unifying them behind `TryGetDependency(DependencyOrigin)` would need a custom comparer and help no caller.
- Built-in implicit extensions aren't dependencies; `NamespaceProvider` reads their names from configuration. `ImplicitExtension` and the fabricated `sys` entry go away.
- A target that can't be read (missing local file) is a `Failed` dependency, not a node. The builder reads the target before choosing the state.

### Configuration

Each node captures `Configuration` and `Features` when it's built, so one compilation sees one configuration even if it changes partway through (today a purge in the middle of a compile can give one compilation two). Two inputs decide which configuration that is:

- **The explicit configuration file, if any.** The CLI `--config` option and the JSON-RPC `configPath` field replace `bicepconfig.json` discovery for every file in the build. It becomes a build input (`BuildAsync(entryUri, current, explicitConfigUri)`), and every node in that build captures it. This replaces `ExplicitConfigurationContext`, which carries the path as ambient `AsyncLocal` state, so work done after the scope ends silently falls back to discovery (configuration plan PR 11, handed off here). The language server never sets it.
- **Otherwise, discovery** through `IBicepConfigurationManager`, as today.

The services the builder calls to resolve a dependency (`ArtifactReferenceResolver`, `RemoteArtifactContextFactory`, `ModuleAliasMockRule`, `FeatureProviderFactory`) take the referencing node's configuration instead of looking it up by URI, so the explicit configuration reaches them without ambient state.

**Configuration files are nodes too.** Each configuration file is a `ConfigurationNode` (URI, text, parsed file), shared by every source node whose chain includes it, so a shared base is parsed once and reused until it changes. Each source node records its `ConfigurationInputs`: the configuration file nodes in its chain, and the paths where discovery looked for a `bicepconfig.json` and found none, like TypeScript's "failed lookup locations". The effective configuration is computed from the chain's nodes, so it changes exactly when one of them does.

```csharp
public sealed record ConfigurationInputs(
    ImmutableArray<ConfigurationNode> Chain,         // leaf first, then each file it extends; empty for the built-in configuration
    ImmutableArray<IOUri> MissingLookupPaths);       // bicepconfig.json paths checked between the node's folder and the leaf
```

How a host learns that configuration changed:

| Host | Model | How it works |
|---|---|---|
| Language server | Push | A batch of watched-file events invalidates the source nodes whose configuration file nodes or missing lookup paths match a changed URI (or a folder containing one). The compilations containing them are rebuilt, which recreates those nodes and their dependents. Nothing is checked against the file system and nothing else is rebuilt. This is how Roslyn (analyzer config documents in the `Solution`) and gopls (snapshots invalidated by watched files) handle it. |
| `bicep jsonrpc`, MCP server | Fresh nodes per request | No watcher and no workspace root, so nothing pushes changes. Each request builds with an empty `current` lookup and caches that live for that build only, so every request sees the current files. Reusing nodes across requests would need a pull check of each node's recorded files; that's only worth adding if profiling shows per-request builds are too slow. |
| One-shot CLI | Neither | One build. |

**Caches have explicit lifetimes.** The builder owns the configuration and `load*()` caches for one build, instead of the DI singletons they are today; the language server's `ActiveSourceFileSet` carries them across updates. It's also the place to converge the two into one cache of file contents (suggested in Azure/bicep#20587's review).

**Until then (configuration plan PR 13).** `bicep jsonrpc` and the MCP server clear the configuration manager at the start of each request and don't cache files read by `load*()` functions. The language server invalidates configuration on watched-file events (`InvalidateFile`) and trims `AuxiliaryFileCache` by hand. Migration step 6 replaces the configuration part.

### Grouping and compilation

```csharp
public sealed class SourceFileGrouping
{
    public static SourceFileGrouping Create(BicepSourceNode entryPoint);   // walks the closure

    public BicepSourceNode EntryNode { get; }
    public ImmutableArray<SourceNode> Nodes { get; }                       // entry point first, then dependency order
    public SourceNode? TryGetNode(IOUri uri);                              // within this closure
    public IEnumerable<SourceNode> GetDependents(SourceNode node);         // within this closure

    // Existing members (EntryPoint, SourceFiles, ArtifactLookup, ImplicitExtensions, GetSourceFilesDependingOn, ...)
    // stay during migration, derived from the nodes, and are removed as consumers move to nodes.
}

public sealed record FileDiagnostics(BicepSourceNode Node, ImmutableArray<IDiagnostic> Diagnostics);

public class Compilation
{
    public SourceFileGrouping SourceFileGrouping { get; }   // one entry point's closure; nothing outside it

    public ISemanticModel GetSemanticModel(ISourceFile file);   // the file's node's model
    public SemanticModel GetEntrypointSemanticModel();

    // True if any file in the closure has an error. Checking the entry point is enough (see section 4).
    public bool HasErrors();
    // Every Bicep file in the closure, entry point first, then in dependency order: emit gating, CLI and
    // JSON-RPC builds, language server build commands. Replaces GetAllDiagnosticsByBicepFile(), whose
    // dictionary no caller used for lookups and which enumerated in hash order. JSON files have no entries:
    // their problems are reported on the Bicep declaration that references them.
    public ImmutableArray<FileDiagnostics> GetDiagnostics();

    // One file, as seen from this compilation: its model diagnostics, plus the entry-point-only
    // rules when the node is the entry point. Replaces GetSourceFileDiagnostics(...).
    public ImmutableArray<IDiagnostic> GetDiagnostics(SourceNode node);
}
```

| Today's `Compilation` member | After |
|---|---|
| `SourceFileGrouping` | Stays, built from the entry node |
| Model cache (`Lazy<ISemanticModel>` by URI, seeded from `modelLookup`) | On each node; the `modelLookup` constructor parameter goes away |
| Services (namespace provider, environment, linter, factory) | With the builder; nodes receive what their models need |
| `GetEntrypointSemanticModel()`, `GetSemanticModel(file)`, emit, `HasErrors()` | Stay |
| `GetAllDiagnosticsByBicepFile()`, `GetSourceFileDiagnostics(...)` | `GetDiagnostics()` (closure, ordered list of `FileDiagnostics`) and `GetDiagnostics(node)` |
| Entry-point-only linter rules | Move here from per-file models; their diagnostics are part of `GetDiagnostics(EntryNode)` |

### Usage

```csharp
// CLI: one build, one compilation.
var entry = await nodeBuilder.BuildAsync(entryUri, SourceNodeLookup.Empty, explicitConfigUri);   // resolve, restore, re-resolve
var compilation = compilationFactory.Create(SourceFileGrouping.Create(entry));
var template = compilation.Emitter.Template();

// Language server: the same loop over affected contexts as today, without modelLookup.
async Task OnDidChange(IOUri uri, ISourceFile newFile)
{
    this.workspace.UpsertSourceFile(newFile);   // replaces the file and invalidates its node

    foreach (var (entryUri, context) in this.activeContexts.Where(x => x.Value.Compilation.SourceFileGrouping.TryGetNode(uri) is not null || x.Key == uri))
    {
        var entry = await nodeBuilder.BuildAsync(entryUri, this.workspace, explicitConfigUri: null);
        var compilation = compilationFactory.Create(SourceFileGrouping.Create(entry));
        this.workspace.UpsertNodes(compilation.SourceFileGrouping.Nodes);
        Publish(entryUri, compilation.GetDiagnostics(compilation.SourceFileGrouping.EntryNode));
    }
}

// Linter: this file's module declarations in declaration order; no global scan, no file filter.
foreach (var dependency in model.Node.Dependencies)
{
    if (dependency.Origin is DependencyOrigin.Declaration { Syntax: ModuleDeclarationSyntax } &&
        dependency.Reference is IOciArtifactReference oci) { /* ... */ }
}

// Hover / go to definition on a declaration.
var reference = node.TryGetDependency(moduleSyntax)?.Reference;

// Restore: one collection covers declared and implicit dependencies.
var toRestore = compilation.SourceFileGrouping.Nodes.OfType<BicepSourceNode>()
    .SelectMany(node => node.Dependencies)
    .OfType<ArtifactDependency.NotRestored>()
    .Select(x => x.Reference);
```

### Reuse across updates (path copying)

A node points to the nodes it depends on, never to a grouping. When a file changes, the next build replaces that node and every node that reaches it, and reuses every other node with its cached semantic model. Recreated dependents keep their `ISourceFile`; nothing is reparsed.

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

| Change | Reparsed | New nodes | Semantic models rebuilt |
|---|---|---|---|
| Edit a leaf module | That file | It and its dependents | It and its dependents |
| Restore finishes | Nothing | Nodes with matching `NotRestored` dependencies, and their dependents | Same |
| `bicepconfig.json` (or a file it `extends`) edited | Nothing | Nodes using that configuration, and their dependents | Same |
| `bicepconfig.json` created or deleted | Nothing | Nodes in folders at or below it, and their dependents | Same |
| Same module in two open entry points | Once | One node, shared | One model, shared |

The objects recreated are exactly those whose models are invalid. This replaces the language server's hand-written `modelLookup` and `ShallowClone()`.

### Language server

The structure of `BicepCompilationManager` stays: one `CompilationContext` per open document, and a loop that rebuilds the contexts a change affects. What changes is underneath it.

- `ActiveSourceFileSet` keeps the latest `ISourceFile` per URI, as today, and adds the current node. Invalidating a URI drops its node but keeps its file unless the file itself changed.
- An affected context is one whose grouping contains a changed or invalidated URI, which is today's check. Its rebuild is `BuildAsync` plus `SourceFileGrouping.Create`, a walk that reuses every valid node.
- `modelLookup`, the reuse check in `UpdateCompilationInternal` and `ShallowClone()` go away. A configuration refresh invalidates the nodes whose `ConfigurationInputs` match instead of cloning entry points.
- Closing a document keeps today's `CloseCompilationInternal` logic, applied to nodes as well as files.

#### A file change, end to end

The user edits `vnet.bicep` (open in the editor), which `storage.bicep` references, which `main.bicep` (also open) references. `other.bicep` is open too and doesn't depend on `vnet.bicep`.

```mermaid
sequenceDiagram
    autonumber
    participant Ed as Editor
    participant LS as Language server
    participant W as ActiveSourceFileSet
    participant B as SourceNodeBuilder
    participant R as Restorer
    participant C as Compilation (per affected entry point)

    Ed->>LS: didChange(vnet.bicep, text)
    LS->>W: upsert new vnet file (its node is invalidated)
    loop contexts whose grouping contains vnet.bicep (vnet.bicep itself, main.bicep)
        LS->>B: BuildAsync(entry, W)
        B->>W: current nodes
        Note over B: vnet' is new (new file, declarations resolved)<br/>storage' and main' are new because a target changed (files reused, not reparsed)<br/>every other node is reused with its cached model
        B-->>LS: entry node
        LS->>C: new Compilation(SourceFileGrouping.Create(entry))
        C->>C: GetDiagnostics(entry)
        Note over C: main'.GetSemanticModel() -> storage'.GetSemanticModel() -> vnet'.GetSemanticModel()<br/>each new node builds its model once, whichever entry point asks first
        LS->>W: upsert the grouping's nodes
        LS-->>Ed: publishDiagnostics(entry)
    end
    Note over LS: other.bicep is not affected: no rebuild, no new diagnostics

    opt NotRestored dependencies
        LS->>R: restore (background)
        R-->>LS: done
        LS->>W: invalidate nodes with matching NotRestored dependencies
        Note over LS: same loop for the contexts containing them
    end
```

1. Only the changed file is reparsed. Its dependents are recreated because they point to it, but they keep their files.
2. A node rebuilt for one entry point is current for the next, so shared modules are resolved and bound once per change.
3. Each compilation is internally consistent. Compilations are updated one at a time, as today, so between two of them a request can see different versions of a shared file from different entry points (see "Alternatives considered").

---

## 4. Decisions

- **Immutable per-file nodes, shared across compilations (R1).** A file's dependencies and model depend on its text, configuration and restore state, not on which entry point reached it, so one node serves every compilation that reaches it. The two entry-point-only linter rules move to `Compilation`, making per-file models independent of the entry point. "Why immutable nodes" (section 3) walks through examples.
- **`SourceFileGrouping` and `Compilation` stay, scoped to one entry point.** A compilation can't reach anything outside its closure. The workspace-wide state (latest file and current node per URI) belongs to the language server's `ActiveSourceFileSet`, as the file pool does today.
- **No back-reference from nodes.** Bicep semantics depend only on a file's text, configuration and explicit references, so a node points to its dependency nodes instead of to a grouping. Immutable nodes are then shareable by construction.
- **Nodes are built bottom-up, and reused only if every target is reused.** This one rule makes dependents follow a change and keeps everything else, without a reverse index. Invalidation removes nodes; it never evicts models.
- **Semantic models are cached per node** (`Lazy`). Building a model can request its dependencies' models, which is safe because the dependency graph has no cycles and a model excludes its own file from lookups (`ISemanticModelLookup.Excluding`). Per-node caches make "no cycles" load-bearing.
- **Polymorphic nodes.** Only Bicep and Bicep parameter files have dependencies; ARM templates and Template Specs are leaves with their own semantic models.
- **The node wraps `ISourceFile`.** The parse types (`BicepFile`, `BicepParamFile`, `ArmTemplateFile`, `TemplateSpecFile`) stay. Splitting them into a Bicep-only `BicepSyntaxTree` with JSON parsed inside its model is optional cleanup (migration step 7), not part of the design.
- **No `SourceText` type.** Bicep has no incremental parsing; the file holds the text and the parse.
- **Names:** `SourceNode` (`BicepSourceNode`, `ArmTemplateNode`, `TemplateSpecNode`), `SourceNodeBuilder`, `ArtifactDependency`, `DependencyOrigin`. Keep `SourceFileGrouping` and `Compilation`.
- **Keep the name `ArtifactDependency`.** Not every target is source (extensions, compiled registry modules, Template Specs), and next to `SourceNode`, `SourceDependency` would read as "a dependency of a source node".
- **Loading isn't duplicated.** Each declaration opens its target once; parsing is deduplicated by URI and restore by reference. If opening ever matters (a local extension `.tgz` is hashed per declaration), add a per-build `ArtifactReference -> Artifact` cache. Dependencies are edges; artifacts and nodes are what they point to.
- **`Compilation.HasErrors()` means "any error in the closure", and checking the entry point is enough.** Errors cascade up every edge: a referenced file with errors puts BCP104 (`ReferencedModuleHasErrors`) or BCP188 (`ReferencedArmTemplateHasErrors`) on the `module`, `test`, `import` and `using` declaration that references it, and an `extends`ed parameters file's errors are re-reported in the extending file (verified with the CLI). So the entry point's model has an error whenever any file in its closure does. `CompilerVersionCheckTests` pins the BCP104 cascade. `CliJsonRpcServer` and `DiagnosticLogger`, which flatten every file's diagnostics to answer the same question, can call `HasErrors()` instead.
- **Referenced auxiliary files belong to the semantic model.** A `load*()` path argument must have a string literal *type*, not literal syntax, so a variable, an interpolation of literals or a variable imported from another file all work (verified with the CLI). Finding the file therefore needs type checking, sometimes of another file's model, and can't happen while nodes are built. That's why `BicepSourceFile.referencedAuxiliaryFileUris` is a mutable bag filled during analysis, and why the MCP server's `get_file_references` calls `GetAllDiagnosticsByBicepFile()` only to force that analysis before reading the bag. The model exposes `GetReferencedAuxiliaryFiles()`, which runs the type checking it needs, so the result is complete whenever it's read. A node whose model was never built has read nothing, so there's nothing to invalidate for it. Consumers walk the closure:

  ```csharp
  // MCP get_file_references, and the language server's auxiliary-file watching.
  foreach (var node in compilation.SourceFileGrouping.Nodes.OfType<BicepSourceNode>())
  {
      fileUris.Add(node.Uri);
      fileUris.UnionWith(node.GetSemanticModel().GetReferencedAuxiliaryFiles());
      if (node.Configuration.ConfigFileUri is { } configUri) { fileUris.Add(configUri); }
  }
  ```

### Alternatives considered

**One workspace-wide, multi-root graph.** An earlier draft replaced `SourceFileGrouping` with a single immutable `SourceGraph` snapshot for the whole workspace: every open document a root, a URI index and reverse edges in the graph, `With*` update operations, and an atomic swap of the snapshot on every change, like Roslyn's `Solution`. It was dropped:

- The correctness fixes come from immutable nodes, not from the shared graph. With nodes, per-entry-point groupings get the same sharing.
- The performance difference is small. Parsing is already shared, and with nodes, models and dependency resolution are too. What's left is walking each affected entry point's closure, which reuses nodes and doesn't parse or resolve. Most users have a few files open.
- It adds Core API surface (roots, update operations, affected-root queries) that only the language server needs, and a `Compilation` that holds the graph can reach files outside its closure.
- Its one remaining advantage is an atomic view across entry points: no request could see one entry point at a newer version of a shared file than another. Each compilation is consistent either way, almost every LSP request reads one compilation, and no current feature reads several. If one ever does, the language server can make its node map immutable and swap it, without changing Core.

**Keeping unreachable nodes as a cache.** When a document closes, nodes no other document reaches could be kept to make reopening it faster. Not worth it: it saves rebinding only that entry point's private modules, and every workspace-wide query would have to skip the cached nodes. Revisit only if profiling shows reopening is slow.

## 5. Invalidation (R3)

Invalidation removes a node from `ActiveSourceFileSet` so the next build recreates it; the contexts whose groupings contain the URI are rebuilt. Rule 1 of the builder then recreates everything that reaches it.

| Trigger | Nodes invalidated | The file |
|---|---|---|
| `didChange` / `didOpen` | The document's node | Replaced with the editor buffer |
| `didClose` of a document still reached by another | The document's node | Replaced by rereading the file from disk |
| A watched file changes or is deleted (not open) | Its node; for a folder, every node under it | Dropped, reread on the next build |
| A watched file is created | Nodes with a `Failed` dependency on that URI | Kept |
| A configuration file, or a missing lookup path, changes | Nodes whose `ConfigurationInputs` match | Kept |
| A restore finishes | Nodes with matching `NotRestored` dependencies | Kept |
| A file read by `load*()` changes | Nodes whose model's `GetReferencedAuxiliaryFiles()` contains it | Kept |

Pushing changes only works if every file a node depends on is recorded: its own file, its configuration chain, its missing lookup paths, and the files its model read through `load*()`. Anything read outside these has to be invalidated by hand, as the language server does today.

## 6. Migration (R4)

Each step leaves a working build.

1. **Read-only node view.** Add `SourceNode` built from today's `ArtifactLookup` (grouped by `ReferencingFile`) plus `ImplicitExtensions`, and move consumers to it. The builder doesn't change.
2. **The builder produces nodes.** `SourceFileGroupingBuilder` becomes `SourceNodeBuilder`, and `SourceFileGrouping.Create(entryNode)` derives today's members from the nodes. `ReferencingFile` and `Syntax` leave `ArtifactDependency`; `DependencyOrigin` arrives. Nodes capture their configuration when they're built; the builder takes the explicit configuration file as an input and passes each node's configuration to the services it calls, and `ExplicitConfigurationContext` is deleted.
3. **Unreadable targets become `Failed`.** `SourceFileLookup` maps URIs to nodes.
4. **Built-in implicit extensions leave the dependencies.** `ImplicitExtension` is deleted.
5. **Nodes own their models.** `node.GetSemanticModel()`; `SemanticModel` reaches dependencies through its node instead of `SourceFileGrouping` and `ModelLookup`; `referencedAuxiliaryFileUris` moves from `BicepSourceFile` to `SemanticModel.GetReferencedAuxiliaryFiles()`; `Compilation` takes the entry-point-only rules and drops its `modelLookup` parameter.
6. **The language server reuses nodes.** `ActiveSourceFileSet` holds the current node per URI, and builds pass it as `current`. `modelLookup`, the reuse check in `UpdateCompilationInternal` and `ShallowClone()` retire. Configuration file nodes and `ConfigurationInputs` arrive in this step, replacing `InvalidateFile` and the configuration refresh (until then, nodes capture `Configuration` from the configuration manager, and a configuration change invalidates every node).
7. **Optional: split the parse layer.** `BicepSourceFile` becomes a `BicepSyntaxTree` holding only parser output, and JSON parsing moves into the JSON semantic models. Mechanical but wide (`BicepFile` alone is on about 660 lines), and nothing above depends on it.

## 7. Open questions

- Which error does an unconfigured implicit `microsoftGraph` report: BCP397, or the retired message with its code fix, as the explicit declaration does?
- Does namespace order (declared, implicit, built-in) affect diagnostics or the emitted `imports`? The node's ordered `Dependencies` should preserve it.
- REP 0022 PR 6 sends data-file loads through the resolver. Data files are found by the model, not the builder (section 4), so they aren't node dependencies. Should the builder's `load*()` cache move to `ActiveSourceFileSet` so the language server keeps one cache of file contents?
- How services reach nodes and models without a back-reference: passed when the builder creates the node, or held by a small shared context object.
- How diagnostics for restore failures are reported per node (today `BicepCompiler` uses `ReferencingFile` and `Syntax`; after step 2, the node plus `DependencyOrigin`).

## 8. Already done (REP 0022 Phase 0.9c, #20575)

- The compiler gets an `Artifact` (`ModuleArtifact`, `ExtensionArtifact`) instead of a file; `ArtifactCacheEntry.EntryPoint` and `TryLoadSourceArchive` removed.
- `ArtifactResolutionInfo` replaced by `ArtifactDependency` (`Loaded` / `NotRestored` / `Failed`), removing `RequiresRestore` and the duplicate `Reference`. The states carry over to this design unchanged.
- `ImplicitExtension.Config` removed: an implicit extension without an `extensions` entry is a `Failed` dependency carrying BCP397. `ExtensionRegistryTests` pins it.
