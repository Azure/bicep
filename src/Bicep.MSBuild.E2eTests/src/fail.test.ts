// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { describe, expect, it } from "vitest";
import * as asserts from "./asserts";
import { Example } from "./example";

describe("msbuild", () => {
  it.each([true, false])("build failures should produce expected diagnostics (BicepBatchCompilation=%s)", (useRpc) => {
    const example = new Example("fail");
    example.cleanProjectDir();

    const result = example.build(false, [`/p:BicepBatchCompilation=${useRpc}`]);

    expect(result.status).not.toBe(0);

    asserts.expectLinesInLog(result.stdout, [
      "1 Warning(s)",
      "3 Error(s)",
      'fail.bicep(3,10): error BCP035: The specified "resource" declaration is missing the following required properties: "location", "name".',
      'fail.bicep(4,3): error BCP037: The property "wrong" is not allowed on objects of type "Microsoft.Resources/resourceGroups". Permissible properties include "asserts", "dependsOn", "location", "managedBy", "name", "properties", "tags".',
      "fail.bicep(7,1): error BCP007: This declaration type is not recognized. Specify a metadata, parameter, variable, resource, or output declaration.",
    ]);
  });
});
