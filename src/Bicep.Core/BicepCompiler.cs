// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Collections.Immutable;
using Bicep.Core.Analyzers.Interfaces;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Navigation;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Microsoft.Extensions.DependencyInjection;

namespace Bicep.Core;

public class BicepCompiler
{
    public static BicepCompiler Create(Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection();
        configureServices?.Invoke(services);

        services.AddBicepCore();

        return services
            .BuildServiceProvider()
            .GetRequiredService<BicepCompiler>();
    }

    private readonly IEnvironment environment;
    private readonly BicepVersionInfo bicepVersion;
    private readonly BicepEnvironmentSettings environmentSettings;
    private readonly INamespaceProvider namespaceProvider;
    private readonly IBicepAnalyzer bicepAnalyzer;
    private readonly IFileExplorer fileExplorer;
    private readonly ArtifactDependencyResolver dependencyResolver;
    private readonly IRemoteArtifactRestorer restorer;
    private readonly CompilerVersionCheckOptions compilerVersionCheckOptions;

    public BicepCompiler(
        IEnvironment environment,
        BicepVersionInfo bicepVersion,
        BicepEnvironmentSettings environmentSettings,
        INamespaceProvider namespaceProvider,
        IBicepAnalyzer bicepAnalyzer,
        IFileExplorer fileExplorer,
        ArtifactDependencyResolver dependencyResolver,
        IRemoteArtifactRestorer restorer,
        ISourceFileFactory sourceFileFactory,
        CompilerVersionCheckOptions compilerVersionCheckOptions)
    {
        this.environment = environment;
        this.bicepVersion = bicepVersion;
        this.environmentSettings = environmentSettings;
        this.namespaceProvider = namespaceProvider;
        this.bicepAnalyzer = bicepAnalyzer;
        this.fileExplorer = fileExplorer;
        this.dependencyResolver = dependencyResolver;
        this.restorer = restorer;
        this.SourceFileFactory = sourceFileFactory;
        this.compilerVersionCheckOptions = compilerVersionCheckOptions;
    }

    public ISourceFileFactory SourceFileFactory { get; }

    public Compilation CreateCompilationWithoutRestore(IOUri bicepUri, IActiveSourceFileLookup? workspace = null, bool markAllForRestore = false)
    {
        workspace ??= new ActiveSourceFileSet();
        var sourceFileGrouping = SourceFileGroupingBuilder.Build(fileExplorer, dependencyResolver, restorer, workspace, this.SourceFileFactory, environmentSettings, bicepUri, markAllForRestore);

        return Create(sourceFileGrouping);
    }

    public async Task<Compilation> CreateCompilation(IOUri bicepUri, IActiveSourceFileLookup? workspace = null, bool skipRestore = false, bool forceRestore = false)
    {
        workspace ??= new ActiveSourceFileSet();
        var compilation = CreateCompilationWithoutRestore(bicepUri, workspace, markAllForRestore: forceRestore);
        var sourceFileGrouping = compilation.SourceFileGrouping;

        if (skipRestore)
        {
            return compilation;
        }

        // module references in the file may be malformed
        // however we still want to surface as many errors as we can for the module refs that are valid
        // so we will try to restore modules with valid refs and skip everything else
        // (the diagnostics will be collected during compilation)
        var artifactsToRestore = sourceFileGrouping.GetArtifactsToRestore(forceRestore);

        if (await restorer.RestoreAsync(artifactsToRestore.GetRemoteArtifactReferences(), forceRestore ? RestoreMode.Force : RestoreMode.IfMissing))
        {
            // modules had to be restored - recompile
            sourceFileGrouping = SourceFileGroupingBuilder.Rebuild(fileExplorer, dependencyResolver, restorer, workspace, this.SourceFileFactory, environmentSettings, sourceFileGrouping);
        }
        else
        {
            // Nothing needed restoring, but analyzer metadata may still be missing from memory.
            await bicepAnalyzer.PrepareAsync(sourceFileGrouping);
        }
        return Create(sourceFileGrouping);
    }

    public async Task<ImmutableDictionary<BicepSourceFile, ImmutableArray<IDiagnostic>>> Restore(Compilation compilation, bool forceRestore)
    {
        var workspace = new ActiveSourceFileSet();
        var sourceFileGrouping = compilation.SourceFileGrouping;
        var artifactsToRestore = sourceFileGrouping.GetArtifactsToRestore(forceRestore);

        if (await restorer.RestoreAsync(artifactsToRestore.GetRemoteArtifactReferences(), forceRestore ? RestoreMode.Force : RestoreMode.IfMissing))
        {
            // artifacts had to be restored - recompile
            sourceFileGrouping = SourceFileGroupingBuilder.Rebuild(fileExplorer, dependencyResolver, restorer, workspace, this.SourceFileFactory, environmentSettings, sourceFileGrouping);
        }

        return GetModuleRestoreDiagnosticsByBicepFile(sourceFileGrouping, [.. artifactsToRestore], forceRestore);
    }

    private Compilation Create(SourceFileGrouping sourceFileGrouping)
        => new(
            environment,
            bicepVersion,
            environmentSettings,
            namespaceProvider,
            sourceFileGrouping,
            bicepAnalyzer,
            this.SourceFileFactory,
            [],
            compilerVersionCheckOptions);

    private static ImmutableDictionary<BicepSourceFile, ImmutableArray<IDiagnostic>> GetModuleRestoreDiagnosticsByBicepFile(SourceFileGrouping sourceFileGrouping, ImmutableHashSet<ArtifactDependency> originalModulesToRestore, bool forceModulesRestore)
    {
        static IDiagnostic? DiagnosticForModule(SourceFileGrouping grouping, IArtifactReferenceSyntax moduleDeclaration)
            => grouping.TryGetSourceFile(moduleDeclaration).IsSuccess(out _, out var errorBuilder) ? null : errorBuilder(DiagnosticBuilder.ForPosition(moduleDeclaration.SourceSyntax));

        static IEnumerable<(BicepSourceFile, IDiagnostic)> GetDiagnosticsForModulesToRestore(SourceFileGrouping grouping, ImmutableHashSet<ArtifactDependency> originalArtifactsToRestore)
        {
            foreach (var dependency in originalArtifactsToRestore)
            {
                if (dependency.Syntax is not null and not ExtensionDeclarationSyntax &&
                    DiagnosticForModule(grouping, dependency.Syntax) is { } diagnostic)
                {
                    yield return (dependency.ReferencingFile, diagnostic);
                }
            }
        }

        static IEnumerable<(BicepSourceFile, IDiagnostic)> GetDiagnosticsForAllModules(SourceFileGrouping grouping)
        {
            foreach (var bicepFile in grouping.SourceFiles.OfType<BicepSourceFile>())
            {
                foreach (var module in bicepFile.ProgramSyntax.Declarations.OfType<ModuleDeclarationSyntax>())
                {
                    if (DiagnosticForModule(grouping, module) is { } diagnostic)
                    {
                        yield return (bicepFile, diagnostic);
                    }
                }
            }
        }

        var diagnosticsByFile = forceModulesRestore ? GetDiagnosticsForAllModules(sourceFileGrouping) : GetDiagnosticsForModulesToRestore(sourceFileGrouping, originalModulesToRestore);

        return diagnosticsByFile
            .ToLookup(t => t.Item1, t => t.Item2)
            .ToImmutableDictionary(g => g.Key, g => g.ToImmutableArray());
    }
}
