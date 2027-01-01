// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bicep.Core;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.PrettyPrint;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Providers.Az;
using Bicep.Core.TypeSystem.Types;

namespace Bicep.McpServer.Core;

internal sealed class SnapshotParamsFileGenerator
{
    public const int DefaultMaxScenarios = 16;
    public const int MaxAllowedScenarios = 64;

    private const int MaxDepth = 16;
    private const int MaxExpandedNodeCount = 10_000;
    private const int MaxCycleVisits = 2;
    private const int MaxGeneratedStringLength = 1024;
    private const int MaxGeneratedArrayLength = 32;
    private const string ZeroGuid = "00000000-0000-0000-0000-000000000000";
    private const string SecurePlaceholder = "test-only-placeholder";

    private static readonly string[] FallbackPatternCandidates =
    [
        ZeroGuid,
        "example01",
        "Example01",
        "example-01",
        "abc123",
        "abc",
        "ABC",
        "10.0.0.0/24",
        "10.0.0.4",
        "https://example.com",
        "PT5M",
        "P1D",
        "2026-01-01T00:00:00Z",
        "2026-01-01",
        "user@example.com",
        $"/subscriptions/{ZeroGuid}/resourceGroups/rg-test-01/providers/Microsoft.Resources/deployments/example",
        "12345",
        "1",
        "a",
        "A",
        "0",
        "",
    ];

    private readonly ISemanticModel targetModel;
    private readonly FormattingConfiguration formattingConfiguration;
    private readonly UsingDeclarationSyntax usingSyntax;
    private readonly int maxScenarios;
    private readonly HashSet<string> warnings = new(StringComparer.Ordinal);
    private readonly List<ParameterInfo> parameters;

    private SnapshotParamsFileGenerator(
        ISemanticModel targetModel,
        FormattingConfiguration formattingConfiguration,
        UsingDeclarationSyntax usingSyntax,
        int maxScenarios,
        List<ParameterInfo> parameters)
    {
        this.targetModel = targetModel;
        this.formattingConfiguration = formattingConfiguration;
        this.usingSyntax = usingSyntax;
        this.maxScenarios = maxScenarios;
        this.parameters = parameters;
    }

    public static BicepDeploymentTools.GenerateSnapshotParameterFilesResult Generate(
        SemanticModel entrypointModel,
        string? usingPath,
        int maxScenarios,
        CancellationToken cancellationToken = default)
    {
        if (maxScenarios is < 1 or > MaxAllowedScenarios)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxScenarios),
                maxScenarios,
                $"maxScenarios must be between 1 and {MaxAllowedScenarios}.");
        }

        var (targetModel, usingSyntax) = ResolveTargetModelAndUsing(entrypointModel, usingPath);
        var resolver = new ResourceDerivedTypeResolver(entrypointModel.Binder);
        var parameters = CollectParameters(targetModel, resolver);

        var generator = new SnapshotParamsFileGenerator(
            targetModel,
            entrypointModel.Configuration.Formatting,
            usingSyntax,
            maxScenarios,
            parameters);
        return generator.BuildResult(cancellationToken);
    }

    private static (ISemanticModel TargetModel, UsingDeclarationSyntax UsingSyntax) ResolveTargetModelAndUsing(
        SemanticModel entrypointModel,
        string? usingPath)
    {
        if (entrypointModel.SourceFile is BicepParamFile)
        {
            var existingUsing = entrypointModel.Root.UsingDeclarationSyntax
                ?? throw new InvalidOperationException("The specified .bicepparam file does not contain a 'using' declaration.");

            if (existingUsing.Path is NoneLiteralSyntax)
            {
                throw new InvalidOperationException("Cannot generate snapshot parameter files for a .bicepparam file with 'using none'.");
            }

            if (!entrypointModel.Root.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var referencedModel, out var failureDiagnostic))
            {
                throw new InvalidOperationException(failureDiagnostic.Message);
            }

            var pathSyntax = !string.IsNullOrWhiteSpace(usingPath)
                ? SyntaxFactory.CreateStringLiteral(usingPath)
                : existingUsing.Path;

            var usingSyntax = new UsingDeclarationSyntax([], SyntaxFactory.UsingKeywordToken, pathSyntax, existingUsing.WithClause);
            return (referencedModel, usingSyntax);
        }

        var resolvedPath = string.IsNullOrWhiteSpace(usingPath)
            ? $"./{entrypointModel.SourceFile.GetFileName()}"
            : usingPath;

        var defaultUsing = new UsingDeclarationSyntax(
            [],
            SyntaxFactory.UsingKeywordToken,
            SyntaxFactory.CreateStringLiteral(resolvedPath),
            SyntaxFactory.EmptySkippedTrivia);

        return (entrypointModel, defaultUsing);
    }

    private static List<ParameterInfo> CollectParameters(ISemanticModel targetModel, ResourceDerivedTypeResolver resolver)
    {
        var list = new List<ParameterInfo>();

        if (targetModel is SemanticModel bicepModel)
        {
            foreach (var symbol in bicepModel.Root.ParameterDeclarations.DistinctBy(p => p.Name, LanguageConstants.IdentifierComparer))
            {
                var metadata = bicepModel.Parameters[symbol.Name];
                var resolvedType = resolver.ResolveResourceDerivedTypes(metadata.TypeReference.Type);
                var defaultSyntax = SyntaxHelper.TryGetDefaultValue(symbol.DeclaringParameter);
                list.Add(new ParameterInfo(symbol.Name, resolvedType, metadata.IsRequired, defaultSyntax));
            }
        }
        else
        {
            foreach (var metadata in targetModel.Parameters.Values)
            {
                var resolvedType = resolver.ResolveResourceDerivedTypes(metadata.TypeReference.Type);
                list.Add(new ParameterInfo(metadata.Name, resolvedType, metadata.IsRequired, DefaultValueSyntax: null));
            }
        }

        return list;
    }

    private BicepDeploymentTools.GenerateSnapshotParameterFilesResult BuildResult(CancellationToken cancellationToken)
    {
        if (targetModel is SemanticModel targetBicep)
        {
            foreach (var diagnostic in targetBicep.GetAllDiagnostics())
            {
                if (diagnostic.Level == DiagnosticLevel.Error)
                {
                    warnings.Add($"Module diagnostic {diagnostic.Code}: {diagnostic.Message}");
                }
            }
        }
        else if (targetModel.HasErrors())
        {
            warnings.Add("Target module reported compilation errors.");
        }

        var scenarioSpecs = BuildScenarioSpecs(cancellationToken);
        var files = new List<BicepDeploymentTools.SnapshotParameterFileScenario>();
        var seenContent = new HashSet<string>(StringComparer.Ordinal);
        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var spec in scenarioSpecs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (files.Count >= maxScenarios)
            {
                break;
            }

            var content = RenderScenario(spec, cancellationToken);
            if (!seenContent.Add(content))
            {
                continue;
            }

            var fileName = MakeUniqueFileName(spec.BaseFileName, usedFileNames);
            files.Add(new BicepDeploymentTools.SnapshotParameterFileScenario(fileName, spec.Description, content));
        }

        return new([.. files], [.. warnings.OrderBy(w => w, StringComparer.Ordinal)]);
    }

    private List<ScenarioSpec> BuildScenarioSpecs(CancellationToken cancellationToken)
    {
        var specs = new List<ScenarioSpec>
        {
            new(
                "minimal",
                "Required parameters only with minimal schema-valid values; optional parameters use module defaults.",
                IncludeOptional: false,
                Selections: []),
            new(
                "full",
                "All required and optional parameters populated with representative mock values.",
                IncludeOptional: true,
                Selections: []),
        };

        var context = new DiscoveryContext(maxScenarios, cancellationToken);

        foreach (var param in parameters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsUnsupportedValueType(param.Type))
            {
                continue;
            }

            DiscoverVariants(
                param.Type,
                param.Name,
                param.DefaultValueSyntax,
                isTopLevel: true,
                selections: [],
                visited: new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance),
                depth: 0,
                context);
        }

        specs.AddRange(context.DiscriminatorSpecs.OrderBy(s => s.Depth).Select(s => s.Spec));
        specs.AddRange(context.TopLevelUnionBranchSpecs);
        specs.AddRange(context.TopLevelBoolSpecs);
        specs.AddRange(context.TopLevelLiteralSpecs);
        specs.AddRange(context.NestedSpecs
            .OrderBy(s => s.Depth)
            .ThenBy(s => s.Priority)
            .Select(s => s.Spec));

        return specs;
    }

    private static void DiscoverVariants(
        TypeSymbol type,
        string path,
        SyntaxBase? defaultValueSyntax,
        bool isTopLevel,
        ImmutableDictionary<string, string> selections,
        HashSet<TypeSymbol> visited,
        int depth,
        DiscoveryContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        if (depth >= MaxDepth || !context.TryConsumeNode())
        {
            return;
        }

        var effectiveType = UnwrapNullable(type);
        switch (effectiveType)
        {
            case BooleanType:
                var baseline = TryGetDefaultBoolean(defaultValueSyntax) ?? false;
                var toggledText = !baseline ? "true" : "false";
                var boolSpec = new ScenarioSpec(
                    $"{ToKebabCase(path)}-{toggledText}",
                    $"Sets '{path}' to {toggledText}.",
                    IncludeOptional: true,
                    Selections: selections.SetItem(path, $"b:{toggledText}"));
                if (isTopLevel)
                {
                    if (context.TopLevelBoolSpecs.Count < context.Limit)
                    {
                        context.TopLevelBoolSpecs.Add(boolSpec);
                    }
                }
                else
                {
                    context.TryAddNested(boolSpec, depth, priority: 2);
                }
                break;

            case DiscriminatedObjectType discriminated:
                if (!visited.Add(discriminated))
                {
                    return;
                }

                try
                {
                    var cases = GetOrderedDiscriminatorCases(discriminated);
                    if (cases.Length == 0)
                    {
                        return;
                    }

                    var discriminatorKey = $"{path}$d";
                    var baselineCase = selections.TryGetValue(discriminatorKey, out var selected)
                        ? cases.FirstOrDefault(c => string.Equals(c.RawValue, selected, StringComparison.Ordinal))
                        : default;
                    if (baselineCase.Member is null)
                    {
                        baselineCase = cases[0];
                    }

                    foreach (var variant in cases)
                    {
                        if (string.Equals(variant.RawValue, baselineCase.RawValue, StringComparison.Ordinal))
                        {
                            DiscoverObjectVariants(variant.Member, path, selections, visited, depth + 1, context);
                            continue;
                        }

                        var variantSelections = selections.SetItem(discriminatorKey, variant.RawValue);
                        context.TryAddDiscriminator(
                            new ScenarioSpec(
                                $"{ToKebabCase(path)}-{ToKebabCase(variant.RawValue)}",
                                $"Selects '{discriminated.DiscriminatorKey}' = '{variant.RawValue}' for '{path}'.",
                                IncludeOptional: true,
                                Selections: variantSelections),
                            depth);

                        DiscoverObjectVariants(variant.Member, path, variantSelections, visited, depth + 1, context);
                    }
                }
                finally
                {
                    visited.Remove(discriminated);
                }
                break;

            case UnionType union:
                if (TryGetLiteralUnionValues(union, out var literals))
                {
                    if (literals.Length < 2)
                    {
                        return;
                    }

                    var baselineKey = TryGetDefaultLiteralKey(defaultValueSyntax, literals) ?? literals[0].Key;
                    foreach (var literal in literals)
                    {
                        if (string.Equals(literal.Key, baselineKey, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var literalSpec = new ScenarioSpec(
                            $"{ToKebabCase(path)}-{ToKebabCase(literal.DisplayValue)}",
                            $"Sets '{path}' to {literal.DisplayValue}.",
                            IncludeOptional: true,
                            Selections: selections.SetItem(path, literal.Key));

                        if (isTopLevel)
                        {
                            if (context.TopLevelLiteralSpecs.Count >= context.Limit)
                            {
                                break;
                            }

                            context.TopLevelLiteralSpecs.Add(literalSpec);
                        }
                        else if (!context.TryAddNested(literalSpec, depth, priority: 1))
                        {
                            break;
                        }
                    }

                    return;
                }

                var branches = GetUnionBranches(union);
                if (branches.Length == 0)
                {
                    return;
                }

                var unionKey = $"{path}$u";
                var baselineIndex = GetBaselineUnionBranchIndex(branches, defaultValueSyntax, selections, unionKey);

                for (var i = 0; i < branches.Length; i++)
                {
                    var branch = branches[i];
                    if (i == baselineIndex)
                    {
                        if (!branch.IsLiteral)
                        {
                            DiscoverVariants(branch.Type, path, null, isTopLevel: false, selections, visited, depth + 1, context);
                        }

                        continue;
                    }

                    var branchSelections = selections.SetItem(unionKey, branch.SelectionValue);
                    var branchSpec = new ScenarioSpec(
                        $"{ToKebabCase(path)}-{ToKebabCase(branch.Label)}",
                        $"Selects '{branch.Label}' variant for '{path}'.",
                        IncludeOptional: true,
                        Selections: branchSelections);

                    if (isTopLevel)
                    {
                        if (context.TopLevelUnionBranchSpecs.Count < context.Limit)
                        {
                            context.TopLevelUnionBranchSpecs.Add(branchSpec);
                        }
                    }
                    else
                    {
                        context.TryAddNested(branchSpec, depth, priority: 0);
                    }

                    if (!branch.IsLiteral)
                    {
                        DiscoverVariants(branch.Type, path, null, isTopLevel: false, branchSelections, visited, depth + 1, context);
                    }
                }
                break;

            case ObjectType obj:
                if (!visited.Add(obj))
                {
                    return;
                }

                try
                {
                    DiscoverObjectVariants(obj, path, selections, visited, depth + 1, context);
                }
                finally
                {
                    visited.Remove(obj);
                }
                break;

            case TupleType tuple:
                if (!visited.Add(tuple))
                {
                    return;
                }

                try
                {
                    for (var i = 0; i < tuple.Items.Length; i++)
                    {
                        DiscoverVariants(tuple.Items[i].Type, $"{path}[{i}]", null, isTopLevel: false, selections, visited, depth + 1, context);
                    }
                }
                finally
                {
                    visited.Remove(tuple);
                }
                break;

            case ArrayType array:
                if (array.MaxLength == 0 || !visited.Add(array))
                {
                    return;
                }

                try
                {
                    DiscoverVariants(array.Item.Type, $"{path}[0]", null, isTopLevel: false, selections, visited, depth + 1, context);
                }
                finally
                {
                    visited.Remove(array);
                }
                break;
        }
    }

    private static void DiscoverObjectVariants(
        ObjectType obj,
        string path,
        ImmutableDictionary<string, string> selections,
        HashSet<TypeSymbol> visited,
        int depth,
        DiscoveryContext context)
    {
        foreach (var (propName, prop) in obj.Properties)
        {
            if (ShouldSkipObjectProperty(prop) || IsUnsupportedValueType(prop.TypeReference.Type))
            {
                continue;
            }

            DiscoverVariants(prop.TypeReference.Type, $"{path}.{propName}", null, isTopLevel: false, selections, visited, depth, context);
        }

        if (TryGetExplicitDictionaryValueType(obj, out var sampleKey, out var valueType))
        {
            DiscoverVariants(valueType, $"{path}.{sampleKey}", null, isTopLevel: false, selections, visited, depth, context);
        }
    }

    private string RenderScenario(ScenarioSpec spec, CancellationToken cancellationToken)
    {
        var nodes = new List<SyntaxBase>
        {
            usingSyntax,
            SyntaxFactory.NewlineToken,
        };

        var assignments = new List<ParameterAssignmentSyntax>();
        var synthContext = new SynthesisContext(spec.IncludeOptional, spec.Selections, cancellationToken);

        foreach (var param in parameters)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!spec.IncludeOptional && !param.IsRequired)
            {
                continue;
            }

            if (IsUnsupportedValueType(param.Type))
            {
                warnings.Add(UnwrapNullable(param.Type) is ResourceType or UnresolvedResourceType or ResourceParameterType or ResourceParentType or ResourceScopeType
                    ? $"Skipped parameter '{param.Name}': resource parameters cannot be supplied directly in a .bicepparam file."
                    : $"Skipped parameter '{param.Name}': type '{param.Type.Name}' could not be synthesized.");
                continue;
            }

            var value = SynthesizeParameterValue(param, synthContext);
            assignments.Add(SyntaxFactory.CreateParameterAssignmentSyntax(param.Name, value));
        }

        if (assignments.Count > 0)
        {
            nodes.Add(SyntaxFactory.NewlineToken);
            foreach (var assignment in assignments)
            {
                nodes.Add(assignment);
                nodes.Add(SyntaxFactory.NewlineToken);
            }
        }

        var program = new ProgramSyntax(nodes, SyntaxFactory.EndOfFileToken);
        return PrettyPrinter.PrintValid(program, formattingConfiguration);
    }

    private ExpressionSyntax SynthesizeParameterValue(ParameterInfo param, SynthesisContext context)
    {
        if (param.DefaultValueSyntax is not null &&
            !HasSelectionUnder(context.Selections, param.Name) &&
            TryCloneSimpleLiteralDefault(param.DefaultValueSyntax) is { } literalDefault &&
            !(literalDefault is NullLiteralSyntax && context.IncludeOptional && TypeHelper.TryRemoveNullability(param.Type) is not null))
        {
            return literalDefault;
        }

        return SynthesizeValue(
            param.Type,
            param.Name,
            param.Name,
            new Dictionary<TypeSymbol, int>(ReferenceEqualityComparer.Instance),
            depth: 0,
            context);
    }

    private ExpressionSyntax SynthesizeValue(
        TypeSymbol type,
        string path,
        string propertyName,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        if (!context.TryConsumeNode() || depth >= MaxDepth)
        {
            warnings.Add($"Truncated synthesis for '{path}' because maximum schema depth or node limit was reached.");
            return CreateFallbackForTruncatedType(UnwrapNullable(type));
        }

        var effectiveType = UnwrapNullable(type);
        if (TypeHelper.IsNullable(type))
        {
            if (!context.IncludeOptional && !HasSelectionUnder(context.Selections, path))
            {
                return SyntaxFactory.CreateNullLiteral();
            }

            if (WouldExceedCycleLimit(effectiveType, visitCounts))
            {
                warnings.Add($"Stopped recursive type cycle expansion for '{path}' ('{effectiveType.Name}').");
                return SyntaxFactory.CreateNullLiteral();
            }
        }

        if (ReferenceEquals(effectiveType, LanguageConstants.Null))
        {
            return SyntaxFactory.CreateNullLiteral();
        }

        return effectiveType switch
        {
            StringLiteralType stringLiteral => SyntaxFactory.CreateStringLiteral(stringLiteral.RawStringValue),
            IntegerLiteralType integerLiteral => SyntaxFactory.CreatePositiveOrNegativeInteger(integerLiteral.Value),
            BooleanLiteralType booleanLiteral => SyntaxFactory.CreateBooleanLiteral(booleanLiteral.Value),
            BooleanType => SynthesizeBoolean(path, context),
            IntegerType integerType => SynthesizeInteger(integerType, path),
            StringType stringType => SynthesizeString(stringType, path, propertyName),
            NullType => SyntaxFactory.CreateNullLiteral(),
            AnyType => SyntaxFactory.CreateObject([]),
            UnionType union => SynthesizeUnion(union, path, propertyName, visitCounts, depth, context),
            DiscriminatedObjectType discriminated => SynthesizeDiscriminatedObject(discriminated, path, visitCounts, depth, context),
            ObjectType obj => SynthesizeObject(obj, path, discriminatorPropertyName: null, visitCounts, depth, context),
            TupleType tuple => SynthesizeTuple(tuple, path, propertyName, visitCounts, depth, context),
            ArrayType array => SynthesizeArray(array, path, propertyName, visitCounts, depth, context),
            _ => SynthesizeUnsupportedPlaceholder(path, effectiveType),
        };
    }

    private ExpressionSyntax SynthesizeUnsupportedPlaceholder(string path, TypeSymbol effectiveType)
    {
        warnings.Add($"Used null placeholder for '{path}' with unsupported type '{effectiveType.Name}'.");
        return SyntaxFactory.CreateNullLiteral();
    }

    private static ExpressionSyntax SynthesizeBoolean(string path, SynthesisContext context)
    {
        if (context.Selections.TryGetValue(path, out var selected))
        {
            var raw = selected.StartsWith("b:", StringComparison.Ordinal) ? selected[2..] : selected;
            if (bool.TryParse(raw, out var boolValue))
            {
                return SyntaxFactory.CreateBooleanLiteral(boolValue);
            }
        }

        return SyntaxFactory.CreateBooleanLiteral(false);
    }

    private ExpressionSyntax SynthesizeInteger(IntegerType integerType, string path)
    {
        long value = 0;

        if (integerType.MinValue is { } min && integerType.MaxValue is { } max && min > max)
        {
            warnings.Add($"Parameter or property '{path}' has conflicting integer bounds (minValue {min} > maxValue {max}).");
            return SyntaxFactory.CreatePositiveOrNegativeInteger(min);
        }

        if (integerType.MinValue is { } minVal && value < minVal)
        {
            value = minVal;
        }

        if (integerType.MaxValue is { } maxVal && value > maxVal)
        {
            value = maxVal;
        }

        return SyntaxFactory.CreatePositiveOrNegativeInteger(value);
    }

    private ExpressionSyntax SynthesizeString(StringType stringType, string path, string propertyName)
    {
        var minLength = stringType.MinLength is { } min && min > 0 ? min : 0;
        var maxLength = stringType.MaxLength;

        if (minLength > MaxGeneratedStringLength)
        {
            warnings.Add($"Clamped generated string length for '{path}' to {MaxGeneratedStringLength} (schema minLength is {minLength}).");
            minLength = MaxGeneratedStringLength;
        }

        if (maxLength is { } max && max < minLength)
        {
            warnings.Add($"Parameter or property '{path}' has conflicting string length bounds (minLength {minLength} > maxLength {max}).");
            maxLength = minLength;
        }

        var maxLen = maxLength is { } ml ? (int)Math.Min(ml, int.MaxValue) : (int?)null;
        var baseCandidate = stringType.ValidationFlags.HasFlag(TypeSymbolValidationFlags.IsSecure)
            ? SecurePlaceholder
            : GetMockStringForName(propertyName);
        var candidate = AdjustStringLength(baseCandidate, (int)minLength, maxLen);

        if (stringType.Pattern is not { } pattern)
        {
            return SyntaxFactory.CreateStringLiteral(candidate);
        }

        try
        {
            if (TypeHelper.MatchesPattern(pattern, candidate))
            {
                return SyntaxFactory.CreateStringLiteral(candidate);
            }

            foreach (var fallback in FallbackPatternCandidates)
            {
                var adjusted = AdjustStringLength(fallback, (int)minLength, maxLen);
                if (TypeHelper.MatchesPattern(pattern, adjusted))
                {
                    return SyntaxFactory.CreateStringLiteral(adjusted);
                }
            }

            warnings.Add($"Could not synthesize a string matching pattern '{pattern}' for '{path}'; using '{candidate}'.");
        }
        catch (ArgumentException ex)
        {
            warnings.Add($"Invalid regex pattern '{pattern}' on '{path}': {ex.Message}");
        }

        return SyntaxFactory.CreateStringLiteral(candidate);
    }

    private static string GetMockStringForName(string name)
    {
        if (name.Contains("subscriptionId", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("tenantId", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("principalId", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("objectId", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("clientId", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("guid", StringComparison.OrdinalIgnoreCase))
        {
            return ZeroGuid;
        }

        if (name.EndsWith("Uri", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("Url", StringComparison.OrdinalIgnoreCase))
        {
            return "https://example.com";
        }

        if (name.EndsWith("AddressPrefix", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("Cidr", StringComparison.OrdinalIgnoreCase))
        {
            return "10.0.0.0/24";
        }

        if (name.EndsWith("IpAddress", StringComparison.OrdinalIgnoreCase))
        {
            return "10.0.0.4";
        }

        if (name.Contains("location", StringComparison.OrdinalIgnoreCase))
        {
            return "eastus";
        }

        if (name.Contains("workspace", StringComparison.OrdinalIgnoreCase))
        {
            return "workspace01";
        }

        if (name.Contains("resourceGroup", StringComparison.OrdinalIgnoreCase))
        {
            return "rg-test-01";
        }

        if (name.Contains("storage", StringComparison.OrdinalIgnoreCase))
        {
            return "stg000001";
        }

        return "example";
    }

    private static string AdjustStringLength(string value, int minLength, int? maxLength)
    {
        var result = value;
        if (maxLength is { } max && result.Length > max)
        {
            result = result[..max];
        }

        if (result.Length < minLength)
        {
            var padChar = result.Length > 0 && char.IsDigit(result[^1])
                ? '0'
                : result.Length > 0 && char.IsUpper(result[^1])
                    ? 'A'
                    : 'a';
            result = result.PadRight(minLength, padChar);
        }

        return result;
    }

    private ExpressionSyntax SynthesizeUnion(
        UnionType union,
        string path,
        string propertyName,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        if (TryGetLiteralUnionValues(union, out var literals) && literals.Length > 0)
        {
            if (context.Selections.TryGetValue(path, out var selected))
            {
                var match = literals.FirstOrDefault(l => string.Equals(l.Key, selected, StringComparison.Ordinal));
                if (match.Syntax is not null)
                {
                    return match.Syntax;
                }
            }

            return literals[0].Syntax;
        }

        var branches = GetUnionBranches(union);
        if (branches.Length == 0)
        {
            return SyntaxFactory.CreateNullLiteral();
        }

        var unionKey = $"{path}$u";
        UnionBranch chosen;
        if (context.Selections.TryGetValue(unionKey, out var selectedBranch) &&
            int.TryParse(selectedBranch, NumberStyles.None, CultureInfo.InvariantCulture, out var idx) &&
            idx >= 0 &&
            idx < branches.Length)
        {
            chosen = branches[idx];
        }
        else
        {
            chosen = branches.FirstOrDefault(b => b.IsLiteral || !WouldExceedCycleLimit(b.Type, visitCounts));
            if (chosen.Type is null)
            {
                chosen = branches[0];
            }
        }

        return chosen.LiteralSyntax ?? SynthesizeValue(chosen.Type, path, propertyName, visitCounts, depth + 1, context);
    }

    private ExpressionSyntax SynthesizeDiscriminatedObject(
        DiscriminatedObjectType discriminated,
        string path,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        var visitCount = IncrementVisitCount(visitCounts, discriminated);
        try
        {
            if (visitCount > MaxCycleVisits)
            {
                warnings.Add($"Stopped recursive type cycle expansion for '{path}' ('{discriminated.Name}').");
                return SyntaxFactory.CreateObject([]);
            }

            var cases = GetOrderedDiscriminatorCases(discriminated);
            if (cases.Length == 0)
            {
                warnings.Add($"Discriminated object '{path}' has no valid member cases; emitted empty object.");
                return SyntaxFactory.CreateObject([]);
            }

            var selectedCase = context.Selections.TryGetValue($"{path}$d", out var selectedKey)
                ? cases.FirstOrDefault(c => string.Equals(c.RawValue, selectedKey, StringComparison.Ordinal))
                : default;

            if (selectedCase.Member is null)
            {
                if (visitCount >= MaxCycleVisits)
                {
                    selectedCase = cases.FirstOrDefault(c => !HasRecursiveRequiredProperty(c.Member, visitCounts));
                }

                if (selectedCase.Member is null)
                {
                    selectedCase = cases[0];
                }
            }

            return SynthesizeObject(
                selectedCase.Member,
                path,
                discriminated.DiscriminatorKey,
                visitCounts,
                depth + 1,
                context);
        }
        finally
        {
            DecrementVisitCount(visitCounts, discriminated);
        }
    }

    private ExpressionSyntax SynthesizeObject(
        ObjectType obj,
        string path,
        string? discriminatorPropertyName,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        var visitCount = IncrementVisitCount(visitCounts, obj);
        try
        {
            if (visitCount > MaxCycleVisits)
            {
                warnings.Add($"Stopped recursive type cycle expansion for '{path}' ('{obj.Name}').");
                return SyntaxFactory.CreateObject([]);
            }

            var properties = new List<ObjectPropertySyntax>();
            foreach (var (propName, prop) in obj.Properties)
            {
                if (ShouldSkipObjectProperty(prop))
                {
                    continue;
                }

                var childPath = $"{path}.{propName}";
                var isDiscriminator = discriminatorPropertyName is not null &&
                    LanguageConstants.IdentifierComparer.Equals(propName, discriminatorPropertyName);
                var isRequired = TypeHelper.IsRequired(prop);
                var hasSelection = HasSelectionUnder(context.Selections, childPath);

                if (IsUnsupportedValueType(prop.TypeReference.Type))
                {
                    if (isRequired || isDiscriminator)
                    {
                        warnings.Add($"Skipped property '{childPath}': type '{prop.TypeReference.Type.Name}' could not be synthesized.");
                    }

                    continue;
                }

                if (!isDiscriminator && !isRequired && !context.IncludeOptional && !hasSelection)
                {
                    continue;
                }

                if (!isDiscriminator && !isRequired && !hasSelection)
                {
                    if (WouldExceedCycleLimit(prop.TypeReference.Type, visitCounts))
                    {
                        warnings.Add($"Stopped recursive type cycle expansion for '{childPath}' ('{UnwrapNullable(prop.TypeReference.Type).Name}').");
                        continue;
                    }

                    if (depth + 1 >= MaxDepth || !context.HasRemainingNodes)
                    {
                        warnings.Add($"Truncated synthesis for '{childPath}' because maximum schema depth or node limit was reached.");
                        continue;
                    }
                }

                var childValue = SynthesizeValue(
                    prop.TypeReference.Type,
                    childPath,
                    propName,
                    visitCounts,
                    depth + 1,
                    context);

                properties.Add(SyntaxFactory.CreateObjectProperty(propName, childValue));
            }

            if (TryGetExplicitDictionaryValueType(obj, out var sampleKey, out var valueType))
            {
                var childPath = $"{path}.{sampleKey}";
                var hasSelection = HasSelectionUnder(context.Selections, childPath);
                if (context.IncludeOptional || hasSelection)
                {
                    if (WouldExceedCycleLimit(valueType, visitCounts))
                    {
                        warnings.Add($"Stopped recursive type cycle expansion for '{childPath}' ('{UnwrapNullable(valueType).Name}').");
                    }
                    else if (depth + 1 < MaxDepth && context.HasRemainingNodes)
                    {
                        var childValue = SynthesizeValue(valueType, childPath, sampleKey, visitCounts, depth + 1, context);
                        properties.Add(SyntaxFactory.CreateObjectProperty(sampleKey, childValue));
                    }
                }
            }

            return SyntaxFactory.CreateObject(properties);
        }
        finally
        {
            DecrementVisitCount(visitCounts, obj);
        }
    }

    private ExpressionSyntax SynthesizeTuple(
        TupleType tuple,
        string path,
        string propertyName,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        var visitCount = IncrementVisitCount(visitCounts, tuple);
        try
        {
            if (visitCount > MaxCycleVisits)
            {
                warnings.Add($"Stopped recursive type cycle expansion for '{path}' ('{tuple.Name}').");
                return SyntaxFactory.CreateArray([]);
            }

            var items = new List<SyntaxBase>(tuple.Items.Length);
            for (var i = 0; i < tuple.Items.Length; i++)
            {
                items.Add(SynthesizeValue(tuple.Items[i].Type, $"{path}[{i}]", propertyName, visitCounts, depth + 1, context));
            }

            return SyntaxFactory.CreateArray(items);
        }
        finally
        {
            DecrementVisitCount(visitCounts, tuple);
        }
    }

    private ExpressionSyntax SynthesizeArray(
        ArrayType array,
        string path,
        string propertyName,
        Dictionary<TypeSymbol, int> visitCounts,
        int depth,
        SynthesisContext context)
    {
        var minLength = array.MinLength is { } min && min > 0 ? min : 0;
        var maxLength = array.MaxLength;

        if (minLength > MaxGeneratedArrayLength)
        {
            warnings.Add($"Clamped generated array length for '{path}' to {MaxGeneratedArrayLength} (schema minLength is {minLength}).");
            minLength = MaxGeneratedArrayLength;
        }

        if (maxLength is { } max && max < minLength)
        {
            warnings.Add($"Parameter or property '{path}' has conflicting array length bounds (minLength {minLength} > maxLength {max}).");
            maxLength = minLength;
        }

        if (minLength == 0 && WouldExceedCycleLimit(array.Item.Type, visitCounts))
        {
            if (context.IncludeOptional)
            {
                warnings.Add($"Stopped recursive type cycle expansion for '{path}' ('{UnwrapNullable(array.Item.Type).Name}').");
            }

            return SyntaxFactory.CreateArray([]);
        }

        if (minLength == 0 && (depth + 1 >= MaxDepth || !context.HasRemainingNodes))
        {
            if (context.IncludeOptional)
            {
                warnings.Add($"Truncated synthesis for '{path}' because maximum schema depth or node limit was reached.");
            }

            return SyntaxFactory.CreateArray([]);
        }

        var wantsSampleItem = (context.IncludeOptional || HasSelectionUnder(context.Selections, $"{path}[0]")) &&
            (maxLength is null || maxLength > 0);
        var count = minLength == 0 && wantsSampleItem ? 1 : (int)minLength;
        if (count == 0)
        {
            return SyntaxFactory.CreateArray([]);
        }

        var items = new List<SyntaxBase>(count);
        for (var i = 0; i < count; i++)
        {
            items.Add(SynthesizeValue(array.Item.Type, $"{path}[{i}]", propertyName, visitCounts, depth + 1, context));
        }

        return SyntaxFactory.CreateArray(items);
    }

    private static ExpressionSyntax CreateFallbackForTruncatedType(TypeSymbol type) => type switch
    {
        ArrayType => SyntaxFactory.CreateArray([]),
        ObjectLikeType or AnyType => SyntaxFactory.CreateObject([]),
        StringType or StringLiteralType => SyntaxFactory.CreateStringLiteral("example"),
        IntegerType or IntegerLiteralType => SyntaxFactory.CreateIntegerLiteral(0),
        BooleanType or BooleanLiteralType => SyntaxFactory.CreateBooleanLiteral(false),
        _ => SyntaxFactory.CreateNullLiteral(),
    };

    private static bool IsUnsupportedValueType(TypeSymbol type) =>
        UnwrapNullable(type) is ErrorType or ResourceType or UnresolvedResourceType or ResourceParameterType or ResourceParentType or ResourceScopeType;

    private static bool ShouldSkipObjectProperty(NamedTypeProperty prop) =>
        prop.Flags.HasFlag(TypePropertyFlags.ReadOnly) ||
        prop.Flags.HasFlag(TypePropertyFlags.FallbackProperty) ||
        ReferenceEquals(UnwrapNullable(prop.TypeReference.Type), AzResourceTypeProvider.ResourceAsserts) ||
        (!TypeHelper.IsRequired(prop) && prop.Flags.HasFlag(TypePropertyFlags.SystemProperty)) ||
        (!TypeHelper.IsRequired(prop) && IsUnsupportedValueType(prop.TypeReference.Type));

    private static bool TryGetExplicitDictionaryValueType(ObjectType obj, out string sampleKey, out TypeSymbol valueType)
    {
        if (obj.HasExplicitAdditionalPropertiesType &&
            obj.AdditionalProperties is { } addl &&
            !addl.Flags.HasFlag(TypePropertyFlags.ReadOnly) &&
            !ReferenceEquals(obj, LanguageConstants.Object) &&
            !ReferenceEquals(obj, LanguageConstants.SecureObject) &&
            !IsUnsupportedValueType(addl.TypeReference.Type))
        {
            sampleKey = "item1";
            var suffix = 2;
            while (obj.Properties.ContainsKey(sampleKey))
            {
                sampleKey = $"item{suffix++}";
            }

            valueType = addl.TypeReference.Type;
            return true;
        }

        sampleKey = string.Empty;
        valueType = LanguageConstants.Never;
        return false;
    }

    private static TypeSymbol UnwrapNullable(TypeSymbol type) =>
        TypeHelper.TryRemoveNullability(type) ?? type;

    private static int IncrementVisitCount(Dictionary<TypeSymbol, int> visitCounts, TypeSymbol type)
    {
        var next = visitCounts.TryGetValue(type, out var current) ? current + 1 : 1;
        visitCounts[type] = next;
        return next;
    }

    private static void DecrementVisitCount(Dictionary<TypeSymbol, int> visitCounts, TypeSymbol type)
    {
        if (!visitCounts.TryGetValue(type, out var current))
        {
            return;
        }

        if (current <= 1)
        {
            visitCounts.Remove(type);
        }
        else
        {
            visitCounts[type] = current - 1;
        }
    }

    private static bool WouldExceedCycleLimit(TypeSymbol type, Dictionary<TypeSymbol, int> visitCounts)
    {
        var unwrapped = UnwrapNullable(type);
        return unwrapped switch
        {
            TupleType tuple => visitCounts.TryGetValue(tuple, out var c) && c >= MaxCycleVisits,
            ArrayType array => WouldExceedCycleLimit(array.Item.Type, visitCounts),
            ObjectType or DiscriminatedObjectType => visitCounts.TryGetValue(unwrapped, out var c) && c >= MaxCycleVisits,
            _ => false,
        };
    }

    private static bool HasRecursiveRequiredProperty(ObjectType obj, Dictionary<TypeSymbol, int> visitCounts)
    {
        foreach (var prop in obj.Properties.Values)
        {
            if (!TypeHelper.IsRequired(prop))
            {
                continue;
            }

            var unwrapped = UnwrapNullable(prop.TypeReference.Type);
            if (visitCounts.TryGetValue(unwrapped, out var count) && count > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static ImmutableArray<(string RawValue, ObjectType Member)> GetOrderedDiscriminatorCases(DiscriminatedObjectType discriminated)
    {
        var keyLiterals = discriminated.DiscriminatorKeysUnionType switch
        {
            UnionType union => union.Members.Select(m => m.Type),
            var single => [single],
        };

        return
        [
            .. keyLiterals
                .OfType<StringLiteralType>()
                .Where(literal => discriminated.UnionMembersByKey.ContainsKey(literal.Name))
                .Select(literal => (literal.RawStringValue, discriminated.UnionMembersByKey[literal.Name]))
                .OrderBy(c => c.RawStringValue, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.RawStringValue, StringComparer.Ordinal),
        ];
    }

    private static bool TryGetLiteralUnionValues(UnionType union, out ImmutableArray<LiteralOption> options)
    {
        if (union.Members.IsEmpty)
        {
            options = [];
            return false;
        }

        var list = new List<LiteralOption>(union.Members.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in union.Members)
        {
            if (!TryCreateLiteralOption(member.Type, out var option))
            {
                options = [];
                return false;
            }

            if (seen.Add(option.Key))
            {
                list.Add(option);
            }
        }

        options =
        [
            .. list
                .OrderBy(o => o.DisplayValue, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.DisplayValue, StringComparer.Ordinal),
        ];
        return true;
    }

    private static bool TryCreateLiteralOption(TypeSymbol type, out LiteralOption option)
    {
        switch (type)
        {
            case StringLiteralType s:
                option = new($"s:{s.RawStringValue}", s.RawStringValue, SyntaxFactory.CreateStringLiteral(s.RawStringValue));
                return true;
            case IntegerLiteralType i:
                var intText = i.Value.ToString(CultureInfo.InvariantCulture);
                option = new($"i:{intText}", intText, SyntaxFactory.CreatePositiveOrNegativeInteger(i.Value));
                return true;
            case BooleanLiteralType b:
                var boolText = b.Value ? "true" : "false";
                option = new($"b:{boolText}", boolText, SyntaxFactory.CreateBooleanLiteral(b.Value));
                return true;
            default:
                option = default;
                return false;
        }
    }

    private static ImmutableArray<UnionBranch> GetUnionBranches(UnionType union)
    {
        var nonNullMembers = union.Members
            .Select(m => m.Type)
            .Where(t => t is not NullType and not ErrorType)
            .ToList();

        if (nonNullMembers.Count == 0)
        {
            return [];
        }

        var hasStringLiterals = nonNullMembers.Any(t => t is StringLiteralType);
        var literals = new List<(LiteralOption Option, TypeSymbol Type)>();
        var seenLiterals = new HashSet<string>(StringComparer.Ordinal);
        var nonLiterals = new List<TypeSymbol>();

        foreach (var member in nonNullMembers)
        {
            if (TryCreateLiteralOption(member, out var option))
            {
                if (seenLiterals.Add(option.Key))
                {
                    literals.Add((option, member));
                }
            }
            else if (!nonLiterals.Any(existing => existing.Equals(member)))
            {
                nonLiterals.Add(member);
            }
        }

        literals.Sort((a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Option.DisplayValue, b.Option.DisplayValue);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Option.DisplayValue, b.Option.DisplayValue);
        });

        var result = ImmutableArray.CreateBuilder<UnionBranch>(literals.Count + nonLiterals.Count);
        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;

        foreach (var (option, literalType) in literals)
        {
            var label = MakeUniqueLabel(option.DisplayValue, usedLabels);
            result.Add(new UnionBranch(
                index++.ToString(CultureInfo.InvariantCulture),
                label,
                IsLiteral: true,
                option.Key,
                literalType,
                option.Syntax));
        }

        foreach (var member in nonLiterals)
        {
            var rawLabel = GetNonLiteralBranchLabel(member, hasStringLiterals);
            var label = MakeUniqueLabel(rawLabel, usedLabels);
            result.Add(new UnionBranch(
                index++.ToString(CultureInfo.InvariantCulture),
                label,
                IsLiteral: false,
                LiteralKey: null,
                member,
                LiteralSyntax: null));
        }

        return result.ToImmutable();
    }

    private static string GetNonLiteralBranchLabel(TypeSymbol member, bool hasStringLiterals) => member switch
    {
        StringType when hasStringLiterals => "custom-string",
        TupleType => "tuple",
        ArrayType => "array",
        ObjectType obj =>
            !string.IsNullOrEmpty(obj.Name) &&
            !obj.Name.Contains('{') &&
            !obj.Name.Contains('[') &&
            !obj.Name.Contains('|') &&
            !string.Equals(obj.Name, LanguageConstants.ObjectType, StringComparison.Ordinal)
                ? obj.Name
                : obj.Properties.FirstOrDefault(p => !ShouldSkipObjectProperty(p.Value)).Key ?? "object",
        DiscriminatedObjectType disc =>
            !string.IsNullOrEmpty(disc.Name) && !disc.Name.Contains('{') && !disc.Name.Contains('|')
                ? disc.Name
                : disc.DiscriminatorKey,
        _ => member.Name,
    };

    private static string MakeUniqueLabel(string raw, HashSet<string> usedLabels)
    {
        var baseLabel = string.IsNullOrWhiteSpace(raw) ? "variant" : raw;
        if (usedLabels.Add(baseLabel))
        {
            return baseLabel;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{baseLabel}-{suffix++}";
            if (usedLabels.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static int GetBaselineUnionBranchIndex(
        ImmutableArray<UnionBranch> branches,
        SyntaxBase? defaultValueSyntax,
        ImmutableDictionary<string, string> selections,
        string unionKey)
    {
        if (selections.TryGetValue(unionKey, out var selected) &&
            int.TryParse(selected, NumberStyles.None, CultureInfo.InvariantCulture, out var idx) &&
            idx >= 0 &&
            idx < branches.Length)
        {
            return idx;
        }

        if (GetDefaultLiteralKey(defaultValueSyntax) is { } defaultKey)
        {
            for (var i = 0; i < branches.Length; i++)
            {
                if (string.Equals(branches[i].LiteralKey, defaultKey, StringComparison.Ordinal))
                {
                    return i;
                }
            }
        }

        return 0;
    }

    private static bool? TryGetDefaultBoolean(SyntaxBase? defaultSyntax) =>
        defaultSyntax is BooleanLiteralSyntax boolLiteral ? boolLiteral.Value : null;

    private static string? GetDefaultLiteralKey(SyntaxBase? defaultSyntax) => defaultSyntax switch
    {
        StringSyntax str when str.TryGetLiteralValue() is { } literalStr => $"s:{literalStr}",
        IntegerLiteralSyntax integer when integer.Value <= long.MaxValue =>
            $"i:{((long)integer.Value).ToString(CultureInfo.InvariantCulture)}",
        UnaryOperationSyntax { Operator: UnaryOperator.Minus, Expression: IntegerLiteralSyntax neg } when neg.Value <= long.MaxValue =>
            $"i:{(-(long)neg.Value).ToString(CultureInfo.InvariantCulture)}",
        UnaryOperationSyntax { Operator: UnaryOperator.Minus, Expression: IntegerLiteralSyntax neg } when neg.Value == (ulong)long.MaxValue + 1 =>
            $"i:{long.MinValue.ToString(CultureInfo.InvariantCulture)}",
        BooleanLiteralSyntax b => $"b:{(b.Value ? "true" : "false")}",
        _ => null,
    };

    private static string? TryGetDefaultLiteralKey(SyntaxBase? defaultSyntax, ImmutableArray<LiteralOption> literals)
    {
        var key = GetDefaultLiteralKey(defaultSyntax);
        return key is not null && literals.Any(l => string.Equals(l.Key, key, StringComparison.Ordinal))
            ? key
            : null;
    }

    private static ExpressionSyntax? TryCloneSimpleLiteralDefault(SyntaxBase defaultSyntax) => defaultSyntax switch
    {
        StringSyntax str when str.TryGetLiteralValue() is { } literalStr => SyntaxFactory.CreateStringLiteral(literalStr),
        IntegerLiteralSyntax integer => SyntaxFactory.CreateIntegerLiteral(integer.Value),
        UnaryOperationSyntax { Operator: UnaryOperator.Minus, Expression: IntegerLiteralSyntax neg } => SyntaxFactory.CreateNegativeIntegerLiteral(neg.Value),
        BooleanLiteralSyntax b => SyntaxFactory.CreateBooleanLiteral(b.Value),
        NullLiteralSyntax => SyntaxFactory.CreateNullLiteral(),
        _ => null,
    };

    private static bool HasSelectionUnder(ImmutableDictionary<string, string> selections, string path)
    {
        if (selections.IsEmpty)
        {
            return false;
        }

        foreach (var key in selections.Keys)
        {
            if (string.Equals(key, path, StringComparison.Ordinal) ||
                (key.Length > path.Length &&
                 key.StartsWith(path, StringComparison.Ordinal) &&
                 key[path.Length] is '.' or '[' or '$'))
            {
                return true;
            }
        }

        return false;
    }

    private static string MakeUniqueFileName(string baseName, HashSet<string> usedNames)
    {
        var sanitized = ToKebabCase(baseName);
        if (sanitized.Length == 0)
        {
            sanitized = "scenario";
        }

        var candidate = $"{sanitized}.bicepparam";
        if (usedNames.Add(candidate))
        {
            return candidate;
        }

        var suffix = 2;
        while (true)
        {
            candidate = $"{sanitized}-{suffix++}.bicepparam";
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string ToKebabCase(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length + 8);
        var previousWasHyphen = true;

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (char.IsLetterOrDigit(c))
            {
                if (char.IsUpper(c) &&
                    i > 0 &&
                    !previousWasHyphen &&
                    (char.IsLower(input[i - 1]) || char.IsDigit(input[i - 1])))
                {
                    sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(c));
                previousWasHyphen = false;
            }
            else if (!previousWasHyphen)
            {
                sb.Append('-');
                previousWasHyphen = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private sealed record ParameterInfo(
        string Name,
        TypeSymbol Type,
        bool IsRequired,
        SyntaxBase? DefaultValueSyntax);

    private sealed record ScenarioSpec(
        string BaseFileName,
        string Description,
        bool IncludeOptional,
        ImmutableDictionary<string, string> Selections);

    private readonly record struct LiteralOption(
        string Key,
        string DisplayValue,
        ExpressionSyntax Syntax);

    private readonly record struct UnionBranch(
        string SelectionValue,
        string Label,
        bool IsLiteral,
        string? LiteralKey,
        TypeSymbol Type,
        ExpressionSyntax? LiteralSyntax);

    private readonly record struct RankedScenario(
        ScenarioSpec Spec,
        int Depth,
        int Priority);

    private sealed class DiscoveryContext(int limit, CancellationToken cancellationToken)
    {
        private readonly int nestedCap = Math.Max(limit * 8, 128);
        private int remainingNodes = MaxExpandedNodeCount;

        public List<RankedScenario> DiscriminatorSpecs { get; } = [];
        public List<ScenarioSpec> TopLevelUnionBranchSpecs { get; } = [];
        public List<ScenarioSpec> TopLevelBoolSpecs { get; } = [];
        public List<ScenarioSpec> TopLevelLiteralSpecs { get; } = [];
        public List<RankedScenario> NestedSpecs { get; } = [];
        public int Limit { get; } = limit;
        public CancellationToken CancellationToken { get; } = cancellationToken;

        public bool TryAddDiscriminator(ScenarioSpec spec, int depth)
        {
            if (DiscriminatorSpecs.Count >= nestedCap)
            {
                return false;
            }

            DiscriminatorSpecs.Add(new(spec, depth, 0));
            return true;
        }

        public bool TryAddNested(ScenarioSpec spec, int depth, int priority)
        {
            if (NestedSpecs.Count >= nestedCap)
            {
                return false;
            }

            NestedSpecs.Add(new(spec, depth, priority));
            return true;
        }

        public bool TryConsumeNode()
        {
            if (remainingNodes == 0)
            {
                return false;
            }

            remainingNodes--;
            return true;
        }
    }

    private sealed class SynthesisContext(
        bool includeOptional,
        ImmutableDictionary<string, string> selections,
        CancellationToken cancellationToken)
    {
        private int remainingNodes = MaxExpandedNodeCount;

        public bool IncludeOptional { get; } = includeOptional;
        public ImmutableDictionary<string, string> Selections { get; } = selections;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public bool HasRemainingNodes => remainingNodes > 0;

        public bool TryConsumeNode()
        {
            if (remainingNodes == 0)
            {
                return false;
            }

            remainingNodes--;
            return true;
        }
    }
}
