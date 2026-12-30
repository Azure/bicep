# JSON output for Bicep dependency commands

> [!NOTE]
> The [Bicep dependency commands](dependency-commands.md) are experimental and aren't yet available in a released version of the Bicep CLI.

Use `--format json` to inspect individual references and choose an update target in a script. Both commands write JSON to standard output and diagnostics to standard error. Check the exit code even if you receive JSON. A lookup can fail for one dependency while others return usable results.

## Inspect dependencies

```sh
bicep dependency outdated main.bicep --format json
```

Unlike the human-readable tables, the JSON response includes dependencies that are up to date or couldn't be checked. In this example, the module uses a registry alias. The `target` value includes the full registry path, so you don't need to resolve the alias in your script.

```json
{
  "schemaVersion": 1,
  "dependencies": [
    {
      "kind": "artifact",
      "type": "module",
      "name": "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account",
      "versions": [
        {
          "version": "0.14.0",
          "target": "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.0"
        },
        {
          "version": "0.14.3",
          "target": "br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3"
        }
      ],
      "occurrences": [
        {
          "location": { "file": "main.bicep", "line": 1, "column": 12 },
          "reference": "br/public:avm/res/storage/storage-account:0.14.0",
          "version": "0.14.0",
          "status": "checked"
        }
      ]
    }
  ],
  "errors": []
}
```

Both commands return `schemaVersion` (the integer `1` for this format) and an `errors` array. Optional properties are omitted when their values are null. Each item in `dependencies` describes one dependency:

| Property | Description |
| --- | --- |
| `kind` | `artifact` for registry modules and extensions or `compiler` for the compiler version pin. |
| `type` | `module` or `extension` for artifacts. Omitted for `compiler`. |
| `name` | The resolved artifact name or `bicep` for the compiler. |
| `versions` | Available versions, which can include the current or earlier versions. Each item has a `version` string, a `target` string for `--target`, and, when available, a UTC `publishedAt` timestamp such as `2026-02-01T12:00:00Z`. For `compiler`, `target` is the version alone. |
| `occurrences` | References to this dependency in source or configuration files. Local file references lead to other files to check but aren't versioned dependencies themselves. |

Each occurrence has a `location`, the original `reference` string, a `version` string when available, and a `status`. A location contains a `file` path relative to the working directory and one-based `line` and `column` numbers.

`checked` means Bicep checked the reference, not that an update is available. For `error`, inspect the [errors array](#handle-errors). For `unsupported`, use `reason` to determine why Bicep couldn't compare versions:

| `reason` | Meaning |
| --- | --- |
| `non-comparable-tag` | The registry tag doesn't follow strict SemVer. You can still replace a specific tag by using `--from`. |
| `digest-reference` | The registry reference uses a digest instead of a tag. |
| `template-spec` | The reference points to a template spec. |
| `version-range` | The [compiler version requirement](dependency-commands.md#update-an-exact-version-pin) is a range rather than an exact pin. |
| `reference-kind-not-supported` | Bicep can't check this kind of reference, such as a remote reference in a test declaration. |

## Update a dependency

Pass the dependency's `kind` and the selected version's `target` to `dependency update`. To restrict the change to a specific current version, pass that version to `--from`. For example, to update the module in the preceding response:

```sh
bicep dependency update main.bicep --kind artifact --target br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3 --from 0.14.0 --format json
```

The command edits files in place. `changedFiles` lists only the files Bicep successfully replaced, relative to the working directory. Check both `changedFiles` and `errors` even when the command exits with a nonzero code.

- `file-read-failed`: Bicep couldn't read a file while preparing the edits. No files changed, so `changedFiles` is empty.
- `file-write-failed`: Bicep stopped at the first file it couldn't replace. The error's `location` points to the first affected dependency in that file. Earlier replacements remain in `changedFiles` and on disk. Bicep doesn't roll them back or attempt later files.

```json
{
  "schemaVersion": 1,
  "changedFiles": ["main.bicep"],
  "errors": []
}
```

## Handle errors

An exit code of `0` means the command completed without errors. Available updates and unsupported references don't by themselves cause a nonzero exit code.

If the command exits with code `1`, check standard output before you parse it:

- If argument validation fails, for example because you supplied both a file and `--pattern`, the command writes a diagnostic to standard error and no JSON to standard output.
- If the command returns JSON, read `errors` even when `dependencies` contains results. Each error has a `code`, a `message`, and an optional `location`. For example, `target-version-not-found` means the requested update version wasn't found in the registry or release feed.

In this illustrative partial result, the registry lookup succeeded but the CLI release lookup failed. The empty `versions` array for `bicep` doesn't mean the compiler pin is current.

```json
{
  "schemaVersion": 1,
  "dependencies": [
    {
      "kind": "artifact",
      "type": "module",
      "name": "br:contoso.azurecr.io/modules/network",
      "versions": [
        { "version": "1.0.0", "target": "br:contoso.azurecr.io/modules/network:1.0.0" }
      ],
      "occurrences": [
        {
          "location": { "file": "main.bicep", "line": 1, "column": 12 },
          "reference": "br:contoso.azurecr.io/modules/network:1.0.0",
          "version": "1.0.0",
          "status": "checked"
        }
      ]
    },
    {
      "kind": "compiler",
      "name": "bicep",
      "versions": [],
      "occurrences": [
        {
          "location": { "file": "bicepconfig.json", "line": 3, "column": 16 },
          "reference": "0.33.1",
          "version": "0.33.1",
          "status": "error"
        }
      ]
    }
  ],
  "errors": [
    { "code": "compiler-release-lookup-failed", "message": "Bicep CLI releases feed did not return a JSON array." }
  ]
}
```
