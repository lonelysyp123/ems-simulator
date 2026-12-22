<template>
  <div class="diesel-page">
    <div class="card">
      <p class="card-title">柴发机组</p>
      <p class="hint">
        单台 35 kV 并网柴发。默认并网时需主断合闸、母线带电且同期满足才合闸。启用孤岛模式后，
        主断已分且失电确认时会自动建压转孤岛带载，按优先级投切岛侧负荷；不会自动起动柴发。
        对外提供 simDg1 Modbus TCP 从站（默认端口 2401）。
      </p>

      <el-alert
        v-if="!configured"
        title="当前工程未配置柴发。可在组态编辑中从「电源」分类拖入「柴发机组（35 kV 并网）」并应用到仿真。"
        type="info"
        :closable="false"
        show-icon
      />

      <template v-else-if="snap">
        <el-descriptions :column="3" border size="small" style="margin-top: 12px">
          <el-descriptions-item label="名称">{{ snap.name || '柴发1' }}</el-descriptions-item>
          <el-descriptions-item label="运行状态">
            <el-tag :type="stateTagType(snap.runState)" size="small">{{ stateLabel(snap.runState) }}</el-tag>
          </el-descriptions-item>
          <el-descriptions-item label="发动机运行">{{ snap.engineRunning ? '是' : '否' }}</el-descriptions-item>
          <el-descriptions-item label="启动状态">{{ snap.startCompleted ? '启动完成' : '未启动' }}</el-descriptions-item>
          <el-descriptions-item label="出口断路器">{{ snap.breakerClosed ? '合闸' : '分闸' }}</el-descriptions-item>
          <el-descriptions-item label="主断/母线条件">{{ snap.gridAvailable ? '可同期' : '不具备' }}</el-descriptions-item>
          <el-descriptions-item label="孤岛模式">{{ snap.enableIslandMode ? (snap.islandGridForming ? '柴发 V/f 构网' : (snap.otherGridFormingPresent ? '其他构网源占用' : '已启用')) : '未启用' }}</el-descriptions-item>
          <el-descriptions-item label="孤岛建压/带载">{{ fmt(snap.islandVoltageV, 0) }} V / {{ fmt(snap.islandFrequencyHz, 2) }} Hz</el-descriptions-item>
          <el-descriptions-item label="孤岛失电确认 / 恢复确认">{{ fmt(snap.islandLossElapsedSec, 2) }} s / {{ fmt(snap.gridRestoreElapsedSec, 2) }} s</el-descriptions-item>
          <el-descriptions-item label="孤岛需求 / 已供">{{ fmt(snap.islandDemandActivePowerKw, 1) }} kW / {{ fmt(snap.islandServedActivePowerKw, 1) }} kW</el-descriptions-item>
          <el-descriptions-item label="孤岛容量/未供">{{ snap.islandOverload ? '过载告警' : '容量内' }} · 未供 {{ fmt(snap.islandUnservedActivePowerKw, 1) }} kW</el-descriptions-item>
          <el-descriptions-item label="可受控恢复并网">{{ snap.reconnectReady ? '条件满足，可请求' : '未满足' }}</el-descriptions-item>
          <el-descriptions-item label="同期确认累计">{{ fmt(snap.syncQualifiedSec, 2) }} s</el-descriptions-item>
          <el-descriptions-item label="同期相角差">{{ fmt(snap.phaseAngleErrorDeg, 2) }}°</el-descriptions-item>
          <el-descriptions-item label="机端电压 / 频率">{{ fmt(snap.outputVoltageV, 0) }} V / {{ fmt(snap.generatorFrequencyHz, 2) }} Hz</el-descriptions-item>
          <el-descriptions-item label="实发 P/Q">{{ fmt(snap.outputActivePowerKw, 1) }} kW / {{ fmt(snap.outputReactivePowerKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="视在 / 功率因数">{{ fmt(snap.apparentPowerKva, 1) }} kVA / {{ fmt(snap.powerFactor, 3) }}</el-descriptions-item>
          <el-descriptions-item label="有效目标 P/Q">{{ fmt(snap.activePowerCommandKw, 1) }} kW / {{ fmt(snap.reactivePowerCommandKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="命令原始值 P/Q">{{ fmt(snap.requestedActivePowerKw, 1) }} kW / {{ fmt(snap.requestedReactivePowerKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="额定 / 视在容量">{{ fmt(snap.ratedPowerKw, 1) }} kW / {{ fmt(snap.ratedApparentPowerKva, 1) }} kVA</el-descriptions-item>
          <el-descriptions-item label="有功上限">{{ fmt(snap.activePowerLimitKw, 1) }} kW</el-descriptions-item>
          <el-descriptions-item label="累计电量 / 运行">{{ fmt(snap.activeEnergyKwh, 2) }} kWh / {{ fmt(snap.runningHours, 3) }} h</el-descriptions-item>
          <el-descriptions-item label="告警">{{ alarmText(snap.alarms) }}</el-descriptions-item>
        </el-descriptions>

        <div class="diesel-actions">
          <el-space wrap>
            <el-button type="primary" :loading="busy" @click="runAction(postDieselStart)">启动</el-button>
            <el-button type="warning" :loading="busy" @click="runAction(postDieselStop)">停机</el-button>
            <el-button type="success" :loading="busy" @click="runAction(() => postDieselBreaker(true))">合出口断路器</el-button>
            <el-button :loading="busy" @click="runAction(() => postDieselBreaker(false))">分出口断路器</el-button>
            <el-button :loading="busy" @click="runAction(postDieselReset)">告警/故障复位</el-button>
            <el-button type="danger" :loading="busy" @click="runAction(postDieselEmergencyStop)">紧急停机</el-button>
            <el-button type="success" plain :loading="busy" :disabled="!snap.reconnectReady" @click="runAction(postDieselReconnect)">同期恢复并网</el-button>
          </el-space>
        </div>

        <div class="diesel-actions">
          <span class="diesel-label">故障注入（联调）</span>
          <el-select v-model="faultName" size="small" style="width: 200px">
            <el-option v-for="f in FAULT_OPTIONS" :key="f.value" :label="`${f.label}（${f.value}）`" :value="f.value" />
          </el-select>
          <el-button type="danger" plain size="small" :loading="busy" @click="injectFault">注入</el-button>
        </div>

        <div class="diesel-actions">
          <span class="diesel-label">并网功率设定</span>
          <el-input-number v-model="activeKw" :step="50" :min="-5000" :max="5000" size="small" />
          <span class="meta">kW</span>
          <el-input-number v-model="reactiveKvar" :step="50" :min="-5000" :max="5000" size="small" />
          <span class="meta">kvar</span>
          <el-button type="primary" size="small" :loading="busy" @click="setPower">下发 P/Q</el-button>
        </div>

        <div v-if="islandLoads.length" class="diesel-actions island-loads">
          <span class="diesel-label">孤岛负荷（按 Priority 优先级；数字小优先）</span>
          <el-table :data="islandLoads" size="small" border style="width: 100%">
            <el-table-column prop="id" label="ID" min-width="100" />
            <el-table-column prop="name" label="名称" min-width="120" />
            <el-table-column prop="priority" label="优先级" width="80" />
            <el-table-column prop="activePowerKw" label="有功 kW" width="100" />
            <el-table-column prop="reactivePowerKvar" label="无功 kvar" width="100" />
            <el-table-column label="断路器" width="100">
              <template #default="{ row }">
                <el-tag :type="row.isConnected ? 'success' : 'info'" effect="plain" size="small">{{ row.isConnected ? '已接入' : '已切除' }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column label="供电" width="100">
              <template #default="{ row }">
                <el-tag :type="row.isSupplied ? 'success' : 'info'" effect="plain" size="small">{{ row.isSupplied ? '孤岛供电' : '未由柴发供电' }}</el-tag>
              </template>
            </el-table-column>
          </el-table>
        </div>
      </template>
    </div>
  </div>
</template>

<script setup>
import { ref, onMounted, onBeforeUnmount } from 'vue'
import { ElMessage } from 'element-plus'
import {
  getDieselGenerator,
  postDieselBreaker,
  postDieselEmergencyStop,
  postDieselFault,
  postDieselPower,
  postDieselReconnect,
  postDieselReset,
  postDieselStart,
  postDieselStop
} from '@/services/api.js'

const configured = ref(false)
const snap = ref(null)
const islandLoads = ref([])
const busy = ref(false)
const activeKw = ref(0)
const reactiveKvar = ref(0)
const faultName = ref('LowOilPressure')
let timer = null

const STATE_LABELS = ['停机', '启动中', '待并网', '并网发电', '减载停机', '冷却中', '故障锁存', '孤岛建压', '孤岛带载']
const STATE_TAGS = ['info', 'warning', 'warning', 'success', 'warning', 'info', 'danger', 'warning', 'success']
const ALARM_BITS = [
  [1, '启动超时'], [2, '同期超时'], [4, '过载'], [8, '逆功率'],
  [16, '失网分闸'], [32, '紧急停机'], [64, '低油压'], [128, '冷却液高温'],
  [256, '超速'], [512, '过压'], [1024, '欠压'], [2048, '过频'],
  [4096, '欠频'], [8192, '过流'], [16384, '断路器故障'], [32768, '燃油液位低']
]
const FAULT_OPTIONS = [
  { value: 'LowOilPressure', label: '低油压跳闸' },
  { value: 'HighCoolantTemp', label: '冷却液高温跳闸' },
  { value: 'OverSpeed', label: '超速跳闸' },
  { value: 'OverVoltage', label: '过压跳闸' },
  { value: 'UnderVoltage', label: '欠压跳闸' },
  { value: 'OverFrequency', label: '过频跳闸' },
  { value: 'UnderFrequency', label: '欠频跳闸' },
  { value: 'OverCurrent', label: '过流跳闸' },
  { value: 'BreakerFailure', label: '断路器故障跳闸' },
  { value: 'FuelLow', label: '燃油液位低告警' },
  { value: 'Overload', label: '过载告警' },
  { value: 'ReversePower', label: '逆功率告警' },
  { value: 'EmergencyStop', label: '紧急停机' }
]

function stateLabel(v) { return STATE_LABELS[Number(v)] || `状态 ${v}` }
function stateTagType(v) { return STATE_TAGS[Number(v)] || 'info' }
function fmt(v, n = 1) {
  const num = Number(v)
  return Number.isFinite(num) ? num.toFixed(n) : '—'
}
function alarmText(bits) {
  const value = Number(bits || 0)
  if (!value) return '无'
  return ALARM_BITS.filter(([bit]) => value & bit).map(([, label]) => label).join('、') || String(value)
}

async function refresh() {
  try {
    const data = await getDieselGenerator()
    configured.value = !!data.configured
    snap.value = data.snapshot || null
    islandLoads.value = data.islandLoads || []
  } catch { /* 轮询失败保留上一帧 */ }
}

async function runAction(action) {
  busy.value = true
  try {
    const r = await action()
    if (r.success) ElMessage.success(r.message)
    else ElMessage.warning(r.message)
    await refresh()
  } catch (e) {
    ElMessage.error(e.message)
  } finally {
    busy.value = false
  }
}

async function setPower() {
  busy.value = true
  try {
    const r = await postDieselPower(Number(activeKw.value), Number(reactiveKvar.value))
    if (r.success) ElMessage.success(r.message)
    else ElMessage.warning(r.message)
    await refresh()
  } catch (e) {
    ElMessage.error(e.message)
  } finally {
    busy.value = false
  }
}

async function injectFault() {
  busy.value = true
  try {
    const r = await postDieselFault(faultName.value)
    if (r.success) ElMessage.success(r.message)
    else ElMessage.warning(r.message)
    await refresh()
  } catch (e) {
    ElMessage.error(e.message)
  } finally {
    busy.value = false
  }
}

onMounted(() => {
  refresh()
  timer = setInterval(refresh, 500)
})
onBeforeUnmount(() => {
  if (timer) clearInterval(timer)
  timer = null
})
</script>

<style scoped>
.diesel-actions { margin-top: 14px; display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.diesel-label { font-size: 13px; color: #606266; }
</style>
