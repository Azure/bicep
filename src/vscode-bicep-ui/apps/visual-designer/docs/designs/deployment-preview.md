# Previewing a template with parameters

The template graph shows declarations. [#17614](https://github.com/Azure/bicep/issues/17614)
asks what those declarations produce for a particular set of inputs. A read-only preview
could answer that question without deploying anything.

## One declaration, two sites

Imagine a template with an App Service plan, a loop that creates `siteCount` sites and a
workspace guarded by `includeLogs`. An author changes only `prod.bicepparam`:

```diff
-param siteCount = 1
-param includeLogs = false
-param skuName = 'B1'
+param siteCount = 2
+param includeLogs = true
+param skuName = 'P1v3'
```

The template graph hasn't changed. A preview based on a Bicep snapshot could show
`shop-web-1`, `shop-web-2` and the workspace, with `P1v3` on `shop-plan`. Selecting
either site could lead back to the same loop if source information is available.

## What can the preview tell us?

The parameters file and deployment scope matter. A placeholder subscription or a value
that couldn't be evaluated should be visible as such. A snapshot predicts resources;
it doesn't tell us what's running in Azure or whether a deployment will succeed.

Would authors rather see only the predicted instances, or keep the declarations nearby
to explain why a resource appeared or disappeared?

[Review the same example in Git](./change-review.md) | [More visual designer ideas](../ideas.md)
