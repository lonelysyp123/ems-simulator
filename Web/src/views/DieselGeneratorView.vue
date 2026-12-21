<template>
  <div class="diesel-page">
    <div class="card">
      <p class="card-title">柴发机组</p>
      <p class="hint">
        单台 35 kV 并网柴发。首版只做并网 PQ 发电注入：主断合闸且母线带电、同期条件满足后才允许合闸；
        主断分闸或母线失压时立即分闸，不转孤岛、不带孤岛负荷。EMS 点位闭环暂未接入。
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
          <el-descriptions-item label="出口断路器">{{ snap.breakerClosed ? '合闸' : '分闸' }}</el-descriptions-item>
          <el-descriptions-item label="主断/母线条件">{{ snap.gridAvailable ? '可同期' : '不具备' }}</el-descriptions-item>
          <el-descriptions-item label="同期确认累计">{{ fmt(snap.syncQualifiedSec, 2) }} s</el-descriptions-item>
          <el-descriptions-item label="实发 P/Q">{{ fmt(snap.outputActivePowerKw, 1) }} kW / {{ fmt(snap.outputReactivePowerKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="有效目标 P/Q">{{ fmt(snap.activePowerCommandKw, 1) }} kW / {{ fmt(snap.reactivePowerCommandKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="命令原始值 P/Q">{{ fmt(snap.requestedActivePowerKw, 1) }} kW / {{ fmt(snap.requestedReactivePowerKvar, 1) }} kvar</el-descriptions-item>
          <el-descriptions-item label="额定 / 视在容量">{{ fmt(snap.ratedPowerKw, 1) }} kW / {{ fmt(snap.ratedApparentPowerKva, 1) }} kVA</el-descriptions-item>
          <el-descriptions-item label="有功上限">{{ fmt(snap.activePowerLimitKw, 1) }} kW</el-descriptions-item>
          <el-descriptions-item label="告警">{{ alarmText(snap.alarms) }}</el-descriptions-item>
        </el-descriptions>

        <div class="diesel-actions">
          <el-space wrap>
            <el-button type="primary" :loading="busy" @click="runAction(postDieselStart)">启动</el-button>
            <el-button type="warning" :loading="busy" @click="runAction(postDieselStop)">停机</el-button>
            <el-button type="success" :loading="busy" @click="runAction(() => postDieselBreaker(true))">合出口断路器</el-button>
            <el-button :loading="busy" @click="runAction(() => postDieselBreaker(false))">分出口断路器</el-button>
            <el-button :loading="busy" @click="runAction(postDieselReset)">告警/故障复位</el-button>
          </el-space>
        </div>

        <div class="diesel-actions">
          <span class="diesel-label">并网功率设定</span>
          <el-input-number v-model="activeKw" :step="50" :min="-5000" :max="5000" size="small" />
          <span class="meta">kW</span>
          <el-input-number v-model="reactiveKvar" :step="50" :min="-5000" :max="5000" size="small" />
          <span class="meta">kvar</span>
          <el-button type="primary" size="small" :loading="busy" @click="setPower">下发 P/Q</el-button>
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
  postDieselPower,
  postDieselReset,
  postDieselStart,
  postDieselStop
} from '@/services/api.js'

const configured = ref(false)
const snap = ref(null)
const busy = ref(false)
const activeKw = ref(0)
const reactiveKvar = ref(0)
let timer = null

const STATE_LABELS = ['停机', '启动中', '待并网', '并网发电', '减载停机', '冷却中', '故障锁存']
const STATE_TAGS = ['info', 'warning', 'warning', 'success', 'warning', 'info', 'danger']
const ALARM_BITS = [
  [1, '启动超时'], [2, '同期超时'], [4, '过载'], [8, '逆功率'], [16, '失网分闸'], [32, '紧急停机']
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
