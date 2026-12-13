/**
 * Blender Mode — host plugin.
 *
 * Exposes `blender_exec` and `blender_scene` tools that talk to a running Blender
 * through the local `Blender Mode Bridge` add-on over newline-delimited JSON.
 *
 * The bridge is loopback-only. Every call lazily (re)connects, so Blender may be
 * opened or restarted after the plugin is loaded.
 */

import net from 'node:net'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { randomUUID } from 'node:crypto'
import { execFile, execFileSync, spawn } from 'node:child_process'
import { fileURLToPath } from 'node:url'

const DEFAULT_HOST = '127.0.0.1'
const DEFAULT_PORT = 9876
const CONNECT_TIMEOUT_MS = 3000
const CALL_TIMEOUT_MS = 120000
function firstExisting(paths) {
  for (const candidate of paths) {
    try {
      if (fs.existsSync(candidate)) return candidate
    } catch {
      // Keep looking.
    }
  }
  return paths[0]
}

// Works in the source layout (bundle/index.js + ../hud/src) and in the npm package
// (index.js + ./hud), so the published plugin needs no absolute paths.
const HUD_EXE = firstExisting([
  fileURLToPath(new URL('../hud/HudShell.exe', import.meta.url)),
  fileURLToPath(new URL('../hud/src/HudShell.exe', import.meta.url)),
])
const OVERLAY_EXE = firstExisting([
  fileURLToPath(new URL('../transition/TransitionOverlay.exe', import.meta.url)),
])
const SETTINGS_DIR = path.join(process.env.APPDATA || path.join(os.homedir(), 'AppData', 'Roaming'), 'blender-mode')
const SETTINGS_FILE = path.join(SETTINGS_DIR, 'settings.json')
const DEFAULT_SETTINGS = {
  transitionDuration: 1600,
  autoStartBlender: true,
  transitionSound: false,
  transitionEnabled: true,
  detailLevel: 3,
  modelingProcess: false,
}

/**
 * The five modelling-detail levels shown by the HUD's detail rail. The text is
 * injected in front of the user's prompt so every model follows the same
 * contract; higher levels ask for more geometry, materials and cleanup.
 */
const DETAIL_LEVELS = [
  {
    id: 1,
    name: '草图',
    short: '只搭大形',
    guidance: '只搭大形与比例：用低面数基础体，不做倒角、不做材质；物体总数控制在 12 个以内，先确认构图。',
  },
  {
    id: 2,
    name: '标准',
    short: '基础形体',
    guidance: '基础形体加必要倒角，使用纯色材质，给主要物体命名。',
  },
  {
    id: 3,
    name: '精细',
    short: '结构齐全',
    guidance: '补齐结构与附件，适度倒角与细分，使用多个材质并命名归类。',
  },
  {
    id: 4,
    name: '高精',
    short: '细节到位',
    guidance: '细节件到位（倒角、布尔、阵列等），材质区分粗糙度与金属度，检查法线与重叠面，整理 Outliner。',
  },
  {
    id: 5,
    name: '极致',
    short: '高模细节',
    guidance: '高模级细节：细分、位移、程序化材质按需使用，检查边流与拓扑，按集合整理并清理未用数据。',
  },
]

function detailLevel(value) {
  const level = Number(value)
  if (!Number.isFinite(level)) return 3
  return Math.min(Math.max(Math.round(level), 1), DETAIL_LEVELS.length)
}

function detailGuidance(value) {
  const level = detailLevel(value)
  const entry = DETAIL_LEVELS[level - 1]
  // Explain the whole scale up front. Injecting only the current level used to make the model
  // mistake that level's numbers for hard limits, so the scale and the current pick are stated
  // together, and only the sketch level keeps hard caps.
  const scale = DETAIL_LEVELS
    .map(item => `${item.id}=${item.name}（${item.short}）`)
    .join('；')
  const tail = level === 1
    ? '草图阶段请遵守上面的低面数与物体数量限制，先确认构图。'
    : '以上只是精度参考，不是硬性上限；请按造型需要发挥，不要被挡位数字限制住。'
  return `【建模细节挡位说明】共 5 挡，数字越大细节越多：${scale}。`
    + `当前挡位：${entry.id}/5（${entry.name}）。${entry.guidance}${tail}`
}

/** Short per-message reminder after the scale has been explained once. */
function detailBrief(value, processOn) {
  const level = detailLevel(value)
  const entry = DETAIL_LEVELS[level - 1]
  return `【建模细节 ${entry.id}/5 · ${entry.name} · 建模过程：${processOn ? '开' : '关'}】`
}

const MODELING_PROCESS_GUIDANCE =
  '【建模过程】请把建模拆成看得见的阶段，一次只做一步：1) 基础块面（立方体、圆柱等）'
  + '2) 大形与比例 3) 结构件 4) 倒角与细分 5) 材质 6) 灯光、相机与检查。'
  + '每个阶段都用 blender_exec 落到场景里并简短说明这一步做了什么，'
  + '不要一次写完整个模型；让用户能在视口里看到它一步步长出来。'

// The long explanation is injected once per Session; afterwards each prompt only carries
// the current level and switches. Sets are process-local, so a Host restart re-introduces once.
const detailIntroduced = new Set()
const processIntroduced = new Set()

/** Build the provider-grouped model catalog for the HUD (same shape as DSH's). */
async function buildModelCatalog(ctx) {
  const providers = ctx.llm.listProviders()
  const groups = []
  const failures = []
  for (const provider of providers) {
    try {
      const models = await ctx.llm.listModels(provider.id)
      const entries = []
      for (const model of models) {
        let reasoning
        try {
          const resolved = await ctx.llm.resolveModelInfo(provider.id, model.id)
          if (resolved && resolved.reasoning !== undefined) {
            reasoning = {
              efforts: (resolved.reasoning.efforts || []).map(effort => ({
                id: effort.id,
                name: effort.name,
                ...(effort.description === undefined ? {} : { description: effort.description }),
              })),
              ...(resolved.reasoning.defaultEffort === undefined
                ? {}
                : { defaultEffort: resolved.reasoning.defaultEffort }),
            }
          }
        } catch {
          // A model without reasoning metadata is still selectable.
        }
        entries.push({
          id: model.id,
          name: model.name,
          ...(model.badge === undefined ? {} : { badge: model.badge }),
          ...(reasoning === undefined ? {} : { reasoning }),
        })
      }
      if (entries.length > 0) {
        groups.push({ id: provider.id, name: provider.name, models: entries })
      }
    } catch (error) {
      failures.push({ id: provider.id, name: provider.name, message: String(error && error.message ? error.message : error) })
    }
  }
  return { groups, failures }
}

function teamService(ctx) {
  try {
    return ctx.get('agentTeams')
  } catch {
    return undefined
  }
}

function teamState(ctx, agent) {
  const teams = teamService(ctx)
  if (teams === undefined) return { available: false, enabled: false }
  try {
    return { available: true, enabled: teams.isEnabled(agent) === true }
  } catch {
    return { available: false, enabled: false }
  }
}

function readSettings() {
  try {
    const raw = fs.readFileSync(SETTINGS_FILE, 'utf8')
    const value = JSON.parse(raw)
    return { ...DEFAULT_SETTINGS, ...(value && typeof value === 'object' ? value : {}) }
  } catch {
    return { ...DEFAULT_SETTINGS }
  }
}

function writeSettings(patch) {
  const next = { ...readSettings(), ...(patch && typeof patch === 'object' ? patch : {}) }
  fs.mkdirSync(SETTINGS_DIR, { recursive: true })
  fs.writeFileSync(SETTINGS_FILE, JSON.stringify(next, null, 2), 'utf8')
  return next
}

class Bridge {
  constructor(config = {}) {
    this.host = typeof config.host === 'string' && config.host.length > 0 ? config.host : DEFAULT_HOST
    this.port = Number.isInteger(config.port) ? config.port : DEFAULT_PORT
    this.callTimeoutMs = Number.isInteger(config.timeoutMs) && config.timeoutMs > 0
      ? config.timeoutMs
      : CALL_TIMEOUT_MS
    this.socket = null
    this.connecting = null
    this.buffer = ''
    this.pending = new Map()
    this.closed = false
  }

  get address() {
    return `${this.host}:${this.port}`
  }

  /** Open the socket if it is not already open; concurrent callers share one attempt. */
  async ensure() {
    if (this.closed) throw new Error('Blender 桥已关闭')
    if (this.socket !== null && !this.socket.destroyed && this.socket.writable) return
    if (this.connecting !== null) return this.connecting

    this.connecting = new Promise((resolve, reject) => {
      const socket = net.connect({ host: this.host, port: this.port })
      let settled = false
      const timer = setTimeout(() => {
        if (settled) return
        settled = true
        socket.destroy()
        reject(new Error(
          `无法连接 Blender 桥 ${this.address}（连接超时）。请确认 Blender 正在运行，`
          + '并在“编辑 > 偏好设置 > 插件”中启用 “Blender Mode Bridge”。',
        ))
      }, CONNECT_TIMEOUT_MS)

      socket.once('connect', () => {
        if (settled) return
        settled = true
        clearTimeout(timer)
        socket.setNoDelay(true)
        socket.setEncoding('utf8')
        socket.on('data', chunk => this.onData(chunk))
        socket.on('close', () => this.failAll(new Error('Blender 桥连接已断开（Blender 可能已退出）')))
        socket.on('error', error => this.failAll(error))
        this.socket = socket
        resolve()
      })

      socket.once('error', (error) => {
        if (settled) return
        settled = true
        clearTimeout(timer)
        reject(new Error(
          `无法连接 Blender 桥 ${this.address}：${error.message}。请确认 Blender 正在运行，`
          + '并在“编辑 > 偏好设置 > 插件”中启用 “Blender Mode Bridge”。',
        ))
      })
    }).finally(() => {
      this.connecting = null
    })

    return this.connecting
  }

  onData(chunk) {
    this.buffer += chunk
    let index = this.buffer.indexOf('\n')
    while (index >= 0) {
      const line = this.buffer.slice(0, index).trim()
      this.buffer = this.buffer.slice(index + 1)
      index = this.buffer.indexOf('\n')
      if (line.length === 0) continue
      let message
      try {
        message = JSON.parse(line)
      } catch {
        continue
      }
      const entry = this.pending.get(message.id)
      if (entry === undefined) continue
      this.pending.delete(message.id)
      clearTimeout(entry.timer)
      if (message.ok === true) entry.resolve(message.result)
      else entry.reject(new Error(typeof message.error === 'string' && message.error.length > 0
        ? message.error
        : 'Blender 执行失败'))
    }
  }

  failAll(error) {
    for (const entry of this.pending.values()) {
      clearTimeout(entry.timer)
      entry.reject(error)
    }
    this.pending.clear()
    this.socket = null
    this.buffer = ''
  }

  async call(method, params = {}, timeoutMs = this.callTimeoutMs) {
    await this.ensure()
    const socket = this.socket
    if (socket === null) throw new Error('Blender 桥未连接')
    const id = randomUUID()
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id)
        reject(new Error(`Blender 桥响应超时（${timeoutMs}ms）`))
      }, timeoutMs)
      this.pending.set(id, { resolve, reject, timer })
      socket.write(`${JSON.stringify({ id, method, params })}\n`, (error) => {
        if (error === undefined || error === null) return
        clearTimeout(timer)
        this.pending.delete(id)
        reject(error)
      })
    })
  }

  close() {
    this.closed = true
    const socket = this.socket
    this.failAll(new Error('Blender 桥已关闭'))
    if (socket !== null) {
      try {
        socket.destroy()
      } catch {
        // Ignore a socket that is already gone.
      }
    }
  }
}

const sceneObjectSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    name: { type: 'string' },
    type: { type: 'string' },
    parent: { type: 'string' },
    location: { type: 'array', items: { type: 'number' } },
    rotation: { type: 'array', items: { type: 'number' } },
    scale: { type: 'array', items: { type: 'number' } },
    selected: { type: 'boolean' },
    hidden: { type: 'boolean' },
  },
  required: ['name', 'type', 'parent', 'location', 'rotation', 'scale', 'selected', 'hidden'],
}

const execOutputSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    result: { type: 'string' },
    resultType: { type: 'string' },
    stdout: { type: 'string' },
    stderr: { type: 'string' },
    durationMs: { type: 'integer' },
  },
  required: ['result', 'resultType', 'stdout', 'stderr', 'durationMs'],
}

const sceneOutputSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    scene: { type: 'string' },
    blenderVersion: { type: 'string' },
    frame: { type: 'integer' },
    engine: { type: 'string' },
    mode: { type: 'string' },
    activeObject: { type: 'string' },
    totalObjects: { type: 'integer' },
    objects: { type: 'array', items: sceneObjectSchema },
  },
  required: ['scene', 'blenderVersion', 'frame', 'engine', 'mode', 'activeObject', 'totalObjects', 'objects'],
}

function vector(value) {
  if (!Array.isArray(value)) return '0, 0, 0'
  return value.map(number => (typeof number === 'number' ? number.toFixed(3) : '?')).join(', ')
}

function sendJson(res, status, body) {
  const text = JSON.stringify(body)
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'cache-control': 'no-store',
  })
  res.end(text)
}

async function readBody(req, limit = 1024 * 1024) {
  const chunks = []
  let size = 0
  for await (const chunk of req) {
    size += chunk.length
    if (size > limit) throw new Error('请求体过大')
    chunks.push(chunk)
  }
  return Buffer.concat(chunks).toString('utf8')
}

function textOf(content) {
  if (!Array.isArray(content)) return ''
  return content
    .filter(block => block !== null && typeof block === 'object' && block.type === 'text')
    .map(block => block.text)
    .join('')
}

function compactEvent(event) {
  const base = { type: event.type, seq: event.seq, time: event.time }
  const data = event.data
  switch (event.type) {
    case 'user/message':
      return { ...base, text: textOf(data.content) }
    case 'assistant/message':
      return { ...base, text: textOf(data.message && data.message.content) }
    case 'tool/call':
      return {
        ...base,
        callId: String(data.callId),
        name: data.name,
        arguments: String(data.arguments || '').slice(0, 2000),
      }
    case 'tool/result':
      return {
        ...base,
        callId: String((data.message && data.message.toolCallId) || ''),
        isError: data.error !== undefined,
        text: textOf(data.message && data.message.content).slice(0, 4000),
      }
    case 'turn/start':
      return { ...base, turn: data.turn }
    case 'turn/end':
      return { ...base, turn: data.turn, reason: data.reason && data.reason.kind }
    case 'step/start':
      return { ...base, step: data.step }
    default:
      return base
  }
}

function checkBlenderProcess() {
  return new Promise((resolve) => {
    execFile(
      'tasklist',
      ['/FI', 'IMAGENAME eq blender.exe', '/FO', 'CSV', '/NH'],
      { windowsHide: true, timeout: 3000 },
      (error, stdout) => {
        if (error) {
          resolve({ running: false, pids: [] })
          return
        }
        const pids = []
        for (const line of String(stdout).split(/\r?\n/)) {
          const match = line.match(/^"blender\.exe","(\d+)"/i)
          if (match) pids.push(Number(match[1]))
        }
        resolve({ running: pids.length > 0, pids })
      },
    )
  })
}

function makeHudHandler(ctx, bridge) {
  return async function handleHud(req, res) {
    const url = new URL(req.url || '/', 'http://127.0.0.1')
    const path = url.pathname

    if (req.method === 'GET' && path === '/blender-mode/hud/health') {
      sendJson(res, 200, { ok: true, name: 'blender-mode', version: '0.1.0' })
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/process') {
      sendJson(res, 200, await checkBlenderProcess())
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/blender') {
      try {
        const result = await bridge.call('ping', {}, 2500)
        sendJson(res, 200, { connected: true, version: String(result && result.blender || '') })
      } catch (error) {
        sendJson(res, 200, {
          connected: false,
          error: String(error && error.message ? error.message : error),
        })
      }
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/scene') {
      try {
        const result = await bridge.call('scene', { limit: 1 }, 2500)
        sendJson(res, 200, {
          ok: true,
          scene: String(result && result.scene || ''),
          activeObject: String(result && result.activeObject || ''),
          mode: String(result && result.mode || ''),
          frame: Number(result && result.frame || 0),
        })
      } catch (error) {
        sendJson(res, 200, { ok: false, error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/sessions') {
      const items = ctx.agents.list().map(agent => ({
        id: String(agent.id),
        status: agent.status,
      }))
      sendJson(res, 200, { items })
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/models') {
      const sessionId = url.searchParams.get('sessionId') || ''
      const agent = sessionId.length > 0 ? ctx.agents.get(sessionId) : undefined
      try {
        const catalog = await buildModelCatalog(ctx)
        let current = null
        if (agent !== undefined) {
          try {
            current = agent.model.current() || null
          } catch {
            current = null
          }
        }
        if (current === null) {
          const defaults = ctx.get('agentDefaultModel')
          if (defaults !== undefined) {
            try {
              current = defaults.currentSelection() || null
            } catch {
              current = null
            }
          }
        }
        sendJson(res, 200, {
          ok: true,
          groups: catalog.groups,
          failures: catalog.failures,
          current,
          team: agent === undefined ? { available: false, enabled: false } : teamState(ctx, agent),
        })
      } catch (error) {
        sendJson(res, 500, { ok: false, error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/hud/model') {
      let body = {}
      try {
        const raw = await readBody(req)
        body = raw.trim().length > 0 ? JSON.parse(raw) : {}
      } catch {
        sendJson(res, 400, { error: 'invalid json' })
        return
      }
      const agent = typeof body.sessionId === 'string' ? ctx.agents.get(body.sessionId) : undefined
      if (agent === undefined) {
        sendJson(res, 404, { error: 'session not found' })
        return
      }
      const provider = typeof body.provider === 'string' ? body.provider : ''
      const model = typeof body.model === 'string' ? body.model : ''
      if (provider.length === 0 || model.length === 0) {
        sendJson(res, 400, { error: 'provider and model are required' })
        return
      }
      try {
        if (!ctx.llm.listProviders().some(entry => entry.id === provider)) {
          throw new Error(`unknown provider: ${provider}`)
        }
        const models = await ctx.llm.listModels(provider)
        if (!models.some(entry => entry.id === model)) {
          throw new Error(`model is not available: ${provider}/${model}`)
        }
        const selection = {
          provider,
          model,
          ...(typeof body.reasoningEffort === 'string' && body.reasoningEffort.length > 0
            ? { reasoningEffort: body.reasoningEffort }
            : {}),
        }
        await ctx.llm.resolveCallConfig(selection)
        agent.model.select(selection)
        const defaults = ctx.get('agentDefaultModel')
        if (defaults !== undefined) defaults.saveSelection(selection).catch(() => {})
        sendJson(res, 200, { ok: true, selected: selection })
      } catch (error) {
        sendJson(res, 400, { ok: false, error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/hud/team') {
      let body = {}
      try {
        const raw = await readBody(req)
        body = raw.trim().length > 0 ? JSON.parse(raw) : {}
      } catch {
        sendJson(res, 400, { error: 'invalid json' })
        return
      }
      const agent = typeof body.sessionId === 'string' ? ctx.agents.get(body.sessionId) : undefined
      if (agent === undefined) {
        sendJson(res, 404, { error: 'session not found' })
        return
      }
      const teams = teamService(ctx)
      if (teams === undefined) {
        sendJson(res, 400, { ok: false, error: 'agent teams service is not mounted in this profile' })
        return
      }
      try {
        await teams.setEnabled(agent, body.enabled === true)
        sendJson(res, 200, { ok: true, enabled: teams.isEnabled(agent) === true })
      } catch (error) {
        sendJson(res, 400, { ok: false, error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/hud/events') {
      const sessionId = url.searchParams.get('sessionId') || ''
      const agent = sessionId.length > 0 ? ctx.agents.get(sessionId) : undefined
      if (agent === undefined) {
        sendJson(res, 404, { error: 'session not found' })
        return
      }
      const session = agent.session
      const seq = Number(session.seq)
      const afterRaw = Number(url.searchParams.get('after') || '0')
      const after = Math.min(Math.max(Number.isFinite(afterRaw) ? Math.floor(afterRaw) : 0, 0), seq)
      const limitRaw = Number(url.searchParams.get('limit') || '200')
      const limit = Math.min(Math.max(Number.isFinite(limitRaw) ? Math.floor(limitRaw) : 200, 1), 500)
      const events = session.snapshotEvents(after, seq)
      sendJson(res, 200, {
        sessionId,
        seq,
        items: events.slice(-limit).map(compactEvent),
      })
      return
    }

    if (req.method === 'GET' && path === '/blender-mode/settings') {
      sendJson(res, 200, readSettings())
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/settings') {
      try {
        const raw = await readBody(req)
        const body = raw.trim().length > 0 ? JSON.parse(raw) : {}
        sendJson(res, 200, writeSettings(body))
      } catch (error) {
        sendJson(res, 400, { error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/transition/start') {
      let body = {}
      try {
        const raw = await readBody(req)
        body = raw.trim().length > 0 ? JSON.parse(raw) : {}
      } catch {
        body = {}
      }
      const settings = readSettings()
      if (settings.transitionEnabled === false) {
        const origin = ctx.webServer.getOrigin()
        const args = ['--process', 'blender', '--base', origin]
        if (typeof body.sessionId === 'string' && body.sessionId.length > 0) {
          args.push('--session', body.sessionId)
        }
        try {
          const child = spawn(HUD_EXE, args, { detached: true, stdio: 'ignore' })
          child.unref()
          sendJson(res, 200, { ok: true, fallback: 'hud', pid: child.pid })
        } catch (error) {
          sendJson(res, 500, { ok: false, error: String(error && error.message ? error.message : error) })
        }
        return
      }

      if (!fs.existsSync(OVERLAY_EXE)) {
        sendJson(res, 500, { ok: false, error: 'TransitionOverlay.exe not found: ' + OVERLAY_EXE })
        return
      }

      try {
        if (process.platform === 'win32') {
          execFileSync('taskkill', ['/IM', 'HudShell.exe', '/F'], { stdio: 'ignore', windowsHide: true })
        }
      } catch {
        // No existing HUD is the normal case.
      }

      const origin = ctx.webServer.getOrigin()
      const duration = Number.isInteger(body.duration) ? body.duration : settings.transitionDuration
      const args = ['--base', origin, '--duration', String(duration)]
      if (typeof body.sessionId === 'string' && body.sessionId.length > 0) {
        args.push('--session', body.sessionId)
      }
      if (settings.autoStartBlender === false) args.push('--no-autostart')
      if (settings.transitionSound === true) args.push('--sound')
      try {
        const child = spawn(OVERLAY_EXE, args, { detached: true, stdio: 'ignore' })
        child.unref()
        sendJson(res, 200, { ok: true, pid: child.pid, duration })
      } catch (error) {
        sendJson(res, 500, { ok: false, error: String(error && error.message ? error.message : error) })
      }
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/hud/open') {
      let body = {}
      try {
        const raw = await readBody(req)
        body = raw.trim().length > 0 ? JSON.parse(raw) : {}
      } catch {
        body = {}
      }
      const origin = ctx.webServer.getOrigin()
      const args = ['--process', 'blender', '--base', origin]
      if (Number.isInteger(body.pid) && body.pid > 0) {
        args.push('--pid', String(body.pid))
      }
      if (body.activate !== false) {
        args.push('--activate')
      }
      if (typeof body.sessionId === 'string'
        && body.sessionId.length > 0
        && body.sessionId.length <= 200) {
        args.push('--session', body.sessionId)
      }
      if (body.dryRun === true) {
        sendJson(res, 200, { ok: true, dryRun: true, exe: HUD_EXE, args })
        return
      }
      try {
        const child = spawn(HUD_EXE, args, { detached: true, stdio: 'ignore' })
        child.unref()
        sendJson(res, 200, { ok: true, pid: child.pid })
      } catch (error) {
        sendJson(res, 500, {
          ok: false,
          error: String(error && error.message ? error.message : error),
        })
      }
      return
    }

    if (req.method === 'POST' && path === '/blender-mode/hud/prompt') {
      const raw = await readBody(req)
      let body
      try {
        body = JSON.parse(raw)
      } catch {
        sendJson(res, 400, { error: 'invalid json' })
        return
      }
      const agent = typeof body.sessionId === 'string' ? ctx.agents.get(body.sessionId) : undefined
      if (agent === undefined) {
        sendJson(res, 404, { error: 'session not found' })
        return
      }
      if (typeof body.text !== 'string' || body.text.trim().length === 0) {
        sendJson(res, 400, { error: 'text required' })
        return
      }
      const context = typeof body.context === 'string' ? body.context.trim() : ''
      const level = body.detailLevel !== undefined
        ? body.detailLevel
        : readSettings().detailLevel
      const processOn = body.modelingProcess !== undefined
        ? body.modelingProcess === true
        : readSettings().modelingProcess === true
      const sessionKey = String(agent.id)
      const notes = []
      if (!detailIntroduced.has(sessionKey)) {
        // First prompt in this Session: explain the whole scale once.
        detailIntroduced.add(sessionKey)
        notes.push(detailGuidance(level))
        if (processOn) {
          processIntroduced.add(sessionKey)
          notes.push(MODELING_PROCESS_GUIDANCE)
        }
      } else {
        notes.push(detailBrief(level, processOn))
        if (processOn && !processIntroduced.has(sessionKey)) {
          processIntroduced.add(sessionKey)
          notes.push(MODELING_PROCESS_GUIDANCE)
        }
      }
      if (context.length > 0) notes.push('（Blender 上下文：' + context + '）')
      notes.push(body.text)
      const text = notes.join('\n\n')
      agent.followup({
        id: randomUUID(),
        role: 'user',
        content: [{ type: 'text', text }],
        source: { kind: 'user' },
      })
      sendJson(res, 200, { ok: true })
      return
    }

    sendJson(res, 404, { error: 'not found' })
  }
}

export const name = 'blender-mode'

export const inject = ['tools', 'agents', 'webServer', 'llm']

export function apply(ctx, config = {}) {
  const bridge = new Bridge(config)

  ctx.effect(() => () => bridge.close())

  const hud = makeHudHandler(ctx, bridge)
  ctx.effect(() => ctx.webServer.register({
    kind: 'prefix',
    path: '/blender-mode',
    handler: (req, res) => {
      Promise.resolve(hud(req, res)).catch((error) => {
        try {
          sendJson(res, 500, { error: String(error && error.message ? error.message : error) })
        } catch {
          // The response already settled.
        }
      })
    },
  }))

  ctx.tools.register({
    name: 'blender_exec',
    description:
      'Run Python inside the running Blender application. `bpy` is already available; assign a '
      + 'JSON-serializable value to `result` to return data. Use it for scene edits, renders, and '
      + 'inspections. Requires the Blender Mode Bridge add-on to be enabled in Blender.',
    parameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        code: {
          type: 'string',
          description: 'Python source executed inside Blender. `bpy` is in scope.',
        },
        description: {
          type: 'string',
          description: 'Short human-readable summary of what the script does.',
        },
      },
      required: ['code'],
    },
    output: {
      schema: execOutputSchema,
      render: (_args, value) => {
        const parts = []
        if (value.result.length > 0) parts.push(`result: ${value.result}`)
        if (value.stdout.length > 0) parts.push(`stdout:\n${value.stdout.trimEnd()}`)
        if (value.stderr.length > 0) parts.push(`stderr:\n${value.stderr.trimEnd()}`)
        if (parts.length === 0) parts.push(`脚本执行完成（${value.durationMs}ms），没有返回值。`)
        return [{ type: 'text', text: parts.join('\n\n') }]
      },
    },
    timeoutMs: 130000,
    isConcurrencySafe: () => false,
    async execute(args) {
      if (typeof args.code !== 'string' || args.code.trim().length === 0) {
        throw new Error('blender_exec 需要非空的 code 参数')
      }
      return bridge.call('exec', { code: args.code })
    },
    presentCall: args => ({
      card: 'generic',
      title: args.description || 'Blender: run Python',
      kind: 'execute',
      rawInput: args.code,
    }),
  })

  ctx.tools.register({
    name: 'blender_scene',
    description:
      'Read a compact summary of the currently open Blender scene: objects, transforms, selection, '
      + 'active object, frame, and render engine. Use it to learn the scene before editing it.',
    parameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        limit: {
          type: 'integer',
          description: 'Maximum objects to return (default 40, max 200).',
        },
      },
    },
    output: {
      schema: sceneOutputSchema,
      render: (_args, value) => {
        const lines = [
          `场景 “${value.scene}” · Blender ${value.blenderVersion} · ${value.totalObjects} 个物体`
          + ` · 帧 ${value.frame} · ${value.engine}`,
          `模式：${value.mode} · 活动物体：${value.activeObject || '无'}`,
        ]
        for (const object of value.objects) {
          const selected = object.selected ? ' *' : ''
          lines.push(
            `- ${object.name} [${object.type}]${selected}  loc ${vector(object.location)}`
            + `  rot ${vector(object.rotation)}  scale ${vector(object.scale)}`,
          )
        }
        if (value.objects.length < value.totalObjects) {
          lines.push(`… 其余 ${value.totalObjects - value.objects.length} 个物体未显示`)
        }
        return [{ type: 'text', text: lines.join('\n') }]
      },
    },
    timeoutMs: 30000,
    isConcurrencySafe: () => true,
    async execute(args) {
      const limit = Number.isInteger(args.limit) ? Math.min(Math.max(args.limit, 1), 200) : 40
      return bridge.call('scene', { limit })
    },
    presentCall: () => ({ card: 'generic', title: 'Blender: read scene', kind: 'read' }),
  })

  ctx.tools.register({
    name: 'blender_screenshot',
    description:
      'Render the current Blender scene to a PNG file and return its path. Use read_image on the path '
      + 'to look at the result. Requires an active camera in the scene.',
    parameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        width: { type: 'integer', description: 'Output width in pixels (default 960, max 2048).' },
        height: { type: 'integer', description: 'Output height in pixels (default 540, max 2048).' },
        path: { type: 'string', description: 'Optional absolute output path. Defaults to a temp file.' },
      },
    },
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          path: { type: 'string' },
          width: { type: 'integer' },
          height: { type: 'integer' },
          bytes: { type: 'integer' },
          engine: { type: 'string' },
        },
        required: ['path', 'width', 'height', 'bytes', 'engine'],
      },
      render: (_args, value) => [{
        type: 'text',
        text: `Screenshot saved to ${value.path} (${value.width}×${value.height}, ${value.engine}). `
          + 'Use read_image to view it.',
      }],
    },
    timeoutMs: 180000,
    isConcurrencySafe: () => false,
    async execute(args) {
      return bridge.call('screenshot', {
        width: Number.isInteger(args.width) ? args.width : undefined,
        height: Number.isInteger(args.height) ? args.height : undefined,
        path: typeof args.path === 'string' && args.path.length > 0 ? args.path : undefined,
      }, 170000)
    },
    presentCall: () => ({ card: 'generic', title: 'Blender: render screenshot', kind: 'other' }),
  })

  ctx.tools.register({
    name: 'blender_hud_open',
    description:
      'Open the Blender Mode overlay HUD (conversation/trace panel and composer) over the running Blender '
      + 'window. Use it when the user asks to enter Blender mode from chat. Blender must be running; the '
      + 'bridge add-on is only required for actual Blender control, not for the overlay itself.',
    parameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        activate: {
          type: 'boolean',
          description: 'Bring the Blender window to the front (default true).',
        },
      },
    },
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          ok: { type: 'boolean' },
          pid: { type: 'integer' },
          sessionId: { type: 'string' },
        },
        required: ['ok', 'pid', 'sessionId'],
      },
      render: (_args, value) => [{
        type: 'text',
        text: `Blender Mode HUD opened (pid ${value.pid}) for ${value.sessionId || 'no session'}.`,
      }],
    },
    timeoutMs: 15000,
    isConcurrencySafe: () => false,
    async execute(args, exec) {
      const origin = ctx.webServer.getOrigin()
      const sessionId = exec.agent ? String(exec.agent.id) : ''
      const hudArgs = ['--process', 'blender', '--base', origin]
      if (args.activate !== false) hudArgs.push('--activate')
      if (sessionId.length > 0) hudArgs.push('--session', sessionId)
      const child = spawn(HUD_EXE, hudArgs, { detached: true, stdio: 'ignore' })
      child.unref()
      return { ok: true, pid: child.pid || 0, sessionId }
    },
    presentCall: () => ({ card: 'generic', title: 'Open Blender Mode HUD', kind: 'other' }),
  })
}
