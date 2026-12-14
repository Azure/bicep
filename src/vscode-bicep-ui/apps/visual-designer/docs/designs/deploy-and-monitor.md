# Deploy and monitor

[Scenarios](../scenarios.md#deploy-and-monitor) · [Roadmap](../roadmap.md#should-the-designer-and-deploy-pane-share-a-workspace) · [Change review](./change-review.md)

**Open question:** Would a shared workspace help authors get from a template to a running
deployment, or would linking the designer and [Deploy pane](../../../deploy-pane/src/components/App.tsx)
be enough? Try the following workflow with separate views first. Keep both entry points:
reading a template or a snapshot diff works offline, and deploying doesn't require opening a graph.

## L01: Review a deployment plan

Run What-If from the Deploy pane for `prod.bicepparam` in `rg-shop`. Open the same result in
[Review](./change-review.md#v08-review-deployment-what-if), inspect `shop-plan`, then return to the
deployment form. The chosen target, parameter overrides and original result should still be there.
Switching views never starts another Azure operation.

Keep the result type visible. A local snapshot predicts resources, Deployment What-If predicts
changes against Azure, and [Deployment Stacks What-If](./change-review.md#v09-review-deployment-stacks-what-if)
also describes changes in stack management. None reports what actually deployed.

## L02: Deploy with reviewed inputs

Try sharing scope and parameter selection between Preview and the Deploy pane. Show the actual
Azure target and effective inputs before validation or deployment. Never treat placeholder scope
values or a saved snapshot as deployment inputs. Keep protected values out of the graph.

If the template, parameters or target change after review, mark the result stale and offer to
run What-If again. For example, switching from `rg-shop` to `rg-dev` must not present the production
result as a review of development. Validation and deployment each require an explicit action.

## L03: Follow a deployment

Show progress for the selected deployment using its operations, not predictions. Keep a table
available for large deployments and operations with no matching node. Where identities match,
selecting a failed operation should reveal the same resource on the graph and its Azure error.
Offer source navigation only when the declaration is known.

**Decision to test:** can someone inspect a change, deploy and investigate a failure without
reselecting inputs or losing track of the target? Compare linked views with a shared workspace
on that task, and check that neither slows down opening a template or deploying directly.
