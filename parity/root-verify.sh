#!/usr/bin/env bash
# End-to-end root parity gate: reference goldens, Unity candidates,
# then fail-closed grading with the repository's measured exception policy.
# Covers every root corpus fixture NOT in 3d-manifest.tsv (the 3D fixtures are
# graded by 3d-verify.sh with the 3D tolerance/exception policy).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
NODE="${NODE:-node}"
PYTHON="${PYTHON:-python3}"
: "${UNITY:?set UNITY to the Unity editor binary}"
: "${UNITY_PROJECT:?set UNITY_PROJECT to a project embedding com.noisemaker.hlsl}"

MANIFEST="$HERE/programs/manifest.tsv"
EXCEPTIONS="$HERE/programs/exceptions.json"
NM_ROOT_TMP="$(mktemp -d "${TMPDIR:-/tmp}/nm-unity-root.XXXXXX")"
trap 'rm -rf -- "$NM_ROOT_TMP"' EXIT
GOLD="$NM_ROOT_TMP/gold"
CAND="$NM_ROOT_TMP/candidate"
RENDER_MANIFEST="$NM_ROOT_TMP/render.tsv"
UNITY_LOG="$NM_ROOT_TMP/unity.log"
mkdir -p "$GOLD" "$CAND"

cd "$ROOT"
"$NODE" "$HERE/batch-golden.mjs" "$MANIFEST" "$GOLD" \
  --size 256 --time 0.25 --backend webgl2

awk -F '\t' -v root="$ROOT" -v out="$CAND" '
  NF >= 2 && $1 !~ /^#/ {
    dsl = $2
    if (substr(dsl, 1, 1) != "/") dsl = root "/" dsl
    print dsl "\t" out "/" $1 ".png"
    count++
  }
  END { if (count == 0) exit 2 }
' "$MANIFEST" > "$RENDER_MANIFEST"

"$HERE/project-import.sh" "$NM_ROOT_TMP/gi-cache" "$NM_ROOT_TMP/import.log"

"$UNITY" -batchmode -quit -projectPath "$UNITY_PROJECT" -logFile "$UNITY_LOG" \
  -giCustomCacheLocation "$NM_ROOT_TMP/gi-cache" \
  -executeMethod Noisemaker.Hlsl.Editor.NMParityRunner.RenderDslBatchFromCommandLine \
  -nmManifest "$RENDER_MANIFEST" -nmSize 256 -nmTime 0.25

EXPECTED_COUNT="$(wc -l < "$RENDER_MANIFEST" | tr -d ' ')"
if ! grep -Fq "[NMParity] dsl batch done: $EXPECTED_COUNT ok, 0 fail" "$UNITY_LOG"; then
  tail -80 "$UNITY_LOG" >&2
  echo "Unity root batch did not render the exact manifest successfully" >&2
  exit 1
fi

"$PYTHON" "$HERE/batch-compare.py" "$GOLD" "$CAND" \
  --out "$NM_ROOT_TMP/report.json" \
  --tolerance 1 --ssim-min 0.9999 \
  --manifest "$MANIFEST" --exceptions "$EXCEPTIONS"
