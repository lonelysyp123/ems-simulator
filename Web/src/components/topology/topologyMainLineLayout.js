/**
 * 由组态工程图（节点 + 连线）推导电气主接线单线图。
 * 站侧结构随工程变化：母线、变压器、电表、负载按连通递归布局；
 * 储能支路按物理拓扑全量绘制（PCS → 直流母线 → BMS，每台设备一张静态卡片，
 * 不引入 EMU / EMU 分组等虚拟概念，暂不绑定运行时实时数据），
 * 光伏单元按设备类型展开内部图例，不按某个具体工程写死站侧骨架。
 *
 * 耦合器件（变压器 / 双耳 / 未来 N 绕组）一律展开为 downstreams[]：
 * 有绕组端口时按绕组分组，下游可以是母线、发电设备或下一台耦合设备；
 * 没有绕组端口时仍按每条交流母线一路。遍历、测宽、落位走同一列表。
 * 器件如何入图由 nodeLayout.sldRole 登记，怎么画由 sldDraw 登记；未登记的模板按 unknown 挂件画出。
 */

import { isSplitTransformer, isTransformerLike, sldDraw, sldRole, sldWinding } from './nodeLayout.js'
import { comparePvu } from './pvuTree.js'

const CARD_W = 132
const CARD_GAP = 20
const DIESEL_CARD_W = 168
const DIESEL_CARD_H = 156
const STS_CARD_W = 188
const STS_CARD_H = 176

function truthy(v) {
  return v === true || v === 'true' || v === 1
}

function paramNum(node, key, fallback = 0) {
  const v = Number(node?.parameters?.[key])
  return Number.isFinite(v) ? v : fallback
}

function paramStr(node, key, fallback = '') {
  const v = node?.parameters?.[key]
  if (v == null || String(v).trim() === '') return fallback
  return String(v)
}

function compareDeviceCanvas(a, b) {
  return (a.y - b.y) || (a.x - b.x) || String(a.id).localeCompare(String(b.id))
}

/**
 * 运行时单元号：与 TopologyRuntimeConverter 一致，含 PCS 的 EMU 按名下 PCS 的画布 (Y,X,Id)
 * 顺序排列，不能用 EMU 虚拟节点的坐标（EMU 只是分组归属，画布位置可能与其 PCS 行不一致）。
 * 馈线排布序号（placement index）会因每单元多组直流母线而错位，不能用来对遥信。
 */
export function runtimeUnitIndexOfEmu(graph, emuId) {
  if (!emuId || !graph?.nodes) return null
  const pcsNodes = graph.nodes
    .filter(n => n.templateId === 'pcs')
    .sort(compareDeviceCanvas)
  const pcsRank = new Map(pcsNodes.map((n, i) => [n.id, i]))
  const emus = graph.nodes
    .filter(n => n.templateId === 'emu')
    .map(e => {
      const ranks = graph.nodes
        .filter(n => n.templateId === 'pcs' && paramStr(n, 'emuId') === e.id)
        .map(n => pcsRank.get(n.id))
        .filter(v => v != null)
      return { emu: e, firstRank: ranks.length ? Math.min(...ranks) : null }
    })
    .filter(x => x.firstRank != null)
    .sort((a, b) => (a.firstRank - b.firstRank) || compareDeviceCanvas(a.emu, b.emu))
  let runtime = 0
  for (const item of emus) {
    if (item.emu.id === emuId) return runtime
    runtime++
  }
  return null
}

function splitCount(n) {
  const total = Math.max(0, Math.round(Number(n) || 0))
  const a = Math.ceil(total / 2)
  return { a, b: total - a }
}

function fmtKv(v) {
  const n = Number(v)
  if (!Number.isFinite(n) || n <= 0) return '—'
  if (n >= 1000) return `${(n / 1000).toFixed(n % 1000 === 0 ? 0 : 1)}kV`
  return `${n.toFixed(0)}V`
}

function neighborsOf(adj, nodeId) {
  return adj.get(nodeId) || []
}

export function makeGraph(nodes, edges) {
  const byId = new Map((nodes || []).map(n => [n.id, n]))
  const adj = new Map()
  for (const n of nodes || []) adj.set(n.id, new Set())
  for (const e of edges || []) {
    if (!adj.has(e.fromNodeId) || !adj.has(e.toNodeId)) continue
    adj.get(e.fromNodeId).add(e.toNodeId)
    adj.get(e.toNodeId).add(e.fromNodeId)
  }
  const listAdj = new Map()
  for (const [id, set] of adj) listAdj.set(id, [...set])
  return { nodes: nodes || [], edges: edges || [], byId, adj: listAdj }
}

/** 穿过串联断路器后的对端设备；最多穿透 4 台串联断路器（与后端保存校验一致），带防环集合。 */
function farSideOfBreaker(graph, breakerNode, fromId, skipIds) {
  const far = []
  const seenFar = new Set()
  const seenBreakers = new Set([breakerNode.id])
  const queue = [{ brk: breakerNode, prevId: fromId, depth: 1 }]
  while (queue.length) {
    const { brk, prevId, depth } = queue.shift()
    for (const farId of neighborsOf(graph.adj, brk.id)) {
      if (farId === prevId || farId === fromId || skipIds.has(farId)) continue
      const n = graph.byId.get(farId)
      if (!n) continue
      if (n.templateId === 'ac_breaker') {
        if (depth < 4 && !seenBreakers.has(n.id)) {
          seenBreakers.add(n.id)
          queue.push({ brk: n, prevId: brk.id, depth: depth + 1 })
        }
      } else if (!seenFar.has(n.id)) {
        seenFar.add(n.id)
        far.push(n)
      }
    }
  }
  return far
}

/** 相邻设备；断路器视为透明，取其另一侧 */
function acHops(graph, fromId, skipIds = new Set()) {
  const hops = []
  const seen = new Set()
  for (const nid of neighborsOf(graph.adj, fromId)) {
    if (skipIds.has(nid)) continue
    const n = graph.byId.get(nid)
    if (!n) continue
    if (n.templateId === 'ac_breaker') {
      for (const far of farSideOfBreaker(graph, n, fromId, skipIds)) {
        if (seen.has(far.id)) continue
        seen.add(far.id)
        hops.push({ node: far, viaBreaker: n })
      }
    } else if (!seen.has(n.id)) {
      seen.add(n.id)
      hops.push({ node: n, viaBreaker: null })
    }
  }
  return hops
}

function xfmrConnectedBuses(graph, xfmrId) {
  const buses = []
  const seen = new Set()
  for (const hop of acHops(graph, xfmrId)) {
    if (hop.node.templateId !== 'ac_bus' || seen.has(hop.node.id)) continue
    seen.add(hop.node.id)
    buses.push({ bus: hop.node, viaBreaker: hop.viaBreaker || null })
  }
  return buses
}

function portOnEdge(edge, nodeId) {
  if (edge.fromNodeId === nodeId) return edge.fromPortId || ''
  if (edge.toNodeId === nodeId) return edge.toPortId || ''
  return ''
}

function otherEnd(edge, nodeId) {
  return edge.fromNodeId === nodeId ? edge.toNodeId : edge.fromNodeId
}

function oppositeBreakerPort(portId) {
  const map = { a: 'a2', b: 'b2', c: 'c2', a2: 'a', b2: 'b', c2: 'c' }
  return map[String(portId || '')] || null
}

function edgeAtExactPort(graph, nodeId, portId) {
  return (graph.edges || []).find(e =>
    (e.fromNodeId === nodeId && e.fromPortId === portId) ||
    (e.toNodeId === nodeId && e.toPortId === portId)) || null
}

/**
 * 从一个端口出发；对端是三相断路器时逐级跨到对侧同相端口（最多 4 级，与保存校验一致），
 * 返回最终对端设备。环或超出串联上限时返回空端点，调用方回落到相邻节点展示。
 */
function endpointThroughBreaker(graph, nodeId, portId) {
  let fromId = nodeId
  let fromPort = portId
  let viaBreaker = null
  const visitedBreakers = new Set()
  for (let depth = 0; depth < 5; depth++) {
    const edge = edgeAtExactPort(graph, fromId, fromPort)
    if (!edge) return { node: null, portId: null, viaBreaker }
    const otherId = otherEnd(edge, fromId)
    const otherPort = edge.fromNodeId === fromId ? edge.toPortId : edge.fromPortId
    const other = graph.byId.get(otherId) || null
    if (other?.templateId !== 'ac_breaker') {
      return { node: other, portId: otherPort, viaBreaker }
    }
    if (visitedBreakers.has(other.id)) return { node: null, portId: null, viaBreaker: other }
    visitedBreakers.add(other.id)
    viaBreaker = other
    const opposite = oppositeBreakerPort(otherPort)
    if (!opposite) return { node: null, portId: null, viaBreaker: other }
    fromId = other.id
    fromPort = opposite
  }
  return { node: null, portId: null, viaBreaker }
}

function endpointAcrossKnownBreakerEdge(graph, breaker, ownerEdge) {
  const breakerPort = ownerEdge.fromNodeId === breaker.id ? ownerEdge.fromPortId : ownerEdge.toPortId
  const exit = edgeAtExactPort(graph, breaker.id, oppositeBreakerPort(breakerPort))
  if (!exit) return null
  return graph.byId.get(otherEnd(exit, breaker.id)) || null
}

function breakerClosed(node) {
  return !(node?.parameters?.closed === false || node?.parameters?.closed === 'false' || node?.parameters?.closed === 0)
}

/** 构建 STS 卡片展示数据（内联主接线与底部兜底共用同一逻辑）。 */
function buildStsCardRecord(graph, n, x, y) {
  const portNeighbor = prefix => {
    const edge = (graph.edges || []).find(e =>
      (e.fromNodeId === n.id && String(e.fromPortId || '').startsWith(prefix)) ||
      (e.toNodeId === n.id && String(e.toPortId || '').startsWith(prefix)))
    if (!edge) return null
    const otherId = edge.fromNodeId === n.id ? edge.toNodeId : edge.fromNodeId
    return graph.byId.get(otherId) || null
  }
  const profile = paramStr(n, 'voltageProfileId', '')
  const aBus = endpointThroughBreaker(graph, n.id, 'a_in_a').node || portNeighbor('a_in_')
  const bBus = endpointThroughBreaker(graph, n.id, 'b_in_a').node || portNeighbor('b_in_')
  const protectedTarget = endpointThroughBreaker(graph, n.id, 'out_a').node || portNeighbor('out_')
  const protectedAssets = collectStsProtectedAssets(graph, protectedTarget, n.id)
  const protectedLoads = protectedAssets.loads
  const protectedPvCount = protectedAssets.pvCount
  const protectedStorageCount = protectedAssets.storageCount
  const hasProtectedPortLoad = !!protectedTarget
  const sourceA = aBus?.id || paramStr(n, 'sourceABusId', '')
  const sourceB = bBus?.id || paramStr(n, 'sourceBBusId', '')
  const sourceAText = aBus?.label || aBus?.parameters?.name || aBus?.id || sourceA
  const sourceBText = bBus?.label || bBus?.parameters?.name || bBus?.id || sourceB
  const protectedTargetName = protectedTarget
    ? (protectedTarget.label || protectedTarget.parameters?.name || protectedTarget.id)
    : ''
  const protectedLoadLabel = !protectedTarget
    ? ''
    : protectedTarget.templateId === 'ac_bus'
      ? `${protectedTargetName} · ${protectedLoads.length} 台负载`
      : protectedTarget.templateId === 'load'
        ? protectedTargetName
        : protectedLoads.length > 0
          ? `${protectedTargetName} · ${protectedLoads.length} 台负载`
          : protectedTargetName
  const profileLabel = profile === 'mv-35k' ? '35 kV'
    : profile === 'lv-690' ? '690 V'
      : profile === 'lv-380' ? '380 V'
        : profile === 'mv-10k' ? '10 kV'
          : (profile || '—')
  return {
    id: n.id,
    node: n,
    x,
    y,
    w: STS_CARD_W,
    h: STS_CARD_H,
    label: n.label || n.parameters?.name || 'STS',
    profileId: profile,
    profileLabel,
    sourceAId: sourceA,
    sourceBId: sourceB,
    sourceAText,
    sourceBText,
    protectedLoadLabel,
    protectedPvCount,
    protectedStorageCount,
    protectedLoadActivePowerKw: hasProtectedPortLoad
      ? protectedLoads.reduce((sum, load) => sum + Math.max(0, -paramNum(load, 'activePowerKw', 0)), 0)
      : paramNum(n, 'protectedLoadActivePowerKw', 0),
    protectedLoadReactivePowerKvar: hasProtectedPortLoad
      ? protectedLoads.reduce((sum, load) => sum + paramNum(load, 'reactivePowerKvar', 0), 0)
      : paramNum(n, 'protectedLoadReactivePowerKvar', 0)
  }
}

/** 递归汇总 STS 受保护输出网络中的负载、光伏与储能；分闸馈线及其下级整支路不投入。 */
function collectStsProtectedAssets(graph, rootTarget, stsId) {
  const loads = []
  const seen = new Set()
  let pvCount = 0
  let storageCount = 0

  const visitAsset = node => {
    if (!node || node.id === stsId || seen.has(node.id)) return
    seen.add(node.id)
    if (node.templateId === 'load') {
      loads.push(node)
      return
    }
    if (node.templateId === 'pcs') {
      storageCount++
      return
    }
    if (node.templateId === 'pv_unit' || node.templateId === 'pv_pcs') {
      pvCount++
      return
    }
    if (node.templateId === 'transformer') {
      if (node.parameters?.pvuId) {
        pvCount++
        return
      }
      // 通用受保护变压器：沿二次侧三相线继续追踪二次母线或直挂设备。
      for (const edge of graph.edges || []) {
        if (edge.fromNodeId !== node.id && edge.toNodeId !== node.id) continue
        const localPort = portOnEdge(edge, node.id)
        if (!String(localPort || '').startsWith('sec_')) continue
        visitAsset(graph.byId.get(otherEnd(edge, node.id)))
      }
      return
    }
    if (node.templateId !== 'ac_bus') return

    const edgesByOther = new Map()
    for (const edge of graph.edges || []) {
      if (edge.fromNodeId !== node.id && edge.toNodeId !== node.id) continue
      const otherId = otherEnd(edge, node.id)
      if (!edgesByOther.has(otherId)) edgesByOther.set(otherId, [])
      edgesByOther.get(otherId).push(edge)
    }
    for (const [otherId, edges] of edgesByOther) {
      if (otherId === stsId) continue
      const other = graph.byId.get(otherId)
      if (!other || seen.has(otherId)) continue
      if (other.templateId === 'ac_breaker') {
        if (!breakerClosed(other)) continue
        const lowerEdge = edges.find(e => ['a2', 'b2', 'c2'].includes(portOnEdge(e, node.id)))
        if (!lowerEdge) continue
        const fed = endpointAcrossKnownBreakerEdge(graph, other, lowerEdge)
        if (fed) visitAsset(fed)
        continue
      }
      visitAsset(other)
    }
  }

  if (rootTarget?.templateId === 'load') loads.push(rootTarget)
  else visitAsset(rootTarget)
  return { loads, pvCount, storageCount }
}

/** 从耦合设备的一条边走到对端；断路器记在引线上，再跳一层。 */
function resolveCouplingFar(graph, xfmrId, neighborId) {
  const n = graph.byId.get(neighborId)
  if (!n) return []
  if (n.templateId === 'ac_breaker') {
    return farSideOfBreaker(graph, n, xfmrId, new Set()).map(node => ({ node, viaBreaker: n }))
  }
  return [{ node: n, viaBreaker: null }]
}

/**
 * 按变压器侧端口把对端归到绕组。
 * recognized 为 false 时边上没有登记过的绕组端口，调用方沿用「每条交流母线一路下游」。
 */
function couplingAttachmentGroups(graph, xfmr) {
  const grouped = new Map()
  let recognized = false
  for (const edge of graph.edges || []) {
    if (edge.fromNodeId !== xfmr.id && edge.toNodeId !== xfmr.id) continue
    const port = portOnEdge(edge, xfmr.id)
    const winding = sldWinding(xfmr.templateId, port)
    if (winding) recognized = true
    const key = winding || `__port:${port || otherEnd(edge, xfmr.id)}`
    if (!grouped.has(key)) grouped.set(key, new Map())
    const bucket = grouped.get(key)
    for (const far of resolveCouplingFar(graph, xfmr.id, otherEnd(edge, xfmr.id))) {
      const role = sldRole(far.node.templateId)
      if (role === 'source' || role === 'dc' || role === 'virtual') continue
      if (!bucket.has(far.node.id)) bucket.set(far.node.id, far)
    }
  }
  return { recognized, grouped }
}

function repX(bucket) {
  let x = Infinity
  for (const att of bucket.values()) x = Math.min(x, att.node.x || 0)
  return x
}

function framesForWinding(graph, xfmr, attachments, fromNodeId, visitedBuses, visitedXfmrs, stsCtx = null) {
  const atts = attachments.filter(a => a.node.id !== fromNodeId)
  const buses = atts
    .filter(a => sldRole(a.node.templateId) === 'bus' && !visitedBuses.has(a.node.id))
    .sort((a, b) => (a.node.x - b.node.x) || (a.node.y - b.node.y) || String(a.node.id).localeCompare(String(b.node.id)))
  const feeders = atts.filter(a => sldRole(a.node.templateId) === 'feeder')
  const couplings = atts.filter(a => sldRole(a.node.templateId) === 'coupling' && !visitedXfmrs.has(a.node.id))
  const taps = atts.filter(a => {
    const role = sldRole(a.node.templateId)
    return role === 'tap' || role === 'unknown'
  })
  const frames = []

  const pushExtra = (frame, busNode) => {
    const neighbors = busNode ? new Set(neighborsOf(graph.adj, busNode.id)) : new Set()
    for (const att of [...feeders, ...taps]) {
      if (neighbors.has(att.node.id)) continue
      frame.hangs.push({ node: att.node, viaBreaker: att.viaBreaker || null })
    }
    if (buses.length === 1) {
      for (const att of couplings) {
        if (neighbors.has(att.node.id) || visitedXfmrs.has(att.node.id)) continue
        visitedXfmrs.add(att.node.id)
        frame.xfmrs.push({
          xfmr: att.node,
          downstreams: buildCouplingDownstreams(graph, att.node, xfmr.id, visitedBuses, visitedXfmrs, stsCtx),
          split: isSplitTransformer(att.node.templateId),
          viaBreaker: att.viaBreaker || null
        })
      }
    }
  }

  if (buses.length) {
    for (const busAtt of buses) {
      const frame = buildBusFrame(graph, busAtt.node, xfmr.id, visitedBuses, visitedXfmrs, stsCtx)
      frame.incomingBreaker = busAtt.viaBreaker || null
      if (buses.length === 1) pushExtra(frame, busAtt.node)
      frames.push(frame)
    }
    return frames
  }

  const hangs = []
  for (const att of [...feeders, ...taps]) {
    hangs.push({ node: att.node, viaBreaker: att.viaBreaker || null })
  }
  const xfmrs = []
  for (const att of couplings) {
    if (visitedXfmrs.has(att.node.id)) continue
    visitedXfmrs.add(att.node.id)
    xfmrs.push({
      xfmr: att.node,
      downstreams: buildCouplingDownstreams(graph, att.node, xfmr.id, visitedBuses, visitedXfmrs, stsCtx),
      split: isSplitTransformer(att.node.templateId),
      viaBreaker: att.viaBreaker || null
    })
  }
  if (!hangs.length && !xfmrs.length) return []
  return [{
    node: null,
    incomingXfmrId: xfmr.id,
    hangs,
    xfmrs,
    busLinks: [],
    synthetic: true,
    incomingBreaker: (feeders[0] || couplings[0] || taps[0])?.viaBreaker || null
  }]
}

/**
 * 耦合设备的下游帧。边上有绕组端口时按绕组分组；否则每条尚未走过的交流母线一路。
 * 若光伏变压器仅通过 pvuId 与光伏 PCS 逻辑归属而未画显式交流边，补挂对应光伏支路，避免孤岛与断头变。
 * fromNodeId 是走过来的那一侧（母线或上一级耦合设备）。
 */
function buildCouplingDownstreams(graph, xfmr, fromNodeId, visitedBuses, visitedXfmrs, stsCtx = null) {
  const { recognized, grouped } = couplingAttachmentGroups(graph, xfmr)
  const attachPvuFallback = frames => {
    if (frames.length > 0 || xfmr.templateId !== 'transformer') return frames
    const pvuId = paramStr(xfmr, 'pvuId')
    if (!pvuId) return frames
    const pvPcsNodes = graph.nodes
      .filter(n => n.templateId === 'pv_pcs'
        && paramStr(n, 'pvuId') === pvuId)
      .sort((a, b) => (a.x - b.x) || (a.y - b.y) || String(a.id).localeCompare(String(b.id)))
    if (!pvPcsNodes.length) return frames
    return [{
      node: null,
      incomingXfmrId: xfmr.id,
      hangs: pvPcsNodes.map(n => ({ node: n, viaBreaker: null })),
      xfmrs: [],
      stses: [],
      busLinks: [],
      synthetic: true,
      incomingBreaker: null
    }]
  }

  if (!recognized) {
    const frames = xfmrConnectedBuses(graph, xfmr.id)
      .filter(b => b.bus.id !== fromNodeId && !visitedBuses.has(b.bus.id))
      .sort((a, b) => (a.bus.x - b.bus.x) || (a.bus.y - b.bus.y) || String(a.bus.id).localeCompare(String(b.bus.id)))
      .map(far => {
        const frame = buildBusFrame(graph, far.bus, xfmr.id, visitedBuses, visitedXfmrs, stsCtx)
        frame.incomingBreaker = far.viaBreaker || null
        return frame
      })
    return attachPvuFallback(frames)
  }

  let incoming = ''
  for (const [key, bucket] of grouped) {
    if (String(key).startsWith('__port:')) continue
    if (bucket.has(fromNodeId)) incoming = key
  }
  const entries = [...grouped.entries()].filter(([key, bucket]) => {
    if (key === incoming) return false
    if (bucket.has(fromNodeId) && [...bucket.values()].every(att => att.node.id === fromNodeId)) return false
    return bucket.size > 0
  })
  entries.sort((a, b) => repX(a[1]) - repX(b[1]) || String(a[0]).localeCompare(String(b[0])))
  const frames = []
  for (const [, bucket] of entries) {
    frames.push(...framesForWinding(graph, xfmr, [...bucket.values()], fromNodeId, visitedBuses, visitedXfmrs, stsCtx))
  }
  return attachPvuFallback(frames)
}

function emuOwnsBreakerIn(idSet, graph, emuId) {
  if (!emuId || !idSet?.size) return false
  for (const id of idSet) {
    const nd = graph.byId.get(id)
    if (nd && paramStr(nd, 'emuId') === emuId) return true
  }
  return false
}

function branchBreakerRecord(brk, x, yTop, brkSpan) {
  return {
    id: brk.id,
    node: brk,
    x,
    yTop,
    y: yTop + brkSpan / 2,
    yBottom: yTop + brkSpan,
    label: brk.label || brk.parameters?.name || '断路器',
    emuId: paramStr(brk, 'emuId') || null,
    unitIndex: null,
    closed: truthy(brk.parameters?.closed),
    tripped: truthy(brk.parameters?.tripped)
  }
}

/** 耦合器件的全部下游母线帧（两绕组 1 路，双耳 2 路，未来 N 绕组同此列表）。 */
function couplingDownstreams(xf) {
  return (xf?.downstreams || []).filter(Boolean)
}

function blocksStemWalk(node) {
  const role = sldRole(node.templateId)
  return role === 'coupling' || role === 'feeder' || role === 'tap'
    || role === 'dc' || role === 'virtual' || role === 'unknown'
}

function pathToFirstBus(graph, startId) {
  const q = [{ id: startId, breakers: [] }]
  const seen = new Set([startId])
  while (q.length) {
    const cur = q.shift()
    const node = graph.byId.get(cur.id)
    if (node?.templateId === 'ac_bus') return { bus: node, breakers: cur.breakers }
    for (const nid of neighborsOf(graph.adj, cur.id)) {
      if (seen.has(nid)) continue
      const nb = graph.byId.get(nid)
      if (!nb || blocksStemWalk(nb)) continue
      seen.add(nid)
      q.push({
        id: nid,
        breakers: nb.templateId === 'ac_breaker' ? [...cur.breakers, nb] : cur.breakers
      })
    }
  }
  return { bus: null, breakers: [] }
}

function hangKind(node) {
  if (sldRole(node.templateId) === 'feeder') return 'feeder'
  return node.templateId
}

function buildStsDownstreamFrame(graph, stsNode, visitedBuses, visitedXfmrs, stsCtx) {
  const outHop = endpointThroughBreaker(graph, stsNode.id, 'out_a')
  const outTarget = outHop.node
  if (!outTarget) return null
  if (outTarget.templateId === 'ac_bus') {
    if (visitedBuses.has(outTarget.id)) return null
    const frame = buildBusFrame(graph, outTarget, stsNode.id, visitedBuses, visitedXfmrs, stsCtx)
    frame.incomingBreaker = outHop.viaBreaker || null
    return frame
  }
  if (isTransformerLike(outTarget.templateId)) {
    if (visitedXfmrs.has(outTarget.id)) return null
    visitedXfmrs.add(outTarget.id)
    const downstreams = buildCouplingDownstreams(graph, outTarget, stsNode.id, visitedBuses, visitedXfmrs, stsCtx)
    return {
      node: null,
      incomingXfmrId: null,
      hangs: [],
      xfmrs: [{
        xfmr: outTarget,
        downstreams,
        split: isSplitTransformer(outTarget.templateId),
        viaBreaker: outHop.viaBreaker || null
      }],
      stses: [],
      busLinks: [],
      synthetic: true,
      incomingBreaker: null
    }
  }
  const role = sldRole(outTarget.templateId)
  if (role === 'feeder' || role === 'tap' || role === 'unknown') {
    return {
      node: null,
      incomingXfmrId: null,
      hangs: [{ node: outTarget, viaBreaker: outHop.viaBreaker || null }],
      xfmrs: [],
      stses: [],
      busLinks: [],
      synthetic: true,
      incomingBreaker: null
    }
  }
  return null
}

function buildBusFrame(graph, bus, incomingXfmrId, visitedBuses, visitedXfmrs, stsCtx = null) {
  visitedBuses.add(bus.id)
  const skip = new Set([incomingXfmrId].filter(Boolean))
  const hangs = []
  const xfmrs = []
  const stses = []
  const busLinks = []
  for (const hop of acHops(graph, bus.id, skip)) {
    const n = hop.node
    if (!n) continue
    if (n.templateId === 'sts' && stsCtx) {
      const parentInfo = stsCtx.parentByStsId.get(n.id)
      if (parentInfo && parentInfo.busId === bus.id && !stsCtx.visitedStses.has(n.id)) {
        stsCtx.visitedStses.add(n.id)
        const downstream = buildStsDownstreamFrame(graph, n, visitedBuses, visitedXfmrs, stsCtx)
        stses.push({
          sts: n,
          viaBreaker: parentInfo.viaBreaker || hop.viaBreaker || null,
          inputSide: parentInfo.inputSide,
          downstream
        })
      }
      continue
    }
    const role = sldRole(n.templateId)
    if (role === 'source' || role === 'dc' || role === 'virtual') continue
    if (role === 'coupling' || isTransformerLike(n.templateId)) {
      if (visitedXfmrs.has(n.id)) continue
      visitedXfmrs.add(n.id)
      const downstreams = buildCouplingDownstreams(graph, n, bus.id, visitedBuses, visitedXfmrs, stsCtx)
      xfmrs.push({
        xfmr: n,
        downstreams,
        split: isSplitTransformer(n.templateId),
        viaBreaker: hop.viaBreaker || null
      })
      continue
    }
    if (role === 'bus' || n.templateId === 'ac_bus') {
      // 母线联络（经分段断路器透明 hop 或直接相连）：邻接母线递归为子帧，中间断路器随子帧绘制
      if (visitedBuses.has(n.id)) continue
      const downstream = buildBusFrame(graph, n, null, visitedBuses, visitedXfmrs, stsCtx)
      downstream.viaBusLink = true
      busLinks.push({ breaker: hop.viaBreaker || null, downstream })
      continue
    }
    if (role === 'feeder' || role === 'tap' || role === 'unknown') {
      hangs.push({ node: n, viaBreaker: hop.viaBreaker || null })
    }
  }
  return { node: bus, incomingXfmrId, hangs, xfmrs, stses, busLinks, synthetic: false }
}

function walkFrames(frame, visit) {
  if (!frame) return
  visit(frame)
  for (const xf of frame.xfmrs || []) {
    for (const d of couplingDownstreams(xf)) walkFrames(d, visit)
  }
  for (const st of frame.stses || []) {
    if (st.downstream) walkFrames(st.downstream, visit)
  }
  for (const bl of frame.busLinks || []) {
    if (bl.downstream) walkFrames(bl.downstream, visit)
  }
}

export function findBmsForPcs(graph, pcsId) {
  const neighborIds = new Set(neighborsOf(graph.adj, pcsId))
  const dcBuses = graph.nodes
    .filter(n => n.templateId === 'dc_bus' && neighborIds.has(n.id))
    .map(n => n.id)
  const dcSet = new Set(dcBuses)
  return graph.nodes
    .filter(n => {
      if (n.templateId !== 'bms') return false
      const nb = new Set(neighborsOf(graph.adj, n.id))
      return nb.has(pcsId) || [...nb].some(id => dcSet.has(id))
    })
    .sort((a, b) => (a.x - b.x) || (a.y - b.y))
}

function findDcBusForPcs(graph, pcsNodes) {
  for (const p of pcsNodes || []) {
    const neighborIds = new Set(neighborsOf(graph.adj, p.id))
    const bus = graph.nodes.find(n => n.templateId === 'dc_bus' && neighborIds.has(n.id))
    if (bus) return bus
  }
  return null
}

/** 储能支路簇：同一台直流母线上挂接的 PCS 为一簇（物理并联）；未接直流母线的 PCS 自成一簇 */
function clusterOfPcs(graph, pcsNode) {
  const dcBus = findDcBusForPcs(graph, [pcsNode])
  let key
  let pcsNodes
  if (dcBus) {
    key = `dc:${dcBus.id}`
    const near = new Set(neighborsOf(graph.adj, dcBus.id))
    pcsNodes = graph.nodes.filter(n => sldDraw(n.templateId) === 'pcsChain' && near.has(n.id))
  } else {
    key = `pcs:${pcsNode.id}`
    pcsNodes = [pcsNode]
  }
  pcsNodes.sort((a, b) => (a.x - b.x) || (a.y - b.y))
  const bmsSeen = new Set()
  const bmsNodes = []
  for (const p of pcsNodes) {
    for (const b of findBmsForPcs(graph, p.id)) {
      if (bmsSeen.has(b.id)) continue
      bmsSeen.add(b.id)
      bmsNodes.push(b)
    }
  }
  return { key, leader: pcsNodes[0] || pcsNode, pcsNodes, dcBus, bmsNodes }
}

function pcsHangOf(graph, pcsNode) {
  const c = clusterOfPcs(graph, pcsNode)
  return { node: c.leader, pcsCluster: c, clusterKey: c.key }
}

/** 帧内多台 PCS 按直流母线簇合并为一个支路挂点（每台设备仍全量绘制） */
function groupFramePcsHangs(graph, frame) {
  if (!frame.hangs.some(h => sldDraw(h.node.templateId) === 'pcsChain')) return
  const others = []
  const merged = new Map()
  for (const h of frame.hangs) {
    if (sldDraw(h.node.templateId) !== 'pcsChain') { others.push(h); continue }
    const hang = pcsHangOf(graph, h.node)
    if (h.viaBreaker) hang.viaBreaker = hang.viaBreaker || h.viaBreaker
    if (!merged.has(hang.clusterKey)) {
      merged.set(hang.clusterKey, hang)
      others.push(hang)
    }
  }
  frame.hangs = others.sort((a, b) =>
    (a.node.x - b.node.x) || String(a.node.id).localeCompare(String(b.node.id)))
}

function pvBranchKey(node) {
  return `pvu:${paramStr(node, 'pvuId') || node.id}`
}

function pvHangOf(graph, pcsNode) {
  const key = pvBranchKey(pcsNode)
  const pvuId = paramStr(pcsNode, 'pvuId')
  const pcsNodes = graph.nodes
    .filter(n => n.templateId === 'pv_pcs' && (pvuId ? paramStr(n, 'pvuId') === pvuId : n.id === pcsNode.id))
    .sort((a, b) => (a.x - b.x) || (a.y - b.y))
  const arrays = []
  const arrayPcsIds = []
  for (const p of pcsNodes) {
    const near = new Set(neighborsOf(graph.adj, p.id))
    const array = graph.nodes
      .filter(n => n.templateId === 'pv_array' && near.has(n.id))
      .sort((a, b) => (a.x - b.x) || (a.y - b.y))[0]
    if (!array) continue
    arrays.push(array)
    arrayPcsIds.push(p.id)
  }
  return {
    node: pcsNodes[0] || pcsNode,
    pcsCluster: { key, pcsNodes, bmsNodes: arrays, arrayPcsIds, dcBus: null, pv: true },
    clusterKey: key
  }
}

/** 同一光伏单元的支路合并成一条 PCS 链，方阵作为下排卡片。 */
function groupFramePvHangs(graph, frame) {
  if (!frame.hangs.some(h => sldDraw(h.node.templateId) === 'pvChain')) return
  const others = []
  const merged = new Map()
  for (const h of frame.hangs) {
    if (sldDraw(h.node.templateId) !== 'pvChain') { others.push(h); continue }
    const hang = pvHangOf(graph, h.node)
    if (h.viaBreaker) hang.viaBreaker = hang.viaBreaker || h.viaBreaker
    if (!merged.has(hang.clusterKey)) {
      merged.set(hang.clusterKey, hang)
      others.push(hang)
    }
  }
  frame.hangs = others.sort((a, b) =>
    (a.node.x - b.node.x) || String(a.node.id).localeCompare(String(b.node.id)))
}

/** 槽位宽度由绘制方案决定：光伏图例占一个单元宽，储能链按卡片列数加边距。 */
function feederSlotWidth(hang, unitW, pad) {
  if (sldDraw(hang?.node?.templateId) === 'pvLegend') return unitW
  return Math.max(clusterSpan(hang) + pad, 240)
}

/** 支路簇占位宽度：PCS / BMS 两行卡片中较宽的一行 */
function clusterSpan(hang) {
  const c = hang.pcsCluster
  const n = Math.max(1, c?.pcsNodes.length || 1)
  const m = c?.bmsNodes.length || 0
  const cols = Math.max(n, m)
  return cols * CARD_W + (cols - 1) * CARD_GAP
}

function canvasX(slotItem) {
  if (slotItem.kind === 'xfmr') return slotItem.xf.xfmr.x || 0
  if (slotItem.kind === 'sts') return slotItem.st.sts.x || 0
  if (slotItem.kind === 'buslink') return slotItem.bl.downstream?.node?.x || 0
  return slotItem.hang.node.x || 0
}

function busLabel(bus, fallbackV = 0) {
  if (!bus) return `${fmtKv(fallbackV)} 母线`
  const v = paramNum(bus, 'nominalVoltage', fallbackV)
  return `${bus.label || 'AC母线'} ${fmtKv(v)}`
}

function expandPvChain(opts) {
  const { feeder, cx, originY, index, scene, busCx, LINK_STUB, pcsCluster } = opts
  const pcsNodes = pcsCluster?.pcsNodes?.length ? pcsCluster.pcsNodes : (feeder ? [feeder] : [])
  const arrays = pcsCluster?.bmsNodes || []
  const arrayPcsIds = pcsCluster?.arrayPcsIds || []
  const n = Math.max(1, pcsNodes.length)
  const m = arrays.length
  const cols = Math.max(n, m)
  const span = cnt => cnt * CARD_W + (cnt - 1) * CARD_GAP
  const cardX = (cnt, i) => -span(cnt) / 2 + CARD_W / 2 + i * (CARD_W + CARD_GAP)
  const pcsTop = LINK_STUB
  const pcsH = 236
  const inverterOrder = [...pcsNodes].sort((a, b) => (a.y - b.y) || (a.x - b.x) || String(a.id).localeCompare(String(b.id)))
  const inverterIndexOf = new Map(inverterOrder.map((p, i) => [p.id, i]))
  const bmsTop = pcsTop + pcsH + LINK_STUB * 2
  const bmsH = 208
  const cards = []
  const pvuId = paramStr(pcsNodes[0], 'pvuId')
  const pvIndex = opts.pvuRank?.get(pvuId) ?? -1
  const sideA = Math.ceil(m / 2)
  const wires = []
  pcsNodes.forEach((p, i) => {
    const x = cardX(n, i)
    const kw = paramNum(p, 'pcsRatedPowerKw', 320)
    const inverterIndex = inverterIndexOf.get(p.id) ?? i
    cards.push({
      id: `pv-pcs-${p.id}`,
      tone: 'pvPcs',
      x, y: pcsTop, w: CARD_W, h: pcsH,
      pvIndex,
      inverterIndex,
      title: `光伏PCS${inverterIndex + 1}`,
      lines: [
        `额定 ${kw} kW`,
        `最大 ${paramNum(p, 'pcsMaxPowerKw', kw)} kW`,
        `直流 ${paramNum(p, 'dcVoltageMin', 500)}~${paramNum(p, 'dcVoltageMax', 1500)} V`
      ]
    })
    wires.push({ x1: cx + x, y1: originY, x2: cx + x, y2: originY + pcsTop })
  })
  arrays.forEach((a, j) => {
    const x = cardX(m, j)
    const stringCount = paramNum(a, 'stringCount', 16)
    const modulesPerString = paramNum(a, 'modulesPerString', 30)
    const moduleModel = paramStr(a, 'moduleModel', 'TSM-NEG21C.20Q')
    const pcsId = arrayPcsIds[j]
    const paired = pcsId ? pcsNodes.find(p => p.id === pcsId) : pcsNodes[j]
    const inverterIndex = paired ? (inverterIndexOf.get(paired.id) ?? j) : j
    cards.push({
      id: `pv-array-${a.id}`,
      tone: 'pvArray',
      x, y: bmsTop, w: CARD_W, h: bmsH,
      title: `方阵${j + 1}`,
      side: j < sideA ? 'A' : 'B',
      inverterIndex,
      stringCount,
      modulesPerString,
      moduleModel,
      lines: [
        moduleModel,
        `${stringCount} 串 × ${modulesPerString} 块`
      ]
    })
    const pcsX = cardX(n, Math.min(j, n - 1))
    wires.push({ x1: cx + pcsX, y1: originY + pcsTop + pcsH, x2: cx + x, y2: originY + bmsTop })
  })
  scene.wires.push(...wires.map(w => ({ ...w, unitWire: true })))
  const bottom = (m > 0 ? bmsTop + bmsH : pcsTop + pcsH) + 16
  return {
    unit: {
      index,
      pvIndex,
      kind: 'pvChain',
      draw: 'pvChain',
      cx,
      originY,
      xfmrId: opts.xfmrId || null,
      busCx: busCx ?? cx,
      pcsNodes,
      bmsNodes: arrays,
      dcBus: null,
      cards,
      labels: [],
      halfSpan: span(cols) / 2,
      bottom
    },
    unitBottom: bottom
  }
}

function expandFeederUnit(opts) {
  const {
    feeder, cx, xfmrId, originY, index, pvRank, graph, scene,
    busCx, UNIT_W, LINK_STUB, BRK_SPAN, pcsCluster, pcsRank, bmsRank, boundClaim,
    sectionBreakerIds, xfmrBranchBreakerIds, stemBreakerIds, viaBreaker
  } = opts
  const draw = sldDraw(feeder?.templateId)
  if (draw === 'pvChain' || pcsCluster?.pv) return expandPvChain(opts)
  const kind = draw === 'pvLegend' ? 'pv' : 'emu'

  if (draw !== 'pvLegend') {
    // 储能支路：按物理拓扑全量绘制 PCS → 直流母线 → BMS 设备链；
    // 不引入 EMU / EMU 分组 / 单元断 / 单元变等虚拟概念；卡片绑定运行时实时数据与控制
    const c = pcsCluster || { pcsNodes: [], dcBus: null, bmsNodes: [] }
    const pcsNodes = c.pcsNodes.length ? c.pcsNodes : (feeder ? [feeder] : [])
    const n = Math.max(1, pcsNodes.length)
    const m = c.bmsNodes.length
    const cols = Math.max(n, m)
    const span = cnt => cnt * CARD_W + (cnt - 1) * CARD_GAP
    const cardX = (cnt, i) => -span(cnt) / 2 + CARD_W / 2 + i * (CARD_W + CARD_GAP)

    // 单元归属的 EMU 虚拟节点（经 PCS 的 emuId 反查），供 3D 等下游识别绑定设备；
    // 绑定断路器（如中压三相断路器）画在母线与 PCS 卡之间的引线段，电表随单元下发供 3D 使用。
    // 同 emu 多支路时按序逐个认领，2D 母线挂件不重复绘制
    const emuId = paramStr(pcsNodes[0], 'emuId')
    const emu = emuId ? graph.byId.get(emuId) || null : null
    const unitIndex = runtimeUnitIndexOfEmu(graph, emuId) ?? index
    const claimed = boundClaim || new Set()
    const placedIds = new Set([
      ...(sectionBreakerIds || []),
      ...(xfmrBranchBreakerIds || []),
      ...(stemBreakerIds || [])
    ])
    const seriesBreaker = viaBreaker && !placedIds.has(viaBreaker.id) ? viaBreaker : null
    if (seriesBreaker) claimed.add(seriesBreaker.id)
    const pickBound = tpl => {
      if (!emuId) return null
      const cand = graph.nodes
        .filter(nd => nd.templateId === tpl && paramStr(nd, 'emuId') === emuId && !claimed.has(nd.id))
        .sort((a, b) => (a.y - b.y) || (a.x - b.x))
      if (cand[0]) claimed.add(cand[0].id)
      return cand[0] || null
    }
    const unitBreakerNode = pickBound('ac_breaker') || seriesBreaker
    // 该断路器若为母线分段断路器（两端皆母线），已按 tieBreaker 画在母线上：
    // 单元内不再重复绘制，仅保留 unitBreakerNode 作为实时遥信的绑定关系。
    // 母线—变压器支路上的串联断同理，已按 branchBreaker 画在变压器引线。
    const unitBreakerOnBus = !!(unitBreakerNode && sectionBreakerIds?.has(unitBreakerNode.id))
      || (!unitBreakerNode && emuOwnsBreakerIn(sectionBreakerIds, graph, emuId))
    const unitBreakerOnXfmr = !!(unitBreakerNode && xfmrBranchBreakerIds?.has(unitBreakerNode.id))
      || (!!emuId && emuOwnsBreakerIn(xfmrBranchBreakerIds, graph, emuId)
        && (!unitBreakerNode || placedIds.has(unitBreakerNode.id)))
    const drawnBreakerNode = seriesBreaker
      || (unitBreakerNode && !placedIds.has(unitBreakerNode.id) ? unitBreakerNode : null)

    // 绑断路器时引线段加高：母线 → 断路器 → PCS 卡；未绑定维持短引线
    const brkTop = LINK_STUB
    const brkMid = brkTop + BRK_SPAN / 2
    const brkBottom = brkTop + BRK_SPAN
    const pcsTop = drawnBreakerNode ? brkBottom + LINK_STUB : LINK_STUB
    // 卡片高度需容纳运行时数据行与设定/启停控件（对齐旧版交互卡）
    const pcsH = 228
    const dcBusY = pcsTop + pcsH + LINK_STUB * 2
    const bmsTop = dcBusY + LINK_STUB * 2
    const bmsH = 214

    const cards = []
    const wires = []
    const labels = []
    if (drawnBreakerNode) {
      // 主干：母线 → 断路器，再经汇流横线接入各 PCS 卡顶（经典馈线画法）
      wires.push({ x1: cx, y1: originY, x2: cx, y2: originY + brkBottom })
      if (n > 1) {
        wires.push({ x1: cx, y1: originY + brkBottom, x2: cx, y2: originY + pcsTop })
        wires.push({ x1: cx + cardX(n, 0), y1: originY + pcsTop, x2: cx + cardX(n, n - 1), y2: originY + pcsTop })
      } else {
        wires.push({ x1: cx, y1: originY + brkBottom, x2: cx + cardX(1, 0), y2: originY + pcsTop })
      }
    }
    pcsNodes.forEach((p, i) => {
      const x = cardX(n, i)
      const displayName = String(p.label ?? '').trim()
      const deviceName = paramStr(p, 'name').trim()
      const runtimePcsNumber = (pcsRank.get(p.id) ?? i) + 1
      cards.push({
        id: `pcs-${p.id}`,
        tone: 'pcs',
        num: runtimePcsNumber,
        x, y: pcsTop, w: CARD_W, h: pcsH,
        title: displayName || deviceName || `PCS${runtimePcsNumber}`,
        displayName,
        deviceName,
        runtimeNumber: runtimePcsNumber,
        lines: [
          `额定 ${paramNum(p, 'pcsRatedPowerKw')} kW`,
          `最大 ${paramNum(p, 'pcsMaxPowerKw')} kW`,
          `交流 ${paramNum(p, 'acVoltage')} V`,
          `直流 ${paramNum(p, 'dcVoltageMin')}~${paramNum(p, 'dcVoltageMax')} V`
        ]
      })
      if (!drawnBreakerNode) {
        wires.push({ x1: cx + x, y1: originY, x2: cx + x, y2: originY + pcsTop })
      }
    })
    c.bmsNodes.forEach((b, j) => {
      const x = cardX(m, j)
      const displayName = String(b.label ?? '').trim()
      const deviceName = paramStr(b, 'name').trim()
      const runtimeBmsNumber = (bmsRank.get(b.id) ?? j) + 1
      cards.push({
        id: `bms-${b.id}`,
        tone: 'bms',
        num: runtimeBmsNumber,
        x, y: bmsTop, w: CARD_W, h: bmsH,
        title: displayName || deviceName || `BMS${runtimeBmsNumber}`,
        displayName,
        deviceName,
        runtimeNumber: runtimeBmsNumber,
        lines: [
          `簇 ${paramNum(b, 'clusterCount')} × 包 ${paramNum(b, 'packCount')}`,
          `串 ${paramNum(b, 'cellSeriesCount')} × 并 ${paramNum(b, 'cellParallelCount')}`,
          `容量 ${paramNum(b, 'cellNominalCapacity')} Ah`,
          `初始SOC ${Math.round(paramNum(b, 'cellInitialSoc', 0) * 100)}%`
        ]
      })
    })

    let bottom
    if (n > 1 || m > 1) {
      // 多 PCS / 多 BMS 必须经汇流横线分叉；没有直流母线节点时也要补一条
      // 细汇流线，否则 BMS 竖线会从 PCS 卡片之间的空白处起画（悬空）。
      const halfSpan = span(cols) / 2
      for (let i = 0; i < n; i++) {
        const x = cardX(n, i)
        wires.push({ x1: cx + x, y1: originY + pcsTop + pcsH, x2: cx + x, y2: originY + dcBusY })
      }
      wires.push({
        x1: cx - halfSpan - 16,
        y1: originY + dcBusY,
        x2: cx + halfSpan + 16,
        y2: originY + dcBusY,
        thick: !!c.dcBus
      })
      if (c.dcBus) {
        labels.push({ x: -halfSpan - 16, y: dcBusY - 6, text: `${c.dcBus.label || '直流母线'} ${fmtKv(paramNum(c.dcBus, 'nominalVoltage', 0))}` })
      }
      for (let j = 0; j < m; j++) {
        const x = cardX(m, j)
        wires.push({ x1: cx + x, y1: originY + dcBusY, x2: cx + x, y2: originY + bmsTop })
      }
      bottom = bmsTop + bmsH
    } else if (m > 0) {
      // 单链：PCS 直连 BMS，引线旁标注直流母线电压
      for (let j = 0; j < m; j++) {
        const x = cardX(m, j)
        wires.push({ x1: cx + x, y1: originY + pcsTop + pcsH, x2: cx + x, y2: originY + bmsTop })
      }
      if (c.dcBus) {
        labels.push({ x: cardX(m, 0) + 10, y: (pcsTop + pcsH + bmsTop) / 2 + 4, text: fmtKv(paramNum(c.dcBus, 'nominalVoltage', 0)) })
      }
      bottom = bmsTop + bmsH
    } else {
      bottom = pcsTop + pcsH
    }
    // unitWire 标记：这些连线仅用于 2D 单线图卡片绘制；3D 由逐设备展开自行布线，转换时应跳过
    scene.wires.push(...wires.map(w => ({ ...w, unitWire: true })))

    return {
      unit: {
        index, unitIndex, kind, draw: 'pcsChain', cx, originY, xfmrId,
        busCx: busCx ?? cx,
        emu,
        pcsNodes,
        pcsNums: pcsNodes.map((p, i) => (pcsRank.get(p.id) ?? i) + 1),
        bmsNodes: c.bmsNodes,
        bmsNums: c.bmsNodes.map((b, j) => (bmsRank.get(b.id) ?? j) + 1),
        dcBus: c.dcBus,
        unitBreakerNode,
        unitBreakerOnBus,
        unitBreakerOnXfmr,
        brkTop,
        brkMid,
        brkBottom,
        pcsTop,
        dcBusY,
        bmsTop,
        cards, labels,
        halfSpan: span(cols) / 2,
        bottom: bottom + 16
      },
      unitBottom: bottom + 16
    }
  }

  // 光伏支路：箱变 + 方阵 A/B 图例（保留实时数据与控制）
  const pv = feeder
  const pvIndex = pvRank.get(pv?.id) ?? -1
  const unitBrkTop = LINK_STUB
  const unitBrkMid = unitBrkTop + BRK_SPAN / 2
  const unitBrkBottom = unitBrkTop + BRK_SPAN
  const unitXfmrTop = unitBrkBottom + LINK_STUB
  const channelX = 92
  const xfmrCardH = 160
  const xfmrCardTop = unitXfmrTop
  const bmsTop = xfmrCardTop + xfmrCardH + LINK_STUB * 2
  const bmsH = 118
  const arraySplitY = xfmrCardTop + xfmrCardH + LINK_STUB
  const unitBottom = bmsTop + bmsH + 16

  const inverterCount = Math.max(1, Math.round(paramNum(pv, 'inverterCount', 4)))
  const inverterRatedKw = paramNum(pv, 'inverterRatedPowerKw', 320)
  const stringCount = Math.max(1, Math.round(paramNum(pv, 'stringCount', 16)))
  const modulesPerString = Math.max(1, Math.round(paramNum(pv, 'modulesPerString', 30)))
  const xfPrimary = paramNum(pv, 'unitXfPrimaryV', 35000)
  const xfSecondary = paramNum(pv, 'unitXfSecondaryV', 690)
  const split = splitCount(inverterCount)
  const moduleModel = paramStr(pv, 'moduleModel', 'TSM-NEG21C.20Q')
  const dcVoltageMin = paramNum(pv, 'dcVoltageMin', 500)
  const dcVoltageMax = paramNum(pv, 'dcVoltageMax', 1500)
  const inverterEfficiency = paramNum(pv, 'inverterEfficiency', 0.99)
  const inverterAcVoltage = paramNum(pv, 'inverterAcVoltage', xfSecondary)
  const makePvGroup = (side, count) => ({
    side,
    inverterCount: count,
    inverterRatedKw,
    inverterMaxKw: paramNum(pv, 'inverterMaxPowerKw', inverterRatedKw),
    inverterEfficiency,
    inverterAcVoltage,
    totalRatedKw: count * inverterRatedKw,
    moduleModel,
    modulesPerString,
    stringCount,
    totalModuleCount: count * stringCount * modulesPerString,
    dcVoltageMin,
    dcVoltageMax
  })

  const unit = {
    index,
    kind,
    draw: 'pvLegend',
    cx,
    busCx: busCx ?? cx,
    originY,
    xfmrId,
    pv,
    pvIndex,
    channelX,
    unitBrkTop,
    unitBrkMid,
    unitBrkBottom,
    unitXfmrTop,
    bmsTop,
    bmsH,
    bottom: unitBottom,
    halfSpan: UNIT_W / 2,
    label: pv?.label || `PV ${pvIndex + 1}`,
    unitXfLabel: `${fmtKv(xfPrimary)}/${fmtKv(xfSecondary)}`,
    inverterCount,
    inverterRatedKw,
    inverterMaxKw: paramNum(pv, 'inverterMaxPowerKw', inverterRatedKw),
    inverterEfficiency,
    inverterAcVoltage,
    totalRatedKw: inverterCount * inverterRatedKw,
    xfRatedKva: paramNum(pv, 'unitXfRatedKva', inverterCount * inverterRatedKw),
    moduleModel,
    modulesPerString,
    stringCount,
    totalModuleCount: inverterCount * stringCount * modulesPerString,
    dcVoltageMin,
    dcVoltageMax,
    groupA: makePvGroup('A', split.a),
    groupB: makePvGroup('B', split.b),
    xfmrCardTop,
    xfmrCardH,
    arraySplitY
  }

  return { unit, unitBottom }
}

/**
 * @param {object} topology TopologyProject
 */
export function buildTopologyMainLineLayout(topology) {
  const graph = makeGraph(topology?.nodes, topology?.edges)
  const nodes = graph.nodes

  const UNIT_W = 360
  const HANG_W = 168
  const MARGIN_X = 48
  const MARGIN_TOP = 24
  const BAY_GAP = 72
  const FEEDER_SLOT_PAD = 80
  const ISLAND_GAP = 72
  const LINK_STUB = 18
  const BRK_SPAN = 28
  const XFMR_SPAN = 44
  const METER_H = 72
  const LOAD_SYMBOL_H = 36
  const SVG_CARD_W = 168
  const SVG_CARD_H = 150
  const METER_HALF_W = 32

  const grid = nodes.find(n => n.templateId === 'grid') || null
  const stsNodes = nodes
    .filter(n => n.templateId === 'sts')
    .sort((a, b) => (a.y - b.y) || (a.x - b.x) || String(a.id).localeCompare(String(b.id)))
  // STS 电源侧母线与归属关系：有端口接线的 STS 作为其电源母线（A 路优先，否则 B 路）的正式下游槽位，
  // 并在其正下方按实际电气拓扑展开受保护母线、变压器、负荷、储能与光伏，不再与主接线割裂。
  const stsSourceBusIds = new Set()
  const parentByStsId = new Map()
  for (const n of stsNodes) {
    const aHop = endpointThroughBreaker(graph, n.id, 'a_in_a')
    const bHop = endpointThroughBreaker(graph, n.id, 'b_in_a')
    if (aHop.node?.templateId === 'ac_bus') stsSourceBusIds.add(aHop.node.id)
    if (bHop.node?.templateId === 'ac_bus') stsSourceBusIds.add(bHop.node.id)
    if (aHop.node?.templateId === 'ac_bus') {
      parentByStsId.set(n.id, { busId: aHop.node.id, viaBreaker: aHop.viaBreaker || null, inputSide: 'A' })
    } else if (bHop.node?.templateId === 'ac_bus') {
      parentByStsId.set(n.id, { busId: bHop.node.id, viaBreaker: bHop.viaBreaker || null, inputSide: 'B' })
    }
    for (const key of ['sourceABusId', 'sourceBBusId']) {
      const bid = paramStr(n, key, '')
      if (bid && graph.byId.get(bid)?.templateId === 'ac_bus') stsSourceBusIds.add(bid)
    }
  }
  // 按相直连 STS A/B 输入的柴发，跟随该 STS 卡片画在左侧。
  const directDieselBySts = new Map()
  for (const d of nodes.filter(n => n.templateId === 'diesel_generator')) {
    const directEdge = (stsId, sidePortPrefix, phase) => {
      const hop = endpointThroughBreaker(graph, d.id, `ac_${phase}`)
      return hop.node?.id === stsId && hop.portId === `${sidePortPrefix}_in_${phase}`
    }
    const target = stsNodes.find(s =>
      ['a', 'b'].some(side => ['a', 'b', 'c'].every(phase => directEdge(s.id, side, phase))))
    if (!target) continue
    const side = ['a', 'b'].find(s => ['a', 'b', 'c'].every(phase => directEdge(target.id, s, phase))).toUpperCase()
    if (!directDieselBySts.has(target.id)) directDieselBySts.set(target.id, [])
    directDieselBySts.get(target.id).push({ node: d, side })
  }
  const stsCtx = { parentByStsId, visitedStses: new Set() }

  const acBuses = nodes.filter(n => n.templateId === 'ac_bus').sort((a, b) =>
    paramNum(b, 'nominalVoltage') - paramNum(a, 'nominalVoltage') || (a.x - b.x)
  )
  const feeders = nodes
    .filter(n => sldRole(n.templateId) === 'feeder')
    .sort((a, b) => (a.x - b.x) || (a.y - b.y))

  // 设备编号秩：按画布坐标 (Y,X,Id) 排序，与运行时转换器顺序保持一致
  const byYX = compareDeviceCanvas
  const pcsRank = new Map()
  nodes.filter(n => n.templateId === 'pcs').sort(byYX).forEach((n, i) => pcsRank.set(n.id, i))
  const bmsRank = new Map()
  nodes.filter(n => n.templateId === 'bms').sort(byYX).forEach((n, i) => bmsRank.set(n.id, i))
  const pvRank = new Map()
  nodes
    .filter(n => sldDraw(n.templateId) === 'pvLegend')
    .sort((a, b) => (a.y - b.y) || (a.x - b.x))
    .forEach((n, i) => pvRank.set(n.id, i))
  const pvuRank = new Map()
  nodes.filter(n => n.templateId === 'pvu').sort(comparePvu).forEach((n, i) => pvuRank.set(n.id, i))

  const visitedBuses = new Set()
  const visitedXfmrs = new Set()
  const stem = pathToFirstBus(graph, grid?.id)
  const startBus = stem.bus || acBuses[0] || null
  const roots = []
  if (startBus) roots.push(buildBusFrame(graph, startBus, null, visitedBuses, visitedXfmrs, stsCtx))
  for (const bus of acBuses) {
    if (!visitedBuses.has(bus.id)) {
      roots.push(buildBusFrame(graph, bus, null, visitedBuses, visitedXfmrs, stsCtx))
    }
  }

  for (const root of roots) walkFrames(root, fr => {
    groupFramePcsHangs(graph, fr)
    groupFramePvHangs(graph, fr)
  })
  const hangingIds = new Set()
  for (const root of roots) walkFrames(root, fr => {
    for (const h of fr.hangs) {
      hangingIds.add(h.node.id)
      for (const p of h.pcsCluster?.pcsNodes || []) hangingIds.add(p.id)
    }
  })
  // 图上到不了的发电设备单独成岛，不再按画布坐标贴到最近母线
  const loose = []
  const seenLoose = new Set()
  for (const f of feeders) {
    if (hangingIds.has(f.id) || seenLoose.has(f.id)) continue
    if (sldDraw(f.templateId) === 'pvChain') {
      const key = pvBranchKey(f)
      if (seenLoose.has(key) || hangingIds.has(f.id)) {
        seenLoose.add(key)
        continue
      }
      const hang = pvHangOf(graph, f)
      if ((hang.pcsCluster?.pcsNodes || []).some(p => hangingIds.has(p.id))) {
        seenLoose.add(key)
        continue
      }
      seenLoose.add(key)
      for (const p of hang.pcsCluster.pcsNodes) seenLoose.add(p.id)
      loose.push(hang)
    } else if (sldDraw(f.templateId) === 'pcsChain') {
      const hang = pcsHangOf(graph, f)
      const members = hang.pcsCluster?.pcsNodes || [f]
      if (members.some(p => hangingIds.has(p.id))) {
        for (const p of members) seenLoose.add(p.id)
        continue
      }
      for (const p of members) seenLoose.add(p.id)
      loose.push(hang)
    } else {
      seenLoose.add(f.id)
      loose.push({ node: f })
    }
  }
  if (loose.length) {
    const island = {
      node: null,
      incomingXfmrId: null,
      hangs: loose,
      xfmrs: [],
      busLinks: [],
      synthetic: true
    }
    groupFramePcsHangs(graph, island)
    groupFramePvHangs(graph, island)
    roots.push(island)
  }
  const frames = []
  for (const root of roots) walkFrames(root, fr => frames.push(fr))
  // 母线分段/联络断路器：两端皆为母线，已随 tieBreakers 画在母线上
  const sectionBreakerIds = new Set()
  for (const fr of frames) {
    for (const bl of fr.busLinks || []) {
      if (bl.breaker) sectionBreakerIds.add(bl.breaker.id)
    }
  }

  const kept = roots.filter(fr => fr.hangs.length > 0 || fr.xfmrs.length > 0 || (fr.stses || []).length > 0 || fr === roots[0])
  const forest = kept.length ? kept : roots

  function measure(frame) {
    const items = [
      ...frame.xfmrs.map(xf => ({ kind: 'xfmr', xf })),
      ...(frame.stses || []).map(st => ({ kind: 'sts', st })),
      ...(frame.busLinks || []).map(bl => ({ kind: 'buslink', bl })),
      ...frame.hangs
        .filter(hang => hangKind(hang.node) === 'feeder')
        .map(hang => ({ kind: 'feeder', hang }))
    ].sort((a, b) => canvasX(a) - canvasX(b) || String(a.hang?.node?.id || a.xf?.xfmr.id || a.st?.sts.id || a.bl?.downstream?.node?.id).localeCompare(String(b.hang?.node?.id || b.xf?.xfmr.id || b.st?.sts.id || b.bl?.downstream?.node?.id)))
    frame.taps = frame.hangs.filter(hang => {
      const r = sldRole(hang.node.templateId)
      return r === 'tap' || r === 'unknown'
    }).sort((a, b) => (a.node.x - b.node.x) || String(a.node.id).localeCompare(b.node.id))
    const slots = []
    for (const item of items) {
      if (item.kind === 'xfmr') {
        const downs = couplingDownstreams(item.xf)
        downs.forEach(measure)
        const downW = downs.reduce((s, d) => s + (d.width || 0), 0) + BAY_GAP * Math.max(0, downs.length - 1)
        slots.push({ item, w: Math.max(downW, UNIT_W) })
      } else if (item.kind === 'sts') {
        if (item.st.downstream) measure(item.st.downstream)
        const directCount = (directDieselBySts.get(item.st.sts.id) || []).length
        const dieselSpan = directCount * (DIESEL_CARD_W + 16)
        const stsBlockW = STS_CARD_W + dieselSpan * 2
        const downW = item.st.downstream?.width || 0
        slots.push({ item, w: Math.max(stsBlockW, downW, UNIT_W) })
      } else if (item.kind === 'buslink') {
        measure(item.bl.downstream)
        slots.push({ item, w: Math.max(item.bl.downstream.width || 0, UNIT_W) })
      } else {
        slots.push({ item, w: feederSlotWidth(item.hang, UNIT_W, FEEDER_SLOT_PAD) })
      }
    }
    frame.slots = slots
    const tapCount = frame.taps.length
    // 母线联络结构 / 多台 PCS 并联支路 / STS 电源母线必须画出母线横杠，不适用单挂件省略规则
    const pcsTotal = slots.reduce((s, sl) => s + (sl.item.kind === 'feeder'
      ? Math.max(1, sl.item.hang.pcsCluster?.pcsNodes.length || 1)
      : 0), 0)
    const isStsSourceBus = !!(frame.node && stsSourceBusIds.has(frame.node.id))
    const structural = (frame.busLinks || []).length > 0 || !!frame.viaBusLink || pcsTotal > 1 || isStsSourceBus
    const slotsWidth = slots.length
      ? slots.reduce((s, sl) => s + sl.w, 0) + BAY_GAP * (slots.length - 1)
      : 0
    const innerWidth = slots.length ? Math.max(UNIT_W, slotsWidth) : Math.max(UNIT_W, tapCount * HANG_W)
    // 将左右两侧挂件（电表/负载/SVG/柴发）超出 slots 区域的宽度纳入 frame.width，
    // 防止 tap 向左越出 viewBox 或向右与兄弟子帧/孤岛重叠。
    let leftTapExtra = 0
    let rightTapExtra = 0
    if (tapCount > 0) {
      const refBusX = frame.node?.x ?? 0
      const leftCount = frame.taps.filter(t => (t.node.x || 0) < refBusX).length
      const rightCount = tapCount - leftCount
      const slotOffset0 = Math.max(0, (innerWidth - slotsWidth) / 2)
      const firstStructX = slots.length ? slotOffset0 + slots[0].w / 2 : innerWidth / 2
      const lastStructX = slots.length ? slotOffset0 + slotsWidth - slots[slots.length - 1].w / 2 : innerWidth / 2
      const tapMargin = Math.max(HANG_W / 2, 64)
      if (leftCount > 0) {
        const minTapX = Math.min(innerWidth / 2, firstStructX) - leftCount * HANG_W
        leftTapExtra = Math.max(0, Math.ceil(tapMargin - minTapX))
      }
      if (rightCount > 0) {
        const maxTapX = Math.max(innerWidth / 2, lastStructX) + rightCount * HANG_W
        rightTapExtra = Math.max(0, Math.ceil(maxTapX + tapMargin - innerWidth))
      }
    }
    frame.innerWidth = innerWidth
    frame.leftTapExtra = leftTapExtra
    frame.rightTapExtra = rightTapExtra
    frame.width = leftTapExtra + innerWidth + rightTapExtra
    if (!slots.length) {
      frame.omit = tapCount <= 1 && !structural
      return
    }
    frame.omit = (slots.length + tapCount) <= 1 && !structural
  }
  for (const root of forest) measure(root)

  const scene = {
    wires: [],
    buses: [],
    transformers: [],
    meters: [],
    loads: [],
    svgs: [],
    diesels: [],
    stses: [],
    unknowns: [],
    tieBreakers: [],
    branchBreakers: [],
    placements: []
  }

  const placedStsIds = new Set()

  function placeFrame(frame, x0, yBus) {
    frame.x0 = x0
    frame.y = yBus
    const leftTapExtra = frame.leftTapExtra || 0
    const rightTapExtra = frame.rightTapExtra || 0
    const innerWidth = Math.max(frame.innerWidth || frame.width || UNIT_W, UNIT_W)
    frame.width = Math.max(frame.width || UNIT_W, leftTapExtra + innerWidth + rightTapExtra)
    const innerX0 = x0 + leftTapExtra
    frame.x1 = innerX0 + 40
    frame.x2 = innerX0 + innerWidth - 40
    frame.cx = innerX0 + innerWidth / 2
    if (frame.node) {
      const v = paramNum(frame.node, 'nominalVoltage', 0)
      scene.buses.push({
        id: frame.node.id,
        node: frame.node,
        x1: frame.x1,
        x2: frame.x2,
        cx: frame.cx,
        y: yBus,
        omit: !!frame.omit,
        label: busLabel(frame.node, v),
        voltage: v
      })
    }

    const slots = frame.slots || []
    const taps = frame.taps || []
    // 帧宽被抬到 UNIT_W 后，单挂件帧会在右侧留下空白；槽位右偏会导致
    // 变压器/母线中心与下游单元中心错位，最终被迫补一条多余的横向折线。
    // 槽位按内容总宽在主干区（innerWidth）内居中，单下游帧即可与上游中心对齐。
    const slotsWidth = slots.reduce((s, sl) => s + sl.w, 0) + BAY_GAP * Math.max(0, slots.length - 1)
    const slotOffset = leftTapExtra + Math.max(0, (innerWidth - slotsWidth) / 2)
    const hasXfmr = slots.some(s => s.item.kind === 'xfmr')
    const hasSts = slots.some(s => s.item.kind === 'sts')
    const hasTieBrk = slots.some(s => s.item.kind === 'buslink' && s.item.bl.breaker)
    const hasMeter = taps.some(t => t.node.templateId === 'ac_meter')
    const hasLoad = taps.some(t => t.node.templateId === 'load')
    const hasSvg = taps.some(t => t.node.templateId === 'svg')
    const hasDiesel = taps.some(t => t.node.templateId === 'diesel_generator')
    const hasUnknown = taps.some(t => sldRole(t.node.templateId) === 'unknown')
    const equipH = Math.max(
      hasXfmr ? XFMR_SPAN : 0,
      hasSts ? STS_CARD_H : 0,
      hasTieBrk ? BRK_SPAN : 0,
      hasMeter ? METER_H : 0,
      hasUnknown ? METER_H : 0,
      hasDiesel ? DIESEL_CARD_H : 0,
      hasLoad ? LOAD_SYMBOL_H + LINK_STUB : 0,
      hasSvg ? SVG_CARD_H + LINK_STUB : 0
    )
    const yEquip = yBus + LINK_STUB
    const structXs = []
    const busRec = frame.node ? scene.buses[scene.buses.length - 1] : null

    let x = x0 + slotOffset
    slots.forEach((slot, idx) => {
      const cx = x + slot.w / 2
      const item = slot.item
      const hasRight = idx < slots.length - 1 || taps.length > 0
      if (item.kind === 'xfmr') {
        const xf = item.xf.xfmr
        const downs = couplingDownstreams(item.xf)
        if (downs.length > 1) {
          for (const d of downs) d.omit = false
        }
        const pri = paramNum(xf, 'primaryVoltage', 0)
        const sec = paramNum(xf, 'secondaryVoltage', 0)
        const hvBrk = item.xf.viaBreaker || null
        const lvBrkAny = downs.some(d => d.incomingBreaker)
        // 无串联断：保持原 yEquip 对齐电表/联络；有高压或低压串联断则按跨距叠高
        const yXf = hvBrk ? (yBus + LINK_STUB + BRK_SPAN + LINK_STUB) : yEquip
        if (hvBrk) {
          const yTop = yBus + LINK_STUB
          scene.wires.push({ x1: cx, y1: yBus, x2: cx, y2: yTop })
          scene.branchBreakers.push(branchBreakerRecord(hvBrk, cx, yTop, BRK_SPAN))
          scene.wires.push({ x1: cx, y1: yTop + BRK_SPAN, x2: cx, y2: yXf })
        } else {
          scene.wires.push({ x1: cx, y1: yBus, x2: cx, y2: yXf })
        }
        const rec = {
          id: xf.id,
          node: xf,
          x: cx,
          y: yXf,
          span: XFMR_SPAN,
          windings: item.xf.split ? 3 : 2,
          split: !!item.xf.split,
          label: xf.label || '变压器',
          ratioLabel: `${fmtKv(pri)}/${fmtKv(sec)}`,
          kvaLabel: paramNum(xf, 'ratedPowerKva', 0) > 0
            ? `${paramNum(xf, 'ratedPowerKva', 0).toFixed(0)} kVA${item.xf.split ? ' · 双耳' : ''}`
            : (item.xf.split ? '双耳' : ''),
          labelSide: hasRight ? 'left' : 'right',
          omitBusLv: downs.length === 1 ? !!downs[0].omit : downs.length === 0,
          busLeft: x + 40,
          busRight: x + slot.w - 40,
          incomingBreakerId: hvBrk?.id || null
        }
        scene.transformers.push(rec)
        structXs.push(cx)
        if (downs.length > 0) {
          const fromY = yXf + XFMR_SPAN
          const lvExtra = lvBrkAny ? (BRK_SPAN + LINK_STUB) : 0
          const yChild = hvBrk || lvBrkAny
            ? fromY + LINK_STUB + lvExtra + (downs.length === 1 && downs[0].omit ? LINK_STUB : 24)
            : yEquip + equipH + LINK_STUB + (downs.length === 1 && downs[0].omit ? LINK_STUB : 24)
          let dx = x
          for (const d of downs) {
            placeFrame(d, dx, yChild)
            dx += (d.width || UNIT_W) + BAY_GAP
          }
          rec.busLeft = downs[0].x1
          rec.busRight = downs[downs.length - 1].x2
          rec.omitBusLv = downs.length === 1 ? !!downs[0].omit : false
          if (downs.length === 1) {
            const lvBrk = downs[0].incomingBreaker
            if (lvBrk) {
              const yTop = fromY + LINK_STUB
              scene.wires.push({ x1: cx, y1: fromY, x2: cx, y2: yTop })
              scene.branchBreakers.push(branchBreakerRecord(lvBrk, cx, yTop, BRK_SPAN))
              scene.wires.push({ x1: cx, y1: yTop + BRK_SPAN, x2: cx, y2: yChild })
            } else {
              scene.wires.push({ x1: cx, y1: fromY, x2: cx, y2: yChild })
            }
            // 单下游且下级母线被省略（如 35/0.38kV 变压器直供 PCS）时，
            // 下级卡片的中心不一定与变压器中心重合；最终在布局完成后统一补横向连接。
          } else {
            const cxs = downs.map(d => d.cx)
            const yJoin = lvBrkAny ? fromY + LINK_STUB : (fromY + yChild) / 2
            scene.wires.push({ x1: cx, y1: fromY, x2: cx, y2: yJoin })
            scene.wires.push({ x1: Math.min(...cxs), y1: yJoin, x2: Math.max(...cxs), y2: yJoin })
            for (const d of downs) {
              const lvBrk = d.incomingBreaker
              if (lvBrk) {
                const yTop = yJoin + LINK_STUB
                scene.wires.push({ x1: d.cx, y1: yJoin, x2: d.cx, y2: yTop })
                scene.branchBreakers.push(branchBreakerRecord(lvBrk, d.cx, yTop, BRK_SPAN))
                scene.wires.push({ x1: d.cx, y1: yTop + BRK_SPAN, x2: d.cx, y2: yChild })
              } else {
                scene.wires.push({ x1: d.cx, y1: yJoin, x2: d.cx, y2: yChild })
              }
            }
          }
        }
      } else if (item.kind === 'sts') {
        const st = item.st
        const stsNode = st.sts
        placedStsIds.add(stsNode.id)
        structXs.push(cx)
        const inBrk = st.viaBreaker || null
        const ySts = inBrk ? (yBus + LINK_STUB + BRK_SPAN + LINK_STUB) : yEquip
        if (inBrk) {
          const yTop = yBus + LINK_STUB
          scene.wires.push({ x1: cx, y1: yBus, x2: cx, y2: yTop })
          scene.branchBreakers.push(branchBreakerRecord(inBrk, cx, yTop, BRK_SPAN))
          scene.wires.push({ x1: cx, y1: yTop + BRK_SPAN, x2: cx, y2: ySts })
        } else {
          scene.wires.push({ x1: cx, y1: yBus, x2: cx, y2: ySts })
        }
        scene.stses.push(buildStsCardRecord(graph, stsNode, cx, ySts))
        const directDiesels = directDieselBySts.get(stsNode.id) || []
        const dieselY = ySts + Math.round((STS_CARD_H - DIESEL_CARD_H) / 2)
        directDiesels.forEach((direct, di) => {
          const d = direct.node
          const dieselX = cx - STS_CARD_W / 2 - 16 - DIESEL_CARD_W / 2 - di * (DIESEL_CARD_W + 16)
          scene.diesels.push({
            id: d.id,
            node: d,
            busId: null,
            busY: null,
            x: dieselX,
            y: dieselY,
            stub: 0,
            w: DIESEL_CARD_W,
            h: DIESEL_CARD_H,
            label: d.label || d.parameters?.name || '柴发机组',
            ratedPowerKw: paramNum(d, 'ratedPowerKw', 0),
            ratedPowerFactor: paramNum(d, 'ratedPowerFactor', 0),
            voltageV: paramNum(d, 'acNominalLineVoltageV', 0),
            directToSts: true,
            directStsInput: direct.side,
            connectedStsId: stsNode.id,
            targetX: cx - STS_CARD_W / 2,
            targetY: dieselY + Math.round(DIESEL_CARD_H / 2)
          })
        })
        if (st.downstream) {
          const fromY = ySts + STS_CARD_H
          const outBrk = st.downstream.incomingBreaker || null
          const outExtra = outBrk ? (BRK_SPAN + LINK_STUB) : 0
          const yChild = fromY + LINK_STUB + outExtra + (st.downstream.omit || st.downstream.synthetic ? LINK_STUB : 24)
          if (outBrk) {
            const yTop = fromY + LINK_STUB
            scene.wires.push({ x1: cx, y1: fromY, x2: cx, y2: yTop })
            scene.branchBreakers.push(branchBreakerRecord(outBrk, cx, yTop, BRK_SPAN))
            scene.wires.push({ x1: cx, y1: yTop + BRK_SPAN, x2: cx, y2: yChild })
          } else {
            scene.wires.push({ x1: cx, y1: fromY, x2: cx, y2: yChild })
          }
          const childW = st.downstream.width || UNIT_W
          const childX = x + Math.max(0, (slot.w - childW) / 2)
          placeFrame(st.downstream, childX, yChild)
        }
      } else if (item.kind === 'buslink') {
        // 母线联络：母线 → 分段断路器 → 子帧母线
        const brk = item.bl.breaker
        const downstream = item.bl.downstream
        structXs.push(cx)
        scene.wires.push({ x1: cx, y1: yBus, x2: cx, y2: yEquip })
        if (brk) {
          scene.tieBreakers.push({
            id: brk.id,
            node: brk,
            x: cx,
            yTop: yEquip,
            y: yEquip + BRK_SPAN / 2,
            yBottom: yEquip + BRK_SPAN,
            label: brk.label || brk.parameters?.name || '断路器',
            emuId: paramStr(brk, 'emuId') || null,
            unitIndex: null,
            closed: truthy(brk.parameters?.closed),
            tripped: truthy(brk.parameters?.tripped)
          })
        }
        const yChild = yEquip + equipH + LINK_STUB + (downstream.omit ? LINK_STUB : 24)
        scene.wires.push({ x1: cx, y1: yEquip + (brk ? BRK_SPAN : 0), x2: cx, y2: yChild })
        placeFrame(downstream, x, yChild)
      } else if (item.kind === 'feeder') {
        structXs.push(cx)
        scene.placements.push({
          feeder: item.hang.node,
          cx,
          xfmrId: frame.incomingXfmrId || null,
          originY: yBus,
          busCx: frame.node ? frame.cx : cx,
          pcsCluster: item.hang.pcsCluster || null,
          viaBreaker: item.hang.viaBreaker || null
        })
      }
      x += slot.w + BAY_GAP
    })

    const busX = frame.node?.x ?? frame.cx
    let rightX = Math.max(frame.cx, ...structXs)
    let leftX = Math.min(frame.cx, ...structXs)
    const centerSingleSyntheticTap = frame.synthetic && slots.length === 0 && taps.length === 1
    for (const tap of taps) {
      const n = tap.node
      const toRight = (n.x || 0) >= busX
      let tapX
      if (centerSingleSyntheticTap) {
        tapX = frame.cx
      } else if (toRight) {
        rightX += HANG_W
        tapX = rightX
      } else {
        leftX -= HANG_W
        tapX = leftX
      }
      if (n.templateId === 'ac_meter') {
        // meterTap 标记：3D 不绘制电表，该挂线在 3D 转换时应跳过，避免悬空线
        scene.wires.push({ x1: tapX, y1: yBus, x2: tapX, y2: yEquip, meterTap: true })
        scene.meters.push({
          id: n.id,
          node: n,
          busId: frame.node?.id || null,
          x: tapX,
          y: yEquip,
          h: METER_H,
          label: n.label || '电表'
        })
      } else if (n.templateId === 'load') {
        scene.wires.push({ x1: tapX, y1: yBus, x2: tapX, y2: yBus + LINK_STUB })
        scene.loads.push({
          id: n.id,
          node: n,
          busId: frame.node?.id || null,
          x: tapX,
          busY: yBus,
          stub: LINK_STUB,
          symbolH: LOAD_SYMBOL_H,
          label: n.label || n.parameters?.name || '负载'
        })
      } else if (n.templateId === 'svg') {
        scene.wires.push({ x1: tapX, y1: yBus, x2: tapX, y2: yBus + LINK_STUB })
        scene.svgs.push({
          id: n.id,
          node: n,
          busId: frame.node?.id || null,
          x: tapX,
          busY: yBus,
          stub: LINK_STUB,
          symbolH: LOAD_SYMBOL_H,
          cardW: SVG_CARD_W,
          cardH: SVG_CARD_H,
          label: n.label || n.parameters?.name || 'SVG'
        })
      } else if (n.templateId === 'diesel_generator') {
        // 柴发是挂接 35 kV 母线的电源支路：按母线挂件定位，避免落入 unknown/丢失。
        scene.wires.push({ x1: tapX, y1: yBus, x2: tapX, y2: yEquip })
        scene.diesels.push({
          id: n.id,
          node: n,
          busId: frame.node?.id || null,
          x: tapX,
          busY: yBus,
          y: yEquip,
          stub: LINK_STUB,
          w: DIESEL_CARD_W,
          h: DIESEL_CARD_H,
          label: n.label || n.parameters?.name || '柴发机组',
          ratedPowerKw: paramNum(n, 'ratedPowerKw', 0),
          ratedPowerFactor: paramNum(n, 'ratedPowerFactor', 0),
          voltageV: paramNum(n, 'acNominalLineVoltageV', 0)
        })
      } else {
        scene.wires.push({ x1: tapX, y1: yBus, x2: tapX, y2: yEquip })
        scene.unknowns.push({
          id: n.id,
          node: n,
          busId: frame.node?.id || null,
          x: tapX,
          y: yEquip,
          h: METER_H,
          label: n.label || n.templateId || '设备'
        })
      }
      if (busRec) {
        busRec.x1 = Math.min(busRec.x1, tapX - 40)
        busRec.x2 = Math.max(busRec.x2, tapX + 40)
      }
      frame.x1 = Math.min(frame.x1, tapX - 40)
      frame.x2 = Math.max(frame.x2, tapX + 40)
    }
  }

  let y = MARGIN_TOP
  const yGrid = y
  y += 50
  const stemBreakers = []
  let yCursor = y + LINK_STUB
  const pathBreakers = grid ? (stem.breakers || []) : []
  if (pathBreakers.length) {
    for (const br of pathBreakers) {
      const yTop = yCursor
      const yMid = yTop + BRK_SPAN / 2
      const yBot = yTop + BRK_SPAN
      stemBreakers.push({
        id: br.id,
        node: br,
        yTop,
        y: yMid,
        yBottom: yBot,
        isMain: truthy(br.parameters?.isMainBreaker),
        label: br.label || br.parameters?.name || '断路器'
      })
      yCursor = yBot + LINK_STUB
    }
  }
  const yRoot = yCursor

  let cursorX = MARGIN_X
  for (const root of forest) {
    placeFrame(root, cursorX, yRoot)
    cursorX += (root.width || UNIT_W) + ISLAND_GAP
  }

  const gridX = forest[0]?.cx ?? (MARGIN_X + UNIT_W / 2)
  if (grid) {
    const yFrom = yGrid + 8
    if (stemBreakers.length) {
      scene.wires.push({ x1: gridX, y1: yFrom, x2: gridX, y2: stemBreakers[0].yTop })
      for (let i = 0; i < stemBreakers.length; i++) {
        const b = stemBreakers[i]
        const yTo = i < stemBreakers.length - 1 ? stemBreakers[i + 1].yTop : yRoot
        scene.wires.push({ x1: gridX, y1: b.yBottom, x2: gridX, y2: yTo })
      }
    } else {
      scene.wires.push({ x1: gridX, y1: yFrom, x2: gridX, y2: yRoot })
    }
  }
  for (const b of stemBreakers) b.x = gridX

  const unitLayouts = []
  let unitBottom = 400
  const boundClaim = new Set()
  const xfmrBranchBreakerIds = new Set(scene.branchBreakers.map(b => b.id))
  const stemBreakerIds = new Set(stemBreakers.map(b => b.id))
  scene.placements.forEach((p, i) => {
    const built = expandFeederUnit({
      feeder: p.feeder,
      cx: p.cx,
      busCx: p.busCx,
      xfmrId: p.xfmrId,
      originY: p.originY,
      index: i,
      pvRank,
      pvuRank,
      graph,
      scene,
      UNIT_W,
      LINK_STUB,
      BRK_SPAN,
      pcsCluster: p.pcsCluster,
      pcsRank,
      bmsRank,
      boundClaim,
      sectionBreakerIds,
      xfmrBranchBreakerIds,
      stemBreakerIds,
      viaBreaker: p.viaBreaker || null
    })
    unitLayouts.push(built.unit)
    unitBottom = Math.max(unitBottom, built.unitBottom)
  })

  // 2D 单元卡片若与上级变压器不在同一 x，补一段横向连接：
  // 典型场景是 35/0.38kV 变压器直供 PCS、380V 母线被省略，若不补，
  // 变压器竖线会停在单元顶部左侧/右侧而无法与 PCS 卡片相连。
  for (const u of unitLayouts) {
    if (!u.xfmrId) continue
    const xf = scene.transformers.find(t => t.id === u.xfmrId)
    if (!xf) continue
    // 只有真实画出的母线横杠才能作为落点；被 omit 的母线不可见，
    // 此时必须把横向连接补到单元自身中心，否则上游竖线停在半空。
    const originBus = scene.buses.find(b => Math.abs(b.y - u.originY) < 0.5)
    const drawnBus = originBus && !originBus.omit ? originBus : null
    const targetX = drawnBus
      ? Math.min(Math.max(xf.x, drawnBus.x1), drawnBus.x2)
      : u.cx
    if (Math.abs(xf.x - targetX) <= 0.5) continue
    const alreadyConnected = scene.wires.some(w =>
      Math.abs(w.y1 - u.originY) < 0.5 &&
      Math.abs(w.y2 - u.originY) < 0.5 &&
      Math.min(w.x1, w.x2) <= Math.min(xf.x, targetX) + 0.5 &&
      Math.max(w.x1, w.x2) >= Math.max(xf.x, targetX) - 0.5)
    if (!alreadyConnected) {
      scene.wires.push({ x1: xf.x, y1: u.originY, x2: targetX, y2: u.originY })
    }
  }

  // 分段 / 变压器支路断路器绑定了 EMU 时，实时分合闸遥信取自该 EMU 对应的运行时单元
  for (const tb of [...scene.tieBreakers, ...scene.branchBreakers]) {
    if (!tb.emuId) continue
    const owner = unitLayouts.find(u => u.emu?.id === tb.emuId)
    if (owner) tb.unitIndex = owner.unitIndex ?? owner.index
  }

  const yUnitTop = unitLayouts[0]?.originY ?? yRoot
  const yBusHv = forest[0]?.y ?? yRoot
  const feederBuses = scene.buses.filter(b => unitLayouts.some(u => Math.abs(u.originY - b.y) < 0.5))
  const omitBusHv = forest[0] ? !!forest[0].omit : true
  const omitBusLv = feederBuses.length
    ? feederBuses.every(b => b.omit)
    : unitLayouts.length <= 1
  const firstXfmr = scene.transformers[0] || null
  const pccMeter = scene.meters[0] || null
  const mainBreakerNode = stemBreakers.find(b => b.isMain)?.node
    || nodes.find(n => n.templateId === 'ac_breaker' && truthy(n.parameters?.isMainBreaker))
    || null
  const firstLoad = scene.loads[0] || null
  const rootBus = forest[0]?.node || null
  const firstLvBus = scene.buses.find(b => b.id && b.id !== rootBus?.id)?.node || null

  let maxX = gridX + 80
  let maxY = yRoot + 80
  for (const b of scene.buses) {
    maxX = Math.max(maxX, b.x2 + 16)
    maxY = Math.max(maxY, b.y + 24)
  }
  for (const t of scene.transformers) {
    maxX = Math.max(maxX, t.x + 80)
    maxY = Math.max(maxY, t.y + t.span + 24)
  }
  for (const m of scene.meters) {
    maxX = Math.max(maxX, m.x + METER_HALF_W + 16)
    maxY = Math.max(maxY, m.y + m.h + 16)
  }
  for (const b of scene.tieBreakers) {
    maxX = Math.max(maxX, b.x + 80)
    maxY = Math.max(maxY, b.yBottom + 24)
  }
  for (const b of scene.branchBreakers) {
    maxX = Math.max(maxX, b.x + 80)
    maxY = Math.max(maxY, b.yBottom + 24)
  }
  for (const u of unitLayouts) {
    maxX = Math.max(maxX, u.cx + (u.halfSpan ?? UNIT_W / 2) + 24)
    maxY = Math.max(maxY, u.originY + u.bottom + 36)
  }
  for (const l of scene.loads) {
    maxX = Math.max(maxX, l.x + 80)
    // 负荷符号高 52，若受保护负载下方渲染调功卡片需额外预留高度，防止被 viewBox 裁切
    maxY = Math.max(maxY, l.busY + (l.stub || 0) + 52 + 116)
  }
  for (const s of scene.svgs) {
    maxX = Math.max(maxX, s.x + (s.cardW || 0) / 2 + 16)
    maxY = Math.max(maxY, s.busY + (s.stub || 0) + (s.cardH || s.symbolH || 0) + 16)
  }
  for (const u of scene.unknowns) {
    maxX = Math.max(maxX, u.x + METER_HALF_W + 16)
    maxY = Math.max(maxY, u.y + u.h + 16)
  }
  for (const d of scene.diesels) {
    maxX = Math.max(maxX, d.x + (d.w || DIESEL_CARD_W) / 2 + 16)
    maxY = Math.max(maxY, d.y + (d.h || DIESEL_CARD_H) + 16)
  }
  for (const s of scene.stses) {
    maxX = Math.max(maxX, s.x + (s.w || STS_CARD_W) / 2 + 16)
    maxY = Math.max(maxY, s.y + (s.h || STS_CARD_H) + 16)
  }

  // 兜底：对于未通过端口连线接入站内交流母线的旧版 STS（仅在参数中引用 A/B 母线 Id），
  // 仍排在所有主设备下方独立成行，保证旧工程完整呈现。
  const unplacedStsNodes = stsNodes.filter(n => !placedStsIds.has(n.id))
  const stsY = maxY + 28
  let stsRowX = MARGIN_X
  unplacedStsNodes.forEach(n => {
    const directDiesels = (directDieselBySts.get(n.id) || [])
      .filter(direct => !scene.diesels.some(x => x.id === direct.node.id))
    const x = stsRowX + directDiesels.length * (DIESEL_CARD_W + 16) + STS_CARD_W / 2
    for (const direct of directDiesels) {
      const d = direct.node
      const dieselX = stsRowX + DIESEL_CARD_W / 2
      scene.diesels.push({
        id: d.id,
        node: d,
        busId: null,
        busY: null,
        x: dieselX,
        y: stsY,
        stub: 0,
        w: DIESEL_CARD_W,
        h: DIESEL_CARD_H,
        label: d.label || d.parameters?.name || '柴发机组',
        ratedPowerKw: paramNum(d, 'ratedPowerKw', 0),
        ratedPowerFactor: paramNum(d, 'ratedPowerFactor', 0),
        voltageV: paramNum(d, 'acNominalLineVoltageV', 0),
        directToSts: true,
        directStsInput: direct.side,
        connectedStsId: n.id,
        targetX: x - STS_CARD_W / 2,
        targetY: stsY + 48
      })
      maxX = Math.max(maxX, dieselX + DIESEL_CARD_W / 2 + 16)
      maxY = Math.max(maxY, stsY + DIESEL_CARD_H + 16)
      stsRowX += DIESEL_CARD_W + 16
    }
    scene.stses.push(buildStsCardRecord(graph, n, x, stsY))
    maxX = Math.max(maxX, x + STS_CARD_W / 2 + 16)
    maxY = Math.max(maxY, stsY + STS_CARD_H + 16)
    stsRowX = x + STS_CARD_W / 2 + 24
  })

  const hvV = paramNum(rootBus, 'nominalVoltage', paramNum(grid, 'outputVoltage', 220000))
  const lvV = paramNum(firstLvBus, 'nominalVoltage', paramNum(firstXfmr?.node, 'secondaryVoltage', 35000))
  const mainBrk = stemBreakers.find(b => b.isMain) || stemBreakers[0] || null

  return {
    width: Math.max(720, maxX + MARGIN_X),
    height: Math.max(320, maxY),
    wires: scene.wires,
    buses: scene.buses,
    transformers: scene.transformers,
    meters: scene.meters,
    loads: scene.loads,
    svgs: scene.svgs,
    diesels: scene.diesels,
    stses: scene.stses,
    unknowns: scene.unknowns,
    tieBreakers: scene.tieBreakers,
    branchBreakers: scene.branchBreakers,
    stemBreakers,
    gridX,
    stationCenterX: gridX,
    xfmrX: firstXfmr?.x ?? gridX,
    stationXfmrs: scene.transformers,
    meterX: pccMeter?.x ?? gridX,
    rowPeerGap: HANG_W,
    xfmrLabelSide: scene.transformers.length > 1 || pccMeter ? 'left' : 'right',
    busLeft: forest[0]?.x1 ?? MARGIN_X + 40,
    busRight: forest[0]?.x2 ?? MARGIN_X + UNIT_W - 40,
    linkStub: LINK_STUB,
    yGrid,
    yAfterGrid: yGrid + 50,
    yMainBreaker: mainBrk?.y ?? null,
    yBrkTop: mainBrk?.yTop ?? null,
    yBrkBottom: mainBrk?.yBottom ?? null,
    yBusHv,
    omitBusHv,
    yXfmr: firstXfmr?.y ?? yRoot + LINK_STUB,
    xfmrSpan: XFMR_SPAN,
    meterH: METER_H,
    yBusLv: yUnitTop,
    omitBusLv,
    yUnitTop,
    hasMainBreaker: !!mainBreakerNode,
    hasPccMeter: !!pccMeter,
    hasLoad: scene.loads.length > 0,
    hasDiesel: scene.diesels.length > 0,
    hasSts: scene.stses.length > 0,
    load: firstLoad?.node || null,
    loadBus: firstLoad ? graph.byId.get(firstLoad.busId) || null : null,
    loadAttachSide: firstLoad
      ? (firstLoad.busId && firstLoad.busId === rootBus?.id ? 'hv' : 'lv')
      : null,
    loadX: firstLoad?.x ?? null,
    loadStub: LINK_STUB,
    loadSymbolH: LOAD_SYMBOL_H,
    loadLabel: firstLoad?.label || '负载',
    grid,
    mainBreaker: mainBreakerNode,
    pccMeter: pccMeter?.node || null,
    mainXfmr: firstXfmr?.node || null,
    busHv: rootBus,
    busLv: firstLvBus,
    busHvLabel: busLabel(rootBus, hvV),
    busLvLabel: busLabel(firstLvBus, lvV),
    xfmrLabel: firstXfmr
      ? firstXfmr.ratioLabel
      : `${fmtKv(hvV)}/${fmtKv(lvV)}`,
    meterLabel: pccMeter?.label || '并网点电表',
    units: unitLayouts,
    groups: []
  }
}
