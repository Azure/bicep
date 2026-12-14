# Presentation and sharing

[Scenarios](../scenarios.md#understand-and-share) · [Roadmap](../roadmap.md) · [Current export](./canvas-and-navigation.md#c03-export-a-view)

## C04: Present a diagram

Hide editing controls, side panels and incidental hover UI. Keep keyboard navigation, an
optional [legend](./onboarding-and-discoverability.md#h01-read-the-legend) and a clear way to exit.
In deployment preview keep the input label, **Prediction** and any incomplete-result warning.
Escape restores the previous view. Don't discard a draft to enter presentation mode.

![Presenting the four predicted resources without the editor dock. The input, prediction label and exit action remain visible.](./mockups/sharing/present.svg)

## C05: Share the right view

Choose the whole graph, viewport or selection. Preview the crop, theme, background and labels
before saving. Offer an optional static key for marks present in the export, not the interactive
Help panel. Mark omitted endpoints rather than leaving unexplained arrows. Never include tooltips,
drafts or protected values. For a prediction retain its context and uncertainty even when cropped.
Explore vector output alongside the current image export.

![Two separate actions: export a selected dependency with a static key, or save a Networking perspective with a visual note.](./mockups/sharing/views.svg)

**Acceptance:** compare the preview and saved image. The key is included only when requested.
Switch back to the [whole graph](./mockups/sharing/export.svg) without losing selection.

## C06: Save a perspective

Save a named view such as **Networking** with its filters, folds and viewport. Reopen against
current source and report missing nodes. Don't persist evaluated values, source drafts or
deployment inputs in the view. Keep annotations visually distinct from Bicep declarations and
outside exported content unless included explicitly. Decide on user-local versus shared storage
before introducing any workspace files.

**Acceptance:** after a saved node disappears, opening the view reports the missing item and
restores surviving nodes. A note must not attach to a different declaration with the same name.
