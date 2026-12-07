#!/usr/bin/env node
// build-legacy-1x.mjs — Build or verify immutable content-addressed legacy 1.x
// effect definitions, archived GLSL sources, and frozen native Unity HLSL
// shader assets under:
//   unity/com.noisemaker.hlsl/Legacy1x/
//   unity/com.noisemaker.hlsl/Shaders/Legacy1x/
//
// Usage:
//   node tools/build-legacy-1x.mjs [--ref-repo <path>] [--freeze-shaders] [--check]

import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = resolve(__dirname, '..')
const PKG_ROOT = join(REPO_ROOT, 'unity', 'com.noisemaker.hlsl')
const OUT_DIR = join(PKG_ROOT, 'Legacy1x')
const LEGACY_SHADERS_DIR = join(PKG_ROOT, 'Shaders', 'Legacy1x')
const ROLLING_SHADERS_DIR = join(PKG_ROOT, 'Shaders', 'Effects')
const ROLLING_INCLUDE_DIR = join(PKG_ROOT, 'Shaders', 'Include')

const EDITIONS = [
  { version: '1.5.48', tag: 'v1.5.48', revision: '8fe30fe6729f520fbb06951d0df7c2b86c2583c2' },
  { version: '1.0.359', tag: 'v1.0.359', revision: 'bd38cd7f91caab0914711022da72b24526640a16' },
  { version: '1.0.353', tag: 'v1.0.353', revision: '7c1ec2270057f89981b336aebad505fad351bc63' },
]

const LINE_MAP = {
  '1': '1.5.48',
  '1.5': '1.5.48',
  '1.5.48': '1.5.48',
  '1.0': '1.0.359',
  '1.0.359': '1.0.359',
  '1.0.353': '1.0.353',
}

// Per-edition overrides whose native HLSL implementation diverges from the frozen
// 1.0.359 common shader snapshot. Every other 1.x effect resolves to its immutable
// asset under Shaders/Legacy1x/common/<ns>/ (never rolling Shaders/Effects/).
const EDITION_SHADER_OVERRIDES = {
  '1.0.353': {
    'points/heightGrid': '1.0.353',
    'render/renderLandscape3d': '1.0.353',
    'synth3d/heightmap3d': '1.0.353',
  },
  '1.5.48': {
    'render/renderLandscape3d': '1.5.48',
  },
}

const NAMESPACES = [
  'classicNoisedeck', 'filter', 'filter3d',
  'mixer', 'points', 'render', 'synth', 'synth3d',
]

function sha256Hex (data) {
  return createHash('sha256').update(data).digest('hex')
}

function deterministicGuid (seed) {
  return sha256Hex(`noisemaker-for-unity-legacy1x-meta:${seed}`).slice(0, 32)
}

function folderMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function textAssetMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nTextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function shaderMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nShaderImporter:\n  externalObjects: {}\n  defaultTextures: []\n  nonModifiableTextures: []\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function hlslMeta (seed) {
  return `fileFormatVersion: 2\nguid: ${deterministicGuid(seed)}\nShaderIncludeImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`
}

function projectGlobal (spec) {
  const out = {}
  if (spec.type !== undefined) out.type = spec.type
  if (spec.default !== undefined) out.default = spec.default
  if (spec.uniform !== undefined) out.uniform = spec.uniform
  if (spec.enum !== undefined) out.enum = spec.enum
  if (spec.enumPath !== undefined) out.enumPath = spec.enumPath
  if (spec.define !== undefined) out.define = spec.define
  if (spec.min !== undefined) out.min = spec.min
  if (spec.max !== undefined) out.max = spec.max
  if (spec.zero !== undefined) out.zero = spec.zero
  if (spec.choices !== undefined) out.choices = spec.choices
  if (spec.colorModeUniform !== undefined) out.colorModeUniform = spec.colorModeUniform
  if (spec.unset !== undefined) out.unset = spec.unset
  if (spec.displayOrder !== undefined) out.displayOrder = spec.displayOrder
  return out
}

function projectGlobals (globals) {
  if (!globals) return {}
  const out = {}
  for (const [k, v] of Object.entries(globals)) out[k] = projectGlobal(v)
  return out
}

function projectPass (pass) {
  const out = { name: pass.name, program: pass.program }
  out.inputs = pass.inputs || {}
  if (pass.uniforms !== undefined) out.uniforms = pass.uniforms
  out.outputs = pass.outputs || {}
  if (pass.viewport !== undefined) out.viewport = pass.viewport
  if (pass.samplerTypes !== undefined) out.samplerTypes = pass.samplerTypes
  if (pass.drawMode !== undefined) out.drawMode = pass.drawMode
  if (pass.drawBuffers !== undefined) out.drawBuffers = pass.drawBuffers
  if (pass.count !== undefined) out.count = pass.count
  if (pass.countUniform !== undefined) out.countUniform = pass.countUniform
  if (pass.repeat !== undefined) out.repeat = pass.repeat
  if (pass.blend !== undefined) out.blend = pass.blend
  if (pass.clear !== undefined) out.clear = pass.clear
  if (pass.type !== undefined) out.type = pass.type
  if (pass.entryPoint !== undefined) out.entryPoint = pass.entryPoint
  if (pass.conditions !== undefined) out.conditions = pass.conditions
  if (pass.defines !== undefined) out.defines = pass.defines
  return out
}

function projectDefinition (instance, namespace, dirName) {
  const func = instance.func || dirName
  const def = {
    name: instance.name || func,
    namespace: instance.namespace || namespace,
    func,
  }
  if (instance.description) def.description = instance.description
  if (Array.isArray(instance.tags)) def.tags = instance.tags
  if (typeof instance.starter === 'boolean') def.starter = instance.starter
  def.globals = projectGlobals(instance.globals)
  def.passes = (instance.passes || []).map(projectPass)
  if (instance.textures && Object.keys(instance.textures).length > 0) def.textures = instance.textures
  if (instance.textures3d && Object.keys(instance.textures3d).length > 0) def.textures3d = instance.textures3d
  if (instance.externalTexture) def.externalTexture = instance.externalTexture
  if (instance.outputTex) def.outputTex = instance.outputTex
  if (instance.outputTex3d) def.outputTex3d = instance.outputTex3d
  if (instance.outputGeo) def.outputGeo = instance.outputGeo
  if (instance.outputXyz) def.outputXyz = instance.outputXyz
  if (instance.outputVel) def.outputVel = instance.outputVel
  if (instance.outputRgba) def.outputRgba = instance.outputRgba
  if (instance.paramAliases && Object.keys(instance.paramAliases).length > 0) def.paramAliases = instance.paramAliases
  if (instance.hidden) def.hidden = true
  if (instance.deprecatedBy) def.deprecatedBy = instance.deprecatedBy
  return def
}

function walkFiles (root) {
  const files = []
  function rec (dir) {
    for (const entry of readdirSync(dir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const full = join(dir, entry.name)
      if (entry.isDirectory()) rec(full)
      else if (entry.isFile()) files.push(full)
    }
  }
  rec(root)
  return files
}

function writeWithMeta (filePath, content, metaContent) {
  mkdirSync(dirname(filePath), { recursive: true })
  writeFileSync(filePath, content, 'utf8')
  writeFileSync(filePath + '.meta', metaContent, 'utf8')
}

function ensureDirWithMeta (dirPath, seed) {
  mkdirSync(dirPath, { recursive: true })
  writeFileSync(dirPath + '.meta', folderMeta(seed), 'utf8')
}

function make10353HeightGridHlsl (baseHlsl) {
  return baseHlsl
    .replace('    float gridDepth = gridScale * aspectInv;\n', '')
    .replace('(0.5 - uv.y) * gridDepth, 1.0);', '(0.5 - uv.y) * gridScale, 1.0);')
}

function make10353Heightmap3dHlsl (baseHlsl) {
  const startMarker = 'int2 hm3d_terrainSpan()'
  const endMarker = 'float hm3d_density(int3 p)'
  const s = baseHlsl.indexOf(startMarker)
  const e = baseHlsl.indexOf(endMarker)
  if (s < 0 || e < 0) throw new Error('Unexpected Heightmap3d.hlsl shape')
  const replacement = `int2 hm3d_imageTexel(int2 column, int2 size)
{
    int2 image = int2(column.x, volumeSize - 1 - column.y);
    return clamp(((image * 2 + 1) * size) / (volumeSize * 2),
        int2(0, 0), size - int2(1, 1));
}

float hm3d_columnHeight(int2 column)
{
    uint hw, hh;
    heightTex.GetDimensions(hw, hh);
    float3 rgb = heightTex.Load(int3(hm3d_imageTexel(column, int2((int)hw, (int)hh)), 0)).rgb;
    float luminance = dot(rgb, float3(0.2126, 0.7152, 0.0722));
    return floor(clamp(luminance * heightScale + baseHeight, 0.0, 1.0) * (float)volumeSize + 0.5);
}

`
  return baseHlsl.slice(0, s) + replacement + baseHlsl.slice(e)
}

function make10353RenderLandscape3dHlsl (baseHlsl) {
  return baseHlsl
    .replace(
      'float3 worldNormal = land_forwardRotation(land_exposedFace(cell, crossed, stepDir, normal));',
      'float3 worldNormal = land_forwardRotation(normal);'
    )
    .replace(
      '            normal = land_exposedFace(cell, crossed, int3(-1, -1, -1), normal);\n',
      ''
    )
}

function make1548RenderLandscape3dHlsl (baseHlsl) {
  const marker = 'Land_FragmentOutput frag_render(NMVaryings i)'
  const idx = baseHlsl.indexOf(marker)
  if (idx < 0) throw new Error('Unexpected RenderLandscape3d.hlsl shape')
  const helpers = `float land_pin(float x)
{
    float bound = 1e30 * resolution.x;
    return min(max(x, -bound), bound);
}

float3 land_pin3(float3 v)
{
    float3 bound = (float3)(1e30 * resolution.x);
    return min(max(v, -bound), bound);
}

float land_productError(float a, float b, float p)
{
    float sa = land_pin(4097.0 * a);
    float ah = land_pin(sa - land_pin(sa - a));
    float al = a - ah;
    float sb = land_pin(4097.0 * b);
    float bh = land_pin(sb - land_pin(sb - b));
    float bl = b - bh;
    return land_pin(land_pin(land_pin(land_pin(ah * bh) - p) + land_pin(ah * bl)) + land_pin(al * bh)) + land_pin(al * bl);
}

float land_divRound(float a, float b)
{
    float q = land_pin(a / b);
    float p = land_pin(q * b);
    float r = land_pin(land_pin(a - p) - land_productError(q, b, p));
    return land_pin(q + land_pin(r / b));
}

`
  const body = `Land_FragmentOutput frag_render(NMVaryings i)
{
    Land_FragmentOutput o;
    o.color = float4(bgColor * bgAlpha, bgAlpha);
    o.geoOut = float4(0.5, 0.5, 1.0, 1.0);
    float2 fullRes = (fullResolution.x > 0.0) ? fullResolution : resolution;
    float2 fragCoord = NM_FragCoord(i);
    float2 uv = (fragCoord + tileOffset - fullRes * 0.5) / fullRes.y;

    if (VIEW_MODE == 2)
    {
        LandscapeOutput persp = land_renderPerspective(uv);
        o.color = persp.fragColor;
        o.geoOut = persp.geoOut;
        return o;
    }

    float size = (float)volumeSize;
    if (FILTERING == 0)
    {
        float aspectIso = fullRes.x / fullRes.y;
        float spanIso = max(1.6329931619, 1.4142135624 / aspectIso) * size * 1.08 / max(zoom, 0.001);
        float3 rightIso = float3(0.7071067812, 0.0, -0.7071067812);
        float3 upIso = float3(-0.4082482905, 0.8164965809, -0.4082482905);
        float3 originIso = (float3)(size * 2.5) + rightIso * (uv.x + panX) * spanIso + upIso * (uv.y + panY) * spanIso;

        float3 nearTIso = originIso - size;
        float enterIso = max(max(nearTIso.x, nearTIso.y), nearTIso.z);
        float leaveIso = min(min(originIso.x, originIso.y), originIso.z);
        if (enterIso >= leaveIso) { return o; }
        float distanceIso = max(enterIso, 0.0);
        float3 normalIso = float3(0.0, 0.0, 1.0);
        if (nearTIso.y >= nearTIso.x && nearTIso.y >= nearTIso.z) { normalIso = float3(0.0, 1.0, 0.0); }
        else if (nearTIso.x >= nearTIso.z) { normalIso = float3(1.0, 0.0, 0.0); }
        Land_IsoHit hit = land_traceIsosurface(originIso, float3(-1.0, -1.0, -1.0), distanceIso, leaveIso);
        if (hit.distance < 0.0) return o;
        float3 p = hit.position;
        if (hit.distance > distanceIso) normalIso = land_isosurfaceNormal(p, normalIso);
        o.color = float4(land_lighting(land_sampleAtlasCoords(volumeCache, hit.coords, true).rgb, normalIso, float3(0.5773502692, 0.5773502692, 0.5773502692)), 1.0);
        o.geoOut = float4(normalIso * 0.5 + 0.5, clamp(hit.distance / (size * 4.0), 0.0, 1.0));
        return o;
    }

    float fitHeight = asfloat(0x3fd105ecu);
    float fitWidth = asfloat(0x3fb504f3u);
    float margin = asfloat(0x3f8a3d71u);
    float minZoom = asfloat(0x3a83126fu);
    float rightAxis = asfloat(0x3f3504f3u);
    float upXZ = asfloat(0xbed105ecu);
    float upY = asfloat(0x3f5105ecu);
    float eps = asfloat(0x38d1b717u);
    float3 isoRight = float3(rightAxis, 0.0, -rightAxis);
    float3 isoUp = float3(upXZ, upY, upXZ);
    float ux = land_divRound(land_pin(land_pin(fragCoord.x + tileOffset.x) - land_pin(fullRes.x * 0.5)), fullRes.y);
    float uy = land_divRound(land_pin(land_pin(fragCoord.y + tileOffset.y) - land_pin(fullRes.y * 0.5)), fullRes.y);
    float aspect = land_divRound(fullRes.x, fullRes.y);
    float baseFit = max(fitHeight, land_divRound(fitWidth, aspect));
    float span = land_divRound(land_pin(land_pin(baseFit * size) * margin), max(zoom, minZoom));
    float px = land_pin(ux + panX);
    float py = land_pin(uy + panY);
    float3 baseOrigin = (float3)land_pin(size * 2.5);
    float3 rightOffset = land_pin3(land_pin3(isoRight * px) * span);
    float3 upOffset = land_pin3(land_pin3(isoUp * py) * span);
    float3 origin = land_pin3(land_pin3(baseOrigin + rightOffset) + upOffset);

    float3 nearT = land_pin3(origin - (float3)size);
    float enter = max(max(nearT.x, nearT.y), nearT.z);
    float leave = min(min(origin.x, origin.y), origin.z);
    if (enter >= leave) { return o; }
    float distance = max(enter, 0.0);
    int3 cell = clamp((int3)floor(land_pin3(origin - (float3)land_pin(distance + eps))), int3(0, 0, 0), (int3)(volumeSize - 1));
    float3 nextT = land_pin3(origin - (float3)cell);
    float3 normal = float3(0.0, 0.0, 1.0);
    if (nearT.y >= nearT.x && nearT.y >= nearT.z) { normal = float3(0.0, 1.0, 0.0); }
    else if (nearT.x >= nearT.z) { normal = float3(1.0, 0.0, 0.0); }

    bool3 crossed = bool3(false, false, false);
    [loop]
    for (int step = 0; step < volumeSize * 3; step++)
    {
        if (any(cell < int3(0, 0, 0)) || distance >= leave) { break; }
        int2 atlas = land_atlasTexel(cell);
        float density = analyticalGeo.Load(int3(atlas, 0)).a;
        if (density > 0.0 && density >= threshold)
        {
            normal = land_exposedFace(cell, crossed, int3(-1, -1, -1), normal);
            float3 color = volumeCache.Load(int3(atlas, 0)).rgb;
            o.color = float4(land_lighting(color, normal, float3(0.5773502692, 0.5773502692, 0.5773502692)), 1.0);
            o.geoOut = float4(normal * 0.5 + 0.5, clamp(distance / (size * 4.0), 0.0, 1.0));
            return o;
        }
        distance = min(min(nextT.x, nextT.y), nextT.z);
        crossed = nextT <= distance;
        if (crossed.y) { normal = float3(0.0, 1.0, 0.0); }
        else if (crossed.x) { normal = float3(1.0, 0.0, 0.0); }
        else { normal = float3(0.0, 0.0, 1.0); }
        cell -= (int3)crossed;
        nextT = land_pin3(nextT + (float3)crossed);
    }
    return o;
}

#endif // NM_EFFECT_RENDERLANDSCAPE3D_INCLUDED
`
  return baseHlsl.slice(0, idx) + helpers + body
}

function freezeNativeShaders () {
  ensureDirWithMeta(LEGACY_SHADERS_DIR, 'Shaders/Legacy1x')
  const includeDest = join(LEGACY_SHADERS_DIR, 'Include')
  ensureDirWithMeta(includeDest, 'Shaders/Legacy1x/Include')
  for (const fname of readdirSync(ROLLING_INCLUDE_DIR).sort()) {
    if (!fname.endsWith('.hlsl')) continue
    const src = readFileSync(join(ROLLING_INCLUDE_DIR, fname), 'utf8')
    writeWithMeta(join(includeDest, fname), src, hlslMeta(`Shaders/Legacy1x/Include/${fname}`))
  }

  const commonDir = join(LEGACY_SHADERS_DIR, 'common')
  ensureDirWithMeta(commonDir, 'Shaders/Legacy1x/common')
  for (const ns of NAMESPACES) {
    const srcNs = join(ROLLING_SHADERS_DIR, ns)
    if (!existsSync(srcNs)) continue
    const dstNs = join(commonDir, ns)
    ensureDirWithMeta(dstNs, `Shaders/Legacy1x/common/${ns}`)
    for (const fname of readdirSync(srcNs).sort()) {
      const full = join(srcNs, fname)
      if (!statSync(full).isFile()) continue
      if (fname.endsWith('.shader')) {
        const raw = readFileSync(full, 'utf8')
        const rewritten = raw.replace(/^Shader\s+"Noisemaker\/([^"]+)"/m, 'Shader "Noisemaker/Legacy1x/common/$1"')
        if (rewritten === raw) throw new Error(`Failed to rewrite Shader header in ${full}`)
        writeWithMeta(join(dstNs, fname), rewritten, shaderMeta(`Shaders/Legacy1x/common/${ns}/${fname}`))
      } else if (fname.endsWith('.hlsl')) {
        const raw = readFileSync(full, 'utf8')
        writeWithMeta(join(dstNs, fname), raw, hlslMeta(`Shaders/Legacy1x/common/${ns}/${fname}`))
      }
    }
  }

  // Build edition-specific override assets for 1.0.353 (3 shaders) and 1.5.48 (1 shader).
  const overrides = [
    {
      bucket: '1.0.353', ns: 'points', base: 'HeightGrid',
      transformHlsl: make10353HeightGridHlsl,
    },
    {
      bucket: '1.0.353', ns: 'synth3d', base: 'Heightmap3d',
      transformHlsl: make10353Heightmap3dHlsl,
    },
    {
      bucket: '1.0.353', ns: 'render', base: 'RenderLandscape3d',
      transformHlsl: make10353RenderLandscape3dHlsl,
    },
    {
      bucket: '1.5.48', ns: 'render', base: 'RenderLandscape3d',
      transformHlsl: make1548RenderLandscape3dHlsl,
    },
  ]

  for (const ov of overrides) {
    const bucketDir = join(LEGACY_SHADERS_DIR, ov.bucket)
    ensureDirWithMeta(bucketDir, `Shaders/Legacy1x/${ov.bucket}`)
    const nsDir = join(bucketDir, ov.ns)
    ensureDirWithMeta(nsDir, `Shaders/Legacy1x/${ov.bucket}/${ov.ns}`)
    const commonShader = readFileSync(join(commonDir, ov.ns, `${ov.base}.shader`), 'utf8')
    const commonHlsl = readFileSync(join(commonDir, ov.ns, `${ov.base}.hlsl`), 'utf8')
    const ovShader = commonShader.replace(
      /^Shader\s+"Noisemaker\/Legacy1x\/common\/([^"]+)"/m,
      `Shader "Noisemaker/Legacy1x/${ov.bucket}/$1"`
    )
    const ovHlsl = ov.transformHlsl(commonHlsl)
    if (ovHlsl === commonHlsl) throw new Error(`Override transform was a no-op for ${ov.bucket}/${ov.ns}/${ov.base}`)
    writeWithMeta(
      join(nsDir, `${ov.base}.shader`),
      ovShader,
      shaderMeta(`Shaders/Legacy1x/${ov.bucket}/${ov.ns}/${ov.base}.shader`)
    )
    writeWithMeta(
      join(nsDir, `${ov.base}.hlsl`),
      ovHlsl,
      hlslMeta(`Shaders/Legacy1x/${ov.bucket}/${ov.ns}/${ov.base}.hlsl`)
    )
  }
}

function scanLegacyNativeShaders () {
  if (!existsSync(LEGACY_SHADERS_DIR)) {
    throw new Error(`Missing frozen legacy shader directory: ${LEGACY_SHADERS_DIR}`)
  }
  const byName = new Map()
  for (const full of walkFiles(LEGACY_SHADERS_DIR)) {
    if (full.endsWith('.meta')) continue
    if (!existsSync(full + '.meta')) {
      throw new Error(`Missing Unity .meta for legacy asset: ${relative(REPO_ROOT, full)}`)
    }
    if (full.endsWith('.shader')) {
      const text = readFileSync(full, 'utf8')
      const m = /^Shader\s+"([^"]+)"/m.exec(text)
      if (!m) throw new Error(`Missing Shader header in ${relative(REPO_ROOT, full)}`)
      const shaderName = m[1]
      if (!shaderName.startsWith('Noisemaker/Legacy1x/')) {
        throw new Error(`Legacy shader name must stay under Noisemaker/Legacy1x/: ${shaderName}`)
      }
      if (byName.has(shaderName)) {
        throw new Error(`Duplicate legacy shader name: ${shaderName}`)
      }
      byName.set(shaderName, full)
    }
    if (full.endsWith('.shader') || full.endsWith('.hlsl')) {
      const text = readFileSync(full, 'utf8')
      const incRe = /#include\s+"([^"]+)"/g
      let m
      while ((m = incRe.exec(text)) !== null) {
        const resolved = resolve(dirname(full), m[1])
        if (!resolved.startsWith(LEGACY_SHADERS_DIR + '/') && resolved !== LEGACY_SHADERS_DIR) {
          throw new Error(
            `Legacy shader ${relative(REPO_ROOT, full)} includes outside Shaders/Legacy1x/: ${m[1]}`
          )
        }
        if (!existsSync(resolved)) {
          throw new Error(
            `Legacy shader ${relative(REPO_ROOT, full)} includes missing file: ${m[1]}`
          )
        }
      }
    }
  }
  return byName
}

function buildShaderAssetsForEdition (version, effects, availableNativeShaders) {
  const overrides = EDITION_SHADER_OVERRIDES[version] || {}
  const assets = {}
  for (const opKey of Object.keys(effects).sort()) {
    const def = effects[opKey]
    const slashKey = `${def.namespace}/${def.func}`
    const bucket = overrides[slashKey] || 'common'
    const candidate = `Noisemaker/Legacy1x/${bucket}/${slashKey}`
    if (availableNativeShaders.has(candidate)) {
      assets[slashKey] = candidate
    }
  }
  return assets
}

async function extractEdition (refRepo, revision) {
  const work = mkdtempSync(join(tmpdir(), 'nm-unity-1x-'))
  try {
    const tarBuf = execFileSync(
      'git',
      ['-C', refRepo, 'archive', '--format=tar', revision, '--', 'shaders/effects', 'shaders/src', 'share/palettes.json'],
      { maxBuffer: 256 * 1024 * 1024 }
    )
    execFileSync('tar', ['-xf', '-', '-C', work], { input: tarBuf })
    writeFileSync(join(work, 'package.json'), '{"type":"module"}\n', 'utf8')

    const effectsRoot = join(work, 'shaders', 'effects')
    const digestHash = createHash('sha256')
    for (const full of walkFiles(effectsRoot)) {
      const rel = relative(effectsRoot, full).replace(/\\/g, '/')
      const raw = readFileSync(full)
      digestHash.update(`${rel}\0${raw.length}\0${sha256Hex(raw)}\n`)
    }
    const contentDigest = digestHash.digest('hex')

    const effects = {}
    const shaders = {}
    for (const ns of NAMESPACES) {
      const nsDir = join(effectsRoot, ns)
      if (!existsSync(nsDir)) continue
      for (const dirName of readdirSync(nsDir).sort()) {
        const effDir = join(nsDir, dirName)
        if (!statSync(effDir).isDirectory()) continue
        const defPath = join(effDir, 'definition.js')
        if (!existsSync(defPath)) continue
        const mod = await import(`${pathToFileURL(defPath).href}?rev=${revision}`)
        const Def = mod.default
        const inst = typeof Def === 'function' ? new Def() : Def
        const def = projectDefinition(inst, ns, dirName)
        const opKey = `${def.namespace}.${def.func}`
        effects[opKey] = def

        const glslDir = join(effDir, 'glsl')
        if (existsSync(glslDir)) {
          for (const fname of readdirSync(glslDir).sort()) {
            if (!fname.endsWith('.glsl') && !fname.endsWith('.frag') && !fname.endsWith('.vert')) continue
            const raw = readFileSync(join(glslDir, fname), 'utf8')
            shaders[`${def.namespace}/${def.func}:${fname}`] = raw
          }
        }
      }
    }
    return { effects, shaders, contentDigest }
  } finally {
    rmSync(work, { recursive: true, force: true })
  }
}

async function main () {
  const args = process.argv.slice(2)
  const checkOnly = args.includes('--check')
  const freezeShaders = args.includes('--freeze-shaders')
  let refRepo = null
  const idx = args.indexOf('--ref-repo')
  if (idx >= 0 && args[idx + 1]) refRepo = resolve(args[idx + 1])
  if (!refRepo) {
    const candidates = [
      process.env.NM_REFERENCE_ROOT,
      resolve(REPO_ROOT, '..', 'noisemaker-2.x'),
      resolve(REPO_ROOT, '..', 'noisemaker'),
    ].filter(Boolean)
    for (const c of candidates) {
      if (existsSync(join(c, '.git'))) { refRepo = resolve(c); break }
    }
  }

  if (freezeShaders) {
    freezeNativeShaders()
  }

  const availableNativeShaders = scanLegacyNativeShaders()

  if (checkOnly && !refRepo) {
    // Offline/CI check without sibling reference git checkout: verify bundle integrity + native assets.
    const editionsDoc = JSON.parse(readFileSync(join(OUT_DIR, 'editions.json'), 'utf8'))
    const catalogPool = JSON.parse(readFileSync(join(OUT_DIR, 'catalog.json'), 'utf8'))
    const shaderPool = JSON.parse(readFileSync(join(OUT_DIR, 'shaders.json'), 'utf8'))
    for (const ed of EDITIONS) {
      const rec = editionsDoc.editions[ed.version]
      if (!rec || rec.revision !== ed.revision) throw new Error(`Invalid edition record: ${ed.version}`)
      for (const h of Object.values(rec.effects)) {
        if (!catalogPool[h]) throw new Error(`Missing catalog entry ${h}`)
      }
      for (const h of Object.values(rec.shaders)) {
        if (!shaderPool[h]) throw new Error(`Missing shader source ${h}`)
      }
      for (const [k, assetName] of Object.entries(rec.shaderAssets || {})) {
        if (!availableNativeShaders.has(assetName)) {
          throw new Error(`Missing native Unity shader asset ${assetName} for ${ed.version} ${k}`)
        }
      }
    }
    const a15 = editionsDoc.editions['1.5.48'].shaderAssets['render/renderLandscape3d']
    const a10 = editionsDoc.editions['1.0.359'].shaderAssets['render/renderLandscape3d']
    const a353 = editionsDoc.editions['1.0.353'].shaderAssets['render/renderLandscape3d']
    if (new Set([a15, a10, a353]).size !== 3) {
      throw new Error(`Expected 3 distinct native renderLandscape3d assets, got ${a15}, ${a10}, ${a353}`)
    }
    console.log(
      `Verified ${Object.keys(editionsDoc.editions).length} immutable legacy 1.x editions ` +
      `(${Object.keys(catalogPool).length} unique definitions, ${Object.keys(shaderPool).length} unique shaders, ` +
      `${availableNativeShaders.size} native HLSL assets)`
    )
    return
  }

  if (!refRepo) {
    throw new Error('Could not locate noisemaker git repository; pass --ref-repo <path>')
  }

  const catalogPool = {}
  const shaderPool = {}
  const editions = {}

  for (const ed of EDITIONS) {
    const { effects, shaders, contentDigest } = await extractEdition(refRepo, ed.revision)
    const edEffects = {}
    for (const opKey of Object.keys(effects).sort()) {
      const serialized = JSON.stringify(effects[opKey])
      const defKey = sha256Hex(serialized).slice(0, 16)
      if (!(defKey in catalogPool)) catalogPool[defKey] = effects[opKey]
      edEffects[opKey] = defKey
    }
    const edShaders = {}
    for (const sKey of Object.keys(shaders).sort()) {
      const sHash = sha256Hex(shaders[sKey]).slice(0, 16)
      if (!(sHash in shaderPool)) shaderPool[sHash] = shaders[sKey]
      edShaders[sKey] = sHash
    }
    const shaderAssets = buildShaderAssetsForEdition(ed.version, effects, availableNativeShaders)
    editions[ed.version] = {
      version: ed.version,
      tag: ed.tag,
      revision: ed.revision,
      contentDigest,
      effects: edEffects,
      shaders: edShaders,
      shaderAssets,
    }
  }

  const sortedCatalog = {}
  for (const k of Object.keys(catalogPool).sort()) sortedCatalog[k] = catalogPool[k]
  const sortedShaders = {}
  for (const k of Object.keys(shaderPool).sort()) sortedShaders[k] = shaderPool[k]

  const expected = new Map([
    [join(PKG_ROOT, 'Legacy1x.meta'), folderMeta('Legacy1x')],
    [join(OUT_DIR, 'editions.json'), JSON.stringify({ lineMap: LINE_MAP, editions }, null, 2) + '\n'],
    [join(OUT_DIR, 'editions.json.meta'), textAssetMeta('Legacy1x/editions.json')],
    [join(OUT_DIR, 'catalog.json'), JSON.stringify(sortedCatalog) + '\n'],
    [join(OUT_DIR, 'catalog.json.meta'), textAssetMeta('Legacy1x/catalog.json')],
    [join(OUT_DIR, 'shaders.json'), JSON.stringify(sortedShaders) + '\n'],
    [join(OUT_DIR, 'shaders.json.meta'), textAssetMeta('Legacy1x/shaders.json')],
  ])

  if (checkOnly) {
    for (const [filePath, content] of expected) {
      if (!existsSync(filePath)) {
        throw new Error(`Missing legacy 1.x artifact: ${filePath}`)
      }
      if (readFileSync(filePath, 'utf8') !== content) {
        throw new Error(`Drift in legacy 1.x artifact: ${filePath}`)
      }
    }
    for (const ed of EDITIONS) {
      for (const [k, assetName] of Object.entries(editions[ed.version].shaderAssets)) {
        if (!availableNativeShaders.has(assetName)) {
          throw new Error(`Missing native Unity shader asset ${assetName} for ${ed.version} ${k}`)
        }
      }
    }
    const a15 = editions['1.5.48'].shaderAssets['render/renderLandscape3d']
    const a10 = editions['1.0.359'].shaderAssets['render/renderLandscape3d']
    const a353 = editions['1.0.353'].shaderAssets['render/renderLandscape3d']
    if (new Set([a15, a10, a353]).size !== 3) {
      throw new Error(`Expected 3 distinct native renderLandscape3d assets, got ${a15}, ${a10}, ${a353}`)
    }
    console.log(
      `Verified ${Object.keys(editions).length} immutable legacy 1.x editions ` +
      `(${Object.keys(sortedCatalog).length} unique definitions, ${Object.keys(sortedShaders).length} unique shaders, ` +
      `${availableNativeShaders.size} native HLSL assets)`
    )
    return
  }

  mkdirSync(OUT_DIR, { recursive: true })
  for (const [filePath, content] of expected) {
    writeFileSync(filePath, content, 'utf8')
  }
  console.log(
    `Built ${Object.keys(editions).length} immutable legacy 1.x editions ` +
    `(${Object.keys(sortedCatalog).length} unique definitions, ${Object.keys(sortedShaders).length} unique shaders, ` +
    `${availableNativeShaders.size} native HLSL assets)`
  )
}

main().catch((err) => {
  console.error(err?.stack || String(err))
  process.exit(1)
})
