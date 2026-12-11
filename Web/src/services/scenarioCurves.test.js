import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import {
  CURVE_SPECS,
  SPEED_MAX,
  SPEED_MIN,
  curveDuration,
  emptyScenario,
  evaluateCurve,
  formatDuration,
  isValidSpeed,
  normalizePoints,
  progressPercent,
  scenarioDuration,
  templateScenario,
  toSeriesData,
  validateScenario
} from './scenarioCurves.js'

const curve = (...pairs) => ({ points: pairs.map(([timeSeconds, value]) => ({ timeSeconds, value })) })

describe('normalizePoints', () => {
  it('sorts by time and coerces numeric strings', () => {
    const pts = normalizePoints([
      { timeSeconds: '60', value: '-400' },
      { timeSeconds: 0, value: -100 },
      { timeSeconds: 30, value: -250 }
    ])
    assert.deepEqual(pts.map(p => p.timeSeconds), [0, 30, 60])
    assert.deepEqual(pts.map(p => p.value), [-100, -250, -400])
  })

  it('drops null entries and tolerates non-arrays', () => {
    assert.deepEqual(normalizePoints(null), [])
    assert.deepEqual(normalizePoints([null, undefined, { timeSeconds: 1, value: 2 }]), [{ timeSeconds: 1, value: 2 }])
  })

  it('keeps invalid numbers so validation can report them', () => {
    const pts = normalizePoints([{ timeSeconds: '', value: '' }])
    assert.equal(pts.length, 1)
    assert.ok(Number.isNaN(pts[0].timeSeconds))
    assert.ok(Number.isNaN(pts[0].value))
  })
})

describe('evaluateCurve', () => {
  it('returns null for an empty curve', () => {
    assert.equal(evaluateCurve([], 10), null)
    assert.equal(evaluateCurve(null, 10), null)
  })

  it('interpolates linearly between points', () => {
    const c = curve([0, -100], [60, -400])
    assert.equal(evaluateCurve(c.points, 0), -100)
    assert.equal(evaluateCurve(c.points, 30), -250)
    assert.equal(evaluateCurve(c.points, 60), -400)
  })

  it('clamps before the first and after the last point', () => {
    const c = curve([10, 200], [20, 800])
    assert.equal(evaluateCurve(c.points, 0), 200)
    assert.equal(evaluateCurve(c.points, 9999), 800)
  })

  it('is constant for a single point', () => {
    const c = curve([5, 25])
    assert.equal(evaluateCurve(c.points, 0), 25)
    assert.equal(evaluateCurve(c.points, 500), 25)
  })

  it('sorts unsorted input before evaluating', () => {
    const c = curve([60, -400], [0, -100])
    assert.equal(evaluateCurve(c.points, 30), -250)
  })

  it('finds the right segment among many points', () => {
    const c = curve([0, 0], [10, 100], [20, 50], [30, 75], [40, 25])
    assert.equal(evaluateCurve(c.points, 15), 75)    // 区间 (10,100)-(20,50)
    assert.equal(evaluateCurve(c.points, 25), 62.5)  // 区间 (20,50)-(30,75)
    assert.equal(evaluateCurve(c.points, 35), 50)    // 区间 (30,75)-(40,25)
  })
})

describe('durations', () => {
  it('takes the last point time of a curve', () => {
    assert.equal(curveDuration(curve([0, 1], [120, 2]).points), 120)
    assert.equal(curveDuration([]), 0)
  })

  it('takes the maximum across the four curves', () => {
    const s = emptyScenario()
    s.loadActiveKw = curve([0, -100], [60, -200])
    s.loadReactiveKvar = curve([0, 0], [30, 10])
    s.irradianceWm2 = curve([0, 0], [120, 1000])
    assert.equal(scenarioDuration(s), 120)
    assert.equal(scenarioDuration(emptyScenario()), 0)
  })
})

describe('validateScenario', () => {
  const valid = () => {
    const s = emptyScenario()
    s.name = '晴天'
    s.loadActiveKw = curve([0, -100], [60, -400])
    return s
  }

  it('accepts a valid scenario', () => {
    assert.deepEqual(validateScenario(valid()), [])
  })

  it('accepts the built-in template', () => {
    const s = templateScenario()
    s.name = '模板'
    assert.deepEqual(validateScenario(s), [])
  })

  it('rejects an empty name and a blank name', () => {
    assert.ok(validateScenario(valid()).length === 0)
    const s = valid()
    s.name = '   '
    assert.match(validateScenario(s).join('|'), /名称/)
  })

  it('rejects a scenario without any curve', () => {
    const s = emptyScenario()
    s.name = '空'
    assert.match(validateScenario(s).join('|'), /至少需要一条曲线/)
  })

  it('rejects positive load active power', () => {
    const s = valid()
    s.loadActiveKw = curve([0, 100])
    assert.match(validateScenario(s).join('|'), /负载有功/)
  })

  it('rejects out-of-range irradiance and temperature', () => {
    const hot = valid()
    hot.irradianceWm2 = curve([0, 1200])
    assert.match(validateScenario(hot).join('|'), /光照/)

    const cold = valid()
    cold.temperatureC = curve([0, -60])
    assert.match(validateScenario(cold).join('|'), /温度/)
  })

  it('rejects duplicate times, negative times and non-finite values', () => {
    const dup = valid()
    dup.irradianceWm2 = curve([0, 0], [30, 500], [30, 600])
    assert.match(validateScenario(dup).join('|'), /重复的时间点/)

    const neg = valid()
    neg.loadActiveKw = curve([-1, -100])
    assert.ok(validateScenario(neg).length > 0)

    const nan = valid()
    nan.loadActiveKw = curve([0, NaN])
    assert.ok(validateScenario(nan).length > 0)
  })

  it('checks the speed range', () => {
    for (const speed of [0, -1, SPEED_MIN / 2, SPEED_MAX + 1, NaN]) {
      const s = valid()
      s.speed = speed
      assert.match(validateScenario(s).join('|'), /倍速/)
      assert.equal(isValidSpeed(speed), false)
    }
    for (const speed of [SPEED_MIN, 1, 60, SPEED_MAX]) {
      const s = valid()
      s.speed = speed
      assert.deepEqual(validateScenario(s), [])
      assert.equal(isValidSpeed(speed), true)
    }
  })
})

describe('toSeriesData', () => {
  it('drops invalid points and keeps order', () => {
    const data = toSeriesData([{ timeSeconds: 60, value: 2 }, { timeSeconds: '', value: 1 }, { timeSeconds: 0, value: 3 }])
    assert.deepEqual(data, [[0, 3], [60, 2]])
  })
})

describe('formatDuration', () => {
  it('formats seconds, minutes and hours', () => {
    assert.equal(formatDuration(0), '0s')
    assert.equal(formatDuration(45), '45s')
    assert.equal(formatDuration(125), '2m 05s')
    assert.equal(formatDuration(3723), '1h 02m 03s')
    assert.equal(formatDuration(-5), '0s')
    assert.equal(formatDuration('abc'), '0s')
  })
})

describe('progressPercent', () => {
  it('computes a clamped percentage', () => {
    assert.equal(progressPercent({ scenarioTimeSeconds: 30, durationSeconds: 60 }), 50)
    assert.equal(progressPercent({ scenarioTimeSeconds: 90, durationSeconds: 60 }), 100)
    assert.equal(progressPercent({ scenarioTimeSeconds: -1, durationSeconds: 60 }), 0)
    assert.equal(progressPercent({ scenarioTimeSeconds: 1, durationSeconds: 0 }), 0)
    assert.equal(progressPercent(null), 0)
  })
})

describe('curve specs', () => {
  it('cover the four backend curve properties', () => {
    assert.deepEqual(CURVE_SPECS.map(s => s.key), [
      'loadActiveKw',
      'loadReactiveKvar',
      'irradianceWm2',
      'temperatureC'
    ])
  })
})
