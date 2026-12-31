/**
 * 将 STS 受保护输出网络中的储能与光伏快照映射为主接线明细表行，
 * 供 MainLineView 的 PCS / BMS / 光伏单元明细表复用并支持独立单测。
 */
export function buildStsProtectedDetailRows(stsBranches, fmt) {
  const pcsRows = []
  const bmsRows = []
  const pvRows = []
  const branches = Array.isArray(stsBranches) ? stsBranches : []
  const multiBranch = branches.length > 1

  for (const branch of branches) {
    const po = branch?.snapshot?.protectedOutput
    if (!po) continue
    const branchId = branch.branchId || branch.topologyNodeId || ''
    const scopeLabel = multiBranch && branchId ? `STS受保护·${branchId}` : 'STS受保护'
    const acLine = `${fmt.fmtVolt(po.lineVoltageV)} / ${fmt.fmtHz(po.frequencyHz)}`
    const gridLabel = po.outputBusEnergized
      ? (po.localGridFormingActive ? '离网构网' : '受保护并网')
      : '失电'

    for (const st of po.storages || []) {
      if (!st) continue
      const name = st.name || st.id || '储能'
      const dischargeKw = Number(st.dischargePowerKw) || 0
      const chargeKw = Number(st.chargePowerKw) || 0
      const netP = dischargeKw - chargeKw
      const state = !st.running
        ? '停机'
        : (st.gridFormingActive
            ? '构网带载'
            : (dischargeKw > 0.05 ? '放电' : (chargeKw > 0.05 ? '充电' : '待机')))

      pcsRows.push({
        unit: scopeLabel,
        pcs: name,
        state,
        startStop: st.running ? '运行' : '停机',
        targetP: st.targetActivePowerKw == null ? '自动' : fmt.fmtKw(st.targetActivePowerKw),
        actualP: fmt.fmtKw(netP),
        targetQ: fmt.fmtKvar(st.targetReactivePowerKvar),
        actualQ: st.running ? fmt.fmtKvar(st.targetReactivePowerKvar) : '0.0 kvar',
        mode: st.gridFormingActive ? 'V/f' : 'PQ',
        blackStart: st.gridFormingEnabled ? (st.gridFormingActive ? '构网中' : '就绪') : '未启用',
        ac: acLine
      })

      bmsRows.push({
        unit: scopeLabel,
        bms: name,
        compact: `SOC ${Number(st.soc ?? 0).toFixed(1)}% · ${Number(st.energyKwh ?? 0).toFixed(1)}/${Number(st.ratedEnergyKwh ?? 0).toFixed(0)} kWh`,
        run: st.running ? (st.gridFormingActive ? '构网运行' : '运行') : '停机',
        energy: `额定 ${fmt.fmtKw(st.ratedPowerKw)} / ${Number(st.ratedEnergyKwh ?? 0).toFixed(0)} kWh`,
        grid: gridLabel,
        blackStart: st.gridFormingEnabled ? '允许构网' : '禁用',
        ac: '—'
      })
    }

    for (const pv of po.pvUnits || []) {
      if (!pv) continue
      const name = pv.name || pv.id || '光伏'
      const stateText = pv.stateText || (pv.standby ? '待机' : (pv.running ? '运行' : '停机'))
      const capText = pv.dischargeCapEnabled ? ` | 限发 ${fmt.fmtKw(pv.dischargeCapKw)}` : ''
      pvRows.push({
        pv: multiBranch && branchId ? `STS(${branchId})·${name}` : `STS·${name}`,
        status: `${stateText} | STS受保护${capText}`,
        activePower: `设 ${fmt.fmtKw(pv.activePowerSettingKw)} / 实 ${fmt.fmtKw(pv.activePowerKw)}`,
        reactivePower: `设 ${fmt.fmtKvar(pv.reactivePowerSettingKvar)} / 实 ${fmt.fmtKvar(pv.reactivePowerKvar)}`,
        arrayA: fmt.fmtPvArray(pv.arrayA),
        arrayB: '—'
      })
    }
  }

  return { pcsRows, bmsRows, pvRows }
}
