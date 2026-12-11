// 场景复现的纯函数：曲线归一化、求值、校验、时长与进度。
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

function toFiniteNumber(v) {
  if (v === '' || v === null || v === undefined) return NaN
  return Number(v)
}

/** 把任意输入整理成按时间升序的点数组；无效点原样保留（由校验报错），null/undefined 丢弃。 */
export function normalizePoints(points) {
  if (!Array.isArray(points)) return []
  return points
    .filter(p => p && typeof p === 'object')
    .map(p => ({ timeSeconds: toFiniteNumber(p.timeSeconds), value: toFiniteNumber(p.value) }))
    .sort((a, b) => {
      const ta = Number.isFinite(a.timeSeconds) ? a.timeSeconds : Number.MAX_VALUE
      const tb = Number.isFinite(b.timeSeconds) ? b.timeSeconds : Number.MAX_VALUE
      return ta - tb
    })
}

function curveOf(scenario, key) {
  const curve = scenario?.[key]
  return curve && Array.isArray(curve.points) ? curve.points : []
}

/** 线性插值求值；空曲线返回 null（不驱动该量）。首点之前取首值，末点之后取末值。 */
export function evaluateCurve(points, timeSeconds) {
  const pts = normalizePoints(points)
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

export function curveDuration(points) {
  const pts = normalizePoints(points)
  if (!pts.length) return 0
  return Math.max(0, pts[pts.length - 1].timeSeconds)
}

/** 场景总时长：各曲线末点时间的最大值。 */
export function scenarioDuration(scenario) {
  return Math.max(...CURVE_SPECS.map(spec => curveDuration(curveOf(scenario, spec.key))))
}

export function isValidSpeed(speed) {
  const s = toFiniteNumber(speed)
  return Number.isFinite(s) && s >= SPEED_MIN && s <= SPEED_MAX
}

function rangeError(spec, value) {
  if (spec.key === 'loadActiveKw' && value > 0) return '负载有功只能 ≤0（负值=消耗）'
  if (value < spec.min) return `不能小于 ${spec.min} ${spec.unit}`
  if (value > spec.max) return `不能大于 ${spec.max} ${spec.unit}`
  return null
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

  let anyPoints = false
  for (const spec of CURVE_SPECS) {
    const raw = curveOf(scenario, spec.key)
    if (raw.length) anyPoints = true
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

    for (let i = 1; i < pts.length; i++) {
      if (pts[i].timeSeconds === pts[i - 1].timeSeconds) {
        errors.push(`${spec.label}曲线在 ${pts[i].timeSeconds} s 处有重复的时间点`)
        break
      }
    }
  }

  if (!anyPoints) errors.push('场景至少需要一条曲线')
  return errors
}

/** 图表用：把曲线整理成 ECharts 的 [[t, v], ...]；无效点丢弃。 */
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
  const pad = n => String(n).padStart(2, '0')
  if (h) return `${h}h ${pad(m)}m ${pad(r)}s`
  if (m) return `${m}m ${pad(r)}s`
  return `${r}s`
}

/** 运行进度百分比（0~100）；没有时长时返回 0。 */
export function progressPercent(status) {
  const duration = toFiniteNumber(status?.durationSeconds)
  const t = toFiniteNumber(status?.scenarioTimeSeconds)
  if (!Number.isFinite(duration) || duration <= 0 || !Number.isFinite(t)) return 0
  return Math.min(100, Math.max(0, (t / duration) * 100))
}
