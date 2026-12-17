#!/usr/bin/env bash
set -euo pipefail

: "${UNITY:?set UNITY to the Unity editor binary}"
: "${UNITY_PROJECT:?set UNITY_PROJECT to a project embedding com.noisemaker.hlsl}"
GI_CACHE="${1:?usage: project-import.sh <gi-cache-dir> [log-file]}"
LOG="${2:-/dev/null}"

mkdir -p "$GI_CACHE"
start=$SECONDS
"$UNITY" -batchmode -nographics -quit -projectPath "$UNITY_PROJECT" \
  -logFile "$LOG" -giCustomCacheLocation "$GI_CACHE"
echo "[NMImport] project import seconds: $((SECONDS - start))"
