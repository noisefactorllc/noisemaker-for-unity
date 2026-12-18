import test from 'node:test'
import assert from 'node:assert/strict'
import { openBrowserSession, openViewerSession, installReferenceBrowser } from '../viewer-port.mjs'
import { mkdirSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

// Negative control for the viewer-port fallback: a held or blocked port makes
// the harness's listen fail (EADDRINUSE when another process holds the port,
// EPERM where a runner permits only explicit loopback ports); both exercise
// the same retry path, and the capture is identical on every port.

function fakeHarness(attempts) {
  const seen = []
  class BrowserSession {
    constructor({ backend }) { this.backend = backend }
    async setup() {
      seen.push(process.env.SHADE_VIEWER_PORT ?? null)
      const failure = attempts[seen.length - 1]
      if (failure) {
        const err = new Error(`listen ${failure}: address problem 127.0.0.1`)
        err.code = failure
        throw err
      }
      this.page = {}
    }
    async teardown() { this.toreDown = true }
  }
  return { BrowserSession, seen }
}

test('openViewerSession keeps the caller-pinned port first, then falls through', async () => {
  const harness = fakeHarness(['EADDRINUSE', 'EADDRINUSE'])
  process.env.SHADE_VIEWER_PORT = '43120'
  try {
    const session = await openViewerSession({ harness, backend: 'webgl2' })
    assert.equal(session.backend, 'webgl2')
    assert.deepEqual(harness.seen, ['43120', null, '43117'])
  } finally {
    delete process.env.SHADE_VIEWER_PORT
  }
})

test('openViewerSession rethrows failures that are not listener errors', async () => {
  const harness = fakeHarness(['EACCES'])
  await assert.rejects(
    () => openViewerSession({ harness, backend: 'webgl2' }),
    /EACCES/,
  )
})

test('openViewerSession rejects after every candidate fails', async () => {
  const harness = fakeHarness(Array(11).fill('EPERM'))
  await assert.rejects(
    () => openViewerSession({ harness, backend: 'webgl2' }),
    /listen EPERM/,
  )
  assert.equal(harness.seen.length, 11)
})

function missingBrowserHarness() {
  const seen = []
  class BrowserSession {
    constructor({ backend }) { this.backend = backend }
    async setup() {
      seen.push(process.env.SHADE_VIEWER_PORT ?? null)
      if (seen.length === 1) {
        throw new Error("browserType.launch: Executable doesn't exist at /nonexistent/chromium-9999/chrome")
      }
      this.page = {}
    }
    async teardown() { this.toreDown = true }
  }
  return { BrowserSession, seen }
}

test('openViewerSession installs the reference browser once and retries the launch', async () => {
  const harness = missingBrowserHarness()
  const installs = []
  const session = await openViewerSession({
    harness,
    backend: 'webgl2',
    installBrowser: async (env) => { installs.push(env); return true },
  })
  assert.equal(session.backend, 'webgl2')
  assert.equal(harness.seen.length, 2)
  assert.equal(installs.length, 1)
})

test('openViewerSession keeps the launch failure when the browser install fails', async () => {
  const harness = missingBrowserHarness()
  await assert.rejects(
    () => openViewerSession({ harness, backend: 'webgl2', installBrowser: () => false }),
    /Executable doesn't exist/,
  )
  assert.equal(harness.seen.length, 1)
})

test('openViewerSession falls through to the next port when the retry hits a busy port', async () => {
  const seen = []
  delete process.env.SHADE_VIEWER_PORT
  class BrowserSession {
    constructor({ backend }) { this.backend = backend }
    async setup() {
      seen.push(process.env.SHADE_VIEWER_PORT ?? null)
      if (seen.length === 1) {
        throw new Error("browserType.launch: Executable doesn't exist at /nonexistent/chromium-9999/chrome")
      }
      if (seen.length === 2) {
        const err = new Error('listen EADDRINUSE: address problem 127.0.0.1')
        err.code = 'EADDRINUSE'
        throw err
      }
      this.page = {}
    }
    async teardown() { this.toreDown = true }
  }
  const installs = []
  const session = await openViewerSession({
    harness: { BrowserSession },
    backend: 'webgl2',
    installBrowser: async () => { installs.push(true); return true },
  })
  assert.equal(session.backend, 'webgl2')
  assert.deepEqual(seen, [null, null, '43117'])
  assert.equal(installs.length, 1)
  delete process.env.SHADE_VIEWER_PORT
})

test('openBrowserSession passes its options through and installs once', async () => {
  const built = []
  class BrowserSession {
    constructor(options) { this.options = options; this.attempt = built.length }
    async setup() {
      built.push(this.options)
      if (built.length === 1) {
        throw new Error("browserType.launch: Executable doesn't exist at /nonexistent/chromium-9999/chrome")
      }
      this.page = {}
    }
    async teardown() { this.toreDown = true }
  }
  const installs = []
  const session = await openBrowserSession({
    harness: { BrowserSession },
    options: { backend: 'webgpu', blankPage: true },
    installBrowser: async () => { installs.push(true); return true },
  })
  assert.deepEqual(session.options, { backend: 'webgpu', blankPage: true })
  assert.equal(built.length, 2)
  assert.equal(installs.length, 1)
})

test('openBrowserSession keeps the setup failure when the install fails', async () => {
  class BrowserSession {
    constructor() {}
    async setup() {
      throw new Error("browserType.launch: Executable doesn't exist at /nonexistent/chromium-9999/chrome")
    }
    async teardown() { this.toreDown = true }
  }
  await assert.rejects(
    () => openBrowserSession({ harness: { BrowserSession }, installBrowser: () => false }),
    /Executable doesn't exist/,
  )
})

test('installReferenceBrowser stops a stalled install and reports failure', () => {
  const root = join(tmpdir(), `nm-install-stall-${process.pid}`)
  mkdirSync(join(root, 'node_modules', 'playwright'), { recursive: true })
  writeFileSync(join(root, 'node_modules', 'playwright', 'cli.js'), 'setInterval(() => {}, 1000)\n')
  try {
    const started = Date.now()
    const ok = installReferenceBrowser({
      NM_REFERENCE_ROOT: root,
      NM_REFERENCE_INSTALL_TIMEOUT_MS: '200',
    })
    assert.equal(ok, false)
    assert.ok(Date.now() - started < 10000, 'install did not stop at its deadline')
  } finally {
    rmSync(root, { recursive: true, force: true })
  }
})
