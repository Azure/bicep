import sharedConfig from "../../eslint.config.mjs";
import storybook from "eslint-plugin-storybook";

export default [
  ...sharedConfig,
  ...storybook.configs["flat/recommended"],
  {
    files: ["src/graph/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-imports": [
        "error",
        {
          paths: [
            {
              name: "@vscode-bicep-ui/messaging",
              message: "The shared graph must not depend on the host protocol.",
            },
          ],
        },
      ],
    },
  },
];
