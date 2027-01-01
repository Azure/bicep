// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;

namespace Bicep.Core.TypeSystem.Types;

/// <summary>
/// The location at which a property of a user-defined type was declared.
/// </summary>
/// <param name="SourceFile">The file containing the declaration, which may not be the file in which the type is used.</param>
/// <param name="Name">The syntax for the property name, or for the asterisk of an additional properties declaration.</param>
public record TypePropertyDeclaration(BicepSourceFile SourceFile, SyntaxBase Name);
