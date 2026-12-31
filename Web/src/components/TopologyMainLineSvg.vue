<template>
  <div class="mainline-zoom-root">
    <div class="mainline-toolbar">
      <el-button-group size="small">
        <el-button :disabled="zoom <= MIN_ZOOM" @click="zoomOut" title="缩小">−</el-button>
        <el-button disabled class="zoom-label">{{ zoomPercent }}%</el-button>
        <el-button :disabled="zoom >= MAX_ZOOM" @click="zoomIn" title="放大">+</el-button>
      </el-button-group>
      <el-slider
        v-model="zoom"
        class="zoom-slider"
        :min="MIN_ZOOM"
        :max="MAX_ZOOM"
        :step="0.1"
        :show-tooltip="true"
        :format-tooltip="v => `${Math.round(v * 100)}%`"
      />
      <el-button size="small" link type="primary" @click="resetZoom">重置 100%</el-button>
      <span v-if="snap.activeProjectName" class="project-tag">工程：{{ snap.activeProjectName }}</span>
      <span class="toolbar-hint">经典单线图 · 右键平移 · Ctrl/⌘ + 滚轮缩放</span>
    </div>

    <div
      ref="viewportRef"
      class="mainline-viewport"
      :class="{ 'is-panning': isPanning }"
      @wheel="onWheel"
      @contextmenu.prevent
      @mousedown="onPanMouseDown"
    >
      <div class="mainline-pan-layer" :style="panLayerStyle">
        <svg
          class="mainline-svg"
          :width="renderWidth"
          :height="renderHeight"
          :viewBox="`0 0 ${viewWidth} ${viewHeight}`"
          preserveAspectRatio="xMinYMin meet"
        >
          <!-- 站侧由组态连通递归生成：电网 / 串联断路器 / 母线 / 变压器 / 电表 / 负载 -->
          <g class="station">
            <line
              v-for="(w, wi) in layout.wires"
              :key="`wire-${wi}`"
              class="bus-line"
              :class="{ 'bus-thick': w.thick }"
              :x1="w.x1"
              :y1="w.y1"
              :x2="w.x2"
              :y2="w.y2"
            />

            <template v-if="layout.grid">
              <text :x="layout.gridX + 14" :y="layout.yGrid + 12" class="label-text">{{ layout.grid.label || '电网' }}</text>
              <text :x="layout.gridX + 14" :y="layout.yGrid + 28" class="value-text">
                PCC {{ fmtVolt(snap.pccLineVoltageV) }} / {{ fmtHz(snap.systemFrequencyHz) }}
              </text>
              <text :x="layout.gridX + 14" :y="layout.yGrid + 42" class="value-text muted-text">
                设定 {{ fmtVolt(snap.gridNominalLineVoltageV) }} / {{ fmtHz(snap.gridNominalFrequencyHz) }}
              </text>
            </template>

            <g
              v-for="br in layout.stemBreakers"
              :key="`stem-brk-${br.id}`"
              :class="{ 'breaker-hit': br.isMain }"
              @click="br.isMain && $emit('toggle-main-breaker')"
            >
              <rect
                :x="br.x - 18"
                :y="br.yTop"
                width="36"
                :height="br.yBottom - br.yTop"
                rx="3"
                fill="transparent"
              />
              <BreakerSymbol
                :x="br.x"
                :y="br.y"
                :span="br.yBottom - br.yTop"
                :closed="br.isMain ? snap.mainBreakerClosed : breakerClosed(br.node)"
                :tripped="br.isMain ? snap.mainBreakerTripped : false"
              />
              <text :x="br.x + 22" :y="br.y + 4" class="label-text breaker-label">
                {{ mvTag(br.id) }}{{ br.isMain ? `主断 ${snap.mainBreakerLabel || fmtBreaker(snap.mainBreakerClosed, snap.mainBreakerTripped)}` : br.label }}
              </text>
            </g>

            <!-- 母线联络分段断路器：绑定 EMU 时取运行时遥信，否则取组态静态参数 -->
            <g v-for="br in layout.tieBreakers" :key="`tie-brk-${br.id}`">
              <rect :x="br.x - 18" :y="br.yTop" width="36" :height="br.yBottom - br.yTop" rx="3" fill="transparent" />
              <BreakerSymbol :x="br.x" :y="br.y" :span="br.yBottom - br.yTop" :closed="tieBreakerLive(br).closed" :tripped="tieBreakerLive(br).tripped" />
              <text :x="br.x + 22" :y="br.y + 4" class="label-text breaker-label">
                {{ mvTag(br.id) }}{{ br.label }} {{ tieBreakerLive(br).label }}
              </text>
            </g>

            <!-- 变压器支路串联断路器（母线—变 / 变—母线）：绑定 EMU 时取运行时遥信 -->
            <g v-for="br in layout.branchBreakers" :key="`branch-brk-${br.id}`">
              <rect :x="br.x - 18" :y="br.yTop" width="36" :height="br.yBottom - br.yTop" rx="3" fill="transparent" />
              <BreakerSymbol :x="br.x" :y="br.y" :span="br.yBottom - br.yTop" :closed="tieBreakerLive(br).closed" :tripped="tieBreakerLive(br).tripped" />
              <text :x="br.x + 22" :y="br.y + 4" class="label-text breaker-label">
                {{ mvTag(br.id) }}{{ br.label }} {{ tieBreakerLive(br).label }}
              </text>
            </g>

            <g v-for="bus in layout.buses" :key="`bus-${bus.id}`">
              <template v-if="!bus.omit">
                <line class="bus-line bus-thick" :x1="bus.x1" :y1="bus.y" :x2="bus.x2" :y2="bus.y" />
                <text :x="bus.x1" :y="bus.y - 8" class="label-text">
                  {{ bus.label }}{{ busTelemetry(bus) }}
                </text>
              </template>
            </g>

            <g v-for="(xf, xfIndex) in layout.transformers" :key="`xfmr-${xf.id}`">
              <TransformerSymbol :x="xf.x" :y="xf.y + xf.span / 2" :span="xf.span" :windings="xf.windings || 2" />
              <text
                :x="xf.labelSide === 'left' ? xf.x - 22 : xf.x + 22"
                :y="xf.y + 14"
                :text-anchor="xf.labelSide === 'left' ? 'end' : 'start'"
                class="label-text"
              >
                {{ xf.label }} {{ xf.ratioLabel }}
              </text>
              <text
                :x="xf.labelSide === 'left' ? xf.x - 22 : xf.x + 22"
                :y="xf.y + 30"
                :text-anchor="xf.labelSide === 'left' ? 'end' : 'start'"
                class="value-text"
              >
                {{ xf.kvaLabel || (xfIndex === 0 ? fmtVolt(snap.mainTransformerSecondary?.lineVoltageV) : '') }}
              </text>
            </g>

            <g v-for="m in layout.meters" :key="`meter-${m.id}`">
              <title>{{ meterTooltip(m) }}</title>
              <rect :x="m.x - 32" :y="m.y" width="64" :height="m.h" rx="4" class="meter-box" />
              <text :x="m.x" :y="m.y + 18" text-anchor="middle" class="label-text">{{ m.label }}</text>
              <text :x="m.x" :y="m.y + 34" text-anchor="middle" class="value-text">PT/CT</text>
              <text :x="m.x" :y="m.y + 48" text-anchor="middle" class="value-text">
                P {{ fmtKw(meterLive(m)?.activePowerKw) }}
              </text>
              <text :x="m.x" :y="m.y + 62" text-anchor="middle" class="value-text">
                Q {{ fmtKvar(meterLive(m)?.reactivePowerKvar) }}
              </text>
            </g>

            <g v-for="s in layout.svgs" :key="`svg-sym-${s.id}`">
              <line class="bus-line" :x1="s.x" :y1="s.busY" :x2="s.x" :y2="s.busY + s.stub" />
              <foreignObject
                v-if="snap.svgPresent"
                :x="s.x - (s.cardW || 156) / 2"
                :y="s.busY + s.stub"
                :width="s.cardW || 156"
                :height="s.cardH || 150"
              >
                <SvgStationCard
                  :snap="snap"
                  @svg-run="v => $emit('svg-run', v)"
                  @svg-set-reactive="v => $emit('svg-set-reactive', v)"
                />
              </foreignObject>
              <template v-else>
                <rect :x="s.x - 22" :y="s.busY + s.stub" width="44" height="22" rx="3" fill="#f3fbf6" stroke="#3d9a6a" />
                <text :x="s.x" :y="s.busY + s.stub + 15" text-anchor="middle" class="label-text">{{ s.label }}</text>
              </template>
            </g>

            <g v-for="d in layout.diesels" :key="`diesel-${d.id}`">
              <line v-if="d.busY != null" class="bus-line" :x1="d.x" :y1="d.busY" :x2="d.x" :y2="d.y" />
              <line
                v-if="d.directToSts"
                class="bus-line"
                :x1="d.x + (d.w || 168) / 2"
                :y1="d.targetY"
                :x2="d.targetX"
                :y2="d.targetY"
              />
              <DieselCard
                :card="d"
                :live="dieselLive"
                :x="d.x - (d.w || 168) / 2"
                :y="d.y"
                :w="d.w || 168"
                :h="d.h || 156"
                @diesel-start="$emit('diesel-start')"
                @diesel-stop="$emit('diesel-stop')"
                @diesel-reset="$emit('diesel-reset')"
              />
            </g>

            <g v-for="s in layout.stses" :key="`sts-${s.id}`">
              <StsCard
                :card="s"
                :live="stsBranchOf(s.id)"
                :x="s.x - s.w / 2"
                :y="s.y"
                :w="s.w"
                :h="s.h"
                @sts-transfer="src => $emit('sts-transfer', { branchId: stsBranchOf(s.id)?.branchId, source: src })"
                @sts-open="$emit('sts-open', { branchId: stsBranchOf(s.id)?.branchId })"
                @sts-reset="$emit('sts-reset', { branchId: stsBranchOf(s.id)?.branchId })"
              />
            </g>

            <g v-for="(load, li) in layout.loads" :key="`load-${load.id}`">
              <LoadSymbol :x="load.x" :y="load.busY + load.stub" />
              <template v-if="protectedLoadEntryOf(load)">
                <ProtectedLoadCard
                  :load="load"
                  :entry="protectedLoadEntryOf(load)"
                  :x="load.x"
                  :y="load.busY + load.stub + 54"
                  @sts-load-set-power="p => $emit('sts-load-set-power', p)"
                />
              </template>
              <template v-else>
                <text :x="load.x + 16" :y="load.busY + load.stub + 12" class="label-text">{{ load.label }}</text>
                <text :x="load.x + 16" :y="load.busY + load.stub + 28" class="value-text">
                  P {{ fmtKw(loadActivePower(load, li)) }}
                </text>
                <text :x="load.x + 16" :y="load.busY + load.stub + 42" class="value-text">
                  Q {{ fmtKvar(loadReactivePower(load, li)) }}
                </text>
              </template>
            </g>

            <g v-for="u in layout.unknowns" :key="`unk-${u.id}`">
              <rect :x="u.x - 32" :y="u.y" width="64" :height="u.h" rx="4" class="meter-box" />
              <text :x="u.x" :y="u.y + 28" text-anchor="middle" class="label-text">{{ u.label }}</text>
              <text :x="u.x" :y="u.y + 48" text-anchor="middle" class="value-text">{{ u.node?.templateId }}</text>
            </g>
          </g>

          <!-- 各发电支路：光伏按设备类型图例展开；储能按物理拓扑全量绘制 -->
          <g
            v-for="u in layout.units"
            :key="u.index"
            :transform="`translate(${u.cx}, ${u.originY ?? layout.yBusLv})`"
          >
            <template v-if="u.kind === 'pv'">
              <line class="bus-line" x1="0" y1="0" x2="0" :y2="u.unitBrkTop" />
              <g>
                <rect x="-22" :y="u.unitBrkTop" width="44" :height="u.unitBrkBottom - u.unitBrkTop" rx="3" fill="transparent" />
                <BreakerSymbol :x="0" :y="u.unitBrkMid" :span="u.unitBrkBottom - u.unitBrkTop" :closed="true" :tripped="false" />
                <text x="26" :y="u.unitBrkMid + 4" class="label-text breaker-label">单元断 —</text>
              </g>
              <line class="bus-line" x1="0" :y1="u.unitBrkBottom" x2="0" :y2="u.xfmrCardTop" />
              <PvXfmrCard
                :unit="u"
                :live="pvLive(u)"
                :x="0"
                :y="u.xfmrCardTop"
                :h="u.xfmrCardH"
                @pv-start="n => $emit('pv-start', n)"
                @pv-stop="n => $emit('pv-stop', n)"
                @pv-set-power="p => $emit('pv-set-power', p)"
                @pv-set-reactive="p => $emit('pv-set-reactive', p)"
              />
              <line class="bus-line" x1="0" :y1="u.xfmrCardTop + u.xfmrCardH" x2="0" :y2="u.arraySplitY" />
              <polyline
                class="bus-line"
                :points="`0,${u.arraySplitY} ${-u.channelX},${u.arraySplitY} ${-u.channelX},${u.bmsTop}`"
              />
              <polyline
                class="bus-line"
                :points="`0,${u.arraySplitY} ${u.channelX},${u.arraySplitY} ${u.channelX},${u.bmsTop}`"
              />
              <PvArrayCard
                :group="u.groupA"
                :live="pvArrayLive(u, 'A')"
                :pv-number="(pvLive(u)?.pvNumber) || ((u.pvIndex ?? 0) + 1)"
                :x="-u.channelX"
                :y="u.bmsTop"
                :h="u.bmsH"
                @pv-set-temp="p => $emit('pv-set-temp', p)"
                @pv-set-angle="p => $emit('pv-set-angle', p)"
                @pv-set-albedo="p => $emit('pv-set-albedo', p)"
              />
              <PvArrayCard
                :group="u.groupB"
                :live="pvArrayLive(u, 'B')"
                :pv-number="(pvLive(u)?.pvNumber) || ((u.pvIndex ?? 0) + 1)"
                :x="u.channelX"
                :y="u.bmsTop"
                :h="u.bmsH"
                @pv-set-temp="p => $emit('pv-set-temp', p)"
                @pv-set-angle="p => $emit('pv-set-angle', p)"
                @pv-set-albedo="p => $emit('pv-set-albedo', p)"
              />
            </template>
            <template v-else>
              <!-- 储能支路：（绑定断路器 →）PCS → 直流母线 → BMS；命中运行时通道时渲染实时数据+控制卡片，否则回退静态参数卡 -->
              <template v-if="u.unitBreakerNode && !u.unitBreakerOnBus && !u.unitBreakerOnXfmr">
                <rect x="-22" :y="u.brkTop" width="44" :height="u.brkBottom - u.brkTop" rx="3" fill="transparent" />
                <BreakerSymbol :x="0" :y="u.brkMid" :span="u.brkBottom - u.brkTop" :closed="emuBreakerLive(u).closed" :tripped="emuBreakerLive(u).tripped" />
                <text x="24" :y="u.brkMid + 4" class="label-text breaker-label">
                  {{ mvTag(u.unitBreakerNode.id) }}{{ u.unitBreakerNode.label || '断路器' }} {{ emuBreakerLive(u).label }}
                </text>
              </template>
              <template v-for="c in u.cards" :key="`card-${c.id}`">
                <PcsCard
                  v-if="c.tone === 'pcs' && pcsChannelOf(c, u)"
                  :channel="pcsChannelOf(c, u)"
                  :card="c"
                  :x="c.x"
                  :y="c.y"
                  :h="c.h"
                  @pcs-start="n => $emit('pcs-start', n)"
                  @pcs-stop="n => $emit('pcs-stop', n)"
                  @pcs-set-power="p => $emit('pcs-set-power', p)"
                  @pcs-set-reactive="p => $emit('pcs-set-reactive', p)"
                />
                <BmsCard
                  v-else-if="c.tone === 'bms' && bmsChannelOf(c, u)"
                  :channel="bmsChannelOf(c, u)"
                  :card="c"
                  :x="c.x"
                  :y="c.y"
                  :h="c.h"
                  @bms-power-on="n => $emit('bms-power-on', n)"
                  @bms-power-off="n => $emit('bms-power-off', n)"
                  @bms-fault-clear="n => $emit('bms-fault-clear', n)"
                  @bms-set-soc="p => $emit('bms-set-soc', p)"
                />
                <PvChainPcsCard
                  v-else-if="c.tone === 'pvPcs'"
                  :card="c"
                  :live="pvInverterLive(u, c)"
                  :pv-number="pvLive(u)?.pvNumber || (Number.isInteger(u.pvIndex) && u.pvIndex >= 0 ? u.pvIndex + 1 : 0)"
                  :x="c.x"
                  :y="c.y"
                  :h="c.h"
                  @pv-pcs-set-power="p => $emit('pv-pcs-set-power', p)"
                  @pv-pcs-set-reactive="p => $emit('pv-pcs-set-reactive', p)"
                  @pv-pcs-start="n => $emit('pv-pcs-start', n)"
                  @pv-pcs-stop="n => $emit('pv-pcs-stop', n)"
                />
                <PvChainArrayCard
                  v-else-if="c.tone === 'pvArray'"
                  :card="c"
                  :live="pvArrayLive(u, c.side)"
                  :inverter-live="pvInverterLive(u, c)"
                  :pv-number="pvLive(u)?.pvNumber || (Number.isInteger(u.pvIndex) && u.pvIndex >= 0 ? u.pvIndex + 1 : 0)"
                  :x="c.x"
                  :y="c.y"
                  :h="c.h"
                  @pv-set-max="p => $emit('pv-set-max', p)"
                  @pv-clear-max="n => $emit('pv-clear-max', n)"
                  @pv-set-temp="p => $emit('pv-set-temp', p)"
                  @pv-set-angle="p => $emit('pv-set-angle', p)"
                />
                <g v-else :transform="`translate(${c.x}, 0)`">
                  <foreignObject :x="-c.w / 2" :y="c.y" :width="c.w" :height="c.h">
                    <div
                      xmlns="http://www.w3.org/1999/xhtml"
                      :class="['svg-device-box', c.tone === 'bms' ? 'bms-box' : 'pcs-box']"
                    >
                      <div class="box-title" :title="c.title">
                        {{ c.title }}
                        <span v-if="c.deviceName && c.deviceName !== c.title" class="box-title-meta">
                          {{ c.deviceName }}
                        </span>
                      </div>
                      <div v-for="(ln, li) in c.lines" :key="li" class="box-line">{{ ln }}</div>
                      <div class="box-line muted">运行时未加载</div>
                    </div>
                  </foreignObject>
                </g>
              </template>
              <text
                v-for="(lb, lbi) in u.labels"
                :key="`unit-lb-${lbi}`"
                :x="lb.x"
                :y="lb.y"
                class="label-text"
              >{{ lb.text }}</text>
            </template>
          </g>
        </svg>
      </div>
    </div>

    <div v-if="blackStartChips.length" class="mainline-blackstart">
      <span class="footer-label">黑启动</span>
      <span
        v-for="chip in blackStartChips"
        :key="chip.pcs"
        class="bs-chip"
        :class="chipStatusClass(chip.status)"
      >PCS{{ chip.pcs }} {{ chip.status }}</span>
    </div>
    <div class="mainline-legend">
      <span><i class="legend-line legend-closed" />合闸</span>
      <span><i class="legend-line legend-open" />分闸/跳闸</span>
      <span>经典单线图图例</span>
      <span>结构随组态工程自动适配</span>
      <span>储能设备按物理拓扑全量绘制</span>
    </div>
  </div>
</template>

<script setup>
import { computed, onBeforeUnmount, reactive, ref } from 'vue'
import { buildTopologyMainLineLayout } from './topology/topologyMainLineLayout.js'
import { mvBreakerCodeMap, protocolBreakerClosed } from './topology/mvBreakerLive.js'
import SvgStationCard from './SvgStationCard.vue'
import { TransformerSymbol, LoadSymbol, BreakerSymbol } from './mainline/MainLineSymbols.js'
import { createPvCards } from './mainline/PvCards.js'
import { createStorageCards } from './mainline/StorageCards.js'
import { createMicrogridCards } from './mainline/MicrogridCards.js'

const MIN_ZOOM = 0.5
const MAX_ZOOM = 10
const DEFAULT_ZOOM = 1
const ZOOM_STEP = 0.1
const BOX_W = 132
const XFMR_BOX_W = 168

/** 主接线设备卡片标题：优先组态「显示名称」(node.label)，参数名称(node.name) 仅作副标题避免重复。 */
function deviceHeadingParts(card, fallback) {
  const displayName = String(card?.displayName ?? '').trim()
  const deviceName = String(card?.deviceName ?? '').trim()
  return {
    primary: displayName || deviceName || fallback,
    meta: displayName && deviceName && deviceName !== displayName ? deviceName : ''
  }
}

function pvConfigLayoutText(modulesPerString, stringCount, inverterCount) {
  const rows = Number(modulesPerString)
  const strings = Number(stringCount)
  const inv = Number(inverterCount)
  if (!(rows > 0 && strings > 0 && inv > 0)) return ''
  return `${rows}×${strings}×${inv}`
}

const props = defineProps({
  snap: { type: Object, required: true }
})
const mvCodes = computed(() => mvBreakerCodeMap(props.snap.topology?.nodes))
function mvTag(id) {
  const code = id ? mvCodes.value[id] : ''
  return code ? `${code} ` : ''
}
defineEmits([
  'toggle-main-breaker',
  'pv-start',
  'pv-stop',
  'pv-set-power',
  'pv-set-reactive',
  'pv-set-temp',
  'pv-set-angle',
  'pv-set-albedo',
  'pv-set-max',
  'pv-clear-max',
  'pv-pcs-set-power',
  'pv-pcs-set-reactive',
  'pv-pcs-start',
  'pv-pcs-stop',
  'pcs-start',
  'pcs-stop',
  'pcs-set-power',
  'pcs-set-reactive',
  'bms-power-on',
  'bms-power-off',
  'bms-fault-clear',
  'bms-set-soc',
  'svg-run',
  'svg-set-reactive',
  'sts-transfer',
  'sts-open',
  'sts-reset',
  'sts-load-set-power',
  'diesel-start',
  'diesel-stop',
  'diesel-reset'
])

const zoom = ref(DEFAULT_ZOOM)
const viewportRef = ref(null)
const panX = ref(0)
const panY = ref(0)
const isPanning = ref(false)
let panDragStart = { x: 0, y: 0, panX: 0, panY: 0 }

const layout = computed(() => {
  const l = buildTopologyMainLineLayout(props.snap.topology)
  return {
    ...l,
    wires: l.wires || [],
    buses: l.buses || [],
    transformers: l.transformers || l.stationXfmrs || [],
    meters: l.meters || [],
    loads: l.loads || [],
    svgs: l.svgs || [],
    diesels: l.diesels || [],
    stses: l.stses || [],
    unknowns: l.unknowns || [],
    stemBreakers: l.stemBreakers || [],
    tieBreakers: l.tieBreakers || [],
    branchBreakers: l.branchBreakers || []
  }
})

const zoomPercent = computed(() => Math.round(zoom.value * 100))
const panLayerStyle = computed(() => ({
  transform: `translate(${panX.value}px, ${panY.value}px)`
}))
const viewWidth = computed(() => layout.value.width || 720)
const viewHeight = computed(() => layout.value.height || 320)
const renderWidth = computed(() => Math.round(viewWidth.value * zoom.value))
const renderHeight = computed(() => Math.round(viewHeight.value * zoom.value))

function clampZoom(v) {
  return Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, +v.toFixed(2)))
}
function zoomIn() { zoom.value = clampZoom(zoom.value + ZOOM_STEP) }
function zoomOut() { zoom.value = clampZoom(zoom.value - ZOOM_STEP) }
function resetZoom() {
  zoom.value = DEFAULT_ZOOM
  panX.value = 0
  panY.value = 0
}
/** 普通滚轮交给页面滚动；按住 Ctrl/⌘ 才缩放接线图 */
function onWheel(e) {
  if (!e.ctrlKey && !e.metaKey) return
  e.preventDefault()
  zoom.value = clampZoom(zoom.value + (e.deltaY > 0 ? -ZOOM_STEP : ZOOM_STEP))
}
function onPanMouseMove(e) {
  if (!isPanning.value) return
  panX.value = panDragStart.panX + (e.clientX - panDragStart.x)
  panY.value = panDragStart.panY + (e.clientY - panDragStart.y)
}
function stopPanning() {
  if (!isPanning.value) return
  isPanning.value = false
  window.removeEventListener('mousemove', onPanMouseMove)
  window.removeEventListener('mouseup', onPanMouseUp)
}
function onPanMouseUp() { stopPanning() }
function onPanMouseDown(e) {
  if (e.button !== 2) return
  e.preventDefault()
  isPanning.value = true
  panDragStart = { x: e.clientX, y: e.clientY, panX: panX.value, panY: panY.value }
  window.addEventListener('mousemove', onPanMouseMove)
  window.addEventListener('mouseup', onPanMouseUp)
}
onBeforeUnmount(() => stopPanning())

const blackStartChips = computed(() => {
  const summary = props.snap.blackStartSummary
  if (!summary) return []
  return summary.split(/\s{2,}/).filter(Boolean).map(part => {
    const m = part.match(/^PCS(\d+):(.+)$/)
    return m ? { pcs: m[1], status: m[2] } : { pcs: part, status: '' }
  })
})
function chipStatusClass(status) {
  if (!status || status === '关') return 'bs-off'
  if (status.includes('运行') || status === '开' || status === '运') return 'bs-on'
  return 'bs-partial'
}

function fmtVolt(v) {
  if (v == null) return '—'
  return v >= 1000 ? `${(v / 1000).toFixed(1)} kV` : `${(v || 0).toFixed(1)} V`
}
function fmtHz(v) { return v == null ? '—' : `${Number(v).toFixed(2)} Hz` }
function fmtKw(v) { return v == null ? '—' : `${Number(v).toFixed(1)} kW` }
function fmtKvar(v) { return v == null ? '—' : `${Number(v).toFixed(1)} kvar` }
function meterLive(m) {
  const list = props.snap?.meters || []
  if (!m) return null
  return list.find(x => x.nodeId === m.id) || null
}
function meterTooltip(m) {
  const live = meterLive(m)
  const name = live?.name || m?.label || '电表'
  if (!live) return `${name} · 尚无采样数据`
  return `${name} · 取样 ${live.sourceBusId || '—'} · 线电压 ${fmtVolt(live.lineVoltageV)} · 电流 ${Number(live.lineCurrentA || 0).toFixed(1)} A · P ${fmtKw(live.activePowerKw)} · Q ${fmtKvar(live.reactivePowerKvar)} · PF ${Number(live.powerFactor || 0).toFixed(3)} · ${fmtHz(live.frequencyHz)}`
}
const DG_STATE_LABELS = ['停机', '启动中', '待并网', '并网发电', '减载停机', '冷却中', '故障锁存', '孤岛建压', '孤岛带载']
const DG_ALARM_LABELS = [
  [1, '启动超时'], [2, '同期超时'], [4, '过载'], [8, '逆功率'],
  [16, '失网分闸'], [32, '紧急停机'], [64, '低油压'], [128, '冷却液高温'],
  [256, '超速'], [512, '过压'], [1024, '欠压'], [2048, '过频'],
  [4096, '欠频'], [8192, '过流'], [16384, '断路器故障'], [32768, '燃油液位低']
]
const STS_RUN_LABELS = ['开断', 'A 路供电', 'B 路供电', '故障锁存']
const STS_MODE_LABELS = {
  AConnected: 'A路带载',
  BConnected: 'B路带载',
  LocalGridForming: '本地构网',
  DeEnergized: '失电'
}
/** 组态 STS 卡片 ↔ 运行时支路：按转换器写入的拓扑节点 Id 匹配。 */
function stsBranchOf(nodeId) {
  if (!nodeId) return null
  return (props.snap?.stsBranches || []).find(b => b.topologyNodeId === nodeId) || null
}
const dieselLive = computed(() => props.snap?.dieselGenerator || null)
function dgAlarmCompact(bits) {
  const value = Number(bits || 0)
  if (!value) return ''
  return DG_ALARM_LABELS.filter(([bit]) => value & bit).map(([, label]) => label).join('、')
}
/** STS 受保护输出网络下的负载、储能与光伏资产实时索引（按组态节点 Id 匹配）。 */
const protectedAssetsMap = computed(() => {
  const loads = new Map()
  const storages = new Map()
  const pvs = new Map()
  for (const b of props.snap?.stsBranches || []) {
    const net = b?.snapshot?.protectedOutput
    if (!net) continue
    for (const l of net.loads || []) {
      if (l?.id) loads.set(l.id, { branchId: b.branchId, load: l })
    }
    for (const s of net.storages || []) {
      if (s?.id) storages.set(s.id, { branchId: b.branchId, storage: s, net })
    }
    for (const p of net.pvUnits || []) {
      if (p?.id) pvs.set(p.id, { branchId: b.branchId, pv: p, net })
    }
  }
  return { loads, storages, pvs }
})
function protectedLoadEntryOf(load) {
  if (!load?.id) return null
  return protectedAssetsMap.value.loads.get(load.id) || null
}
function protectedPvEntryOf(u, card) {
  const map = protectedAssetsMap.value.pvs
  if (!map.size) return null
  const cardNodeId = String(card?.id || '').replace(/^pv-pcs-/, '')
  if (cardNodeId && map.has(cardNodeId)) return map.get(cardNodeId)
  const firstPcsId = u?.pcsNodes?.[0]?.id
  if (firstPcsId && map.has(firstPcsId)) return map.get(firstPcsId)
  const pvuId = u?.pcsNodes?.[0]?.parameters?.pvuId
  if (pvuId && map.has(pvuId)) return map.get(pvuId)
  return null
}
function pvLive(u) {
  const entry = protectedPvEntryOf(u, null)
  if (entry) return { ...entry.pv, stsBranchId: entry.branchId, stsAssetId: entry.pv.id }
  const list = props.snap.pvUnits || []
  const idx = u?.pvIndex
  if (Number.isInteger(idx) && idx >= 0 && list[idx]) return list[idx]
  return list.find(p => p.pvNumber === (idx + 1)) || null
}
function pvInverterLive(u, card) {
  const entry = protectedPvEntryOf(u, card)
  if (entry) return { ...entry.pv, stsBranchId: entry.branchId, stsAssetId: entry.pv.id }
  const list = pvLive(u)?.inverters || []
  const idx = card?.inverterIndex
  if (Number.isInteger(idx) && list[idx]) return list[idx]
  return null
}
function pvArrayLive(u, side) {
  const live = pvLive(u) || {}
  return side === 'B' ? (live.arrayB || live.arrayA || null) : (live.arrayA || null)
}
const capPanels = reactive({})
function capPanel(pvNumber, inverterIndex, inverterLive) {
  const key = `${pvNumber || 0}:${inverterIndex ?? 0}`
  const enabled = !!inverterLive?.dischargeCapEnabled
  let panel = capPanels[key]
  if (!panel) {
    panel = {
      open: enabled,
      draft: enabled && inverterLive?.dischargeCapKw != null ? String(inverterLive.dischargeCapKw) : '',
      seen: enabled
    }
    capPanels[key] = panel
  } else if (panel.seen !== enabled) {
    panel.seen = enabled
    panel.open = enabled
    if (enabled && inverterLive?.dischargeCapKw != null)
      panel.draft = String(inverterLive.dischargeCapKw)
  }
  return panel
}
/** 运行时通道索引：卡片编号 N ↔ channel.pcsNumber / compartmentNumber == N */
const runtimeChannelMaps = computed(() => {
  const pcsMap = new Map()
  const bmsMap = new Map()
  for (const u of props.snap.units || []) {
    for (const ch of u.channels || []) {
      if (!ch) continue
      if (ch.pcsNumber != null) pcsMap.set(ch.pcsNumber, ch)
      if (ch.compartmentNumber != null) bmsMap.set(ch.compartmentNumber, ch)
    }
  }
  return { pcsMap, bmsMap }
})
function protectedStorageEntryOf(card, u) {
  const map = protectedAssetsMap.value.storages
  if (!map.size) return null
  const cardNodeId = String(card?.id || '').replace(/^pcs-/, '')
  if (cardNodeId && map.has(cardNodeId)) return map.get(cardNodeId)
  const firstPcsId = u?.pcsNodes?.[0]?.id
  if (firstPcsId && map.has(firstPcsId)) return map.get(firstPcsId)
  return null
}
function pcsChannelOf(card, u) {
  const entry = protectedStorageEntryOf(card, u)
  if (!entry) return runtimeChannelMaps.value.pcsMap.get(card?.num) || null
  const s = entry.storage
  const net = entry.net
  const actP = (Number(s.dischargePowerKw) || 0) - (Number(s.chargePowerKw) || 0)
  const targetP = s.targetActivePowerKw != null ? Number(s.targetActivePowerKw) : actP
  const targetQ = Number(s.targetReactivePowerKvar) || 0
  return {
    stsBranchId: entry.branchId,
    stsAssetId: s.id,
    pcsNumber: card?.num ?? 1,
    slotInUnit: 0,
    pcsDeviceState: !s.running ? '状态:停机' : (s.gridFormingActive ? '状态:构网运行' : '状态:并网运行'),
    pcsStartStop: `启停:${s.running ? '运行' : '停机'}`,
    pcsTargetP: s.targetActivePowerKw != null ? `P设:${targetP.toFixed(1)} kW` : 'P设:自动平衡',
    pcsActualP: `P实:${actP.toFixed(1)} kW`,
    pcsTargetQ: `Q设:${targetQ.toFixed(1)} kvar`,
    pcsActualQ: `Q实:${targetQ.toFixed(1)} kvar`,
    pcsGridMode: s.gridFormingActive ? '构网' : (net?.outputBusEnergized ? '并网' : '失电'),
    pcsBlackStart: s.gridFormingEnabled ? '构网:允许' : '构网:禁止',
    targetActivePowerKw: targetP,
    targetReactivePowerKvar: targetQ
  }
}
function bmsChannelOf(card, u) {
  const entry = protectedStorageEntryOf(null, u)
  if (!entry) return runtimeChannelMaps.value.bmsMap.get(card?.num) || null
  const s = entry.storage
  const socPct = Number(s.soc || 0) * 100
  const actP = (Number(s.dischargePowerKw) || 0) - (Number(s.chargePowerKw) || 0)
  return {
    stsBranchId: entry.branchId,
    stsAssetId: s.id,
    compartmentNumber: card?.num ?? 1,
    socPercent: socPct,
    bmsCompact: `SOC ${socPct.toFixed(1)}% · ${Number(s.energyKwh || 0).toFixed(1)} kWh`,
    bmsRunStatus: !s.running ? '运行:停机' : (actP > 0.05 ? '运行:放电' : actP < -0.05 ? '运行:充电' : '运行:待机'),
    bmsEnergy: `额定 ${Number(s.ratedEnergyKwh || 0).toFixed(1)} kWh`,
    gridConnect: entry.net?.outputBusEnergized ? '带电' : '失电'
  }
}
/** 储能支路绑定断路器的运行时状态：优先同索引运行时单元，未命中回落组态静态参数 */
function emuBreakerLive(u) {
  const idx = u.unitIndex ?? u.index
  const live = (props.snap.units || []).find(x => x.unitIndex === idx)
    || (props.snap.units || [])[idx]
  if (live) {
    return {
      closed: !!live.unitBreakerClosed,
      tripped: !!live.unitBreakerTripped,
      label: live.unitBreakerLabel || fmtBreaker(live.unitBreakerClosed, live.unitBreakerTripped)
    }
  }
  const closed = breakerClosed(u.unitBreakerNode)
  return { closed, tripped: false, label: fmtBreaker(closed, false) }
}
/** 母线分段断路器状态：绑定了 EMU 时取该运行时单元的实时遥信，否则回落组态静态参数 */
function tieBreakerLive(br) {
  const override = br.unitIndex == null ? protocolBreakerClosed(props.snap, br.id) : null
  if (override != null) {
    return { closed: override, tripped: false, label: fmtBreaker(override, false) }
  }
  const live = br.unitIndex != null
    ? (props.snap.units || []).find(x => x.unitIndex === br.unitIndex)
    : null
  if (live) {
    return {
      closed: !!live.unitBreakerClosed,
      tripped: !!live.unitBreakerTripped,
      label: live.unitBreakerLabel || fmtBreaker(live.unitBreakerClosed, live.unitBreakerTripped)
    }
  }
  return { closed: br.closed, tripped: br.tripped, label: fmtBreaker(br.closed, br.tripped) }
}
function fmtBreaker(closed, tripped) { return tripped ? '跳闸' : closed ? '合' : '分' }
function breakerClosed(node) {
  const override = protocolBreakerClosed(props.snap, node?.id)
  if (override != null) return override
  const v = node?.parameters?.closed
  return v === true || v === 'true' || v === 1
}
function loadActivePower(load, index) {
  if (index === 0) return props.snap.loadActivePowerKw
  const p = Number(load?.node?.parameters?.activePowerKw)
  return Number.isFinite(p) ? p : null
}
function loadReactivePower(load, index) {
  if (index === 0) return props.snap.loadReactivePowerKvar
  const q = Number(load?.node?.parameters?.reactivePowerKvar)
  return Number.isFinite(q) ? q : null
}
function busTelemetry(bus) {
  const sections = props.snap.stationSections || []
  if (bus?.id && sections.length) {
    const sec = sections.find(s => s.topologyBusId === bus.id)
    if (sec) {
      const sv = Number(sec.busVoltageV || sec.secondaryVoltageV || 0)
      const t = fmtVolt(sv)
      return t === '—' ? '' : ` · ${t}`
    }
  }
  const v = Number(bus?.voltage || 0)
  if (v >= 100000) {
    const t = fmtVolt(props.snap.pccLineVoltageV)
    return t === '—' ? '' : ` · ${t}`
  }
  if (v >= 1000 && v <= 40000) {
    const t = fmtVolt(props.snap.stationBus35LineVoltageV)
    return t === '—' ? '' : ` · ${t}`
  }
  return ''
}
const powerDrafts = reactive({})
function draftKey(ch, kind) {
  const deviceType = ch?.pvNumber != null ? 'pv' : 'pcs'
  return `${deviceType}-${kind}-${ch?.pvNumber ?? ch?.pcsNumber ?? ch?.compartmentNumber ?? ''}-${ch?.side ?? ''}`
}
function getDraft(ch, kind, fallback) {
  const key = draftKey(ch, kind)
  if (powerDrafts[key] === undefined) powerDrafts[key] = String(Number(fallback ?? 0).toFixed(1))
  return powerDrafts[key]
}
function setDraft(ch, kind, value) { powerDrafts[draftKey(ch, kind)] = value }

const { PvXfmrCard, PvArrayCard, PvChainPcsCard, PvChainArrayCard } = createPvCards({
  boxW: BOX_W,
  xfmrBoxW: XFMR_BOX_W,
  getDraft,
  setDraft,
  capPanel,
  pvConfigLayoutText
})

const { PcsCard, BmsCard } = createStorageCards({
  boxW: BOX_W,
  getDraft,
  setDraft,
  deviceHeadingParts
})

const { ProtectedLoadCard, StsCard, DieselCard } = createMicrogridCards({
  boxW: BOX_W,
  getDraft,
  setDraft,
  fmtVolt,
  fmtHz,
  fmtKw,
  fmtKvar,
  dgAlarmCompact,
  stsRunLabels: STS_RUN_LABELS,
  stsModeLabels: STS_MODE_LABELS,
  dgStateLabels: DG_STATE_LABELS
})
</script>

<style scoped>
.mainline-zoom-root { width: 100%; }
.mainline-toolbar {
  display: flex; align-items: center; gap: 12px; flex-wrap: wrap;
  margin-bottom: 8px; padding: 4px 0;
}
.zoom-slider { width: 140px; margin: 0 4px; }
.zoom-label { min-width: 52px; font-variant-numeric: tabular-nums; }
.project-tag {
  font-size: 12px; color: #409eff; background: #ecf5ff;
  border: 1px solid #d9ecff; border-radius: 4px; padding: 2px 8px;
}
.toolbar-hint { font-size: 12px; color: #909399; margin-left: auto; }
.mainline-viewport {
  overflow: hidden; width: 100%; height: min(78vh, 860px);
  border: 1px solid #ebeef5; border-radius: 6px; background: #fafbfc;
  position: relative; touch-action: none;
}
.mainline-viewport.is-panning { cursor: grabbing; user-select: none; }
.mainline-pan-layer { position: absolute; left: 0; top: 0; will-change: transform; }
.mainline-svg { display: block; flex-shrink: 0; }
.breaker-hit { cursor: pointer; }
.breaker-hit:hover .breaker-label { fill: #1e6abc; font-weight: 600; }
.breaker-label { font-size: 11px; }
.label-text { font-size: 11px; fill: #303133; }
.value-text { font-size: 10px; fill: #606266; }
.muted-text { fill: #909399; }
.bus-line { stroke: #000; stroke-width: 2; fill: none; }
.bus-thick { stroke-width: 3.5; }
.meter-box { fill: #f5eef8; stroke: #8e44ad; stroke-width: 1.5; }
.mainline-blackstart {
  display: flex; flex-wrap: wrap; align-items: center; gap: 6px 8px;
  margin-top: 8px; padding: 8px 10px; border: 1px solid #ebeef5;
  border-radius: 6px; background: #fafbfc;
}
.footer-label { font-size: 12px; font-weight: 600; color: #606266; margin-right: 2px; }
.bs-chip {
  font-size: 11px; line-height: 1.2; padding: 2px 8px; border-radius: 10px;
  border: 1px solid #dcdfe6; background: #fff; color: #606266; white-space: nowrap;
}
.bs-chip.bs-on { border-color: #b3e19d; background: #f0f9eb; color: #529b2e; }
.bs-chip.bs-partial { border-color: #f3d19e; background: #fdf6ec; color: #b88230; }
.bs-chip.bs-off { border-color: #e4e7ed; background: #f4f4f5; color: #909399; }
.mainline-legend {
  display: flex; flex-wrap: wrap; align-items: center; gap: 6px 14px;
  margin-top: 6px; font-size: 11px; color: #909399;
}
.mainline-legend .legend-line {
  display: inline-block; width: 18px; height: 0; margin-right: 4px;
  vertical-align: middle; border-top-width: 2px; border-top-style: solid;
}
.mainline-legend .legend-closed { border-top-color: #67c23a; }
.mainline-legend .legend-open { border-top-color: #f56c6c; border-top-style: dashed; }
</style>

<style>
.svg-device-box {
  font-size: 10px; line-height: 1.4; padding: 5px 6px; border-radius: 4px;
  box-sizing: border-box; word-break: break-word; height: 100%;
  display: flex; flex-direction: column;
}
.svg-device-box.pcs-box { background: #eef5ff; border: 1px solid #1e6abc; color: #303133; }
.svg-device-box.bms-box { background: #fff7e6; border: 1px solid #e6a23c; color: #303133; }
.svg-device-box.pv-array-box {
  background: #fffbeb; border: 1px solid #e6a817; color: #303133;
  padding: 3px 5px; font-size: 10px; line-height: 1.2;
  height: auto;
}
.svg-device-box.pv-array-box .box-title { margin-bottom: 1px; white-space: nowrap; }
.svg-device-box.pv-array-box .box-title-meta { font-weight: 500; color: #606266; }
.svg-device-box.pv-array-box .box-line { margin-bottom: 0; line-height: 1.2; white-space: nowrap; }
.svg-device-box.pv-array-box .box-controls { margin-top: 2px; padding-top: 0; }
.svg-device-box.pv-array-box .power-row { margin-top: 2px; height: 16px; }
.svg-device-box.pv-array-box .power-input { height: 16px; padding: 0 3px; }
.svg-device-box.pv-array-box .act-btn { height: 16px; padding: 0 4px; line-height: 14px; }
.svg-device-box.pv-array-box .cap-switch { margin: 0 4px 0 0; vertical-align: middle; }
.svg-device-box.pv-array-box .cap-reserve { visibility: hidden; }
.svg-device-box.pv-array-box .climate-locked { color: #c0c4cc; }
.svg-device-box.pv-array-box .climate-locked .power-input,
.svg-device-box.pv-array-box .climate-locked .act-btn {
  color: #c0c4cc;
  background: #f5f7fa;
  border-color: #e4e7ed;
  cursor: not-allowed;
}
.svg-device-box.pv-xfmr-box {
  background: #f3faf3; border: 1px solid #529b2e; color: #303133;
  padding: 3px 5px; font-size: 10px; line-height: 1.2;
  height: auto;
}
.svg-device-box.pv-xfmr-box .box-title { margin-bottom: 1px; }
.svg-device-box.pv-xfmr-box .box-line { margin-bottom: 0; line-height: 1.2; }
.svg-device-box.pv-xfmr-box .box-controls { margin-top: 3px; padding-top: 0; }
.svg-device-box.pv-xfmr-box .power-row { margin-top: 3px; height: 18px; }
.svg-device-box.pv-xfmr-box .power-input { height: 18px; padding: 0 3px; }
.svg-device-box.pv-xfmr-box .act-btn { height: 18px; padding: 0 4px; line-height: 16px; }
.svg-device-box.pv-xfmr-box .box-actions { margin-top: 3px; }
.svg-device-box.svg-station-box {
  background: #f3fbf6; border: 1px solid #3d9a6a; color: #303133;
  padding: 3px 5px; font-size: 10px; line-height: 1.2;
  height: auto;
}
.svg-device-box.svg-station-box .box-title { margin-bottom: 1px; white-space: nowrap; }
.svg-device-box.svg-station-box .box-title-meta { font-weight: 500; color: #606266; }
.svg-device-box.svg-station-box .box-line { margin-bottom: 0; line-height: 1.2; }
.svg-device-box.svg-station-box .box-controls { margin-top: 3px; padding-top: 0; }
.svg-device-box.svg-station-box .power-row { margin-top: 3px; height: 18px; }
.svg-device-box.svg-station-box .power-input { height: 18px; padding: 0 3px; }
.svg-device-box.svg-station-box .act-btn { height: 18px; padding: 0 4px; line-height: 16px; }
.svg-device-box.svg-station-box .box-actions { margin-top: 3px; }
.svg-device-box.sts-box {
  background: #f6f2fb; border: 1px solid #6c4bb6; color: #303133;
}
.svg-device-box.sts-box .box-title { color: #4c3a86; }
.svg-device-box.diesel-box {
  background: #fff5f2; border: 1px solid #b03a2e; color: #303133;
}
.svg-device-box.diesel-box .box-title { color: #8c3a2e; }
.svg-device-box.load-box {
  background: #fef6f6; border: 1px solid #c0392b; color: #303133;
}
.svg-device-box.load-box .box-title { color: #922b21; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.svg-device-box .box-title-flex {
  display: flex; align-items: center; justify-content: space-between; gap: 4px;
}
.svg-device-box .box-title-main {
  min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.svg-device-box .state-badge {
  flex: 0 0 auto; font-size: 9px; font-weight: 600; line-height: 1.2;
  padding: 1px 4px; border-radius: 3px; white-space: nowrap;
}
.svg-device-box .state-badge.badge-on {
  background: #f0f9eb; color: #529b2e; border: 1px solid #b3e19d;
}
.svg-device-box .state-badge.badge-off {
  background: #f4f4f5; color: #606266; border: 1px solid #dcdfe6;
}
.svg-device-box .state-badge.badge-fault {
  background: #fef0f0; color: #f56c6c; border: 1px solid #fbc4c4;
}
.svg-device-box.sts-box .box-line,
.svg-device-box.diesel-box .box-line {
  white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
}
.svg-device-box .box-line.line-active { color: #4c3a86; font-weight: 600; }
.svg-device-box .box-line.line-danger { color: #f56c6c; font-weight: 600; }
.svg-device-box .act-btn.act-active {
  background: #f0f9eb; border-color: #67c23a; color: #529b2e; font-weight: 600;
}
.svg-device-box .box-title { font-weight: 700; margin-bottom: 3px; color: #1e3a5f; }
.svg-device-box.pcs-box .box-title,
.svg-device-box.bms-box .box-title { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.svg-device-box.pcs-box .box-title-meta,
.svg-device-box.bms-box .box-title-meta { font-weight: 500; color: #606266; font-size: 10px; }
.svg-device-box .box-line { white-space: normal; overflow: visible; margin-bottom: 1px; }
.svg-device-box .box-line.muted { color: #909399; }
.svg-device-box .box-actions { display: flex; gap: 4px; margin-top: 4px; }
.svg-device-box .box-controls { margin-top: auto; padding-top: 4px; }
.svg-device-box .act-btn {
  flex: 1; font-size: 10px; line-height: 1.2; padding: 2px 0; border-radius: 3px;
  border: 1px solid #c0c4cc; background: #fff; cursor: pointer; color: #303133;
}
.svg-device-box .act-btn:hover { border-color: #409eff; color: #409eff; }
.svg-device-box .act-btn.act-on:hover { border-color: #67c23a; color: #67c23a; }
.svg-device-box .act-btn.act-off:hover { border-color: #e6a23c; color: #e6a23c; }
.svg-device-box .act-btn.act-clear { flex: 1; }
.svg-device-box .act-btn.act-clear:hover { border-color: #f56c6c; color: #f56c6c; }
.svg-device-box .power-row { display: flex; align-items: center; gap: 3px; margin-top: 4px; }
.svg-device-box .power-label { font-size: 9px; color: #606266; white-space: nowrap; }
.svg-device-box .power-input {
  flex: 1; min-width: 0; font-size: 10px; padding: 1px 3px;
  border: 1px solid #c0c4cc; border-radius: 3px; box-sizing: border-box;
}
.svg-device-box .act-btn.act-set { flex: 0 0 auto; min-width: 32px; padding: 2px 4px; }
.svg-device-box .act-btn.act-set:hover { border-color: #409eff; color: #409eff; }
</style>
