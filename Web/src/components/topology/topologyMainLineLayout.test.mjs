import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { buildTopologyMainLineLayout } from './topologyMainLineLayout.js'

function node(id, templateId, label, x, parameters = {}) {
  return { id, templateId, label, x, y: 0, parameters }
}

function edge(fromNodeId, toNodeId) {
  return { fromNodeId, toNodeId, fromPortId: 'ac_a', toPortId: 'a' }
}

describe('buildTopologyMainLineLayout pv units', () => {
  it('draws a pv_unit feeder as one box transformer plus two arrays, without dashed frame', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('bus', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', '光伏单元-1', 200, {
          inverterCount: 16,
          inverterRatedPowerKw: 320,
          unitXfPrimaryV: 35000,
          unitXfSecondaryV: 690,
          unitXfRatedKva: 5120,
          modulesPerString: 30,
          stringCount: 16,
          moduleModel: 'TSM-NEG21C.20Q'
        })
      ],
      edges: [edge('pv1', 'bus')]
    }

    const layout = buildTopologyMainLineLayout(topology, [{ unitIndex: 0, unitNumber: 1 }])
    assert.equal(layout.units.length, 1)
    const u = layout.units[0]
    assert.equal(u.kind, 'pv')
    assert.equal(u.draw, 'pvLegend')
    assert.equal(u.label, '光伏单元-1')
    assert.equal(u.pvIndex, 0)
    assert.equal(u.modulesPerString, 30)
    assert.equal(u.stringCount, 16)
    assert.equal(u.inverterCount, 16)
    assert.equal(u.groupA.modulesPerString, 30)
    assert.equal(u.groupA.stringCount, 16)
    assert.equal(u.groupA.inverterCount, 8)
    assert.equal(u.groupB.modulesPerString, 30)
    assert.equal(u.groupB.stringCount, 16)
    assert.equal(u.groupB.inverterCount, 8)
    assert.equal(u.groupA.totalRatedKw, 2560)
    assert.equal(u.groupB.totalRatedKw, 2560)
    assert.equal(u.totalRatedKw, 5120)
    assert.equal(u.unitXfLabel, '35kV/690V')
    assert.equal(layout.groups.length, 0, '不再画任何外框虚线')
    assert.ok(u.xfmrCardTop >= u.unitBrkBottom)
    assert.ok(u.bmsTop >= u.xfmrCardTop + u.xfmrCardH, '两路光伏方阵在箱变模块下方')
    assert.ok(u.arraySplitY > u.xfmrCardTop + u.xfmrCardH)
    assert.ok(u.arraySplitY < u.bmsTop)
    assert.ok(u.bmsH <= 124 && u.bmsH >= 112, '光伏方阵框刚好容纳内容')
    assert.ok(u.xfmrCardH <= 172 && u.xfmrCardH >= 148, '箱变框刚好容纳内容')
  })

  it('uses topology inverterCount for array split and xfmr grid-connect layout', () => {
    const topology = {
      nodes: [
        node('pv1', 'pv_unit', '光伏单元-1', 200, {
          inverterCount: 20,
          inverterRatedPowerKw: 320,
          modulesPerString: 30,
          stringCount: 16
        })
      ],
      edges: []
    }
    const layout = buildTopologyMainLineLayout(topology, [{ unitIndex: 0, unitNumber: 1 }])
    const u = layout.units[0]
    assert.equal(u.modulesPerString, 30)
    assert.equal(u.stringCount, 16)
    assert.equal(u.inverterCount, 20)
    assert.equal(u.groupA.inverterCount, 10)
    assert.equal(u.groupB.inverterCount, 10)
  })

  it('places emu and pv left-to-right and carries device nodes on emu units', () => {
    // 新模型：储能支路由 PCS 物理拓扑展开，单元携带设备节点；2D 不绑定运行时快照（绑定在卡片/3D 层按编号完成）
    const topology = {
      nodes: [
        node('emu1', 'emu', 'EMU-1', 400),
        node('dc1', 'dc_bus', '直流母线', 420, { nominalVoltage: 800 }),
        node('pcs1', 'pcs', 'PCS-1', 380, { emuId: 'emu1' }),
        node('pcs2', 'pcs', 'PCS-2', 460, { emuId: 'emu1' }),
        node('pv1', 'pv_unit', '光伏单元-1', 100, { inverterCount: 16, inverterRatedPowerKw: 320 })
      ],
      edges: [edge('pcs1', 'dc1'), edge('pcs2', 'dc1')]
    }
    const units = [{ unitIndex: 0, unitNumber: 1, channels: [{ pcsNumber: 1 }] }]
    const layout = buildTopologyMainLineLayout(topology, units)

    assert.equal(layout.units.length, 2)
    assert.equal(layout.units[0].kind, 'pv')
    assert.equal(layout.units[1].kind, 'emu')
    assert.equal(layout.units[1].draw, 'pcsChain')
    assert.equal(layout.units[1].pcsNodes.length, 2)
    assert.deepEqual(layout.units[1].pcsNums, [1, 2], 'PCS 全局编号与卡片 num 一致')
    assert.equal(layout.units[1].emu?.id, 'emu1')
    assert.equal(layout.omitBusLv, false)
  })

  it('orders emu feeders by pcs canvas position, independent of emu node order', () => {
    // emu1 节点在左但其 PCS 画在右侧；绘制序按 PCS 画布坐标，emu 字段随支路反查携带
    const topology = {
      nodes: [
        node('emu1', 'emu', 'EMU-1', 100),
        node('emu2', 'emu', 'EMU-2', 700),
        node('pcs1', 'pcs', 'PCS-1', 760, { emuId: 'emu1' }),
        node('pcs2', 'pcs', 'PCS-2', 160, { emuId: 'emu2' })
      ],
      edges: []
    }
    const layout = buildTopologyMainLineLayout(topology, [])

    assert.equal(layout.units.length, 2)
    // 绘制序：pcs2（x=160）在左，其归属 emu2 随支路携带；全局编号按 (Y,X) 秩：左起 1、2
    assert.equal(layout.units[0].pcsNodes[0].id, 'pcs2')
    assert.equal(layout.units[0].emu?.id, 'emu2')
    assert.equal(layout.units[0].unitIndex, 0, 'runtime unit order follows PCS canvas rank')
    assert.deepEqual(layout.units[0].pcsNums, [1])
    assert.equal(layout.units[1].pcsNodes[0].id, 'pcs1')
    assert.equal(layout.units[1].emu?.id, 'emu1')
    assert.equal(layout.units[1].unitIndex, 1)
    assert.deepEqual(layout.units[1].pcsNums, [2])
  })

  it('binds runtime pcs numbers and displays topology names when virtual emu nodes are scattered', () => {
    const at = (id, templateId, label, x, y, parameters = {}) => ({ ...node(id, templateId, label, x, parameters), y })
    const topology = {
      nodes: [
        at('emu1', 'emu', 'EMU-01', -60, 240, { name: 'EMU储能单元' }),
        at('emu2', 'emu', 'EMU-02', 140, 760, { name: 'EMU储能单元' }),
        at('emu3', 'emu', 'EMU-03', 1100, 700, { name: 'EMU储能单元' }),
        at('emu4', 'emu', 'EMU-04', 1040, 700, { name: 'EMU储能单元' }),
        at('p4', 'pcs', 'PCS-英博', 820, 380, { emuId: 'emu4', name: 'PCS-04' }),
        at('p3', 'pcs', 'PCS-英博', 640, 380, { emuId: 'emu3', name: 'PCS-03' }),
        at('p2', 'pcs', 'PCS-英博', 440, 380, { emuId: 'emu2', name: 'PCS-02' }),
        at('p1', 'pcs', 'PCS-英博', 260, 380, { emuId: 'emu1', name: 'PCS-01' })
      ],
      edges: []
    }
    const layout = buildTopologyMainLineLayout(topology, [])

    assert.equal(layout.units.length, 4)
    assert.deepEqual(layout.units.map(u => u.emu?.id), ['emu1', 'emu2', 'emu3', 'emu4'])
    assert.deepEqual(layout.units.map(u => u.unitIndex), [0, 1, 2, 3])
    assert.deepEqual(layout.units.map(u => u.pcsNums[0]), [1, 2, 3, 4])
    assert.deepEqual(layout.units.map(u => u.cards.find(c => c.tone === 'pcs').num), [1, 2, 3, 4])
    assert.deepEqual(layout.units.map(u => u.cards.find(c => c.tone === 'pcs').displayName),
      ['PCS-英博', 'PCS-英博', 'PCS-英博', 'PCS-英博'])
    assert.deepEqual(layout.units.map(u => u.cards.find(c => c.tone === 'pcs').deviceName),
      ['PCS-01', 'PCS-02', 'PCS-03', 'PCS-04'])
    assert.deepEqual(layout.units.map(u => u.cards.find(c => c.tone === 'pcs').title),
      ['PCS-英博', 'PCS-英博', 'PCS-英博', 'PCS-英博'])
  })

  it('omits lv bus when only one pv feeder hangs below', () => {
    const topology = {
      nodes: [
        node('bus', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', '光伏单元-1', 0, { inverterCount: 16, inverterRatedPowerKw: 320 })
      ],
      edges: []
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.omitBusLv, true)
  })

  it('draws both station transformers and keeps pv on their lv buses', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('hv', 'ac_bus', '220kV', 400, { nominalVoltage: 220000 }),
        node('xf1', 'transformer', '主变1', 200, { primaryVoltage: 220000, secondaryVoltage: 35000, ratedPowerKva: 31500 }),
        node('xf2', 'transformer', '主变2', 800, { primaryVoltage: 220000, secondaryVoltage: 35000, ratedPowerKva: 31500 }),
        node('lv1', 'ac_bus', '35kV-1', 200, { nominalVoltage: 35000 }),
        node('lv2', 'ac_bus', '35kV-2', 800, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 120, { inverterCount: 16, inverterRatedPowerKw: 320 }),
        node('pv2', 'pv_unit', 'PV-2', 280, { inverterCount: 16, inverterRatedPowerKw: 320 }),
        node('pv3', 'pv_unit', 'PV-3', 720, { inverterCount: 16, inverterRatedPowerKw: 320 }),
        node('pv4', 'pv_unit', 'PV-4', 880, { inverterCount: 16, inverterRatedPowerKw: 320 })
      ],
      edges: [
        edge('hv', 'xf1'),
        edge('hv', 'xf2'),
        edge('xf1', 'lv1'),
        edge('xf2', 'lv2'),
        edge('lv1', 'pv1'),
        edge('lv1', 'pv2'),
        edge('lv2', 'pv3'),
        edge('lv2', 'pv4')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.stationXfmrs.length, 2)
    assert.equal(layout.units.length, 4)
    assert.equal(layout.units[0].label, 'PV-1')
    assert.equal(layout.units[2].label, 'PV-3')
    assert.ok(layout.stationXfmrs[0].x < layout.stationXfmrs[1].x)
    assert.ok(layout.units[1].cx < layout.stationXfmrs[1].x)
    assert.ok(layout.units[2].cx > layout.stationXfmrs[0].x)
    assert.ok(layout.stationXfmrs[0].busRight < layout.stationXfmrs[1].busLeft)
    assert.equal(layout.stationXfmrs[0].omitBusLv, false)
    assert.equal(layout.omitBusHv, false)
    assert.equal(layout.units[0].xfmrId, 'xf1')
    assert.equal(layout.units[2].xfmrId, 'xf2')
  })
})

describe('buildTopologyMainLineLayout protected transformer branches', () => {
  it('aggregates loads, storage and PV behind a protected transformer and skips open feeder branches', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 电源母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '关键负荷STS', 700, {
          name: '关键负荷STS', voltageProfileId: 'mv-35k'
        }),
        y: 420
      },
      { ...node('protectedBus', 'ac_bus', '受保护35kV母线', 760, { nominalVoltage: 35000 }), y: 560 },
      { ...node('stepdown', 'transformer', '2级变压器', 760, {
        primaryVoltage: 35000, secondaryVoltage: 690, ratedPowerKva: 1600
      }), y: 650 },
      { ...node('bus690', 'ac_bus', '受保护690V母线', 760, { nominalVoltage: 690 }), y: 760 },
      { ...node('load1', 'load', '690V负载', 660, { activePowerKw: -420, reactivePowerKvar: 50 }), y: 860 },
      { ...node('feedBrk', 'ac_breaker', '备用馈线开关', 760, { closed: false }), y: 830 },
      { ...node('load2', 'load', '分闸支路负载', 760, { activePowerKw: -300, reactivePowerKvar: 30 }), y: 920 },
      { ...node('pcs1', 'pcs', '690V储能', 840, { acVoltage: 690 }), y: 860 },
      { ...node('pv1', 'pv_unit', '690V光伏单元', 940, { acVoltage: 690 }), y: 860 }
    ]
    const edges = [
      { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }
    ]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', fromPortId: `a_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `b_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `out_${phase}`, toNodeId: 'protectedBus', toPortId: phase })
      edges.push({ fromNodeId: 'protectedBus', fromPortId: `${phase}2`, toNodeId: 'stepdown', toPortId: `pri_${phase}` })
      edges.push({ fromNodeId: 'stepdown', fromPortId: `sec_${phase}`, toNodeId: 'bus690', toPortId: phase })
      edges.push({ fromNodeId: 'bus690', fromPortId: `${phase}2`, toNodeId: 'load1', toPortId: phase })
      edges.push({ fromNodeId: 'bus690', fromPortId: `${phase}2`, toNodeId: 'feedBrk', toPortId: phase })
      edges.push({ fromNodeId: 'feedBrk', fromPortId: `${phase}2`, toNodeId: 'load2', toPortId: phase })
      edges.push({ fromNodeId: 'bus690', fromPortId: `${phase}2`, toNodeId: 'pcs1', toPortId: `ac_${phase}` })
      edges.push({ fromNodeId: 'bus690', fromPortId: `${phase}2`, toNodeId: 'pv1', toPortId: `ac_${phase}` })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const sts = layout.stses[0]
    assert.equal(sts.protectedLoadActivePowerKw, 420)
    assert.equal(sts.protectedLoadLabel, '受保护35kV母线 · 1 台负载')
    assert.equal(sts.protectedStorageCount, 1)
    assert.equal(sts.protectedPvCount, 1)
    // 受保护网络直接在 STS 下方按电气拓扑展开渲染
    assert.equal(layout.buses.some(b => b.id === 'protectedBus'), true)
    assert.equal(layout.buses.some(b => b.id === 'bus690'), true)
    assert.equal(layout.transformers.some(t => t.id === 'stepdown'), true)
    assert.ok(layout.buses.find(b => b.id === 'protectedBus').y > sts.y + sts.h)
    assert.equal(layout.unknowns.length, 0)
  })
})

describe('buildTopologyMainLineLayout follows topology graph', () => {
  it('does not invent a station transformer when the project has none', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 0, { outputVoltage: 35000 }),
        node('bus', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 0, { inverterCount: 16, inverterRatedPowerKw: 320 })
      ],
      edges: [edge('grid', 'bus'), edge('bus', 'pv1')]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.transformers.length, 0)
    assert.equal(layout.stationXfmrs.length, 0)
    assert.equal(layout.units.length, 1)
    assert.equal(layout.units[0].kind, 'pv')
  })

  it('draws every transformer that hangs off the same high-voltage bus', () => {
    const topology = {
      nodes: [
        node('hv', 'ac_bus', '220kV', 400, { nominalVoltage: 220000 }),
        node('xf1', 'transformer', 'T1', 100, { primaryVoltage: 220000, secondaryVoltage: 35000 }),
        node('xf2', 'transformer', 'T2', 400, { primaryVoltage: 220000, secondaryVoltage: 35000 }),
        node('xf3', 'transformer', 'T3', 700, { primaryVoltage: 220000, secondaryVoltage: 35000 }),
        node('lv1', 'ac_bus', '35-1', 100, { nominalVoltage: 35000 }),
        node('lv2', 'ac_bus', '35-2', 400, { nominalVoltage: 35000 }),
        node('lv3', 'ac_bus', '35-3', 700, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 100, { inverterCount: 8 }),
        node('pv2', 'pv_unit', 'PV-2', 400, { inverterCount: 8 }),
        node('pv3', 'pv_unit', 'PV-3', 700, { inverterCount: 8 })
      ],
      edges: [
        edge('hv', 'xf1'), edge('xf1', 'lv1'), edge('lv1', 'pv1'),
        edge('hv', 'xf2'), edge('xf2', 'lv2'), edge('lv2', 'pv2'),
        edge('hv', 'xf3'), edge('xf3', 'lv3'), edge('lv3', 'pv3')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.transformers.length, 3)
    assert.deepEqual(layout.transformers.map(t => t.label), ['T1', 'T2', 'T3'])
    assert.equal(layout.units.length, 3)
    assert.ok(layout.transformers[0].x < layout.transformers[1].x)
    assert.ok(layout.transformers[1].x < layout.transformers[2].x)
  })

  it('stacks cascaded transformers by voltage instead of flattening to one row', () => {
    const topology = {
      nodes: [
        node('hv', 'ac_bus', '220kV', 0, { nominalVoltage: 220000 }),
        node('xf1', 'transformer', '220/110', 0, { primaryVoltage: 220000, secondaryVoltage: 110000 }),
        node('mid', 'ac_bus', '110kV', 0, { nominalVoltage: 110000 }),
        node('xf2', 'transformer', '110/35', 0, { primaryVoltage: 110000, secondaryVoltage: 35000 }),
        node('lv', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 0, { inverterCount: 8 }),
        node('pv2', 'pv_unit', 'PV-2', 80, { inverterCount: 8 })
      ],
      edges: [
        edge('hv', 'xf1'), edge('xf1', 'mid'),
        edge('mid', 'xf2'), edge('xf2', 'lv'),
        edge('lv', 'pv1'), edge('lv', 'pv2')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.transformers.length, 2)
    assert.ok(layout.transformers[0].y < layout.transformers[1].y)
    assert.equal(layout.units.length, 2)
    assert.equal(layout.units[0].xfmrId, 'xf2')
    assert.ok(layout.units[0].originY > layout.transformers[1].y)
  })

  it('hangs meters and loads on the bus they are actually connected to', () => {
    const topology = {
      nodes: [
        node('hv', 'ac_bus', '220kV', 0, { nominalVoltage: 220000 }),
        node('xf1', 'transformer', 'T1', 0, { primaryVoltage: 220000, secondaryVoltage: 35000 }),
        node('lv', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('meter', 'ac_meter', '并网点', 120, { isPccMeter: true }),
        node('load', 'load', '站用变负荷', 40, { ratedVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 0, { inverterCount: 8 }),
        node('pv2', 'pv_unit', 'PV-2', 80, { inverterCount: 8 })
      ],
      edges: [
        edge('hv', 'xf1'), edge('xf1', 'lv'),
        edge('hv', 'meter'), edge('lv', 'load'),
        edge('lv', 'pv1'), edge('lv', 'pv2')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.meters.length, 1)
    assert.equal(layout.loads.length, 1)
    const hv = layout.buses.find(b => b.node?.id === 'hv')
    const lv = layout.buses.find(b => b.node?.id === 'lv')
    assert.ok(hv && lv)
    assert.equal(layout.meters[0].busId, 'hv')
    assert.equal(layout.loads[0].busId, 'lv')
    assert.ok(Math.abs(layout.meters[0].y - (hv.y + layout.linkStub)) < 1)
    assert.equal(layout.loads[0].busY, lv.y)
  })
})

describe('buildTopologyMainLineLayout emu device binding', () => {
  function emuTopology(extraNodes = [], extraEdges = []) {
    return {
      nodes: [
        node('bus', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcs1', 'pcs', 'PCS-1', 360, { emuId: 'emu1' }),
        node('pcs2', 'pcs', 'PCS-2', 440, { emuId: 'emu1' }),
        ...extraNodes
      ],
      edges: [edge('emu1', 'bus'), ...extraEdges]
    }
  }

  it('lays out pcs and bms device cards inside the unit', () => {
    // 新模型不再画虚线框；改为验证单元内容：设备卡片行 + 底边覆盖到 BMS 底部 + 槽位至少一个单元宽
    const layout = buildTopologyMainLineLayout(
      emuTopology([
        node('dc1', 'dc_bus', '直流母线', 400, { nominalVoltage: 800 }),
        node('bms1', 'bms', 'BMS-1', 400, { clusterCount: 1, packCount: 1 })
      ], [
        edge('pcs1', 'dc1'), edge('pcs2', 'dc1'), edge('bms1', 'dc1')
      ]),
      []
    )
    const u = layout.units.find(x => x.kind === 'emu')
    assert.ok(u, 'emu unit exists')
    assert.equal(layout.groups.length, 0, '不引入虚线框等虚拟概念')
    const pcsCards = u.cards.filter(c => c.tone === 'pcs')
    const bmsCards = u.cards.filter(c => c.tone === 'bms')
    assert.equal(pcsCards.length, 2)
    assert.equal(bmsCards.length, 1)
    const bmsBottom = Math.max(...bmsCards.map(c => c.y + c.h))
    assert.ok(u.bottom >= bmsBottom, 'unit bottom covers down to bms bottom')
    // 单元宽度随物理卡片行自适应（2 列：2*132 + 间隔 20）
    assert.equal(u.halfSpan * 2, 2 * 132 + 20, 'unit span follows the card rows')
  })

  it('picks bound breaker into the unit and keeps every meter as an ordinary bus pendant', () => {
    const topology = emuTopology([
      node('brk1', 'ac_breaker', '单元断-1', 400, { emuId: 'emu1' }),
      node('meter1', 'ac_meter', '单元电表', 520, { emuId: 'emu1' })
    ], [edge('meter1', 'bus')])
    const layout = buildTopologyMainLineLayout(topology, [])
    const u = layout.units.find(x => x.kind === 'emu')
    assert.equal(u.unitBreakerNode?.id, 'brk1', 'bound breaker node picked')
    assert.equal(u.unitMeterNode, undefined, '电表不再进入单元绑定视图')
    // 绑定断路器在引线段绘制：母线 → 断路器 → PCS 卡，卡片行相应下移；主干引线接至断路器
    assert.equal(u.brkMid, 18 + 14)
    assert.equal(u.pcsTop, 18 + 28 + 18, 'pcs row shifted below the breaker')
    assert.ok(u.cards.filter(c => c.tone === 'pcs').every(c => c.y === u.pcsTop))
    assert.ok(layout.wires.some(w => Math.abs(w.y1 - u.originY) < 0.5 && Math.abs(w.y2 - (u.originY + u.brkBottom)) < 0.5), 'stem wire reaches the breaker')
    // 即使旧工程残留 emuId，电表仍按所接母线作为普通挂件显示，不丢表。
    assert.ok(layout.meters.some(m => m.node?.id === 'meter1'), 'meter stays a bus pendant')
  })

  it('leaves breaker unbound without error and keeps default slot width', () => {
    const bound = buildTopologyMainLineLayout(
      emuTopology([node('meter1', 'ac_meter', '单元电表', 520, { emuId: 'emu1' })], [edge('meter1', 'bus')]),
      []
    )
    const unbound = buildTopologyMainLineLayout(emuTopology(), [])
    const uBound = bound.units.find(x => x.kind === 'emu')
    const uFree = unbound.units.find(x => x.kind === 'emu')
    assert.equal(uBound.unitBreakerNode, null, 'no breaker bound')
    assert.equal(uFree.unitBreakerNode, null)
    assert.ok(bound.meters.some(m => m.node?.id === 'meter1'), 'meter remains visible as bus pendant')
    assert.equal(bound.meters.length, 1)
    // 未绑定断路器时维持短引线（卡片行不下移）；绑定设备不影响槽位宽度（物理卡片行决定宽度）
    assert.equal(uFree.pcsTop, 18)
    assert.equal(uFree.halfSpan, uBound.halfSpan)
  })

  it('draws a collector when one PCS feeds multiple BMS without a dc bus node', () => {
    const topology = {
      nodes: [
        node('bus', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcs1', 'pcs', 'PCS-1', 400, { emuId: 'emu1' }),
        node('bms1', 'bms', 'BMS-1', 340, {}),
        node('bms2', 'bms', 'BMS-2', 460, {})
      ],
      edges: [
        edge('pcs1', 'bus'),
        edge('pcs1', 'bms1'),
        edge('pcs1', 'bms2')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const u = layout.units.find(x => x.kind === 'emu')
    assert.ok(u)
    assert.equal(u.bmsNodes.length, 2)
    const collectorY = u.originY + u.dcBusY
    const collector = layout.wires.find(w =>
      w.unitWire &&
      Math.abs(w.y1 - collectorY) < 0.5 &&
      Math.abs(w.y2 - collectorY) < 0.5 &&
      Math.min(w.x1, w.x2) < u.cx &&
      Math.max(w.x1, w.x2) > u.cx
    )
    assert.ok(collector, '多 BMS 时应有一条经过单元中心的汇流横线')
    for (const card of u.cards.filter(c => c.tone === 'bms')) {
      assert.ok(layout.wires.some(w =>
        w.unitWire &&
        Math.abs(w.x1 - (u.cx + card.x)) < 0.5 &&
        Math.abs(w.x2 - (u.cx + card.x)) < 0.5 &&
        Math.abs(w.y1 - collectorY) < 0.5 &&
        Math.abs(w.y2 - (u.originY + card.y)) < 0.5
      ), `BMS 竖线应从汇流线起画：${card.id}`)
    }
  })

  it('keeps adjacent emu feeders from sitting flush', () => {
    const topology = {
      nodes: [
        node('bus', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('emu1', 'emu', 'EMU-1', 200),
        node('emu2', 'emu', 'EMU-2', 600),
        node('pcs1', 'pcs', 'PCS-1', 200, { emuId: 'emu1' }),
        node('pcs2', 'pcs', 'PCS-2', 600, { emuId: 'emu2' })
      ],
      edges: [edge('pcs1', 'bus'), edge('pcs2', 'bus')]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const emus = layout.units.filter(u => u.kind === 'emu').sort((a, b) => a.cx - b.cx)
    assert.equal(emus.length, 2)
    const gap = emus[1].cx - emus[0].cx - emus[0].halfSpan - emus[1].halfSpan
    assert.ok(gap >= 100, `emu card-edge gap ${gap}`)
  })
})

describe('buildTopologyMainLineLayout sectional bus breaker', () => {
  // 单母线分段：35kV 主母线 —[中压断路器 emuId=emu1]— 35kV 分段母线 → 级变 → 690V → EMU
  function sectionTopology() {
    return {
      nodes: [
        node('main', 'ac_bus', '35kV主母线', 400, { nominalVoltage: 35000 }),
        node('sec', 'ac_breaker', '中压三相断路器', 300, { emuId: 'emu1', closed: true }),
        node('sub', 'ac_bus', '35kV分段', 200, { nominalVoltage: 35000 }),
        node('emu1', 'emu', 'EMU-1', 200),
        node('xf', 'transformer', '级变', 200, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        node('lv', 'ac_bus', '690V', 200, { nominalVoltage: 690 }),
        node('pcs1', 'pcs', 'PCS-1', 160, { emuId: 'emu1' }),
        node('dc1', 'dc_bus', '直流母线', 200, { nominalVoltage: 800 }),
        node('bms1', 'bms', 'BMS-1', 200, {})
      ],
      edges: [
        edge('main', 'sec'), edge('sec', 'sub'), edge('sub', 'xf'), edge('xf', 'lv'),
        edge('lv', 'pcs1'), edge('pcs1', 'dc1'), edge('dc1', 'bms1'), edge('emu1', 'lv')
      ]
    }
  }

  it('emits the emuId-bound section breaker once, on the bus, with its unit index', () => {
    const layout = buildTopologyMainLineLayout(sectionTopology(), [])
    assert.equal(layout.tieBreakers.length, 1, 'section breaker drawn on the bus')
    const tb = layout.tieBreakers[0]
    assert.equal(tb.id, 'sec')
    assert.equal(tb.emuId, 'emu1', 'emu binding surfaced for live telemetry')
    const u = layout.units.find(x => x.kind === 'emu')
    assert.equal(tb.unitIndex, u.unitIndex ?? u.index, 'tie breaker points at its owning unit')
    // 遥信绑定保留，但单元内不再重复绘制、引线段也不因此加高
    assert.equal(u.unitBreakerNode?.id, 'sec')
    assert.equal(u.unitBreakerOnBus, true)
    assert.equal(u.pcsTop, 18, 'unit card is not shifted down by a breaker it does not draw')
  })

  it('binds section breakers to runtime unit index, not feeder placement order', () => {
    // 每单元两组独立直流母线 = 两条馈线。馈线按画布 X 排列后 emu2 的第一路是第 3 条（index 2），
    // 运行时单元号按 EMU 节点 (Y,X) 排序：emu1=0、emu2=1。画面必须绑 1，否则遥信对不上、回退组态「合」。
    const n = (id, templateId, label, x, y, parameters = {}) =>
      ({ id, templateId, label, x, y, parameters })
    const topology = {
      nodes: [
        n('grid', 'grid', '电网', 400, 0, { outputVoltage: 35000 }),
        n('main', 'ac_bus', '35kV主', 400, 40, { nominalVoltage: 35000 }),
        n('emu1', 'emu', 'EMU-1', 200, 10),
        n('brk1', 'ac_breaker', '中压断1', 200, 80, { emuId: 'emu1', closed: true }),
        n('sub1', 'ac_bus', '35kV-1', 200, 120, { nominalVoltage: 35000 }),
        n('xf1', 'transformer', '变1', 200, 160, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        n('lv1', 'ac_bus', '690V-1', 200, 200, { nominalVoltage: 690 }),
        n('pcs1a', 'pcs', 'PCS1A', 100, 240, { emuId: 'emu1' }),
        n('dc1a', 'dc_bus', 'DC1A', 100, 280, { nominalVoltage: 800 }),
        n('pcs1b', 'pcs', 'PCS1B', 300, 240, { emuId: 'emu1' }),
        n('dc1b', 'dc_bus', 'DC1B', 300, 280, { nominalVoltage: 800 }),
        n('emu2', 'emu', 'EMU-2', 600, 20),
        n('brk2', 'ac_breaker', '中压断2', 600, 80, { emuId: 'emu2', closed: true }),
        n('sub2', 'ac_bus', '35kV-2', 600, 120, { nominalVoltage: 35000 }),
        n('xf2', 'transformer', '变2', 600, 160, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        n('lv2', 'ac_bus', '690V-2', 600, 200, { nominalVoltage: 690 }),
        n('pcs2a', 'pcs', 'PCS2A', 500, 240, { emuId: 'emu2' }),
        n('dc2a', 'dc_bus', 'DC2A', 500, 280, { nominalVoltage: 800 }),
        n('pcs2b', 'pcs', 'PCS2B', 700, 240, { emuId: 'emu2' }),
        n('dc2b', 'dc_bus', 'DC2B', 700, 280, { nominalVoltage: 800 })
      ],
      edges: [
        edge('grid', 'main'),
        edge('main', 'brk1'), edge('brk1', 'sub1'), edge('sub1', 'xf1'), edge('xf1', 'lv1'),
        edge('lv1', 'pcs1a'), edge('pcs1a', 'dc1a'),
        edge('lv1', 'pcs1b'), edge('pcs1b', 'dc1b'),
        edge('emu1', 'lv1'),
        edge('main', 'brk2'), edge('brk2', 'sub2'), edge('sub2', 'xf2'), edge('xf2', 'lv2'),
        edge('lv2', 'pcs2a'), edge('pcs2a', 'dc2a'),
        edge('lv2', 'pcs2b'), edge('pcs2b', 'dc2b'),
        edge('emu2', 'lv2')
      ]
    }

    const layout = buildTopologyMainLineLayout(topology)
    assert.equal(layout.units.filter(u => u.kind === 'emu').length, 4, 'two feeders per emu')
    assert.ok(layout.units.filter(u => u.emu?.id === 'emu2').every(u => u.index >= 2),
      'emu2 feeders are later in canvas order')

    const brk2 = layout.tieBreakers.find(b => b.id === 'brk2')
    assert.ok(brk2, 'emu2 section breaker present')
    assert.equal(brk2.unitIndex, 1, 'runtime unit 2, not feeder index 2')
    assert.ok(layout.units.filter(u => u.emu?.id === 'emu2').every(u => u.unitIndex === 1),
      'every emu2 feeder shares runtime unitIndex 1')

    const brk1 = layout.tieBreakers.find(b => b.id === 'brk1')
    assert.equal(brk1?.unitIndex, 0)
  })
})

describe('buildTopologyMainLineLayout coupling downstreams', () => {
  it('forks a split transformer onto both LV buses and draws each PCS once', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('split', 'split_transformer', '双耳1', 400, {
          primaryVoltage: 35000, secondaryVoltage: 690, ratedPowerKva: 6300, emuId: 'emu1'
        }),
        node('busL', 'ac_bus', '左690', 200, { nominalVoltage: 690 }),
        node('busR', 'ac_bus', '右690', 600, { nominalVoltage: 690 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcsL', 'pcs', 'PCS-L', 200, { emuId: 'emu1' }),
        node('pcsR', 'pcs', 'PCS-R', 600, { emuId: 'emu1' })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 'split'),
        edge('split', 'busL'),
        edge('split', 'busR'),
        edge('busL', 'pcsL'),
        edge('busR', 'pcsR')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.transformers.length, 1)
    assert.equal(layout.transformers[0].windings, 3)
    assert.equal(layout.transformers[0].split, true)
    const lv = layout.buses.filter(b => b.node?.id === 'busL' || b.node?.id === 'busR')
    assert.equal(lv.length, 2)
    assert.ok(lv.every(b => !b.omit), 'both ear buses drawn')
    const pcsIds = layout.units.flatMap(u => (u.pcsNodes || []).map(p => p.id))
    assert.deepEqual([...pcsIds].sort(), ['pcsL', 'pcsR'])
    assert.equal(pcsIds.length, new Set(pcsIds).size, 'each PCS drawn once')
    const hv = layout.buses.find(b => b.node?.id === 'hv')
    assert.ok(hv)
    assert.ok(layout.units.every(u => Math.abs(u.originY - hv.y) > 1), 'PCS hang from LV, not HV')
    const uL = layout.units.find(u => u.pcsNodes.some(p => p.id === 'pcsL'))
    const uR = layout.units.find(u => u.pcsNodes.some(p => p.id === 'pcsR'))
    assert.ok(uL && uR)
    assert.ok(uL.cx < uR.cx)
    assert.equal(uL.xfmrId, 'split')
    assert.equal(uR.xfmrId, 'split')
  })

  it('lays out two split transformers on the same HV bus independently', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('s1', 'split_transformer', '双耳1', 200, { primaryVoltage: 35000, secondaryVoltage: 690, emuId: 'emu1' }),
        node('s2', 'split_transformer', '双耳2', 800, { primaryVoltage: 35000, secondaryVoltage: 690, emuId: 'emu1' }),
        node('l1', 'ac_bus', 'L1', 100, { nominalVoltage: 690 }),
        node('r1', 'ac_bus', 'R1', 300, { nominalVoltage: 690 }),
        node('l2', 'ac_bus', 'L2', 700, { nominalVoltage: 690 }),
        node('r2', 'ac_bus', 'R2', 900, { nominalVoltage: 690 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('p1', 'pcs', 'P1', 100, { emuId: 'emu1' }),
        node('p2', 'pcs', 'P2', 300, { emuId: 'emu1' }),
        node('p3', 'pcs', 'P3', 700, { emuId: 'emu1' }),
        node('p4', 'pcs', 'P4', 900, { emuId: 'emu1' })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 's1'), edge('s1', 'l1'), edge('s1', 'r1'), edge('l1', 'p1'), edge('r1', 'p2'),
        edge('hv', 's2'), edge('s2', 'l2'), edge('s2', 'r2'), edge('l2', 'p3'), edge('r2', 'p4')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.transformers.length, 2)
    assert.ok(layout.transformers[0].x < layout.transformers[1].x)
    assert.equal(layout.buses.filter(b => Number(b.voltage) === 690).length, 4)
    const pcsIds = layout.units.flatMap(u => (u.pcsNodes || []).map(p => p.id)).sort()
    assert.deepEqual(pcsIds, ['p1', 'p2', 'p3', 'p4'])
    assert.equal(layout.units.filter(u => u.xfmrId === 's1').length, 2)
    assert.equal(layout.units.filter(u => u.xfmrId === 's2').length, 2)
  })

  it('still draws an unregistered template as a bus pendant', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 0, { outputVoltage: 35000 }),
        node('bus', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('arrester', 'surge_arrester', '避雷器', 120),
        node('pv1', 'pv_unit', 'PV-1', 0, { inverterCount: 8 })
      ],
      edges: [edge('grid', 'bus'), edge('bus', 'pv1'), edge('bus', 'arrester')]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.unknowns.length, 1)
    assert.equal(layout.unknowns[0].id, 'arrester')
    assert.equal(layout.unknowns[0].busId, 'bus')
    assert.equal(layout.units.length, 1)
  })

  it('hangs an svg node on the bus instead of the unknown box', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 0, { outputVoltage: 35000 }),
        node('bus', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('svg1', 'svg', '站用SVG', 160, { ratedCapacityKvar: 10000, acVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 0, { inverterCount: 8 })
      ],
      edges: [edge('grid', 'bus'), edge('bus', 'pv1'), edge('bus', 'svg1')]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.svgs.length, 1)
    assert.equal(layout.svgs[0].id, 'svg1')
    assert.equal(layout.svgs[0].busId, 'bus')
    assert.equal(layout.unknowns.length, 0)
  })

  it('keeps an svg on the bus it connects to when a lower-voltage feeder bus exists', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 0, { outputVoltage: 220000 }),
        node('hv', 'ac_bus', '220kV', 0, { nominalVoltage: 220000 }),
        node('xf', 'transformer', '主变', 0, { primaryVoltage: 220000, secondaryVoltage: 35000 }),
        node('lv', 'ac_bus', '35kV', 200, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 200, { inverterCount: 8 }),
        node('svg1', 'svg', 'SVG', 400, { ratedCapacityKvar: 10000, acVoltage: 220000 })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 'xf'), edge('xf', 'lv'),
        edge('lv', 'pv1'),
        edge('hv', 'svg1')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const hv = layout.buses.find(b => b.id === 'hv')
    const lv = layout.buses.find(b => b.id === 'lv')
    const svg = layout.svgs[0]
    assert.equal(svg.busId, 'hv')
    assert.equal(svg.busY, hv.y)
    assert.notEqual(svg.busY, lv.y)
    assert.ok(svg.x >= hv.x1 && svg.x <= hv.x2)
    assert.ok(svg.x > lv.x2)
    assert.ok(layout.height >= svg.busY + svg.stub + svg.cardH)
  })
})

describe('buildTopologyMainLineLayout series breaker on transformer branch', () => {
  function splitWithHvBreaker(opts = {}) {
    const brkParams = { closed: true, ...(opts.emuId ? { emuId: opts.emuId } : {}) }
    return {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('cb', 'ac_breaker', '中压三相断路器', 400, brkParams),
        node('split', 'split_transformer', '双耳1', 400, {
          primaryVoltage: 35000, secondaryVoltage: 690, ratedPowerKva: 6300, emuId: opts.emuId || undefined
        }),
        node('busL', 'ac_bus', '左690', 200, { nominalVoltage: 690 }),
        node('busR', 'ac_bus', '右690', 600, { nominalVoltage: 690 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcsL', 'pcs', 'PCS-L', 200, { emuId: 'emu1' }),
        node('pcsR', 'pcs', 'PCS-R', 600, { emuId: 'emu1' })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 'cb'), edge('cb', 'split'),
        edge('split', 'busL'), edge('split', 'busR'),
        edge('busL', 'pcsL'), edge('busR', 'pcsR')
      ]
    }
  }

  it('places the 35kV-CB-split-transformer breaker on the HV lead, not on either 690V feeder', () => {
    const layout = buildTopologyMainLineLayout(splitWithHvBreaker({ emuId: 'emu1' }), [])
    assert.equal(layout.branchBreakers.length, 1)
    assert.equal(layout.branchBreakers[0].id, 'cb')
    assert.ok(!layout.tieBreakers.some(b => b.id === 'cb'), 'not a bus-section tie')
    const hv = layout.buses.find(b => b.node?.id === 'hv')
    const xf = layout.transformers.find(t => t.id === 'split')
    const br = layout.branchBreakers[0]
    assert.ok(hv && xf && br)
    assert.ok(br.y > hv.y, 'breaker below the 35kV bus')
    assert.ok(br.y < xf.y, 'breaker above the dual-ear transformer')
    const emus = layout.units.filter(u => u.kind === 'emu')
    assert.equal(emus.length, 2)
    for (const u of emus) {
      assert.equal(u.unitBreakerOnXfmr, true)
      assert.equal(u.pcsTop, 18, 'PCS row is not shifted by a breaker drawn on the xfmr')
    }
    assert.equal(br.unitIndex, 0)
  })

  it('places a two-winding unit transformer HV breaker on the xfmr lead', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('cb', 'ac_breaker', '中压断', 400, { emuId: 'emu1', closed: true }),
        node('xf', 'transformer', '单元变', 400, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        node('lv', 'ac_bus', '690V', 400, { nominalVoltage: 690 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcs1', 'pcs', 'PCS-1', 400, { emuId: 'emu1' })
      ],
      edges: [
        edge('grid', 'hv'), edge('hv', 'cb'), edge('cb', 'xf'), edge('xf', 'lv'), edge('lv', 'pcs1')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.branchBreakers.map(b => b.id).join(), 'cb')
    assert.equal(layout.tieBreakers.length, 0)
    const hv = layout.buses.find(b => b.node?.id === 'hv')
    const xf = layout.transformers.find(t => t.id === 'xf')
    assert.ok(layout.branchBreakers[0].y > hv.y && layout.branchBreakers[0].y < xf.y)
    const u = layout.units.find(x => x.kind === 'emu')
    assert.equal(u.unitBreakerOnXfmr, true)
    assert.equal(u.pcsTop, 18)
  })

  it('places a LV-side series breaker on the transformer-to-bus lead', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('xf', 'transformer', '单元变', 400, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        node('cb', 'ac_breaker', '低压断', 400, { closed: true }),
        node('lv', 'ac_bus', '690V', 400, { nominalVoltage: 690 }),
        node('emu1', 'emu', 'EMU-1', 400),
        node('pcs1', 'pcs', 'PCS-1', 400, { emuId: 'emu1' })
      ],
      edges: [
        edge('grid', 'hv'), edge('hv', 'xf'), edge('xf', 'cb'), edge('cb', 'lv'), edge('lv', 'pcs1')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.branchBreakers.map(b => b.id).join(), 'cb')
    const xf = layout.transformers.find(t => t.id === 'xf')
    const lv = layout.buses.find(b => b.node?.id === 'lv')
    const br = layout.branchBreakers[0]
    assert.ok(xf && lv && br)
    assert.ok(br.y > xf.y, 'breaker below the transformer')
    assert.ok(br.y < lv.y, 'breaker above the 690V bus')
    const u = layout.units.find(x => x.kind === 'emu')
    assert.equal(u.pcsTop, 18, 'not redrawn on the PCS feeder')
  })

  it('places a station-transformer HV breaker on that xfmr lead, not on the stem', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('hv', 'ac_bus', '220kV', 400, { nominalVoltage: 220000 }),
        node('cb', 'ac_breaker', '主变高压断', 400, { closed: true }),
        node('xf', 'transformer', '主变', 400, { primaryVoltage: 220000, secondaryVoltage: 35000, ratedPowerKva: 31500 }),
        node('lv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('pv1', 'pv_unit', 'PV-1', 400, { inverterCount: 8 })
      ],
      edges: [
        edge('grid', 'hv'), edge('hv', 'cb'), edge('cb', 'xf'), edge('xf', 'lv'), edge('lv', 'pv1')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    assert.equal(layout.stemBreakers.length, 0, 'stem is grid to first bus; this CB is after the 220kV bus')
    assert.equal(layout.branchBreakers.map(b => b.id).join(), 'cb')
    const hv = layout.buses.find(b => b.node?.id === 'hv')
    const xf = layout.transformers.find(t => t.id === 'xf')
    assert.ok(layout.branchBreakers[0].y > hv.y && layout.branchBreakers[0].y < xf.y)
  })

  it('still draws a series breaker with no emuId', () => {
    const layout = buildTopologyMainLineLayout(splitWithHvBreaker({}), [])
    assert.equal(layout.branchBreakers.map(b => b.id).join(), 'cb')
    assert.ok(layout.units.filter(u => u.kind === 'emu').every(u => u.pcsTop === 18))
  })

  it('keeps three unit HV breakers on their own transformers and does not steal onto 690V feeders', () => {
    const n = (id, templateId, label, x, y, parameters = {}) =>
      ({ id, templateId, label, x, y, parameters })
    const topology = {
      nodes: [
        n('grid', 'grid', '电网', 400, 0, { outputVoltage: 35000 }),
        n('hv', 'ac_bus', '35kV', 400, 40, { nominalVoltage: 35000 }),
        n('cb1', 'ac_breaker', '中压断1', 100, 80, { emuId: 'emu1', closed: true }),
        n('cb2', 'ac_breaker', '中压断2', 400, 80, { emuId: 'emu2', closed: true }),
        n('cb3', 'ac_breaker', '中压断3', 700, 80, { emuId: 'emu3', closed: true }),
        n('s1', 'split_transformer', '双耳1', 100, 120, { primaryVoltage: 35000, secondaryVoltage: 690, emuId: 'emu1' }),
        n('s2', 'split_transformer', '双耳2', 400, 120, { primaryVoltage: 35000, secondaryVoltage: 690, emuId: 'emu2' }),
        n('s3', 'split_transformer', '双耳3', 700, 120, { primaryVoltage: 35000, secondaryVoltage: 690, emuId: 'emu3' }),
        n('l1', 'ac_bus', 'L1', 40, 200, { nominalVoltage: 690 }),
        n('r1', 'ac_bus', 'R1', 160, 200, { nominalVoltage: 690 }),
        n('l2', 'ac_bus', 'L2', 340, 200, { nominalVoltage: 690 }),
        n('r2', 'ac_bus', 'R2', 460, 200, { nominalVoltage: 690 }),
        n('l3', 'ac_bus', 'L3', 640, 200, { nominalVoltage: 690 }),
        n('r3', 'ac_bus', 'R3', 760, 200, { nominalVoltage: 690 }),
        n('emu1', 'emu', 'EMU-1', 100, 10),
        n('emu2', 'emu', 'EMU-2', 400, 10),
        n('emu3', 'emu', 'EMU-3', 700, 10),
        n('p1a', 'pcs', 'P1A', 40, 240, { emuId: 'emu1' }),
        n('p1b', 'pcs', 'P1B', 160, 240, { emuId: 'emu1' }),
        n('p2a', 'pcs', 'P2A', 340, 240, { emuId: 'emu2' }),
        n('p2b', 'pcs', 'P2B', 460, 240, { emuId: 'emu2' }),
        n('p3a', 'pcs', 'P3A', 640, 240, { emuId: 'emu3' }),
        n('p3b', 'pcs', 'P3B', 760, 240, { emuId: 'emu3' })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 'cb1'), edge('cb1', 's1'), edge('s1', 'l1'), edge('s1', 'r1'), edge('l1', 'p1a'), edge('r1', 'p1b'),
        edge('hv', 'cb2'), edge('cb2', 's2'), edge('s2', 'l2'), edge('s2', 'r2'), edge('l2', 'p2a'), edge('r2', 'p2b'),
        edge('hv', 'cb3'), edge('cb3', 's3'), edge('s3', 'l3'), edge('s3', 'r3'), edge('l3', 'p3a'), edge('r3', 'p3b')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const ids = layout.branchBreakers.map(b => b.id).sort()
    assert.deepEqual(ids, ['cb1', 'cb2', 'cb3'])
    assert.equal(layout.tieBreakers.length, 0)
    const emus = layout.units.filter(u => u.kind === 'emu')
    assert.equal(emus.length, 6)
    assert.ok(emus.every(u => u.unitBreakerOnXfmr && u.pcsTop === 18))
    assert.equal(new Set(layout.branchBreakers.map(b => b.unitIndex)).size, 3)
  })
})

describe('buildTopologyMainLineLayout winding downstreams', () => {
  function windingEdges(xfmrId, winding, otherId) {
    return ['a', 'b', 'c'].map(phase => ({
      fromNodeId: xfmrId,
      toNodeId: otherId,
      fromPortId: `${winding}_${phase}`,
      toPortId: `ac_${phase}`
    }))
  }

  it('hangs each pv on its own ear of the split transformer', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('hv', 'ac_bus', '220kV', 400, { nominalVoltage: 220000 }),
        node('cb', 'ac_breaker', '光伏进线', 400, { closed: true }),
        node('split', 'split_transformer', '光伏双耳', 400, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        node('pvL', 'pv_unit', '光伏左', 200, { inverterCount: 8 }),
        node('pvR', 'pv_unit', '光伏右', 600, { inverterCount: 8 })
      ],
      edges: [
        edge('grid', 'hv'),
        edge('hv', 'cb'),
        ...windingEdges('split', 'pri', 'cb'),
        ...windingEdges('split', 'ear_l', 'pvL'),
        ...windingEdges('split', 'ear_r', 'pvR')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const left = layout.units.find(u => u.pv?.id === 'pvL')
    const right = layout.units.find(u => u.pv?.id === 'pvR')
    assert.ok(left && right)
    assert.equal(left.xfmrId, 'split')
    assert.equal(right.xfmrId, 'split')
    assert.ok(left.cx < right.cx)
    assert.equal(layout.buses.filter(b => Number(b.voltage) === 690).length, 0)
    assert.equal(layout.branchBreakers.map(b => b.id).join(), 'cb')
    const hv = layout.buses.find(b => b.id === 'hv')
    assert.ok(left.originY > hv.y)
    assert.equal(left.busCx, left.cx)
    assert.equal(right.busCx, right.cx)
  })

  it('keeps a 690V ear bus and a pv on the other ear in separate slots', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 35000 }),
        node('hv', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('split', 'split_transformer', '双耳', 400, { primaryVoltage: 35000, secondaryVoltage: 690 }),
        node('bus690', 'ac_bus', '690V', 200, { nominalVoltage: 690 }),
        node('pcs1', 'pcs', 'PCS-1', 200, { emuId: 'emu1' }),
        node('emu1', 'emu', 'EMU-1', 200),
        node('pv1', 'pv_unit', '光伏', 700, { inverterCount: 8 })
      ],
      edges: [
        edge('grid', 'hv'),
        ...windingEdges('split', 'pri', 'hv'),
        ...windingEdges('split', 'ear_l', 'bus690'),
        edge('bus690', 'pcs1'),
        ...windingEdges('split', 'ear_r', 'pv1')
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const lv = layout.buses.filter(b => Number(b.voltage) === 690)
    assert.equal(lv.length, 1)
    assert.equal(lv[0].id, 'bus690')
    const pv = layout.units.find(u => u.kind === 'pv')
    const pcs = layout.units.find(u => u.kind === 'emu')
    assert.equal(pv.xfmrId, 'split')
    assert.equal(pcs.xfmrId, 'split')
    assert.ok(pv.cx > lv[0].x2, 'pv sits beside the 690V bus, not on it')
    assert.ok(pcs.cx >= lv[0].x1 && pcs.cx <= lv[0].x2)
  })

  it('draws a feeder with no bus connection as its own island', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 0, { outputVoltage: 35000 }),
        node('bus', 'ac_bus', '35kV', 0, { nominalVoltage: 35000 }),
        node('pvOn', 'pv_unit', 'PV-on', 0, { inverterCount: 8 }),
        node('pvOff', 'pv_unit', 'PV-off', 800, { inverterCount: 8 })
      ],
      edges: [edge('grid', 'bus'), edge('bus', 'pvOn')]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const bus = layout.buses.find(b => b.id === 'bus')
    const on = layout.units.find(u => u.pv?.id === 'pvOn')
    const off = layout.units.find(u => u.pv?.id === 'pvOff')
    assert.ok(on && off && bus)
    assert.ok(on.cx >= bus.x1 && on.cx <= bus.x2)
    assert.ok(off.cx > bus.x2)
    assert.equal(off.xfmrId, null)
  })
})

describe('buildTopologyMainLineLayout pv pcs chain', () => {
  it('draws four pcs cards over four arrays with no dc bus', () => {
    const branches = [0, 1, 2, 3].flatMap(i => [
      node(`c${i}`, 'pv_pcs', `光伏PCS-${i + 1}`, 100 + i * 40, {
        pvuId: 'u1', pcsRatedPowerKw: 320, pcsMaxPowerKw: 352, dcVoltageMin: 500, dcVoltageMax: 1500
      }),
      node(`a${i}`, 'pv_array', `方阵-${i + 1}`, 100 + i * 40, {
        moduleModel: 'TSM-NEG21C.20Q', stringCount: 16, modulesPerString: 30
      })
    ])
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
        node('bus', 'ac_bus', '35kV', 200, { nominalVoltage: 35000 }),
        node('u1', 'pvu', '光伏单元-1', 160, {}),
        ...branches
      ],
      edges: [
        edge('grid', 'bus'),
        ...[0, 1, 2, 3].flatMap(i => [
          edge(`c${i}`, 'bus'),
          { fromNodeId: `c${i}`, toNodeId: `a${i}`, fromPortId: 'dc_pos', toPortId: 'dc_pos' }
        ])
      ]
    }
    const layout = buildTopologyMainLineLayout(topology, [])
    const units = layout.units.filter(u => u.kind === 'pvChain')
    assert.equal(units.length, 1)
    const u = units[0]
    assert.equal(u.dcBus, null)
    assert.equal(u.pcsNodes.length, 4)
    assert.equal(u.bmsNodes.length, 4)
    const pcs = u.cards.filter(c => c.tone === 'pvPcs')
    const arrays = u.cards.filter(c => c.tone === 'pvArray')
    assert.equal(pcs.length, 4)
    assert.equal(arrays.length, 4)
    assert.deepEqual(pcs.map(c => c.inverterIndex), [0, 1, 2, 3])
    assert.ok(pcs.every(c => c.pvIndex === 0))
    assert.ok(pcs.every(c => c.title.startsWith('光伏PCS')))
    assert.ok(pcs.every(c => c.lines.some(ln => ln.includes('320'))))
    assert.ok(arrays.every(c => c.title.startsWith('方阵')))
    assert.ok(arrays.every(c => c.lines.includes('TSM-NEG21C.20Q')))
    assert.ok(arrays.every(c => c.lines.some(ln => ln.includes('16') && ln.includes('30'))))
    assert.deepEqual(arrays.map(c => c.side), ['A', 'A', 'B', 'B'])
    assert.deepEqual(arrays.map(c => c.inverterIndex), [0, 1, 2, 3])
    assert.equal(u.pvIndex, 0)
    assert.ok(arrays.every(c => c.stringCount === 16 && c.modulesPerString === 30))
    assert.ok(!u.cards.some(c => String(c.title).includes('BMS')))
  })

  it('numbers photovoltaic units by canvas Y then X', () => {
    const unit = (id, y, x) => {
      const pvu = node(id, 'pvu', id, x, {})
      pvu.y = y
      const pcs = node(`${id}-pcs`, 'pv_pcs', id, x, { pvuId: id })
      pcs.y = y
      const array = node(`${id}-a`, 'pv_array', id, x, { stringCount: 16, modulesPerString: 30 })
      array.y = y
      return [pvu, pcs, array]
    }
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
        node('bus', 'ac_bus', '35kV', 200, { nominalVoltage: 35000 }),
        ...unit('low', 0, 400),
        ...unit('high', 0, 100)
      ],
      edges: [
        edge('grid', 'bus'),
        edge('low-pcs', 'bus'),
        edge('high-pcs', 'bus'),
        { fromNodeId: 'low-pcs', toNodeId: 'low-a', fromPortId: 'dc_pos', toPortId: 'dc_pos' },
        { fromNodeId: 'high-pcs', toNodeId: 'high-a', fromPortId: 'dc_pos', toPortId: 'dc_pos' }
      ]
    }
    const units = buildTopologyMainLineLayout(topology, []).units.filter(u => u.kind === 'pvChain')
    const byPvu = Object.fromEntries(units.map(u => [u.pcsNodes[0].parameters.pvuId, u.pvIndex]))
    assert.equal(byPvu.high, 0)
    assert.equal(byPvu.low, 1)
  })

  it('numbers photovoltaic units by unitNumber ahead of canvas position', () => {
    const unit = (id, y, x, unitNumber) => {
      const pvu = node(id, 'pvu', id, x, { unitNumber })
      pvu.y = y
      const pcs = node(`${id}-pcs`, 'pv_pcs', id, x, { pvuId: id })
      pcs.y = y
      const array = node(`${id}-a`, 'pv_array', id, x, { stringCount: 16, modulesPerString: 30 })
      array.y = y
      return [pvu, pcs, array]
    }
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
        node('bus', 'ac_bus', '35kV', 200, { nominalVoltage: 35000 }),
        ...unit('right', 0, 400, 1),
        ...unit('left', 0, 100, 2)
      ],
      edges: [
        edge('grid', 'bus'),
        edge('right-pcs', 'bus'),
        edge('left-pcs', 'bus'),
        { fromNodeId: 'right-pcs', toNodeId: 'right-a', fromPortId: 'dc_pos', toPortId: 'dc_pos' },
        { fromNodeId: 'left-pcs', toNodeId: 'left-a', fromPortId: 'dc_pos', toPortId: 'dc_pos' }
      ]
    }
    const units = buildTopologyMainLineLayout(topology, []).units.filter(u => u.kind === 'pvChain')
    const byPvu = Object.fromEntries(units.map(u => [u.pcsNodes[0].parameters.pvuId, u.pvIndex]))
    assert.equal(byPvu.right, 0)
    assert.equal(byPvu.left, 1)
  })

  it('numbers inverters by canvas Y then X inside one unit', () => {
    const pcs = (id, x, y) => {
      const nodePcs = node(id, 'pv_pcs', id, x, { pvuId: 'u1' })
      nodePcs.y = y
      return nodePcs
    }
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
        node('bus', 'ac_bus', '35kV', 200, { nominalVoltage: 35000 }),
        node('u1', 'pvu', '光伏单元', 0, {}),
        pcs('west', 0, 20),
        pcs('east', 200, 0)
      ],
      edges: [
        edge('grid', 'bus'),
        edge('west', 'bus'),
        edge('east', 'bus')
      ]
    }
    const cards = buildTopologyMainLineLayout(topology, []).units
      .filter(u => u.kind === 'pvChain')
      .flatMap(u => u.cards.filter(c => c.tone === 'pvPcs'))
    const byId = Object.fromEntries(cards.map(c => [c.id, c.inverterIndex]))
    assert.equal(byId['pv-pcs-east'], 0)
    assert.equal(byId['pv-pcs-west'], 1)
    assert.ok(cards[0].x < cards[1].x)
  })
})

describe('buildTopologyMainLineLayout transformer to PCS connection', () => {
  it('centers a single downstream unit under the transformer when the LV bus is omitted', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('bus35', 'ac_bus', '35kV', 400, { nominalVoltage: 35000 }),
        node('xf', 'transformer', '2级变压器', 400, {
          emuId: 'emu1',
          primaryVoltage: 35000,
          secondaryVoltage: 380,
          ratedPowerKva: 5000
        }),
        node('pcs', 'pcs', 'PCS-1', 380, { emuId: 'emu1', pcsRatedPowerKw: 125 }),
        node('bms', 'bms', 'BMS-1', 380, {
          name: 'BMS-1',
          clusterCount: 1,
          packCount: 5,
          cellSeriesCount: 52,
          cellParallelCount: 1
        }),
        node('emu1', 'emu', 'EMU-1', 100)
      ],
      edges: [
        { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' },
        { fromNodeId: 'bus35', fromPortId: 'a2', toNodeId: 'xf', toPortId: 'pri_a' },
        { fromNodeId: 'xf', fromPortId: 'sec_a', toNodeId: 'pcs', toPortId: 'ac_a' },
        { fromNodeId: 'pcs', fromPortId: 'dc_pos', toNodeId: 'bms', toPortId: 'dc_pos' },
        { fromNodeId: 'pcs', fromPortId: 'dc_neg', toNodeId: 'bms', toPortId: 'dc_neg' }
      ]
    }

    const layout = buildTopologyMainLineLayout(topology)
    const unit = layout.units[0]
    const xf = layout.transformers.find(t => t.id === 'xf')
    assert.ok(xf)
    assert.equal(xf.x, unit.cx, '单下游单元应与上级变压器同轴，避免补横向折线')
    assert.ok(layout.wires.every(w =>
      !(Math.abs(w.y1 - unit.originY) < 0.5 &&
        Math.abs(w.y2 - unit.originY) < 0.5 &&
        Math.abs(w.x1 - w.x2) > 0.5)
    ), '同轴后不应再出现单元顶部的横向连接线')
  })

  it('connects a pv chain when its LV bus is omitted', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 400, { outputVoltage: 220000 }),
        node('hv', 'ac_bus', '220kV', 400, { nominalVoltage: 220000 }),
        node('xf', 'transformer', '光伏主变', 660, {
          primaryVoltage: 220000,
          secondaryVoltage: 35000,
          ratedPowerKva: 31500,
          pvuId: 'pvu1'
        }),
        node('pcs', 'pv_pcs', '光伏PCS', 680, { pvuId: 'pvu1', pcsRatedPowerKw: 320 }),
        node('array', 'pv_array', '光伏方阵', 680, { pvuId: 'pvu1', stringCount: 16, modulesPerString: 30 }),
        node('pvu1', 'pvu', '光伏单元', 1140)
      ],
      edges: [
        edge('grid', 'hv'),
        { fromNodeId: 'hv', fromPortId: 'a2', toNodeId: 'xf', toPortId: 'pri_a' },
        { fromNodeId: 'xf', fromPortId: 'sec_a', toNodeId: 'pcs', toPortId: 'ac_a' },
        { fromNodeId: 'pcs', fromPortId: 'dc_pos', toNodeId: 'array', toPortId: 'dc_pos' }
      ]
    }

    const layout = buildTopologyMainLineLayout(topology)
    const unit = layout.units.find(u => u.kind === 'pvChain')
    const xf = layout.transformers.find(t => t.id === 'xf')
    assert.ok(unit && xf)
    assert.equal(unit.xfmrId, 'xf')
    const connected = Math.abs(xf.x - unit.cx) <= 0.5 || layout.wires.some(w =>
      Math.abs(w.y1 - unit.originY) < 0.5 &&
      Math.abs(w.y2 - unit.originY) < 0.5 &&
      Math.min(w.x1, w.x2) <= Math.min(xf.x, unit.cx) + 0.5 &&
      Math.max(w.x1, w.x2) >= Math.max(xf.x, unit.cx) - 0.5
    )
    assert.equal(connected, true, '光伏单元顶部必须与上级变压器相连')
  })
})

describe('buildTopologyMainLineLayout diesel and STS', () => {
  it('draws a connected 35 kV diesel generator as a bus tap instead of an unknown node', () => {
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
        { ...node('bus35', 'ac_bus', '35kV 母线', 120, { nominalVoltage: 35000 }), y: 120 },
        {
          ...node('dg1', 'diesel_generator', '柴发1', 240, {
            name: '柴发1', ratedPowerKw: 800, ratedPowerFactor: 0.8, acNominalLineVoltageV: 35000
          }),
          y: 260
        }
      ],
      edges: [
        { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' },
        { fromNodeId: 'dg1', fromPortId: 'ac_a', toNodeId: 'bus35', toPortId: 'a2' }
      ]
    }

    const layout = buildTopologyMainLineLayout(topology, [])

    assert.equal(layout.diesels.length, 1)
    const d = layout.diesels[0]
    assert.equal(d.id, 'dg1')
    assert.equal(d.label, '柴发1')
    assert.equal(d.ratedPowerKw, 800)
    assert.equal(d.busId, 'bus35')
    assert.equal(layout.unknowns.length, 0, 'registered diesel must not fall into unknown-attachment rendering')
    assert.ok(layout.wires.some(w => w.x1 === d.x && w.y1 === d.busY && w.y2 === d.y),
      'diesel must have a vertical tap wire from its bus')
    assert.ok(d.h >= 96 && layout.height >= d.y + d.h + 16)
  })

  it('places parameter-bound STS branches in a separate bottom row without overlap and shows bindings', () => {
    const stsParams = (name, a, b) => ({
      name,
      voltageProfileId: 'mv-35k',
      sourceABusId: a,
      sourceBBusId: b,
      protectedLoadActivePowerKw: 600,
      protectedLoadReactivePowerKvar: 100
    })
    const topology = {
      nodes: [
        node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
        { ...node('bus35', 'ac_bus', '35kV 母线', 120, { nominalVoltage: 35000 }), y: 120 },
        {
          ...node('sts1', 'sts', '关键负荷 STS', 700, stsParams('关键负荷 STS', 'BUS_35_MAINS', 'BUS_35')),
          y: 320
        },
        {
          ...node('sts2', 'sts', '备用 STS', 720, stsParams('备用 STS', 'BUS_35', 'BUS_35')),
          y: 420
        }
      ],
      edges: [{ fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }]
    }

    const layout = buildTopologyMainLineLayout(topology, [])

    assert.equal(layout.stses.length, 2)
    const [first, second] = layout.stses
    assert.equal(first.id, 'sts1')
    assert.equal(first.sourceAId, 'BUS_35_MAINS')
    assert.equal(first.sourceBId, 'BUS_35')
    assert.equal(first.profileLabel, '35 kV')
    assert.equal(first.protectedLoadActivePowerKw, 600)
    assert.ok(first.y > layout.yBusHv + 20, 'STS row must be below the main bus diagram')
    assert.ok(second.x - first.x >= first.w + 20, 'multiple STS cards must not overlap')
    assert.ok(layout.height >= first.y + first.h + 16)
    assert.ok(layout.width >= second.x + second.w / 2 + 16)
    assert.equal(layout.unknowns.length, 0)
  })

  it('reads a port-wired STS from its A/B input edges and protected load output edge', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 站用母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '关键负荷STS', 700, {
          name: '关键负荷STS', voltageProfileId: 'mv-35k',
          sourceABusId: '', sourceBBusId: '',
          protectedLoadActivePowerKw: 0, protectedLoadReactivePowerKvar: 0
        }),
        y: 420
      },
      {
        ...node('load1', 'load', '受保护负荷A', 720, {
          name: '受保护负荷A', ratedVoltage: 35000, activePowerKw: -600, reactivePowerKvar: 100
        }),
        y: 560
      }
    ]
    const edges = [{ fromNodeId: 'grid', toNodeId: 'bus35', fromPortId: 'a', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', toNodeId: 'bus35', fromPortId: `a_in_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', toNodeId: 'bus35', fromPortId: `b_in_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', toNodeId: 'load1', fromPortId: `out_${phase}`, toPortId: phase })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const s = layout.stses[0]
    assert.equal(layout.stses.length, 1)
    assert.equal(s.sourceAId, 'bus35')
    assert.equal(s.sourceBId, 'bus35')
    assert.equal(s.sourceAText, '35kV 站用母线')
    assert.equal(s.sourceBText, '35kV 站用母线')
    assert.equal(s.protectedLoadLabel, '受保护负荷A')
    assert.equal(s.protectedLoadActivePowerKw, 600)
    assert.equal(s.protectedLoadReactivePowerKvar, 100)
    // STS 内联于电源母线下方，直连受保护负荷展开在 STS 底部正下方。
    assert.equal(layout.loads.length, 1)
    assert.ok(layout.loads[0].busY > s.y + s.h)
    assert.equal(layout.unknowns.length, 0)
  })

  it('draws a diesel generator directly wired to STS B input without requiring a station bus', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 站用母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '35kV STS', 700, {
          name: '35kV STS', voltageProfileId: 'mv-35k',
          sourceABusId: '', sourceBBusId: '',
          protectedLoadActivePowerKw: 0, protectedLoadReactivePowerKvar: 0
        }),
        y: 420
      },
      {
        ...node('load1', 'load', '关键负荷', 720, {
          name: '关键负荷', ratedVoltage: 35000, activePowerKw: -600, reactivePowerKvar: 100
        }),
        y: 560
      },
      {
        ...node('dg1', 'diesel_generator', '直连柴发', 980, {
          name: '直连柴发', ratedPowerKw: 800, acNominalLineVoltageV: 35000
        }),
        y: 560
      }
    ]
    const edges = [{ fromNodeId: 'grid', toNodeId: 'bus35', fromPortId: 'a', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', toNodeId: 'bus35', fromPortId: `a_in_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'dg1', toNodeId: 'sts1', fromPortId: `ac_${phase}`, toPortId: `b_in_${phase}` })
      edges.push({ fromNodeId: 'sts1', toNodeId: 'load1', fromPortId: `out_${phase}`, toPortId: phase })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const dg = layout.diesels.find(d => d.id === 'dg1')
    const s = layout.stses[0]
    assert.ok(dg, 'direct diesel card is rendered')
    assert.equal(dg.directToSts, true)
    assert.equal(dg.busId, null)
    assert.equal(dg.busY, null)
    assert.equal(dg.connectedStsId, 'sts1')
    assert.equal(dg.directStsInput, 'B')
    assert.equal(s.sourceBText, '直连柴发')
    assert.ok(s.x - s.w / 2 >= dg.x + dg.w / 2 + 16, 'diesel card must not overlap STS card')
    assert.equal(layout.unknowns.length, 0)
  })

  it('draws a diesel generator directly wired to STS A input and labels the A side', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 站用母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '35kV STS', 700, { voltageProfileId: 'mv-35k' }),
        y: 420
      },
      { ...node('load1', 'load', '关键负荷', 720, { ratedVoltage: 35000, activePowerKw: -600 }), y: 560 },
      {
        ...node('dg1', 'diesel_generator', '直连A路柴发', 980, {
          name: '直连A路柴发', ratedPowerKw: 800, acNominalLineVoltageV: 35000
        }),
        y: 560
      }
    ]
    const edges = [{ fromNodeId: 'grid', toNodeId: 'bus35', fromPortId: 'a', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', toNodeId: 'bus35', fromPortId: `b_in_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'dg1', toNodeId: 'sts1', fromPortId: `ac_${phase}`, toPortId: `a_in_${phase}` })
      edges.push({ fromNodeId: 'sts1', toNodeId: 'load1', fromPortId: `out_${phase}`, toPortId: phase })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const dg = layout.diesels.find(d => d.id === 'dg1')
    const s = layout.stses[0]
    assert.ok(dg)
    assert.equal(dg.directToSts, true)
    assert.equal(dg.directStsInput, 'A')
    assert.equal(s.sourceAText, '直连A路柴发')
    assert.equal(s.sourceBText, '35kV 站用母线')
    assert.equal(layout.unknowns.length, 0)
  })

  it('aggregates loads on a dedicated STS protected output bus into the STS card', () => {
    const loadNode = (id, label, p, q) => ({
      ...node(id, 'load', label, 1040, {
        name: label, ratedVoltage: 35000, activePowerKw: p, reactivePowerKvar: q
      }),
      y: 760
    })
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 站用母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '关键负荷STS', 700, {
          name: '关键负荷STS', voltageProfileId: 'mv-35k',
          sourceABusId: '', sourceBBusId: '',
          protectedLoadActivePowerKw: 0, protectedLoadReactivePowerKvar: 0
        }),
        y: 420
      },
      {
        ...node('protectedBus', 'ac_bus', '关键负荷保护母线', 980, { nominalVoltage: 35000 }),
        y: 620
      },
      loadNode('load1', '照明负载', -320, 40),
      loadNode('load2', '控制电源负载', -280, 30),
      { ...node('pvProtected', 'pv_unit', '保护母线光伏', 1040, { name: '保护母线光伏' }), y: 780 },
      { ...node('pcsProtected', 'pcs', '保护母线储能', 1080, { name: '保护母线储能' }), y: 780 }
    ]
    const edges = [{ fromNodeId: 'grid', toNodeId: 'bus35', fromPortId: 'a', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', toNodeId: 'bus35', fromPortId: `a_in_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', toNodeId: 'protectedBus', fromPortId: `out_${phase}`, toPortId: phase })
      edges.push({ fromNodeId: 'load1', toNodeId: 'protectedBus', fromPortId: phase, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'load2', toNodeId: 'protectedBus', fromPortId: phase, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'pvProtected', toNodeId: 'protectedBus', fromPortId: `ac_${phase}`, toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'pcsProtected', toNodeId: 'protectedBus', fromPortId: `ac_${phase}`, toPortId: `${phase}2` })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const s = layout.stses[0]
    assert.equal(s.protectedLoadLabel, '关键负荷保护母线 · 2 台负载')
    assert.equal(s.protectedLoadActivePowerKw, 600)
    assert.equal(s.protectedLoadReactivePowerKvar, 70)
    assert.equal(s.protectedPvCount, 1)
    assert.equal(s.protectedStorageCount, 1)
    // 受保护母线与下游负载/光储在 STS 下方展开渲染。
    assert.equal(layout.loads.length, 2)
    assert.equal(layout.buses.some(b => b.id === 'protectedBus'), true)
    assert.ok(layout.buses.find(b => b.id === 'protectedBus').y > s.y + s.h)
    assert.equal(layout.unknowns.length, 0)
  })

  it('follows series breakers for upstream diesel, output bus, and feeder loads in STS card', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 电源母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '关键负荷STS', 700, {
          name: '关键负荷STS', voltageProfileId: 'mv-35k'
        }),
        y: 420
      },
      { ...node('dg1', 'diesel_generator', '直连A路柴发', 950, { name: '直连A路柴发', ratedPowerKw: 800 }), y: 520 },
      { ...node('dgBrk', 'ac_breaker', '柴发出线开关', 820, { closed: true }), y: 520 },
      { ...node('outBrk', 'ac_breaker', '保护母线总开关', 760, { closed: true }), y: 540 },
      { ...node('protectedBus', 'ac_bus', '关键负荷保护母线', 720, { nominalVoltage: 35000 }), y: 620 },
      { ...node('feedBrk', 'ac_breaker', '照明馈线开关', 700, { closed: true }), y: 700 },
      { ...node('load1', 'load', '照明负载', 700, { activePowerKw: -320, reactivePowerKvar: 30 }), y: 790 },
      { ...node('load2', 'load', '控制负载', 840, { activePowerKw: -280, reactivePowerKvar: 30 }), y: 790 }
    ]
    const edges = [
      { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }
    ]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'dg1', fromPortId: `ac_${phase}`, toNodeId: 'dgBrk', toPortId: phase })
      edges.push({ fromNodeId: 'dgBrk', fromPortId: `${phase}2`, toNodeId: 'sts1', toPortId: `a_in_${phase}` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `b_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `out_${phase}`, toNodeId: 'outBrk', toPortId: phase })
      edges.push({ fromNodeId: 'outBrk', fromPortId: `${phase}2`, toNodeId: 'protectedBus', toPortId: phase })
      edges.push({ fromNodeId: 'protectedBus', fromPortId: `${phase}2`, toNodeId: 'feedBrk', toPortId: phase })
      edges.push({ fromNodeId: 'feedBrk', fromPortId: `${phase}2`, toNodeId: 'load1', toPortId: phase })
      edges.push({ fromNodeId: 'protectedBus', fromPortId: `${phase}2`, toNodeId: 'load2', toPortId: phase })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const s = layout.stses[0]
    const dg = layout.diesels.find(d => d.id === 'dg1')
    assert.equal(s.sourceAText, '直连A路柴发')
    assert.equal(dg.directStsInput, 'A')
    assert.equal(s.protectedLoadActivePowerKw, 600)
    assert.equal(s.protectedLoadLabel, '关键负荷保护母线 · 2 台负载')
    assert.equal(layout.loads.length, 2)
    assert.equal(layout.buses.some(b => b.id === 'protectedBus'), true)
    assert.ok(layout.branchBreakers.some(b => b.id === 'outBrk'), 'STS output series breaker is rendered')
    assert.equal(layout.unknowns.length, 0)

    nodes.find(n => n.id === 'feedBrk').parameters.closed = false
    const opened = buildTopologyMainLineLayout({ nodes, edges }, [])
    assert.equal(opened.stses[0].protectedLoadActivePowerKw, 280)
    assert.equal(opened.stses[0].protectedLoadLabel, '关键负荷保护母线 · 1 台负载')
  })

  it('resolves STS input through two series breakers to the real source, not the breaker', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 电源母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '双开关STS', 700, {
          name: '双开关STS', voltageProfileId: 'mv-35k'
        }),
        y: 460
      },
      { ...node('brk1', 'ac_breaker', '上级开关', 500, { closed: true }), y: 260 },
      { ...node('brk2', 'ac_breaker', '近端开关', 600, { closed: true }), y: 350 },
      { ...node('load1', 'load', '受保护负载', 700, { activePowerKw: -100, reactivePowerKvar: 10 }), y: 720 }
    ]
    const edges = [{ fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'bus35', fromPortId: `${phase}2`, toNodeId: 'brk1', toPortId: phase })
      edges.push({ fromNodeId: 'brk1', fromPortId: `${phase}2`, toNodeId: 'brk2', toPortId: phase })
      edges.push({ fromNodeId: 'brk2', fromPortId: `${phase}2`, toNodeId: 'sts1', toPortId: `a_in_${phase}` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `b_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `out_${phase}`, toNodeId: 'load1', toPortId: phase })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const s = layout.stses[0]
    assert.equal(s.sourceAText, '35kV 电源母线')
    assert.equal(s.sourceBText, '35kV 电源母线')
    assert.equal(layout.buses.some(b => b.id === 'bus35'), true)
    assert.equal(layout.unknowns.length, 0)
  })
})

describe('buildTopologyMainLineLayout direct STS PV endpoint', () => {
  it('folds a pv_unit wired directly to the STS output into the STS card', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV 电源母线', 120, { nominalVoltage: 35000 }), y: 120 },
      {
        ...node('sts1', 'sts', '直连光伏STS', 700, {
          name: '直连光伏STS', voltageProfileId: 'mv-35k', protectedLoadActivePowerKw: 999
        }),
        y: 420
      },
      { ...node('pv1', 'pv_unit', '直连光伏单元', 720, { acVoltage: 35000 }), y: 700 }
    ]
    const edges = [{ fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', fromPortId: `a_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `b_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `out_${phase}`, toNodeId: 'pv1', toPortId: `ac_${phase}` })
    }

    const layout = buildTopologyMainLineLayout({ nodes, edges }, [])
    const sts = layout.stses[0]
    assert.equal(sts.protectedPvCount, 1)
    assert.equal(sts.protectedStorageCount, 0)
    assert.equal(sts.protectedLoadLabel, '直连光伏单元')
    // 端口接线模式不能继续使用属性里的旧静态负载值，且光伏单元展开在 STS 正下方。
    assert.equal(sts.protectedLoadActivePowerKw, 0)
    assert.equal(layout.units.length, 1)
    assert.ok(layout.units[0].originY > sts.y + sts.h)
    assert.equal(layout.unknowns.length, 0)
  })
})

describe('buildTopologyMainLineLayout layout regression fixes', () => {
  it('attaches pv_pcs under its pvuId transformer when no explicit AC edge is drawn', () => {
    const nodes = [
      node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
      { ...node('bus220', 'ac_bus', '220kV母线', 200, { nominalVoltage: 220000 }), y: 120 },
      { ...node('pvu1', 'pvu', '光伏单元', 600, { name: '光伏单元' }), y: 100 },
      { ...node('pvXf', 'transformer', '光伏变', 400, { primaryVoltage: 220000, secondaryVoltage: 35000, pvuId: 'pvu1' }), y: 240 },
      { ...node('pvPcs', 'pv_pcs', '光伏PCS', 400, { acVoltage: 35000, pcsRatedPowerKw: 320, pvuId: 'pvu1' }), y: 400 },
      { ...node('pvArr', 'pv_array', '光伏方阵', 400, { stringCount: 16, modulesPerString: 30 }), y: 540 }
    ]
    const edges = [
      { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus220', toPortId: 'a' },
      { fromNodeId: 'bus220', fromPortId: 'a2', toNodeId: 'pvXf', toPortId: 'pri_a' },
      { fromNodeId: 'pvPcs', fromPortId: 'dc_pos', toNodeId: 'pvArr', toPortId: 'dc_pos' }
    ]
    const layout = buildTopologyMainLineLayout({ nodes, edges })
    assert.equal(layout.units.length, 1)
    assert.equal(layout.units[0].kind, 'pvChain')
    assert.equal(layout.units[0].xfmrId, 'pvXf')
    assert.ok(layout.units[0].originY > layout.transformers[0].y, 'pv_pcs must sit below its transformer, not at yRoot island')
  })

  it('keeps an STS source bus visible instead of omitting it when STS is its only load', () => {
    const nodes = [
      node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
      { ...node('bus220', 'ac_bus', '220kV母线', 200, { nominalVoltage: 220000 }), y: 120 },
      { ...node('xf1', 'transformer', '主变', 200, { primaryVoltage: 220000, secondaryVoltage: 35000 }), y: 240 },
      { ...node('bus35', 'ac_bus', '35kV母线', 200, { nominalVoltage: 35000 }), y: 360 },
      { ...node('sts1', 'sts', 'STS', 200, { voltageProfileId: 'mv-35k' }), y: 500 },
      { ...node('load1', 'load', '受保护负载', 200, { activePowerKw: -100 }), y: 640 }
    ]
    const edges = [
      { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus220', toPortId: 'a' },
      { fromNodeId: 'bus220', fromPortId: 'a2', toNodeId: 'xf1', toPortId: 'pri_a' },
      { fromNodeId: 'xf1', fromPortId: 'sec_a', toNodeId: 'bus35', toPortId: 'a' },
      { fromNodeId: 'bus35', fromPortId: 'a2', toNodeId: 'sts1', toPortId: 'a_in_a' },
      { fromNodeId: 'sts1', fromPortId: 'out_a', toNodeId: 'load1', toPortId: 'a' }
    ]
    const layout = buildTopologyMainLineLayout({ nodes, edges })
    const bus35 = layout.buses.find(b => b.id === 'bus35')
    assert.ok(bus35)
    assert.equal(bus35.omit, false, 'STS source bus should be drawn so transformer lead is not dangling')
  })

  it('accounts for tap widths in frame.width so left taps stay inside viewBox and right taps do not overlap siblings', () => {
    const nodes = [
      node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
      { ...node('bus220', 'ac_bus', '220kV母线', 200, { nominalVoltage: 220000 }), y: 120 },
      { ...node('mLeft', 'ac_meter', '左侧电表', 0, {}), y: 200 },
      { ...node('mRight', 'ac_meter', '右侧电表', 500, {}), y: 200 },
      { ...node('xf1', 'transformer', '主变', 200, { primaryVoltage: 220000, secondaryVoltage: 35000 }), y: 240 },
      { ...node('bus35', 'ac_bus', '35kV母线', 200, { nominalVoltage: 35000 }), y: 360 },
      { ...node('pcs1', 'pcs', 'PCS-1', 200, { acVoltage: 35000 }), y: 480 },
      { ...node('loosePcs', 'pcs', '独立PCS', 900, { acVoltage: 35000 }), y: 480 }
    ]
    const edges = [
      { fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus220', toPortId: 'a' },
      { fromNodeId: 'bus220', fromPortId: 'a2', toNodeId: 'mLeft', toPortId: 'pt_a' },
      { fromNodeId: 'bus220', fromPortId: 'a2', toNodeId: 'mRight', toPortId: 'pt_a' },
      { fromNodeId: 'bus220', fromPortId: 'a2', toNodeId: 'xf1', toPortId: 'pri_a' },
      { fromNodeId: 'xf1', fromPortId: 'sec_a', toNodeId: 'bus35', toPortId: 'a' },
      { fromNodeId: 'bus35', fromPortId: 'a2', toNodeId: 'pcs1', toPortId: 'ac_a' }
    ]
    const layout = buildTopologyMainLineLayout({ nodes, edges })
    const leftMeter = layout.meters.find(m => m.id === 'mLeft')
    const rightMeter = layout.meters.find(m => m.id === 'mRight')
    const looseUnit = layout.units.find(u => u.pcsNodes?.some(p => p.id === 'loosePcs'))
    assert.ok(leftMeter && leftMeter.x - 32 >= 0, 'left tap must not be clipped at x < 0')
    assert.ok(rightMeter && looseUnit && (looseUnit.cx - looseUnit.halfSpan) > (rightMeter.x + 32), 'right tap must not overlap adjacent island')
  })

  it('traverses up to 4 series breakers on a bus branch without dropping downstream equipment', () => {
    const nodes = [
      node('grid', 'grid', '电网', 200, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV母线', 200, { nominalVoltage: 35000 }), y: 120 },
      { ...node('b1', 'ac_breaker', '开关1', 200, { closed: true }), y: 200 },
      { ...node('b2', 'ac_breaker', '开关2', 200, { closed: true }), y: 280 },
      { ...node('b3', 'ac_breaker', '开关3', 200, { closed: true }), y: 360 },
      { ...node('b4', 'ac_breaker', '开关4', 200, { closed: true }), y: 440 },
      { ...node('pcs1', 'pcs', 'PCS-1', 200, { acVoltage: 35000 }), y: 540 }
    ]
    const edges = [
      edge('grid', 'bus35'),
      edge('bus35', 'b1'),
      edge('b1', 'b2'),
      edge('b2', 'b3'),
      edge('b3', 'b4'),
      edge('b4', 'pcs1')
    ]
    const layout = buildTopologyMainLineLayout({ nodes, edges })
    assert.equal(layout.units.length, 1)
    assert.equal(layout.units[0].pcsNodes[0].id, 'pcs1')
  })

  it('counts pv_pcs wired directly to an STS protected bus inside the STS card', () => {
    const nodes = [
      node('grid', 'grid', '电网', 120, { outputVoltage: 220000 }),
      { ...node('bus35', 'ac_bus', '35kV母线', 120, { nominalVoltage: 35000 }), y: 120 },
      { ...node('sts1', 'sts', '关键负荷STS', 400, { voltageProfileId: 'mv-35k' }), y: 260 },
      { ...node('pBus', 'ac_bus', '受保护母线', 400, { nominalVoltage: 35000 }), y: 400 },
      { ...node('pvPcs1', 'pv_pcs', '光伏PCS支路', 460, { acVoltage: 35000, pcsRatedPowerKw: 320 }), y: 540 },
      { ...node('pvArr1', 'pv_array', '光伏方阵', 460, { stringCount: 16, modulesPerString: 30 }), y: 680 }
    ]
    const edges = [{ fromNodeId: 'grid', fromPortId: 'a', toNodeId: 'bus35', toPortId: 'a' }]
    for (const phase of ['a', 'b', 'c']) {
      edges.push({ fromNodeId: 'sts1', fromPortId: `a_in_${phase}`, toNodeId: 'bus35', toPortId: `${phase}2` })
      edges.push({ fromNodeId: 'sts1', fromPortId: `out_${phase}`, toNodeId: 'pBus', toPortId: phase })
      edges.push({ fromNodeId: 'pBus', fromPortId: `${phase}2`, toNodeId: 'pvPcs1', toPortId: `ac_${phase}` })
    }
    edges.push({ fromNodeId: 'pvPcs1', fromPortId: 'dc_pos', toNodeId: 'pvArr1', toPortId: 'dc_pos' })
    const layout = buildTopologyMainLineLayout({ nodes, edges })
    assert.equal(layout.stses[0].protectedPvCount, 1)
    assert.equal(layout.units.length, 1)
    assert.equal(layout.units[0].kind, 'pvChain')
    assert.ok(layout.units[0].originY > layout.stses[0].y + layout.stses[0].h)
  })
})
