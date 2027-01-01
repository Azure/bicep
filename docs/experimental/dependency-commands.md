# Bicep dependency commands

> [!NOTE]
> The `dependency` commands are experimental and aren't yet available in a released version of the Bicep CLI. They don't require a feature flag.

Use `bicep dependency` to check for newer versions of registry modules, extensions, and the Bicep compiler version specified in your configuration. You can then update one dependency at a time.

## `dependency outdated`

Check a Bicep file and the local files it references without changing them:

```sh
bicep dependency outdated main.bicep
```

By default, the command checks both kinds of dependencies. Use `--kind artifact` to check only registry modules and extensions, or `--kind compiler` to check only `bicep.version` in the effective configuration.

The default `human` format lists available updates in separate tables for artifacts and compiler versions. Each row shows the source file, line and column, dependency name, current version, and latest applicable version. For a stable version, Bicep suggests only stable releases. For a prerelease, it also considers newer prereleases.

If all references are unsupported and there are no errors, Bicep reports how many it couldn't check. Use `--format json` to see why.

To process multiple files with either command, use `--pattern` instead of an input file. Quote each pattern so your shell doesn't expand it. Both `--pattern` and `--exclude` ignore case on Windows and match case on Linux and macOS. For example, this command checks two folders and excludes one file from the results:

```sh
bicep dependency outdated --pattern './infra/*.bicep' --pattern './apps/*.bicep' --exclude 'infra/legacy.bicep' --format json
```

## `dependency update`

Use `--kind` and `--target` to select the dependency and version to write **in place**. Both options are required. You can copy the `target` value from the `versions` array in the [JSON output](dependency-json.md) of `dependency outdated`. Bicep checks that the target exists in the registry or CLI release feed before editing files.

For `artifact`, specify the registry reference and tag (`<name>:<version>`). For example, update only storage account module references at `0.6.0` to `0.14.3`:

```sh
bicep dependency update main.bicep --kind artifact --target br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.14.3 --from 0.6.0
```

For `compiler`, specify a published `major.minor.patch` version without prerelease or build metadata. This example updates existing [compiler version pins](#update-an-exact-version-pin), not the installed CLI:

```sh
bicep dependency update --pattern './*.bicep' --kind compiler --target 0.34.44 --format json
```

The versions in these examples illustrate the syntax. Choose a target that's compatible with your files.

Without `--from`, Bicep updates only versions older than the target. For artifacts, both tags must follow semantic versioning (SemVer) for Bicep to compare them. With `--from`, Bicep replaces only matching versions, even if the target is older. You can also use `--from` to replace a specific registry tag that doesn't follow SemVer. If no matching reference needs a change, the command returns an error.

If Bicep can't read a file while preparing the edits (`file-read-failed`), it leaves all files unchanged. Once writing starts, Bicep replaces one file at a time. On the first write failure (`file-write-failed`), it stops and exits with a nonzero code. It doesn't roll back earlier replacements or try the remaining files. The default output lists completed updates on standard output and reports the error on standard error.

Review the changes even if the command fails. A module or extension can be referenced in multiple files, and an extension or compiler version can be declared in a shared configuration file.

## Update an exact version pin

Use `bicep dependency outdated main.bicep --kind compiler` to check the exact versions required by `main.bicep` and its local dependencies.

`bicep dependency update` with `--kind compiler` edits the configuration file that declares each matching `bicep.version` value. If a file inherits the setting, the update changes the shared configuration and can affect other projects that inherit it. The command doesn't add missing pins or install a different compiler.

`outdated` reports version ranges as unsupported in JSON output. If the update includes a range, it fails rather than replacing the range with an exact version. Use `--from` with an exact version to select only matching pins, or `--exclude` to skip the configuration file that declares the range.

## Options for both dependency commands

| Option | Description |
| --- | --- |
| `<input-file>` or `--pattern <glob>` | Specify one existing `.bicep` or `.bicepparam` file or one or more quoted patterns, not both. Repeat `--pattern` for each glob. Bicep checks overlapping matches once and returns an error if the patterns match no files. |
| `--exclude <glob>` | Exclude matching files from results or edits. Repeat for each glob. Match paths relative to the working directory, using `/` as the separator. Bicep still follows local references in excluded files. |
| `--config <path>` | Use a specific configuration file instead of automatic discovery. |
| `--format <human\|json>` | Show tables or a summary of edits (`human`, the default), or return [structured JSON](dependency-json.md) for automation. |
