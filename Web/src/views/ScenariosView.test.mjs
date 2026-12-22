import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

const source = readFileSync(new URL('./ScenariosView.vue', import.meta.url), 'utf8')

describe('ScenariosView wiring', () => {
  it('uses the scenario API for list, save, delete, run and stop', () => {
    for (const fn of ['getScenarios', 'getScenario', 'putScenario', 'deleteScenario', 'runScenario', 'stopScenario', 'getScenarioStatus']) {
      assert.match(source, new RegExp(`\\b${fn}\\b`))
    }
  })

  it('validates with the shared rules before saving', () => {
    assert.match(source, /validateScenario\(payload\)/)
    assert.match(source, /if \(errors\.length\)/)
  })

  it('renders the four curve editors from CURVE_SPECS', () => {
    assert.match(source, /v-for="spec in CURVE_SPECS"/)
    assert.match(source, /form\[spec\.key\]\.points/)
  })

  it('offers run, stop and save-as-new actions', () => {
    assert.match(source, /@click="runSelected">运行</)
    assert.match(source, /@click="stopRun">停止</)
    assert.match(source, /@click="save\(true\)">另存为新场景</)
  })

  it('polls run status and cleans up on unmount', () => {
    assert.match(source, /setInterval\(pollStatus, 1000\)/)
    assert.match(source, /clearInterval\(pollTimer\)/)
    assert.match(source, /loadChart\?\.dispose\(\)/)
  })

  it('edits the time as hour, minute and second inputs', () => {
    for (const part of ['hours', 'minutes', 'seconds']) {
      assert.match(source, new RegExp(`v-model="row\\.${part}"`))
      assert.match(source, new RegExp(`@input="v => onTimeInput\\(row, '${part}', v\\)"`))
      assert.match(source, new RegExp(`@blur="onTimeBlur\\(row, '${part}'\\)"`))
    }
  })

  it('defaults new points to 00:00:00', () => {
    assert.match(source, /hours: '00',\s*minutes: '00',\s*seconds: '00',/)
  })

  it('prompts and stops the save when times are out of order', () => {
    const start = source.indexOf('const issues = findOrderIssues(payload)')
    const end = source.indexOf('const errors = validateScenario(payload)')
    assert.ok(start > 0 && end > start, 'order check must run before the other validation')

    const orderCheck = source.slice(start, end)
    assert.match(orderCheck, /ElMessageBox\.alert\(describeOrderIssue\(issues\[0\]\), '时间顺序有误，未保存'/)
    assert.match(orderCheck, /return/)
  })

  it('marks out-of-order rows and never sorts points', () => {
    assert.match(source, /is-out-of-order/)
    assert.match(source, /orderIssue\(spec\.key\)/)
    assert.doesNotMatch(source, /normalizePoints/)
    assert.doesNotMatch(source, /\.sort\(/)
  })

  it('exports a CSV template as a download', () => {
    assert.match(source, /@click="exportTemplate">导出模板</)
    assert.match(source, /new Blob\(\[buildTemplateCsv\(\)\]/)
    assert.match(source, /link\.download = '场景复现-曲线模板\.csv'/)
  })

  it('imports curves from a picked CSV file', () => {
    assert.match(source, /@click="pickCsv">导入 CSV</)
    assert.match(source, /type="file"/)
    assert.match(source, /accept="\.csv,text\/csv"/)
    assert.match(source, /decodeCsvBytes\(await file\.arrayBuffer\(\)\)/)
    assert.match(source, /parseScenarioCsv\(decoded\.text\)/)
  })

  it('never saves on import and asks before overwriting existing curves', () => {
    const start = source.indexOf('async function onCsvSelected')
    const end = source.indexOf('function chartOption')
    assert.ok(start > 0 && end > start)

    const importFlow = source.slice(start, end)
    assert.match(importFlow, /ElMessageBox\.confirm\(/)
    assert.doesNotMatch(importFlow, /putScenario/)
  })

  it('draws the trend without point markers', () => {
    const start = source.indexOf('function chartOption')
    const end = source.indexOf('function renderCharts')
    assert.ok(start > 0 && end > start)

    const chart = source.slice(start, end)
    // 两个点以上不画点标记；单点没有趋势可画，保留一个标记
    assert.match(chart, /symbol: data\.length >= 2 \? 'none' : 'circle'/)
    assert.doesNotMatch(chart, /showSymbol: true/)
  })
})
