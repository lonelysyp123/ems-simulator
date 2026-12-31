import test from 'node:test'
import assert from 'node:assert/strict'
import { buildStsProtectedDetailRows } from './mainLineProtectedRows.js'

const fmt = {
  fmtVolt: v => `${Number(v || 0).toFixed(1)} V`,
  fmtHz: f => `${Number(f || 0).toFixed(2)} Hz`,
  fmtKw: p => `${Number(p || 0).toFixed(1)} kW`,
  fmtKvar: q => `${Number(q || 0).toFixed(1)} kvar`,
  fmtPvArray: a => (a ? `POA ${a.planeOfArrayWm2} W/m²` : '—')
}

test('buildStsProtectedDetailRows maps single-branch protected storage and PV rows', () => {
  const { pcsRows, bmsRows, pvRows } = buildStsProtectedDetailRows([
    {
      branchId: 'sts1',
      snapshot: {
        protectedOutput: {
          outputBusEnergized: true,
          localGridFormingActive: true,
          lineVoltageV: 400,
          frequencyHz: 50,
          storages: [
            {
              id: 'ess-1',
              name: '储能柜1',
              running: true,
              soc: 62.5,
              energyKwh: 125,
              ratedEnergyKwh: 200,
              ratedPowerKw: 100,
              targetActivePowerKw: null,
              targetReactivePowerKvar: 12,
              chargePowerKw: 0,
              dischargePowerKw: 45,
              gridFormingActive: true,
              gridFormingEnabled: true
            }
          ],
          pvUnits: [
            {
              id: 'pv-1',
              name: '屋顶光伏1',
              running: true,
              stateText: '运行',
              activePowerSettingKw: 80,
              activePowerKw: 65,
              reactivePowerSettingKvar: 0,
              reactivePowerKvar: 0,
              dischargeCapEnabled: true,
              dischargeCapKw: 70,
              arrayA: { planeOfArrayWm2: 850 }
            }
          ]
        }
      }
    }
  ], fmt)

  assert.equal(pcsRows.length, 1)
  assert.equal(pcsRows[0].unit, 'STS受保护')
  assert.equal(pcsRows[0].pcs, '储能柜1')
  assert.equal(pcsRows[0].state, '构网带载')
  assert.equal(pcsRows[0].mode, 'V/f')
  assert.equal(pcsRows[0].targetP, '自动')
  assert.equal(pcsRows[0].actualP, '45.0 kW')
  assert.equal(pcsRows[0].ac, '400.0 V / 50.00 Hz')

  assert.equal(bmsRows.length, 1)
  assert.equal(bmsRows[0].unit, 'STS受保护')
  assert.match(bmsRows[0].compact, /SOC 62\.5%/)
  assert.equal(bmsRows[0].grid, '离网构网')

  assert.equal(pvRows.length, 1)
  assert.equal(pvRows[0].pv, 'STS·屋顶光伏1')
  assert.match(pvRows[0].status, /STS受保护/)
  assert.match(pvRows[0].status, /限发 70\.0 kW/)
  assert.equal(pvRows[0].arrayA, 'POA 850 W/m²')
})

test('buildStsProtectedDetailRows disambiguates multiple STS branches and handles stopped storage', () => {
  const { pcsRows, bmsRows } = buildStsProtectedDetailRows([
    {
      branchId: 'sts1',
      snapshot: {
        protectedOutput: {
          outputBusEnergized: true,
          localGridFormingActive: false,
          lineVoltageV: 400,
          frequencyHz: 50,
          storages: [{ id: 's1', name: 'S1', running: false, chargePowerKw: 0, dischargePowerKw: 0, targetReactivePowerKvar: 10 }]
        }
      }
    },
    {
      branchId: 'sts2',
      snapshot: {
        protectedOutput: {
          outputBusEnergized: false,
          localGridFormingActive: false,
          lineVoltageV: 0,
          frequencyHz: 0,
          storages: [{ id: 's2', name: 'S2', running: true, chargePowerKw: 20, dischargePowerKw: 0, targetActivePowerKw: -20, targetReactivePowerKvar: 0 }]
        }
      }
    }
  ], fmt)

  assert.equal(pcsRows[0].unit, 'STS受保护·sts1')
  assert.equal(pcsRows[0].state, '停机')
  assert.equal(pcsRows[0].actualQ, '0.0 kvar')
  assert.equal(bmsRows[0].grid, '受保护并网')

  assert.equal(pcsRows[1].unit, 'STS受保护·sts2')
  assert.equal(pcsRows[1].state, '充电')
  assert.equal(pcsRows[1].actualP, '-20.0 kW')
  assert.equal(bmsRows[1].grid, '失电')
})
