# Native extension resource parenting

Extension types opt in per resource body by declaring a `parent` property whose
type is the serialized `ResourceParentType` from `Azure.Bicep.Types`. No parser
syntax, provider-specific compiler rule, or ARM protocol field is added.

```json
{
  "$type": "ResourceParentType",
  "resourceType": "Example/parents",
  "identifierBindings": {
    "parentKey": "key"
  }
}
```

`resourceType` excludes the API version. Binding keys are top-level provider wire
properties; values are top-level required, readable scalar identifier properties
on the parent. Each source must have a declared identifying expression. Bindings
do not project arbitrary parent state. When a wire property is also declared in
the child schema, its type must accept the identifier type.

Use the existing property flags `Identifier | DeployTimeConstant | WriteOnly`
(28), adding `Required` (29) when the relationship is mandatory. Put this property
on a resource-path-specific body, not a shared entity definition.

```bicep
resource p 'ext:Example/parents@v1' = {
  key: 'parent'
  resource child 'children' = {
    key: 'leaf'
  }
}
```

The equivalent separate declaration uses `parent: p`. Both lower to the ordinary
flat provider properties `{ key: 'leaf', parentKey: 'parent' }`. The compiler omits
`parent`, preserves normal conditions/dependencies, and substitutes parent loop
indices when moving identifier expressions. Known identifiers do not introduce a
`reference()` call. Existing restrictions on nesting declarations inside parent
loops remain in effect.

Opted-in explicit and lexical relationships require the same
namespace/configuration instance and the declared parent type. Invalid
projections, authored wire bindings, and explicit native relationships without
opt-in are errors even when the provider normally warns about schema mismatches.
Historical lexical nesting without the resource-specific marker retains its
previous namespace/fallback behavior and body, with no projected selectors. An
optional opted-in relationship with no parent also emits no projection.

The discriminator is not a universal minimum-CLI-version guarantee. The tested
installed CLI 0.48.1 exits 1 on an archive containing this kind, but older loaders
may handle unavailable types differently. No supported minimum-version field was
found in `TypeSettings`; none is invented here. Providers must still reject
incomplete identity before writes. Reconstructing erased parent relationships in
decompilation is outside this change's scope.
