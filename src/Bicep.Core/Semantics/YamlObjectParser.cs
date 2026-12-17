// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Text;
using Newtonsoft.Json.Linq;
using SharpYaml;
using SharpYaml.Events;

namespace Bicep.Core.Semantics;

public class YamlObjectParser : ObjectParser
{
    // Bicep's pre-scan budget for all alias copies, including nested copies. It charges for both nodes and
    // text (scalar values, anchor names, and tags), so copying a large scalar costs more than copying a short one.
    private const int MaxEstimatedExpandedYamlSize = 1024 * 1024;

    // SharpYaml's separate limit on nodes copied during deserialization. It does not account for text length.
    private const int MaxYamlAliasExpansionNodeCount = 65_536;

    // Maximum nesting of mappings and sequences, both in the source and after alias expansion.
    private const int MaxYamlNestingDepth = 64;

    protected override ResultWithDiagnostic<JToken> ExtractTokenFromObject(string fileContent, IPositionable positionable)
    {
        try
        {
            if (ValidateAliasExpansion(fileContent, positionable) is { } diagnostic)
            {
                return new(diagnostic);
            }

            var deserialized = YamlSerializer.Deserialize<object>(fileContent, new YamlSerializerOptions
            {
                MaxAliasExpansion = MaxYamlAliasExpansionNodeCount,
                MaxDepth = MaxYamlNestingDepth,
                ReferenceHandling = YamlReferenceHandling.None,
            });

            return deserialized is { } ? new(JToken.FromObject(deserialized)) : new(UnparsableYaml());
        }
        catch (Exception exception) when (exception is YamlException or ArgumentException)
        {
            return new(UnparsableYaml());
        }

        Diagnostic UnparsableYaml() => DiagnosticBuilder.ForPosition(positionable).UnparsableYamlType();
    }

    private static Diagnostic? ValidateAliasExpansion(string fileContent, IPositionable positionable)
    {
        // Check expanded size before the deserializer replays alias events into copied nodes.
        var parser = Parser.CreateParser(new StringReader(fileContent), MaxYamlNestingDepth);
        var anchors = new Dictionary<string, (long Cost, int Depth)>(StringComparer.Ordinal);
        var collections = new Stack<(string? Anchor, long Cost, int Depth)>();
        long remainingCost = MaxEstimatedExpandedYamlSize;
        var documentCount = 0;

        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case DocumentStart:
                    if (++documentCount > 1)
                    {
                        return DiagnosticBuilder.ForPosition(positionable).MultiDocumentYamlNotSupported();
                    }

                    anchors.Clear();
                    break;
                case NodeEvent node when node is MappingStart or SequenceStart:
                    collections.Push((node.Anchor, GetNodeCost(node), 1));
                    break;
                case MappingEnd or SequenceEnd:
                    var collection = collections.Pop();
                    CompleteNode(collection.Anchor, collection.Cost, collection.Depth);
                    break;
                case Scalar scalar:
                    CompleteNode(scalar.Anchor, GetNodeCost(scalar) + scalar.Value.Length, 0);
                    break;
                case AnchorAlias alias:
                    if (!anchors.TryGetValue(alias.Value, out var target))
                    {
                        return DiagnosticBuilder.ForPosition(positionable).UnparsableYamlType();
                    }

                    remainingCost -= target.Cost;
                    if (remainingCost < 0 || collections.Count + target.Depth > MaxYamlNestingDepth)
                    {
                        return DiagnosticBuilder.ForPosition(positionable).YamlAliasExpansionLimitExceeded();
                    }

                    CompleteNode(null, target.Cost, target.Depth);
                    break;
            }
        }

        return null;

        void CompleteNode(string? anchor, long cost, int depth)
        {
            if (!string.IsNullOrEmpty(anchor))
            {
                anchors[anchor] = (cost, depth);
            }

            if (collections.TryPop(out var parent))
            {
                collections.Push((parent.Anchor, parent.Cost + cost, Math.Max(parent.Depth, depth + 1)));
            }
        }

        // Charge for both structure and text, including empty nodes and metadata copied with a subtree.
        static long GetNodeCost(NodeEvent node) => 16L + (node.Anchor?.Length ?? 0) + (node.Tag?.Length ?? 0);
    }
}
