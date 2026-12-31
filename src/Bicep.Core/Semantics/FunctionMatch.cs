// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Semantics;

public readonly record struct FunctionMatch(FunctionOverload Overload, FunctionResult Result);
