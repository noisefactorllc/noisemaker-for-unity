// viewer-port.mjs — open a BrowserSession whose viewer server port survives
// restricted runners.
//
// The harness's viewer server is transport, not part of the capture, but the
// port choice decides whether the render starts at all:
//   * a pinned SHADE_VIEWER_PORT gives the harness a single candidate, so a
//     busy port aborts the render (listen EADDRINUSE), and
//   * an ephemeral listen(0) fails with EPERM in runners that permit only
//     explicit loopback ports (43117-43126).
// openViewerSession() therefore tries candidates in turn, keeping the caller's
// pinned port first, then the harness's own chain (unset env: NM_TS_PORT,
// ephemeral, fixed fallbacks), then each permitted fixed port. The request
// handling and capture are identical for every port.
import { existsSync } from 'node:fs'
import { spawnSync } from 'node:child_process'
import { join } from 'node:path'

const MISSING_BROWSER = /Executable doesn't exist|Looks like Playwright was just installed/
const INSTALL_TIMEOUT_MS = 60000

export function installReferenceBrowser(env) {
  const root = env.NM_REFERENCE_ROOT
  if (!root) return false
  const cli = join(root, 'node_modules', 'playwright', 'cli.js')
  if (!existsSync(cli)) return false
  const timeout = Number(env.NM_REFERENCE_INSTALL_TIMEOUT_MS) || INSTALL_TIMEOUT_MS
  const result = spawnSync(process.execPath, [cli, 'install', 'chromium'],
    { env, stdio: 'inherit', timeout, killSignal: 'SIGKILL' })
  return result.status === 0
}

export async function openBrowserSession({ harness, options = {}, env = process.env, installBrowser = installReferenceBrowser }) {
  const { BrowserSession } = harness
  let browserInstalled = false
  for (;;) {
    const session = new BrowserSession(options)
    try {
      await session.setup()
      return session
    } catch (err) {
      const message = String(err?.message ?? err)
      if (!browserInstalled && MISSING_BROWSER.test(message)) {
        browserInstalled = true
        await session.teardown()
        if (await installBrowser(env)) continue
      }
      throw err
    }
  }
}

export async function openViewerSession({ harness, backend, env = process.env, ports = ['43117', '43118', '43119', '43120', '43121', '43122', '43123', '43124', '43125', '43126'], installBrowser = installReferenceBrowser }) {
  const { BrowserSession } = harness
  const candidates = []
  if (env.SHADE_VIEWER_PORT) candidates.push(env.SHADE_VIEWER_PORT)
  candidates.push(null, ...ports)
  let lastListenError = null
  let browserInstalled = false
  for (let index = 0; index < candidates.length; index += 1) {
    const viewerPort = candidates[index]
    if (viewerPort === null) delete env.SHADE_VIEWER_PORT
    else env.SHADE_VIEWER_PORT = viewerPort
    const session = new BrowserSession({ backend })
    try {
      await session.setup()
      return session
    } catch (err) {
      const message = String(err?.message ?? err)
      if (/listen (EADDRINUSE|EPERM)/.test(message)) {
        lastListenError = err
        await session.teardown()
        continue
      }
      if (!browserInstalled && MISSING_BROWSER.test(message)) {
        browserInstalled = true
        await session.teardown()
        if (await installBrowser(env)) {
          index -= 1
          continue
        }
      }
      throw err
    }
  }
  throw lastListenError ?? new Error('no permitted viewer port for the parity viewer server')
}
