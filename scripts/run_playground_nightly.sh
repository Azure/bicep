#!/bin/bash
# Copyright (c) Microsoft Corporation.
# Licensed under the MIT License.
set -euo pipefail

runId=""
branch="main"
repo="Azure/bicep"
port="8080"

while [ $# -gt 0 ]; do
  case "$1" in
    --run-id|--branch|--repo|--port)
      if [ $# -lt 2 ] || [ -z "$2" ] || [[ "$2" == --* ]]; then
        echo "Missing value for $1." >&2
        exit 1
      fi
      case "$1" in
        --run-id) runId="$2";;
        --branch) branch="$2";;
        --repo) repo="$2";;
        --port) port="$2";;
      esac
      shift 2
      ;;
    *)
      echo "Unrecognized argument \"$1\". Usage: $0 [--run-id ID] [--branch BRANCH] [--repo OWNER/REPO] [--port PORT]" >&2
      exit 1
      ;;
  esac
done

if ! [[ "$port" =~ ^[0-9]{1,5}$ ]] || [ "$port" -lt 1 ] || [ "$port" -gt 65535 ]; then
  echo "Port must be a number between 1 and 65535." >&2
  exit 1
fi

if ! command -v gh > /dev/null; then
  echo "Please install the GitHub CLI and sign in with 'gh auth login': https://cli.github.com/" >&2
  exit 1
fi
if ! command -v npx > /dev/null; then
  echo "Please install Node.js and npm: https://nodejs.org/" >&2
  exit 1
fi

if [ -z "$runId" ]; then
  runId=$(gh run list -R "$repo" --branch "$branch" --workflow build.yml --status success -L 1 --json databaseId -q ".[0].databaseId")
  if [ -z "$runId" ]; then
    echo "Failed to find a successful build to preview." >&2
    exit 1
  fi
fi

tmpDir=$(mktemp -d)
trap 'rm -rf -- "$tmpDir"' EXIT
gh run download -R "$repo" "$runId" -n playground --dir "$tmpDir"

echo "Previewing https://github.com/$repo/actions/runs/$runId at http://127.0.0.1:$port"
echo "Press Ctrl+C to stop the server and remove the downloaded files."
npx --yes http-server "$tmpDir" -a 127.0.0.1 -p "$port" -c-1 -o
