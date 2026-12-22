import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import {
  CSV_COLUMNS,
  CURVE_SPECS,
  SPEED_MAX,
  SPEED_MIN,
  buildTemplateCsv,
  curveDuration,
  decodeCsvBytes,
  describeOrderIssue,
  emptyScenario,
  evaluateCurve,
  findOrderIssues,
  formatClock,
  formatDuration,
  isValidSpeed,
  normalizePoints,
  normalizeTimePart,
  parseClockCell,
  parseScenarioCsv,
  partsToSeconds,
  pointTimeSeconds,
  progressPercent,
  sanitizeTimePart,
  scenarioDuration,
  secondsToParts,
  templateScenario,
  toFiniteNumber,
  toSeriesData,
  validateCurves,
  validateScenario
} from './scenarioCurves.js'

const curve = (...pairs) => ({ points: pairs.map(([timeSeconds, value]) => ({ timeSeconds, value })) })
const row = (hours, minutes, seconds, value = 0) => ({ hours, minutes, seconds, value })

describe('toFiniteNumber', () => {
  it('treats empty, null and undefined as invalid instead of zero', () => {
    for (const v of ['', null, undefined]) assert.ok(Number.isNaN(toFiniteNumber(v)))
    assert.equal(toFiniteNumber('12'), 12)
    assert.equal(toFiniteNumber(0), 0)
  })
})

describe('time part inputs', () => {
  it('sanitizes typed text: digits only, one dot for seconds', () => {
    assert.equal(sanitizeTimePart('hours', '1a2'), '12')
    assert.equal(sanitizeTimePart('minutes', '1.5'), '15')
    assert.equal(sanitizeTimePart('seconds', '1.5.7'), '1.57')
    assert.equal(sanitizeTimePart('seconds', 'abc'), '')
  })

  it('normalizes on blur: empty to 00, clamps, pads to two digits', () => {
    assert.equal(normalizeTimePart('hours', ''), '00')
    assert.equal(normalizeTimePart('hours', '.'), '00')
    assert.equal(normalizeTimePart('hours', '7'), '07')
    assert.equal(normalizeTimePart('hours', '30'), '30')
    assert.equal(normalizeTimePart('hours', '5000'), '999')
    assert.equal(normalizeTimePart('minutes', '75'), '59')
    assert.equal(normalizeTimePart('seconds', '9'), '09')
    assert.equal(normalizeTimePart('seconds', '60'), '59.999')
    assert.equal(normalizeTimePart('seconds', '30.5'), '30.5')
  })

  it('converts seconds to padded parts and back', () => {
    assert.deepEqual(secondsToParts(0), { hours: '00', minutes: '00', seconds: '00' })
    assert.deepEqual(secondsToParts(3723), { hours: '01', minutes: '02', seconds: '03' })
    assert.deepEqual(secondsToParts(90000), { hours: '25', minutes: '00', seconds: '00' })
    assert.deepEqual(secondsToParts(30.5), { hours: '00', minutes: '00', seconds: '30.5' })
    assert.deepEqual(secondsToParts(NaN), { hours: '00', minutes: '00', seconds: '00' })
    assert.deepEqual(secondsToParts(-5), { hours: '00', minutes: '00', seconds: '00' })

    assert.equal(partsToSeconds({ hours: '01', minutes: '02', seconds: '03' }), 3723)
    assert.equal(partsToSeconds({ hours: '00', minutes: '00', seconds: '00' }), 0)
    assert.equal(partsToSeconds({ hours: '25', minutes: '00', seconds: '00' }), 90000)
    assert.equal(partsToSeconds({ hours: '00', minutes: '00', seconds: '30.5' }), 30.5)
    assert.ok(Number.isNaN(partsToSeconds({ hours: '', minutes: '00', seconds: '00' })))
  })

  it('round-trips whole-second times', () => {
    for (const t of [0, 59, 60, 3599, 3600, 86399, 86400, 359999]) {
      assert.equal(partsToSeconds(secondsToParts(t)), t)
    }
  })

  it('reads the time from either a stored point or an editor row', () => {
    assert.equal(pointTimeSeconds({ timeSeconds: 120, value: 1 }), 120)
    assert.equal(pointTimeSeconds(row('00', '02', '00', 1)), 120)
    assert.ok(Number.isNaN(pointTimeSeconds(null)))
  })

  it('formats a clock for messages', () => {
    assert.equal(formatClock(0), '00:00:00')
    assert.equal(formatClock(3723), '01:02:03')
    assert.equal(formatClock(90000), '25:00:00')
    assert.equal(formatClock(30.5), '00:00:30.5')
    assert.equal(formatClock(NaN), '--:--:--')
  })
})

describe('normalizePoints', () => {
  it('keeps entry order and coerces numeric strings', () => {
    const pts = normalizePoints([
      { timeSeconds: '60', value: '-400' },
      { timeSeconds: 0, value: -100 },
      { timeSeconds: 30, value: -250 }
    ])
    assert.deepEqual(pts.map(p => p.timeSeconds), [60, 0, 30])
    assert.deepEqual(pts.map(p => p.value), [-400, -100, -250])
  })

  it('accepts editor rows with hour/minute/second parts', () => {
    const pts = normalizePoints([row('01', '00', '00', -200), row('00', '30', '00', -100)])
    assert.deepEqual(pts.map(p => p.timeSeconds), [3600, 1800])
    assert.deepEqual(pts.map(p => p.value), [-200, -100])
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

  it('evaluates by time even when the points were entered out of order', () => {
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
  it('is the latest point time of a curve', () => {
    assert.equal(curveDuration(curve([0, 1], [120, 2]).points), 120)
    assert.equal(curveDuration([]), 0)
  })

  it('uses the maximum, not the last row, when times are out of order', () => {
    assert.equal(curveDuration(curve([0, 1], [120, 2], [60, 3]).points), 120)
    assert.equal(curveDuration([row('00', '00', '00'), row('01', '00', '00'), row('00', '30', '00')]), 3600)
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

describe('order check', () => {
  it('finds the first row that is earlier than the one before it', () => {
    const s = emptyScenario()
    s.loadActiveKw = curve([0, -100], [3600, -400], [1800, -250], [60, -120])

    const issues = findOrderIssues(s)

    assert.equal(issues.length, 1)
    assert.deepEqual(issues[0], { key: 'loadActiveKw', label: '负载有功', index: 2, prevTime: 3600, time: 1800 })
    assert.match(
      describeOrderIssue(issues[0]),
      /负载有功曲线的时间没有按先后顺序排列：第 3 行（00:30:00）早于第 2 行（01:00:00）/
    )
  })

  it('reports one issue per curve and accepts equal times as ordered', () => {
    const s = emptyScenario()
    s.loadActiveKw = curve([0, -100], [60, -200])
    s.irradianceWm2 = curve([0, 0], [120, 800], [60, 500])
    s.temperatureC = curve([0, 20], [0, 21])

    const issues = findOrderIssues(s)

    assert.deepEqual(issues.map(i => i.key), ['irradianceWm2'])
    assert.equal(issues[0].index, 2)
  })

  it('reads editor rows as well as stored points', () => {
    const s = emptyScenario()
    s.temperatureC = { points: [row('01', '00', '00', 30), row('00', '30', '00', 25)] }

    assert.equal(findOrderIssues(s)[0].index, 1)
    assert.equal(findOrderIssues(s)[0].time, 1800)
  })

  it('ignores curves with fewer than two points and invalid times', () => {
    const s = emptyScenario()
    s.loadActiveKw = curve([60, -400])
    s.temperatureC = { points: [{ timeSeconds: '', value: 1 }, { timeSeconds: '', value: 2 }] }

    assert.deepEqual(findOrderIssues(s), [])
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

  it('rejects out-of-order times and does not reorder them', () => {
    const s = valid()
    s.loadActiveKw = curve([0, -100], [3600, -400], [1800, -250])

    const errors = validateScenario(s)

    assert.equal(errors.length, 1)
    assert.match(errors[0], /负载有功曲线的时间没有按先后顺序排列：第 3 行（00:30:00）早于第 2 行（01:00:00）/)
    assert.deepEqual(s.loadActiveKw.points.map(p => p.timeSeconds), [0, 3600, 1800])
  })

  it('rejects out-of-order editor rows', () => {
    const s = valid()
    s.temperatureC = { points: [row('01', '00', '00', 30), row('00', '59', '00', 25)] }

    assert.match(validateScenario(s).join('|'), /温度曲线的时间没有按先后顺序排列/)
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

  it('rejects an empty time box in an editor row', () => {
    const s = valid()
    s.temperatureC = { points: [row('00', '', '00', 25)] }

    assert.match(validateScenario(s).join('|'), /温度曲线第 1 个点的时间/)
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
  it('drops invalid points and keeps entry order', () => {
    const data = toSeriesData([{ timeSeconds: 60, value: 2 }, { timeSeconds: '', value: 1 }, { timeSeconds: 0, value: 3 }])
    assert.deepEqual(data, [[60, 2], [0, 3]])
  })

  it('accepts editor rows', () => {
    assert.deepEqual(toSeriesData([row('00', '01', '00', 5), row('00', '00', '30', 6)]), [[60, 5], [30, 6]])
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

describe('validateCurves', () => {
  it('checks only the curves, not name or speed', () => {
    const s = emptyScenario()
    s.loadActiveKw = curve([0, -100], [60, -400])

    assert.deepEqual(validateCurves(s), [])
    assert.ok(validateScenario(s).length > 0)   // 缺名称
  })

  it('reports the same curve errors as validateScenario', () => {
    const s = emptyScenario()
    s.name = 'x'
    s.speed = 1
    s.loadActiveKw = curve([0, 100])

    assert.deepEqual(validateCurves(s), validateScenario(s))
  })
})

describe('parseClockCell', () => {
  it('reads hour:minute:second', () => {
    assert.equal(parseClockCell('00:00:00'), 0)
    assert.equal(parseClockCell('01:02:03'), 3723)
    assert.equal(parseClockCell('25:00:00'), 90000)
    assert.equal(parseClockCell('00:00:30.5'), 30.5)
    assert.equal(parseClockCell(' 01:00:00 '), 3600)
  })

  it('reads plain seconds', () => {
    assert.equal(parseClockCell('0'), 0)
    assert.equal(parseClockCell('90'), 90)
    assert.equal(parseClockCell('86400'), 86400)
  })

  it('rejects anything else', () => {
    for (const raw of ['', '  ', 'abc', '1:2', '1:2:3:4', '00:60:00', '00:00:60', '-5', '00:-1:00', '01::00']) {
      assert.ok(Number.isNaN(parseClockCell(raw)), `should reject ${JSON.stringify(raw)}`)
    }
  })
})

describe('buildTemplateCsv', () => {
  it('starts with a BOM, uses CRLF and lists the documented headers', () => {
    const csv = buildTemplateCsv()

    assert.ok(csv.startsWith('\uFEFF'))
    assert.ok(csv.endsWith('\r\n'))
    const lines = csv.slice(1).split('\r\n').filter(Boolean)
    assert.equal(lines[0], CSV_COLUMNS.map(c => c.header).join(','))
    assert.equal(lines.length, 8)   // 表头 + 7 行示例
    for (const line of lines.slice(1)) assert.equal(line.split(',').length, CSV_COLUMNS.length)
  })

  it('is importable as is', () => {
    const parsed = parseScenarioCsv(buildTemplateCsv())

    assert.equal(parsed.ok, true)
    assert.equal(parsed.rowCount, 7)
    assert.deepEqual(parsed.curves.loadActiveKw.points, [
      { timeSeconds: 0, value: -300 },
      { timeSeconds: 21600, value: -800 },
      { timeSeconds: 32400, value: -1000 },
      { timeSeconds: 43200, value: -1200 },
      { timeSeconds: 54000, value: -1300 },
      { timeSeconds: 64800, value: -1500 },
      { timeSeconds: 86400, value: -600 }
    ])
    assert.equal(parsed.curves.irradianceWm2.points[3].value, 1000)
    assert.equal(parsed.curves.temperatureC.points.length, 7)
  })
})

describe('decodeCsvBytes', () => {
  it('decodes UTF-8 and strips the BOM', () => {
    const bytes = new TextEncoder().encode('\uFEFF时间,温度(℃)\r\n00:00:00,25')
    const decoded = decodeCsvBytes(bytes)

    assert.equal(decoded.ok, true)
    assert.equal(decoded.encoding, 'utf-8')
    assert.equal(decoded.text, '时间,温度(℃)\r\n00:00:00,25')
  })

  it('falls back to GBK for Excel-saved files', () => {
    // 「时间」的 GBK 字节：CA B1 BC E4
    const decoded = decodeCsvBytes(new Uint8Array([0xca, 0xb1, 0xbc, 0xe4]))

    assert.equal(decoded.ok, true)
    assert.equal(decoded.encoding, 'gbk')
    assert.equal(decoded.text, '时间')
  })

  it('accepts an ArrayBuffer as well as a Uint8Array', () => {
    const bytes = new TextEncoder().encode('时间')
    const decoded = decodeCsvBytes(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength))

    assert.equal(decoded.text, '时间')
  })
})

describe('parseScenarioCsv', () => {
  const HEADER = '时间,负载有功(kW),负载无功(kvar),光伏辐照(W/㎡),温度(℃)'

  it('reads clock times, skips empty cells and tolerates blank lines', () => {
    const csv = [HEADER, '00:00:00,-100,,0,', '00:01:00,-200,-10,500,26', '', '01:00:00,-400,-60,1000,40', ''].join('\r\n')

    const parsed = parseScenarioCsv(csv)

    assert.equal(parsed.ok, true)
    assert.equal(parsed.rowCount, 3)
    assert.deepEqual(parsed.curves.loadActiveKw.points, [
      { timeSeconds: 0, value: -100 },
      { timeSeconds: 60, value: -200 },
      { timeSeconds: 3600, value: -400 }
    ])
    // 第一行无功、温度为空：这两个量从第二行开始才有点
    assert.deepEqual(parsed.curves.loadReactiveKvar.points, [
      { timeSeconds: 60, value: -10 },
      { timeSeconds: 3600, value: -60 }
    ])
    assert.deepEqual(parsed.curves.temperatureC.points, [
      { timeSeconds: 60, value: 26 },
      { timeSeconds: 3600, value: 40 }
    ])
  })

  it('accepts plain seconds, a BOM, LF line endings and trimmed cells', () => {
    const csv = '\uFEFF时间(s),光照,气温\n0, 0 ,18\n 3600 ,1000,40\n'

    const parsed = parseScenarioCsv(csv)

    assert.equal(parsed.ok, true)
    assert.deepEqual(parsed.curves.irradianceWm2.points, [
      { timeSeconds: 0, value: 0 },
      { timeSeconds: 3600, value: 1000 }
    ])
    assert.deepEqual(parsed.curves.temperatureC.points, [
      { timeSeconds: 0, value: 18 },
      { timeSeconds: 3600, value: 40 }
    ])
    assert.deepEqual(parsed.curves.loadActiveKw.points, [])
  })

  it('ignores unknown columns and columns that are absent', () => {
    const parsed = parseScenarioCsv('备注,时间,负载有功,其它\n早,00:00:00,-100,x\n晚,00:30:00,-200,y')

    assert.equal(parsed.ok, true)
    assert.deepEqual(parsed.curves.loadActiveKw.points, [
      { timeSeconds: 0, value: -100 },
      { timeSeconds: 1800, value: -200 }
    ])
    assert.deepEqual(parsed.curves.irradianceWm2.points, [])
  })

  it('allows the same time on two rows when they carry different quantities', () => {
    const parsed = parseScenarioCsv('时间,负载有功,温度\n00:01:00,-100,\n00:01:00,,25')

    assert.equal(parsed.ok, true)
    assert.deepEqual(parsed.curves.loadActiveKw.points, [{ timeSeconds: 60, value: -100 }])
    assert.deepEqual(parsed.curves.temperatureC.points, [{ timeSeconds: 60, value: 25 }])
  })

  it('rejects an empty file or a header-only file', () => {
    assert.match(parseScenarioCsv('').error, /空的/)
    assert.match(parseScenarioCsv('  \r\n\r\n').error, /空的/)
    assert.match(parseScenarioCsv(HEADER).error, /只有表头/)
  })

  it('rejects a missing time column, no curve column and a duplicated header', () => {
    assert.match(parseScenarioCsv('负载有功,温度\n-100,25').error, /找不到「时间」列/)
    assert.match(parseScenarioCsv('时间,备注\n00:00:00,x').error, /没有可识别的曲线列/)
    assert.match(parseScenarioCsv('时间,负载有功,负载有功(kW)\n00:00:00,-100,-200').error, /重复/)
  })

  it('rejects an unparseable time and names the line', () => {
    const parsed = parseScenarioCsv(`${HEADER}\n00:00:00,-100,0,0,20\n8点,-200,0,0,20`)

    assert.equal(parsed.ok, false)
    assert.match(parsed.error, /第 3 行的时间「8点」/)
  })

  it('rejects times that go backwards and names both lines', () => {
    const parsed = parseScenarioCsv(`${HEADER}\n00:00:00,-100,0,0,20\n01:00:00,-300,0,0,30\n00:30:00,-200,0,0,25`)

    assert.equal(parsed.ok, false)
    assert.match(parsed.error, /时间没有按先后顺序排列：第 4 行（00:30:00）早于第 3 行（01:00:00）/)
  })

  it('rejects a non-numeric value', () => {
    const parsed = parseScenarioCsv(`${HEADER}\n00:00:00,abc,0,0,20`)

    assert.equal(parsed.ok, false)
    assert.match(parsed.error, /第 2 行的负载有功「abc」不是数字/)
  })

  it('rejects out-of-range values through the shared curve rules', () => {
    assert.match(parseScenarioCsv(`${HEADER}\n00:00:00,100,0,0,20`).error, /负载有功只能 ≤0/)
    assert.match(parseScenarioCsv(`${HEADER}\n00:00:00,-100,0,1500,20`).error, /光照/)
    assert.match(parseScenarioCsv(`${HEADER}\n00:00:00,-100,0,0,120`).error, /温度/)
  })

  it('rejects the same time twice for one quantity', () => {
    const parsed = parseScenarioCsv('时间,负载有功\n00:01:00,-100\n00:01:00,-200')

    assert.equal(parsed.ok, false)
    assert.match(parsed.error, /重复的时间点/)
  })

  it('rejects a file whose curve cells are all empty', () => {
    assert.match(parseScenarioCsv(`${HEADER}\n00:00:00,,,,\n00:01:00,,,,`).error, /没有任何数据点/)
  })
})
