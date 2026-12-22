// 场景复现的纯函数：曲线归一化、求值、校验、时长与进度，以及「时:分:秒」输入框的换算。
// 与后端 Web/Scenarios/ScenarioValidator.cs、ScenarioCurveEvaluator.cs 保持同一套规则；
// 后端是权威校验，这里只负责在界面上提前给出同样的错误。

export const SPEED_MIN = 0.1
export const SPEED_MAX = 3600
export const MAX_POINTS_PER_CURVE = 2000
export const MAX_NAME_LENGTH = 100
export const MAX_DESCRIPTION_LENGTH = 500

/** 四条曲线的定义：key 与后端 ScenarioDefinition 的属性名一致（camelCase）。 */
export const CURVE_SPECS = [
  {
    key: 'loadActiveKw',
    label: '负载有功',
    unit: 'kW',
    min: -Infinity,
    max: 0,
    hint: '只能 ≤0，负值=从电网取电',
    color: '#1e6abc'
  },
  {
    key: 'loadReactiveKvar',
    label: '负载无功',
    unit: 'kvar',
    min: -Infinity,
    max: Infinity,
    hint: '可正可负，正=升压支撑',
    color: '#7b61ff'
  },
  {
    key: 'irradianceWm2',
    label: '光照',
    unit: 'W/㎡',
    min: 0,
    max: 1000,
    hint: '全站光伏共用，0~1000（1000=正对）',
    color: '#e6a23c'
  },
  {
    key: 'temperatureC',
    label: '温度',
    unit: '℃',
    min: -40,
    max: 90,
    hint: '同时作用于光伏方阵与储能舱/PCS',
    color: '#f56c6c'
  }
]

export function emptyScenario() {
  return {
    id: '',
    name: '',
    description: '',
    speed: 1,
    loadActiveKw: { points: [] },
    loadReactiveKvar: { points: [] },
    irradianceWm2: { points: [] },
    temperatureC: { points: [] }
  }
}

/** 新建场景的默认模板：一条 24 小时典型晴天曲线（时间单位：秒）。 */
export function templateScenario() {
  const h = 3600
  return {
    id: '',
    name: '',
    description: '',
    speed: 60,
    loadActiveKw: {
      points: [
        { timeSeconds: 0, value: -300 },
        { timeSeconds: 6 * h, value: -800 },
        { timeSeconds: 12 * h, value: -1200 },
        { timeSeconds: 18 * h, value: -1500 },
        { timeSeconds: 24 * h, value: -600 }
      ]
    },
    loadReactiveKvar: {
      points: [
        { timeSeconds: 0, value: 0 },
        { timeSeconds: 12 * h, value: -200 },
        { timeSeconds: 24 * h, value: 0 }
      ]
    },
    irradianceWm2: {
      points: [
        { timeSeconds: 0, value: 0 },
        { timeSeconds: 6 * h, value: 0 },
        { timeSeconds: 9 * h, value: 450 },
        { timeSeconds: 12 * h, value: 1000 },
        { timeSeconds: 15 * h, value: 450 },
        { timeSeconds: 18 * h, value: 0 },
        { timeSeconds: 24 * h, value: 0 }
      ]
    },
    temperatureC: {
      points: [
        { timeSeconds: 0, value: 18 },
        { timeSeconds: 6 * h, value: 20 },
        { timeSeconds: 14 * h, value: 38 },
        { timeSeconds: 24 * h, value: 22 }
      ]
    }
  }
}

/** 空串、null、undefined 都算无效（NaN），不能被 Number() 悄悄变成 0。 */
export function toFiniteNumber(v) {
  if (v === '' || v === null || v === undefined) return NaN
  return Number(v)
}

const pad2 = n => String(n).padStart(2, '0')

/** 「时:分:秒」三个输入框的取值范围。小时不封顶 24（场景可以跨天）；秒允许小数。 */
export const TIME_PART_LIMITS = {
  hours: { min: 0, max: 999 },
  minutes: { min: 0, max: 59 },
  seconds: { min: 0, max: 59.999 }
}

/** 输入过程中过滤：只留数字；秒允许一个小数点。 */
export function sanitizeTimePart(part, raw) {
  let text = String(raw ?? '').replace(/[^\d.]/g, '')
  if (part === 'seconds') {
    const dot = text.indexOf('.')
    if (dot >= 0) text = text.slice(0, dot + 1) + text.slice(dot + 1).replace(/\./g, '')
  } else {
    text = text.replace(/\./g, '')
  }
  return text
}

/** 失焦时规整：清空或非法 → 00，越界 → 钳到范围内，整数补成两位。 */
export function normalizeTimePart(part, raw) {
  const text = sanitizeTimePart(part, raw)
  if (text === '' || text === '.') return '00'
  const n = Number(text)
  const limit = TIME_PART_LIMITS[part]
  if (!limit || !Number.isFinite(n)) return '00'
  const v = Math.min(limit.max, Math.max(limit.min, n))
  if (!Number.isInteger(v)) return String(v)
  return pad2(v)
}

/** 秒 → 三个输入框的显示值（字符串，已补零）。 */
export function secondsToParts(totalSeconds) {
  const t = toFiniteNumber(totalSeconds)
  if (!Number.isFinite(t) || t < 0) return { hours: '00', minutes: '00', seconds: '00' }
  const whole = Math.floor(t)
  const frac = t - whole
  const h = Math.floor(whole / 3600)
  const m = Math.floor((whole % 3600) / 60)
  const s = whole % 60 + frac
  return { hours: pad2(h), minutes: pad2(m), seconds: Number.isInteger(s) ? pad2(s) : String(s) }
}

/** 三个输入框 → 秒；任一格无效则结果为 NaN（由校验报错）。 */
export function partsToSeconds(parts) {
  return (
    toFiniteNumber(parts?.hours) * 3600 +
    toFiniteNumber(parts?.minutes) * 60 +
    toFiniteNumber(parts?.seconds)
  )
}

/**
 * 取一个点的时刻（秒）。兼容两种形状：
 * 存盘/接口的点 `{ timeSeconds, value }`，和编辑器里的一行 `{ hours, minutes, seconds, value }`。
 */
export function pointTimeSeconds(point) {
  if (!point || typeof point !== 'object') return NaN
  if (point.timeSeconds === undefined) return partsToSeconds(point)
  return toFiniteNumber(point.timeSeconds)
}

/** 把任意输入整理成点数组；保持录入顺序（不排序），null/undefined 丢弃。 */
export function normalizePoints(points) {
  if (!Array.isArray(points)) return []
  return points
    .filter(p => p && typeof p === 'object')
    .map(p => ({ timeSeconds: pointTimeSeconds(p), value: toFiniteNumber(p.value) }))
}

/** 线性插值求值；空曲线返回 null（不驱动该量）。首点之前取首值，末点之后取末值。 */
export function evaluateCurve(points, timeSeconds) {
  const pts = normalizePoints(points).slice().sort((a, b) => a.timeSeconds - b.timeSeconds)
  if (!pts.length) return null
  const t = toFiniteNumber(timeSeconds)
  if (!Number.isFinite(t) || t <= pts[0].timeSeconds) return pts[0].value
  const last = pts[pts.length - 1]
  if (t >= last.timeSeconds) return last.value

  let lo = 0
  let hi = pts.length - 1
  while (hi - lo > 1) {
    const mid = lo + Math.floor((hi - lo) / 2)
    if (pts[mid].timeSeconds <= t) lo = mid
    else hi = mid
  }
  const a = pts[lo]
  const b = pts[hi]
  const span = b.timeSeconds - a.timeSeconds
  if (span <= 0) return b.value
  return a.value + ((b.value - a.value) * (t - a.timeSeconds)) / span
}

/** 曲线时长（秒）：各点时刻的最大值（录入顺序不保证递增，所以不取末点）。 */
export function curveDuration(points) {
  const pts = normalizePoints(points)
  if (!pts.length) return 0
  return Math.max(0, ...pts.map(p => (Number.isFinite(p.timeSeconds) ? p.timeSeconds : 0)))
}

/** 场景总时长：各曲线时长的最大值。 */
export function scenarioDuration(scenario) {
  return Math.max(...CURVE_SPECS.map(spec => curveDuration(curveOf(scenario, spec.key))))
}

export function isValidSpeed(speed) {
  const s = toFiniteNumber(speed)
  return Number.isFinite(s) && s >= SPEED_MIN && s <= SPEED_MAX
}

function curveOf(scenario, key) {
  const curve = scenario?.[key]
  return curve && Array.isArray(curve.points) ? curve.points : []
}

function rangeError(spec, value) {
  if (spec.key === 'loadActiveKw' && value > 0) return '负载有功只能 ≤0（负值=消耗）'
  if (value < spec.min) return `不能小于 ${spec.min} ${spec.unit}`
  if (value > spec.max) return `不能大于 ${spec.max} ${spec.unit}`
  return null
}

/** 秒 → 时:分:秒（小时不封顶 24），用于提示文案里定位是哪一行。 */
export function formatClock(seconds) {
  const t = toFiniteNumber(seconds)
  if (!Number.isFinite(t) || t < 0) return '--:--:--'
  const whole = Math.floor(t)
  const frac = t - whole
  const h = Math.floor(whole / 3600)
  const m = Math.floor((whole % 3600) / 60)
  const s = whole % 60 + frac
  return `${pad2(h)}:${pad2(m)}:${Number.isInteger(s) ? pad2(s) : String(s)}`
}

/**
 * 找出时间乱序的曲线：按录入顺序，后一行的时刻早于上一行即算乱序。
 * 每条曲线只报第一处；等时刻不算乱序（由「重复的时间点」另行报错）。
 */
export function findOrderIssues(scenario) {
  const issues = []
  for (const spec of CURVE_SPECS) {
    const pts = normalizePoints(curveOf(scenario, spec.key))
    for (let i = 1; i < pts.length; i++) {
      const prev = pts[i - 1].timeSeconds
      const cur = pts[i].timeSeconds
      if (Number.isFinite(prev) && Number.isFinite(cur) && cur < prev) {
        issues.push({ key: spec.key, label: spec.label, index: i, prevTime: prev, time: cur })
        break
      }
    }
  }
  return issues
}

export function describeOrderIssue({ label, index, prevTime, time }) {
  return `${label}曲线的时间没有按先后顺序排列：第 ${index + 1} 行（${formatClock(time)}）早于第 ${index} 行（${formatClock(prevTime)}）。请按时间先后调整后再保存。`
}

/** 只校验四条曲线（量程、时间顺序、重复时刻）；不涉及名称与倍速。CSV 导入也用它。 */
export function validateCurves(scenario) {
  const errors = []
  for (const spec of CURVE_SPECS) {
    const raw = curveOf(scenario, spec.key)
    if (raw.length > MAX_POINTS_PER_CURVE) {
      errors.push(`${spec.label}曲线最多 ${MAX_POINTS_PER_CURVE} 个点`)
      continue
    }

    const pts = normalizePoints(raw)
    let bad = false
    for (let i = 0; i < pts.length; i++) {
      const p = pts[i]
      if (!Number.isFinite(p.timeSeconds) || p.timeSeconds < 0) {
        errors.push(`${spec.label}曲线第 ${i + 1} 个点的时间须为不小于 0 的有限数（秒）`)
        bad = true
        break
      }
      if (!Number.isFinite(p.value)) {
        errors.push(`${spec.label}曲线第 ${i + 1} 个点的数值不是有限数`)
        bad = true
        break
      }
      const range = rangeError(spec, p.value)
      if (range) {
        errors.push(`${spec.label}曲线第 ${i + 1} 个点：${range}`)
        bad = true
        break
      }
    }
    if (bad) continue

    // 时间必须按录入顺序递增：乱序不重排，直接报错（与后端一致）
    for (let i = 1; i < pts.length; i++) {
      const prev = pts[i - 1].timeSeconds
      const cur = pts[i].timeSeconds
      if (cur < prev) {
        errors.push(describeOrderIssue({ label: spec.label, index: i, prevTime: prev, time: cur }))
        break
      }
      if (cur === prev) {
        errors.push(`${spec.label}曲线在 ${cur} s 处有重复的时间点`)
        break
      }
    }
  }
  return errors
}

/** 与后端同一套规则；返回错误文字数组，空数组表示通过。 */
export function validateScenario(scenario) {
  const errors = []
  if (!scenario || typeof scenario !== 'object') return ['场景内容为空']

  const name = String(scenario.name ?? '').trim()
  if (!name) errors.push('场景名称不能为空')
  else if (name.length > MAX_NAME_LENGTH) errors.push(`场景名称不能超过 ${MAX_NAME_LENGTH} 个字符`)

  if (String(scenario.description ?? '').trim().length > MAX_DESCRIPTION_LENGTH)
    errors.push(`场景说明不能超过 ${MAX_DESCRIPTION_LENGTH} 个字符`)

  if (!isValidSpeed(scenario.speed))
    errors.push(`默认倍速须在 ${SPEED_MIN}~${SPEED_MAX} 之间`)

  errors.push(...validateCurves(scenario))

  const anyPoints = CURVE_SPECS.some(spec => curveOf(scenario, spec.key).length > 0)
  if (!anyPoints) errors.push('场景至少需要一条曲线')
  return errors
}

/** 图表用：把曲线整理成 ECharts 的 [[t, v], ...]；保持录入顺序，无效点丢弃。 */
export function toSeriesData(points) {
  return normalizePoints(points)
    .filter(p => Number.isFinite(p.timeSeconds) && Number.isFinite(p.value))
    .map(p => [p.timeSeconds, p.value])
}

export function formatDuration(seconds) {
  const s = Math.max(0, Math.round(toFiniteNumber(seconds) || 0))
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const r = s % 60
  if (h) return `${h}h ${pad2(m)}m ${pad2(r)}s`
  if (m) return `${m}m ${pad2(r)}s`
  return `${r}s`
}

/** 运行进度百分比（0~100）；没有时长时返回 0。 */
export function progressPercent(status) {
  const duration = toFiniteNumber(status?.durationSeconds)
  const t = toFiniteNumber(status?.scenarioTimeSeconds)
  if (!Number.isFinite(duration) || duration <= 0 || !Number.isFinite(t)) return 0
  return Math.min(100, Math.max(0, (t / duration) * 100))
}

// ---------------------------------------------------------------------------
// CSV 导入 / 导出模板
// ---------------------------------------------------------------------------

/**
 * CSV 列定义。header 是导出模板里的表头；match 是导入时识别列用的关键字，
 * 按表头文字包含匹配，所以带单位或写成「时间(s)」「光照」也能认。
 */
export const CSV_COLUMNS = [
  { key: 'time', header: '时间', match: ['时间', '时刻', 'time'] },
  { key: 'loadActiveKw', header: '负载有功(kW)', match: ['负载有功', '有功'] },
  { key: 'loadReactiveKvar', header: '负载无功(kvar)', match: ['负载无功', '无功'] },
  { key: 'irradianceWm2', header: '光伏辐照(W/㎡)', match: ['辐照', '光照', '光伏'] },
  { key: 'temperatureC', header: '温度(℃)', match: ['温度', '气温'] }
]

/** 导出模板里的示例行：一条按时间递增的典型日曲线。 */
const TEMPLATE_CSV_ROWS = [
  { timeSeconds: 0, loadActiveKw: -300, loadReactiveKvar: 0, irradianceWm2: 0, temperatureC: 18 },
  { timeSeconds: 6 * 3600, loadActiveKw: -800, loadReactiveKvar: 0, irradianceWm2: 0, temperatureC: 20 },
  { timeSeconds: 9 * 3600, loadActiveKw: -1000, loadReactiveKvar: -100, irradianceWm2: 450, temperatureC: 28 },
  { timeSeconds: 12 * 3600, loadActiveKw: -1200, loadReactiveKvar: -200, irradianceWm2: 1000, temperatureC: 35 },
  { timeSeconds: 15 * 3600, loadActiveKw: -1300, loadReactiveKvar: -100, irradianceWm2: 450, temperatureC: 33 },
  { timeSeconds: 18 * 3600, loadActiveKw: -1500, loadReactiveKvar: 0, irradianceWm2: 0, temperatureC: 30 },
  { timeSeconds: 24 * 3600, loadActiveKw: -600, loadReactiveKvar: 0, irradianceWm2: 0, temperatureC: 22 }
]

/**
 * 时间单元格 → 秒。接受「时:分:秒」（分、秒须小于 60）和纯秒数；无法识别返回 NaN。
 */
export function parseClockCell(raw) {
  const text = String(raw ?? '').trim()
  if (text === '') return NaN

  if (text.includes(':')) {
    const parts = text.split(':')
    if (parts.length !== 3) return NaN
    const nums = parts.map(p => (p.trim() === '' ? NaN : Number(p)))
    const [h, m, s] = nums
    if (!nums.every(Number.isFinite) || h < 0 || m < 0 || m >= 60 || s < 0 || s >= 60) return NaN
    return h * 3600 + m * 60 + s
  }

  const n = Number(text)
  return Number.isFinite(n) && n >= 0 ? n : NaN
}

function matchCsvHeader(cell) {
  const text = String(cell ?? '').trim().toLowerCase()
  if (!text) return null
  for (const col of CSV_COLUMNS) {
    if (col.match.some(keyword => text.includes(keyword.toLowerCase()))) return col.key
  }
  return null
}

function labelOf(key) {
  return CURVE_SPECS.find(spec => spec.key === key)?.label || key
}

/**
 * 导出模板内容：UTF-8 带 BOM（Excel 直接打开不乱码），CRLF 换行，表头 + 示例行。
 * 返回字符串，调用方直接塞进 Blob。
 */
export function buildTemplateCsv() {
  const header = CSV_COLUMNS.map(col => col.header).join(',')
  const rows = TEMPLATE_CSV_ROWS.map(row =>
    [formatClock(row.timeSeconds), ...CURVE_SPECS.map(spec => row[spec.key] ?? '')].join(',')
  )
  return '\uFEFF' + [header, ...rows].join('\r\n') + '\r\n'
}

/**
 * 按字节识别编码：先按 UTF-8 严格解码，失败再按 GBK（中文 Windows 上 Excel 另存的 CSV）。
 * 两者都不行时返回错误。
 */
export function decodeCsvBytes(bytes) {
  const data = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes)
  try {
    return { ok: true, text: new TextDecoder('utf-8', { fatal: true }).decode(data), encoding: 'utf-8' }
  } catch {
    try {
      return { ok: true, text: new TextDecoder('gbk').decode(data), encoding: 'gbk' }
    } catch {
      return { ok: false, error: '无法识别文件编码，请另存为 UTF-8 或 GBK 的 CSV' }
    }
  }
}

/**
 * 解析 CSV 文本 → 四条曲线。成功返回 { ok: true, curves, rowCount }；
 * 失败返回 { ok: false, error }，error 是给用户看的中文说明（带行号）。
 *
 * 规则：首行是表头；每行一个时刻，空单元格表示该时刻这一量没有点；
 * 时间必须按行序不减（倒序即失败）；数值非法、越界、同一曲线同一时刻重复都算失败。
 */
export function parseScenarioCsv(text) {
  const lines = String(text ?? '').replace(/^\uFEFF/, '').split(/\r?\n/)
  const rows = []
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].trim()
    if (line !== '') rows.push({ lineNo: i + 1, cells: line.split(',').map(c => c.trim()) })
  }

  if (rows.length === 0) return { ok: false, error: '文件是空的' }
  if (rows.length === 1) return { ok: false, error: 'CSV 里只有表头，没有数据行' }

  const columnIndex = {}
  for (const cell of rows[0].cells) {
    const key = matchCsvHeader(cell)
    if (!key) continue
    if (columnIndex[key] !== undefined) return { ok: false, error: `表头「${cell}」重复` }
    columnIndex[key] = rows[0].cells.indexOf(cell)
  }

  if (columnIndex.time === undefined) return { ok: false, error: '表头里找不到「时间」列' }

  const curveKeys = CURVE_SPECS.map(spec => spec.key).filter(key => columnIndex[key] !== undefined)
  if (!curveKeys.length) {
    return { ok: false, error: '表头里没有可识别的曲线列（负载有功 / 负载无功 / 光伏辐照 / 温度）' }
  }

  const curves = {}
  for (const spec of CURVE_SPECS) curves[spec.key] = { points: [] }

  let prevTime = null
  let prevLine = 0
  for (let r = 1; r < rows.length; r++) {
    const { lineNo, cells } = rows[r]
    const rawTime = cells[columnIndex.time] ?? ''
    const time = parseClockCell(rawTime)
    if (!Number.isFinite(time)) {
      return { ok: false, error: `第 ${lineNo} 行的时间「${rawTime}」不是「时:分:秒」或秒数` }
    }
    if (prevTime !== null && time < prevTime) {
      return {
        ok: false,
        error: `时间没有按先后顺序排列：第 ${lineNo} 行（${formatClock(time)}）早于第 ${prevLine} 行（${formatClock(prevTime)}）`
      }
    }
    prevTime = time
    prevLine = lineNo

    for (const key of curveKeys) {
      const raw = cells[columnIndex[key]] ?? ''
      if (raw === '') continue
      const value = Number(raw)
      if (!Number.isFinite(value)) {
        return { ok: false, error: `第 ${lineNo} 行的${labelOf(key)}「${raw}」不是数字` }
      }
      curves[key].points.push({ timeSeconds: time, value })
    }
  }

  if (!CURVE_SPECS.some(spec => curves[spec.key].points.length > 0)) {
    return { ok: false, error: 'CSV 里没有任何数据点（曲线列都是空的）' }
  }

  const errors = validateCurves(curves)
  if (errors.length) return { ok: false, error: errors[0] }

  return { ok: true, curves, rowCount: rows.length - 1 }
}
