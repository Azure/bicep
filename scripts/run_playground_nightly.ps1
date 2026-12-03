# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
[CmdletBinding()]
param(
    [string]$RunId,
    [string]$Branch = "main",
    [string]$Repo = "Azure/bicep",
    [ValidateRange(1, 65535)]
    [int]$Port = 8080
)

$ErrorActionPreference = "Stop"

if (!(Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "Please install the GitHub CLI and sign in with 'gh auth login': https://cli.github.com/"
}
if (!(Get-Command npx -ErrorAction SilentlyContinue)) {
    throw "Please install Node.js and npm: https://nodejs.org/"
}

if (!$RunId) {
    $RunId = & gh run list -R $Repo --branch $Branch --workflow build.yml --status success -L 1 --json databaseId -q ".[0].databaseId"
    if (!$?) { throw "Failed to list successful builds." }
    if (!$RunId) {
        throw "Failed to find a successful build to preview."
    }
}

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ([System.IO.Path]::GetRandomFileName())
try {
    & gh run download -R $Repo $RunId -n playground --dir $tmpDir
    if (!$?) { throw "Failed to download the playground artifact." }

    Write-Host "Previewing https://github.com/$Repo/actions/runs/$RunId at http://127.0.0.1:$Port"
    Write-Host "Press Ctrl+C to stop the server and remove the downloaded files."
    & npx --yes http-server $tmpDir -a 127.0.0.1 -p $Port -c-1 -o
    if (!$?) { throw "The playground server failed." }
}
finally {
    if (Test-Path -LiteralPath $tmpDir) {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force
    }
}
