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
})
