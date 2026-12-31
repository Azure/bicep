import sharedConfig from "../../eslint.config.mjs";

// Layer boundaries for this app. See README.md:
//   app -> features, core, ui, utils, devtools | devtools -> features, core, ui, utils
//   features -> core, ui, utils | core -> utils | ui -> utils | utils -> utils
// Structure rules that are not machine-checked decay.
//
// devtools is not a feature: it impersonates the extension host, which is why it is the one module
// allowed to reach into core's and every feature's api.ts. Keeping it a sibling of app makes that
// privilege explicit, so its cross-feature imports are distinguishable from features importing each other.
//
// ALIAS_ONLY_LAYERS exists because "utils" is also a folder name inside features. Matching
// `**/utils/**` would flag a feature's own `../utils/x` import, so that layer is matched through the
// `@/` alias only -- which is how cross-layer imports are written anyway.
const LAYERS = [
  {
    layer: "utils",
    forbids: ["features", "core", "ui", "app", "devtools"],
  },
  {
    layer: "core",
    forbids: ["features", "ui", "app", "devtools"],
  },
  {
    layer: "ui",
    forbids: ["features", "core", "app", "devtools"],
  },
  {
    layer: "features",
    forbids: ["app", "devtools"],
  },
];

const ALIAS_ONLY_LAYERS = new Set(["utils"]);

const layerPatterns = (layer, forbids) =>
  forbids.map((forbidden) => ({
    group: ALIAS_ONLY_LAYERS.has(forbidden)
      ? [`@/${forbidden}`, `@/${forbidden}/**`]
      : [`@/${forbidden}`, `@/${forbidden}/**`, `**/${forbidden}`, `**/${forbidden}/**`],
    message: `"${layer}" must not import from "${forbidden}". See apps/visual-designer/README.md.`,
  }));

const layerBoundaries = LAYERS.map(({ layer, forbids }) => ({
  files: [`src/${layer}/**/*.{ts,tsx}`],
  rules: {
    "no-restricted-imports": ["error", { patterns: layerPatterns(layer, forbids) }],
  },
}));

export default [...sharedConfig, ...layerBoundaries];
