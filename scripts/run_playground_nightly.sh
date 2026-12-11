#!/bin/bash
# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
set -e

while [ $# -gt 0 ]; do
  case "$1" in
    --run-id)  runId="${2}"; shift;;
    --branch)  branch="${2}"; shift;;
    --repo)    repo="${2}"; shift;;
    --port)    port="${2}"; shift;;
    *)         echo "Unrecognized argument \"${1}\"."; exit 1;;
  esac
  shift
done

if ! command -v gh > /dev/null; then
  echo "Please install the GitHub CLI: https://cli.github.com/"; exit 1;
fi
if ! command -v npx > /dev/null; then
  echo "Please install Node.js and npm: https://nodejs.org/"; exit 1;
fi

# Fetch
if [ -z "$port" ]; then
  port=8080
fi
if [ -z "$repo" ]; then
  repo="Azure/bicep"
fi
if [ -z "$branch" ]; then
  branch=main
fi
if [ -z "$runId" ]; then
  runId=$(gh run list -R $repo --branch $branch --workflow build --status success -L 1 --json databaseId -q ".[0].databaseId")
  if [ -z "$runId" ]; then
    echo "Failed to find a successful build to preview"; exit 1;
  fi
fi
tmpDir=$(mktemp -d)
gh run download -R $repo $runId -n "playground" --dir $tmpDir

# Run
echo "Previewing https://github.com/$repo/actions/runs/$runId at http://127.0.0.1:$port"
echo "Press Ctrl+C to stop the server."
npx --yes http-server "$tmpDir" -a 127.0.0.1 -p "$port" -c-1 -o

# Cleanup
rm -Rf $tmpDir
