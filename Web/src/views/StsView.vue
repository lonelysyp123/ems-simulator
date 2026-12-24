<template>
  <div class="sts-page">
    <div class="card">
      <p class="card-title">STS 静态转换开关</p>
      <p class="hint">
        两路同档交流电源输入，始终先断后合，同一时刻最多接通一路。
        A/B 仅区分电源分区，不固定电源类型；受保护输出母线可同时带负载、光伏和储能。
      </p>

      <el-alert
        v-if="!configured"
        title="当前工程未配置 STS 支路。可在组态编辑「开关」分类放置 STS 并连接同档 A/B 电源区，或配置 Simulator.StsBranches；输入未建压、未合格或接载策略不允许时不会闭合。"
        type="info"
        :closable="false"
        show-icon
      />

      <el-alert
        v-else
        title="A/B 是否可接载由电源分区状态决定，本页面不能直接写调试许可。外部输入均不可用时，受保护输出母线可由带构网许可且 SOC 足够的本地储能独立建压。"
        type="warning"
        :closable="false"
        show-icon
        class="sts-note"
      />

      <div v-for="branch in branches" :key="branch.id" class="sts-branch">
        <div class="sts-branch-head">
          <div>
            <strong>{{ branch.snapshot.device.name || branch.id }}</strong>
            <span class="muted">（{{ branch.id }} · {{ profileName(branch.snapshot.device.voltageProfileId) }} · {{ branch.snapshot.device.poleCount }} 极）</span>
          </div>
          <div>
            <el-tag :type="stateType(snapOf(branch).runState)" effect="dark" size="small">
              {{ stateLabel(snapOf(branch).runState) }}
            </el-tag>
            <el-tag v-if="snapOf(branch).holdOpen" type="info" size="small" class="ml8">人工断开保持</el-tag>
          </div>
        </div>

        <div class="sts-chain">
          <div v-for="source in sourcesOf(branch)" :key="source.key" class="sts-source"
               :class="{ selected: snapOf(branch).activeSource === source.id }">
            <div class="sts-source-title">
              <span>{{ source.key }} 路（{{ source.role }}）</span>
              <el-tag v-if="snapOf(branch).activeSource === source.id" type="success" size="small">当前供电</el-tag>
              <el-tag v-else-if="snapOf(branch).pendingSource === source.id" type="warning" size="small">待投入</el-tag>
              <el-tag v-else type="info" size="small">未选中</el-tag>
            </div>
            <div class="sts-grid">
              <span>母线</span><span>{{ source.busId }}</span>
              <span>实测线电压</span><span>{{ fmt(source.data.lineVoltageV, 1) }} V</span>
              <span>实测频率</span><span>{{ fmt(source.data.frequencyHz, 2) }} Hz</span>
              <span>合格状态</span>
              <span>
                <el-tag :type="source.data.isQualified ? 'success' : 'warning'" size="small">
                  {{ source.data.isQualified ? '合格' : '未合格' }}
                </el-tag>
                <span v-if="!source.data.isQualified && source.data.qualifyProgressSec > 0" class="muted">
                  确认 {{ fmt(source.data.qualifyProgressSec, 2) }} s
                </span>
              </span>
              <span>接载许可</span>
              <span>
                <el-tag :type="source.data.canAcceptLoad ? 'success' : 'danger'" size="small">
                  {{ source.data.canAcceptLoad ? '允许接载' : '不允许接载' }}
                </el-tag>
                <span v-if="!source.data.canAcceptLoad" class="muted">等待电源分区接载许可</span>
              </span>
            </div>
          </div>

          <div class="sts-arrow">→</div>

          <div class="sts-output">
            <div class="sts-source-title">
              <span>受保护输出母线</span>
              <el-tag :type="outputEnergized(branch) ? 'success' : 'danger'" size="small">
                {{ outputEnergized(branch) ? '已带电' : '失电' }}
              </el-tag>
              <el-tag v-if="netOf(branch)?.localGridFormingActive" type="warning" size="small" class="ml8">本地构网</el-tag>
            </div>
            <div v-if="netOf(branch)" class="sts-grid">
              <span>供电方式</span><span>{{ supplyModeLabel(netOf(branch).supplyMode) }}</span>
              <span>母线电压 / 频率</span><span>{{ fmt(netOf(branch).lineVoltageV, 1) }} V / {{ fmt(netOf(branch).frequencyHz, 2) }} Hz</span>
              <span>负载 P / Q</span><span>{{ fmt(netOf(branch).loadActivePowerKw, 1) }} kW / {{ fmt(netOf(branch).loadReactivePowerKvar, 1) }} kvar</span>
              <span>已供 / 未供</span><span>{{ fmt(netOf(branch).servedLoadActivePowerKw, 1) }} kW / {{ fmt(netOf(branch).unservedLoadActivePowerKw, 1) }} kW</span>
              <span>光伏可用 / 使用 / 限发</span><span>{{ fmt(netOf(branch).pvAvailableActivePowerKw, 1) }} / {{ fmt(netOf(branch).pvUsedActivePowerKw, 1) }} / {{ fmt(netOf(branch).pvCurtailedActivePowerKw, 1) }} kW</span>
              <span>储能充电 / 放电</span><span>{{ fmt(netOf(branch).storageChargePowerKw, 1) }} kW / {{ fmt(netOf(branch).storageDischargePowerKw, 1) }} kW</span>
              <span>储能 SOC / 能量</span><span>{{ fmt(netOf(branch).weightedSoc * 100, 1) }} % · {{ fmt(netOf(branch).totalStorageEnergyKwh, 1) }} / {{ fmt(netOf(branch).totalStorageRatedEnergyKwh, 1) }} kWh</span>
              <span>经 STS 净交换</span><span>{{ fmt(netOf(branch).netExchangeActivePowerKw, 1) }} kW / {{ fmt(netOf(branch).netExchangeReactivePowerKvar, 1) }} kvar（正=从输入取电，负=反送）</span>
              <template v-for="s in netOf(branch).storages" :key="s.id">
                <span>储能 · {{ s.name }}</span>
                <span>SOC {{ fmt(s.soc * 100, 1) }} % · 充 {{ fmt(s.chargePowerKw, 1) }} / 放 {{ fmt(s.dischargePowerKw, 1) }} kW · {{ s.gridFormingActive ? '构网运行' : (s.gridFormingEnabled ? '待机/跟网' : '未允许构网') }}</span>
              </template>
            </div>
            <div v-else class="sts-grid">
              <span>输出电压 / 频率</span><span>{{ fmt(snapOf(branch).outputLineVoltageV, 1) }} V / {{ fmt(snapOf(branch).outputFrequencyHz, 2) }} Hz</span>
              <span>输出电流</span><span>{{ fmt(snapOf(branch).outputLineCurrentA, 1) }} A</span>
              <span>输出 P / Q</span><span>{{ fmt(snapOf(branch).outputActivePowerKw, 1) }} kW / {{ fmt(snapOf(branch).outputReactivePowerKvar, 1) }} kvar</span>
              <span>输入 P / 损耗</span><span>{{ fmt(snapOf(branch).inputActivePowerKw, 1) }} kW / {{ fmt(snapOf(branch).lossKw, 2) }} kW</span>
              <span>负载需求 / 未供电</span><span>{{ fmt(snapOf(branch).requestedLoadActivePowerKw, 1) }} kW / {{ fmt(snapOf(branch).requestedLoadActivePowerKw - snapOf(branch).outputActivePowerKw, 1) }} kW</span>
            </div>
          </div>
        </div>

        <div class="sts-actions">
          <el-button type="primary" size="small" :loading="busy" @click="runAction(id => postStsTransfer(id, 'A'), branch.id)">转 A 电源</el-button>
          <el-button type="primary" size="small" :loading="busy" @click="runAction(id => postStsTransfer(id, 'B'), branch.id)">转 B 电源</el-button>
          <el-button size="small" :loading="busy" @click="runAction(postStsOpen, branch.id)">断开并保持</el-button>
          <el-button size="small" :loading="busy" @click="runAction(postStsReset, branch.id)">复位</el-button>
          <el-button type="danger" plain size="small" :loading="busy" @click="runAction(postStsTrip, branch.id)">故障锁存</el-button>
        </div>

        <div class="sts-actions">
          <el-tag :type="snapOf(branch).autoTransferEnabled ? 'success' : 'info'" size="small">自动切换：{{ snapOf(branch).autoTransferEnabled ? '开' : '关' }}</el-tag>
          <el-button size="small" :loading="busy" @click="runAction(id => postStsAutoTransfer(id, !snapOf(branch).autoTransferEnabled), branch.id)">
            {{ snapOf(branch).autoTransferEnabled ? '关闭自动切换' : '开启自动切换' }}
          </el-button>
          <el-tag :type="snapOf(branch).autoRetransferEnabled ? 'success' : 'info'" size="small">自动回切：{{ snapOf(branch).autoRetransferEnabled ? '开' : '关' }}</el-tag>
          <el-button size="small" :loading="busy" @click="runAction(id => postStsAutoRetransfer(id, !snapOf(branch).autoRetransferEnabled), branch.id)">
            {{ snapOf(branch).autoRetransferEnabled ? '关闭自动回切' : '开启自动回切' }}
          </el-button>
          <span class="muted">自动回切延时 {{ fmt(snapOf(branch).autoRetransferDelaySec, 1) }} s</span>
        </div>

        <div class="sts-meta">
          <span>首选：{{ sourceLabel(snapOf(branch).preferredSource) }}</span>
          <span>待投入：{{ sourceLabel(snapOf(branch).pendingSource) }}</span>
          <span>切换次数：{{ snapOf(branch).transferCount }}</span>
          <span>最近动作：{{ reasonLabel(snapOf(branch).lastTransitionReason) }}</span>
          <span>耗时：{{ snapOf(branch).lastTransferElapsedSec == null ? '—' : fmt(snapOf(branch).lastTransferElapsedSec, 2) + ' s' }}</span>
          <span>告警：{{ alarmText(snapOf(branch).alarms) }}</span>
        </div>
      </div>
    </div>

    <div class="card">
      <p class="card-title">四档电压档案</p>
      <p class="hint">标称电压为线电压有效值。各档单独保存判据与时间，不按电压倍率统一缩放；界面数值是仿真默认值，现场须按设备定值整定。</p>
      <el-table :data="profiles" size="small" border>
        <el-table-column prop="displayName" label="档案" min-width="110" />
        <el-table-column label="标称线电压" width="120"><template #default="{ row }">{{ fmt(row.nominalLineVoltageV, 0) }} V</template></el-table-column>
        <el-table-column label="投入窗口" min-width="135"><template #default="{ row }">{{ fmt(row.qualifyVoltageMinPu, 2) }}–{{ fmt(row.qualifyVoltageMaxPu, 2) }} pu</template></el-table-column>
        <el-table-column label="退出窗口" min-width="135"><template #default="{ row }">{{ fmt(row.dropoutVoltageMinPu, 2) }}–{{ fmt(row.dropoutVoltageMaxPu, 2) }} pu</template></el-table-column>
        <el-table-column label="投入/退出频率" min-width="145"><template #default="{ row }">{{ fmt(row.qualifyFrequencyMinHz, 1) }}–{{ fmt(row.qualifyFrequencyMaxHz, 1) }} / {{ fmt(row.dropoutFrequencyMinHz, 1) }}–{{ fmt(row.dropoutFrequencyMaxHz, 1) }} Hz</template></el-table-column>
        <el-table-column label="确认/退出/最小开路" min-width="180"><template #default="{ row }">{{ fmt(row.qualifyConfirmSec, 2) }} / {{ fmt(row.dropoutConfirmSec, 2) }} / {{ fmt(row.minOpenIntervalSec, 2) }} s</template></el-table-column>
        <el-table-column label="默认极数" width="85"><template #default="{ row }">{{ row.defaultPoleCount }}P</template></el-table-column>
      </el-table>
    </div>
  </div>
</template>

<script setup>
import { onMounted, onBeforeUnmount, ref } from 'vue'
import { ElMessage } from 'element-plus'
import {
  getSts,
  getStsProfiles,
  postStsAutoRetransfer,
  postStsAutoTransfer,
  postStsOpen,
  postStsReset,
  postStsTransfer,
  postStsTrip
} from '@/services/api.js'

const configured = ref(false)
const branches = ref([])
const profiles = ref([])
const busy = ref(false)
let timer = null

const STATE_LABELS = ['断开', 'A 路供电', 'B 路供电', '故障锁存']
const STATE_TYPES = ['info', 'success', 'success', 'danger']
const REASON_LABELS = ['无', '首次自动投入', '人工转电', '电源失格自动切换', '首选恢复自动回切', '人工断开', '故障锁存', '复位', '容量不足自动退出']
const PROFILE_NAMES = { 'lv-380': '380 V 低压', 'lv-690': '690 V 低压', 'mv-10k': '10 kV 中压', 'mv-35k': '35 kV 中压' }
const ALARM_BITS = [[1, '供电电源失格'], [2, '故障锁存']]

function fmt(v, n = 1) {
  const num = Number(v)
  return Number.isFinite(num) ? num.toFixed(n) : '—'
}
function snapOf(branch) { return branch.snapshot.device }
function netOf(branch) { return branch.snapshot.protectedOutput || null }
function outputEnergized(branch) { return !!(snapOf(branch).isOutputEnergized || netOf(branch)?.outputBusEnergized) }
function supplyModeLabel(mode) {
  return { AConnected: 'A 路输入供电', BConnected: 'B 路输入供电', LocalGridForming: '输出侧储能构网', DeEnergized: '失电' }[mode] || mode || '—'
}
function stateLabel(v) { return STATE_LABELS[Number(v)] || '未知状态' }
function stateType(v) { return STATE_TYPES[Number(v)] || 'info' }
function sourceLabel(v) { return Number(v) === 1 ? 'A' : Number(v) === 2 ? 'B' : '无' }
function reasonLabel(v) { return REASON_LABELS[Number(v)] || '—' }
function profileName(id) { return PROFILE_NAMES[id] || id || '—' }
function alarmText(bits) {
  const n = Number(bits || 0)
  if (!n) return '无'
  return ALARM_BITS.filter(([bit]) => n & bit).map(([, label]) => label).join('、') || String(n)
}
function sourcesOf(branch) {
  const snapshot = snapOf(branch)
  return [
    { key: 'A', role: '电源分区', id: 1, busId: branch.sourceABusId, data: snapshot.sourceA },
    { key: 'B', role: '电源分区', id: 2, busId: branch.sourceBBusId, data: snapshot.sourceB }
  ]
}

async function refresh() {
  try {
    const data = await getSts()
    configured.value = !!data.configured
    branches.value = data.branches || []
  } catch { /* 轮询失败保留上一帧 */ }
}
async function refreshProfiles() {
  try {
    const data = await getStsProfiles()
    profiles.value = data.profiles || []
  } catch { /* 保留上一帧 */ }
}
async function runAction(action, id) {
  busy.value = true
  try {
    const r = await action(id)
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
  refreshProfiles()
  timer = setInterval(refresh, 500)
})
onBeforeUnmount(() => {
  if (timer) clearInterval(timer)
  timer = null
})
</script>

<style scoped>
.sts-note { margin-top: 10px; }
.sts-branch { border: 1px solid #e4e7ed; border-radius: 8px; padding: 14px; margin-top: 16px; background: #fafafa; }
.sts-branch-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
.sts-chain { display: flex; gap: 12px; align-items: stretch; margin-top: 12px; }
.sts-source, .sts-output { flex: 1; background: #fff; border: 1px solid #dcdfe6; border-radius: 6px; padding: 10px; min-width: 0; }
.sts-source.selected { border-color: #67c23a; box-shadow: 0 0 0 1px #67c23a inset; }
.sts-source-title { display: flex; align-items: center; gap: 8px; font-weight: 600; flex-wrap: wrap; }
.sts-grid { display: grid; grid-template-columns: max-content 1fr; gap: 6px 12px; margin-top: 10px; font-size: 13px; }
.sts-grid > span:nth-child(odd) { color: #909399; }
.sts-arrow { display: flex; align-items: center; font-size: 24px; color: #909399; }
.sts-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-top: 12px; }
.sts-meta { display: flex; gap: 8px 18px; flex-wrap: wrap; color: #606266; font-size: 13px; margin-top: 12px; }
.muted { color: #909399; font-size: 12px; }
.ml8 { margin-left: 8px; }
@media (max-width: 1100px) { .sts-chain { flex-direction: column; } .sts-arrow { justify-content: center; transform: rotate(90deg); } }
</style>
