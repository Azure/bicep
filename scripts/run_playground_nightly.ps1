# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
[cmdletbinding()]
param(
   [string]$RunId,
   [string]$Branch,
   [string]$Repo,
   [string]$Port
)

$ErrorActionPreference="Stop"

if ((Get-Command "gh" -ErrorAction SilentlyContinue) -eq $null) {
    throw "Please install the GitHub CLI: https://cli.github.com/"
}
if ((Get-Command "npx" -ErrorAction SilentlyContinue) -eq $null) {
    throw "Please install Node.js and npm: https://nodejs.org/"
}

# Fetch
if (!$Port) {
  $Port = "8080"
}
if (!$Repo) {
  $Repo = "Azure/bicep"
}
if (!$Branch) {
  $Branch = "main"
}
if (!$RunId) {
  $RunId = & gh run list -R $Repo --branch $Branch --workflow build --status success -L 1 --json databaseId -q ".[0].databaseId"; if(!$?) { throw }
  if (!$RunId) {
    throw "Failed to find a successful build to preview"
  }
}
$tmpDir = [System.IO.Path]::combine([System.IO.Path]::GetTempPath(), [System.IO.Path]::GetRandomFileName())
& gh run download -R $Repo $RunId -n "playground" --dir $tmpDir; if(!$?) { throw }

# Run
echo "Previewing https://github.com/$Repo/actions/runs/$RunId at http://127.0.0.1:$Port"
echo "Press Ctrl+C to stop the server."
& npx --yes http-server $tmpDir -a 127.0.0.1 -p $Port -c-1 -o; if(!$?) { throw }

# Cleanup
Remove-Item $tmpDir -Recurse
