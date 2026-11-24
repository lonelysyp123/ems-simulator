<template>
  <div class="cell-models-page">
    <div class="card run-bar">
      <div class="run-row">
        <span class="card-title" style="margin:0">电芯模型库</span>
        <el-tag :type="needsApply ? 'warning' : 'success'" size="small">
          {{ needsApply ? '待重新初始化' : '已应用' }}
        </el-tag>
        <span class="meta">当前选择</span>
        <el-select
          :model-value="selectedId"
          style="width: 260px"
          :disabled="busy"
          @change="onSelectDefault"
        >
          <el-option
            v-for="m in models"
            :key="m.id"
            :label="`${m.name}（${m.id}）`"
            :value="m.id"
          >
            <span>{{ m.name }}</span>
            <span class="option-meta">{{ m.id }} · {{ m.nominalCapacityAh }} Ah</span>
          </el-option>
        </el-select>
        <span class="meta">运行中：{{ runtimeModel ? runtimeModel.name : runtimeSelectedId || '—' }}</span>
        <div class="run-actions">
          <el-button :loading="loading" :disabled="busy" @click="refreshList">刷新</el-button>
          <el-button type="primary" :disabled="busy" @click="newModel">新建模型</el-button>
          <el-button type="warning" :loading="applying" :disabled="busy" @click="applyAndRestart">
            应用并重新初始化
          </el-button>
        </div>
      </div>
      <p class="hint">
        每种电芯产品一个独立文件 <code>configs/cell-models/&lt;id&gt;.json</code>，所有 BMS 电池堆使用当前选中的模型。
        保存/切换只写文件；点「应用并重新初始化」重启后端后才按新模型重建电池（SOC 等运行状态会重置）。
      </p>
    </div>

    <div class="cell-model-layout">
      <div class="card list-card">
        <div class="list-head">
          <span class="card-title">模型列表</span>
          <span class="meta">共 {{ models.length }} 个</span>
        </div>
        <el-table
          :data="models"
          v-loading="loading"
          highlight-current-row
          border
          size="small"
          empty-text="暂无电芯模型"
          :row-class-name="rowClassName"
          @row-click="onRowClick"
        >
          <el-table-column prop="name" label="名称" min-width="150" show-overflow-tooltip>
            <template #default="{ row }">
              <div class="model-name">{{ row.name }}</div>
              <div class="model-id">{{ row.id }}</div>
            </template>
          </el-table-column>
          <el-table-column prop="chemistry" label="体系" width="70" />
          <el-table-column label="容量" width="88" align="right">
            <template #default="{ row }">{{ fmt(row.nominalCapacityAh) }} Ah</template>
          </el-table-column>
          <el-table-column label="电压窗" width="118" align="center">
            <template #default="{ row }">{{ fmt(row.minVoltage) }}~{{ fmt(row.maxVoltage) }} V</template>
          </el-table-column>
          <el-table-column label="状态" width="112">
            <template #default="{ row }">
              <el-tag v-if="row.isSelected" type="success" size="small">当前选择</el-tag>
              <el-tag v-if="row.isRuntime" type="warning" size="small" style="margin-left:4px">运行中</el-tag>
            </template>
          </el-table-column>
        </el-table>
      </div>

      <div class="card editor-card">
        <div class="editor-head">
          <span class="card-title">{{ isNew ? '新建电芯模型' : `编辑：${form.name || form.id}` }}</span>
          <el-tag v-if="!isNew && form.id === selectedId" type="success" size="small">当前选择</el-tag>
          <el-tag v-if="!isNew && form.id === runtimeSelectedId" type="warning" size="small">运行中</el-tag>
          <el-tag v-if="editorDirty" type="info" size="small">未保存</el-tag>
        </div>

        <el-form label-width="150px" size="small" class="editor-form" :disabled="busy">
          <el-divider content-position="left">基本信息</el-divider>
          <div class="form-grid">
            <el-form-item label="模型 Id">
              <el-input v-model="form.id" :disabled="!isNew" placeholder="如 lfp-314ah" />
            </el-form-item>
            <el-form-item label="名称">
              <el-input v-model="form.name" placeholder="如 LFP 314Ah" />
            </el-form-item>
            <el-form-item label="化学体系">
              <el-input v-model="form.chemistry" placeholder="LFP / NMC / LTO" />
            </el-form-item>
            <el-form-item label="厂家">
              <el-input v-model="form.manufacturer" placeholder="选填" />
            </el-form-item>
          </div>
          <el-form-item label="说明">
            <el-input v-model="form.description" type="textarea" :rows="2" placeholder="选填：型号、测试条件等" />
          </el-form-item>

          <el-divider content-position="left">电气特性</el-divider>
          <div class="form-grid">
            <el-form-item label="标称电压 (V)">
              <el-input-number v-model="form.nominalVoltage" :precision="3" :step="0.1" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="额定容量 (Ah)">
              <el-input-number v-model="form.nominalCapacityAh" :precision="2" :step="10" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="最低电压 (V)">
              <el-input-number v-model="form.minVoltage" :precision="3" :step="0.05" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="最高电压 (V)">
              <el-input-number v-model="form.maxVoltage" :precision="3" :step="0.05" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="DCIR 内阻 (Ω)">
              <el-input-number v-model="form.internalResistanceOhm" :precision="6" :step="0.00005" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="参考倍率 (C)">
              <el-input-number v-model="form.referenceCRate" :precision="3" :step="0.1" :controls="false" style="width:100%" />
            </el-form-item>
          </div>
          <p class="inline-hint">
            单芯标称能量 {{ fmt(nominalEnergyWh / 1000, 3) }} kWh；内阻直接决定端电压压降与 I²R 热损耗。
          </p>

          <el-divider content-position="left">热模型与热损耗</el-divider>
          <div class="form-grid">
            <el-form-item label="质量 (kg)">
              <el-input-number v-model="form.massKg" :precision="3" :step="0.1" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="比热容 (J/kg·K)">
              <el-input-number v-model="form.specificHeatJPerKgK" :precision="1" :step="50" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="散热系数 (W/K)">
              <el-input-number v-model="form.thermalCoolingWPerK" :precision="4" :step="0.1" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="热损耗系数">
              <el-input-number v-model="form.heatGenerationScale" :precision="3" :step="0.1" :min="0" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="散热基准温度 (℃)">
              <el-input-number v-model="form.coolingFactorRefCelsius" :precision="1" :step="5" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="高温拐点 (℃)">
              <el-input-number v-model="form.coolingFactorMinAtCelsius" :precision="1" :step="5" :controls="false" style="width:100%" />
            </el-form-item>
            <el-form-item label="高温散热比例">
              <el-input-number v-model="form.coolingFactorMinFraction" :precision="3" :step="0.05" :min="0.01" :max="1" :controls="false" style="width:100%" />
            </el-form-item>
          </div>

          <el-divider content-position="left">OCV-SOC 曲线</el-divider>
          <div class="curve-head">
            <span class="meta">SOC 0~100%，电压 0.5~5.0 V；必须包含 0% 与 100% 两个点。</span>
            <div class="curve-actions">
              <el-button size="small" @click="sortOcv">按 SOC 排序</el-button>
              <el-button size="small" type="primary" plain @click="addOcv">新增 OCV 点</el-button>
            </div>
          </div>
          <div ref="chartEl" class="ocv-chart"></div>
          <el-table :data="form.ocv" border size="small" max-height="240" class="ocv-table">
            <el-table-column label="SOC (%)" width="150">
              <template #default="{ row }">
                <el-input-number v-model="row.socPercent" :min="0" :max="100" :precision="2" :controls="false" size="small" style="width:100%" />
              </template>
            </el-table-column>
            <el-table-column label="电压 (V)" width="150">
              <template #default="{ row }">
                <el-input-number v-model="row.voltage" :min="0.5" :max="5" :precision="4" :controls="false" size="small" style="width:100%" />
              </template>
            </el-table-column>
            <el-table-column label="操作" width="90">
              <template #default="{ $index }">
                <el-button link type="danger" size="small" :disabled="form.ocv.length <= 2" @click="removeOcv($index)">删除</el-button>
              </template>
            </el-table-column>
          </el-table>

          <el-collapse class="offset-collapse">
            <el-collapse-item title="倍率电压偏移（可选，参考倍率下的最大偏移）" name="offsets">
              <div class="offset-grid">
                <div>
                  <div class="curve-head">
                    <span class="meta">充电偏移 (V)</span>
                    <el-button size="small" @click="addOffset('chargeOffset')">新增</el-button>
                  </div>
                  <el-table :data="form.chargeOffset" border size="small" max-height="200">
                    <el-table-column label="SOC (%)" width="130">
                      <template #default="{ row }">
                        <el-input-number v-model="row.socPercent" :min="0" :max="100" :precision="2" :controls="false" size="small" style="width:100%" />
                      </template>
                    </el-table-column>
                    <el-table-column label="偏移 (V)" width="130">
                      <template #default="{ row }">
                        <el-input-number v-model="row.offsetVoltage" :precision="4" :controls="false" size="small" style="width:100%" />
                      </template>
                    </el-table-column>
                    <el-table-column label="操作" width="80">
                      <template #default="{ $index }">
                        <el-button link type="danger" size="small" @click="removeOffset('chargeOffset', $index)">删除</el-button>
                      </template>
                    </el-table-column>
                  </el-table>
                </div>
                <div>
                  <div class="curve-head">
                    <span class="meta">放电偏移 (V，通常为负)</span>
                    <el-button size="small" @click="addOffset('dischargeOffset')">新增</el-button>
                  </div>
                  <el-table :data="form.dischargeOffset" border size="small" max-height="200">
                    <el-table-column label="SOC (%)" width="130">
                      <template #default="{ row }">
                        <el-input-number v-model="row.socPercent" :min="0" :max="100" :precision="2" :controls="false" size="small" style="width:100%" />
                      </template>
                    </el-table-column>
                    <el-table-column label="偏移 (V)" width="130">
                      <template #default="{ row }">
                        <el-input-number v-model="row.offsetVoltage" :precision="4" :controls="false" size="small" style="width:100%" />
                      </template>
                    </el-table-column>
                    <el-table-column label="操作" width="80">
                      <template #default="{ $index }">
                        <el-button link type="danger" size="small" @click="removeOffset('dischargeOffset', $index)">删除</el-button>
                      </template>
                    </el-table-column>
                  </el-table>
                </div>
              </div>
            </el-collapse-item>
          </el-collapse>

          <div class="editor-actions">
            <el-button type="primary" :loading="saving" :disabled="busy" @click="save">保存</el-button>
            <el-button :disabled="busy || isNew || form.id === selectedId" @click="setAsDefault">设为当前选择</el-button>
            <el-button
              type="danger"
              plain
              :disabled="busy || isNew || form.id === selectedId || models.length <= 1"
              @click="removeModel"
            >删除模型</el-button>
            <span class="meta">保存只写文件；需要点顶部「应用并重新初始化」才会重建电池。</span>
          </div>
        </el-form>
      </div>
    </div>
  </div>
</template>

<script setup>
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import * as echarts from 'echarts'
import {
  applyCellModels,
  deleteCellModel,
  getCellModel,
  getCellModels,
  putCellModel,
  selectCellModel
} from '@/services/api.js'
import { lockSystem, unlockSystem, updateSystemProgress } from '@/services/systemLock.js'
import { waitBackendReady } from '@/services/systemRestart.js'

const models = ref([])
const selectedId = ref('')
const runtimeSelectedId = ref('')
const loading = ref(false)
const saving = ref(false)
const applying = ref(false)
const dirtySinceApply = ref(false)
const isNew = ref(false)
const chartEl = ref(null)
let chart = null

const form = reactive(emptyModel())
const editorSnapshot = ref('')

const busy = computed(() => loading.value || saving.value || applying.value)
const selectedModel = computed(() => models.value.find(m => m.id === selectedId.value) || null)
const runtimeModel = computed(() => models.value.find(m => m.id === runtimeSelectedId.value) || null)
const needsApply = computed(
  () => dirtySinceApply.value || (!!selectedId.value && selectedId.value !== runtimeSelectedId.value)
)
const nominalEnergyWh = computed(
  () => (Number(form.nominalVoltage) || 0) * (Number(form.nominalCapacityAh) || 0)
)
const editorDirty = computed(() => !!editorSnapshot.value && JSON.stringify(payload()) !== editorSnapshot.value)

function emptyModel() {
  return {
    id: '',
    name: '',
    chemistry: 'LFP',
    manufacturer: '',
    description: '',
    nominalVoltage: 3.2,
    nominalCapacityAh: 314,
    minVoltage: 2.5,
    maxVoltage: 3.65,
    internalResistanceOhm: 0.0002,
    referenceCRate: 2,
    massKg: 0.05,
    specificHeatJPerKgK: 900,
    thermalCoolingWPerK: 0.5,
    heatGenerationScale: 1,
    coolingFactorRefCelsius: 25,
    coolingFactorMinAtCelsius: 55,
    coolingFactorMinFraction: 0.3,
    ocv: [
      { socPercent: 0, voltage: 3.05 },
      { socPercent: 50, voltage: 3.25 },
      { socPercent: 100, voltage: 3.33 }
    ],
    chargeOffset: [],
    dischargeOffset: []
  }
}

function applyModel(model) {
  const base = emptyModel()
  Object.assign(form, base, model || {})
  form.ocv = normalizePoints(model?.ocv, base.ocv)
  form.chargeOffset = normalizePoints(model?.chargeOffset, [])
  form.dischargeOffset = normalizePoints(model?.dischargeOffset, [])
  editorSnapshot.value = JSON.stringify(payload())
  nextTick(renderChart)
}

function normalizePoints(points, fallback) {
  if (!Array.isArray(points)) return fallback.map(p => ({ ...p }))
  return points.map(p => ({ ...p }))
}

function fmt(v, digits = 2) {
  const n = Number(v)
  return Number.isFinite(n) ? n.toFixed(digits).replace(/\.?0+$/, '') : '—'
}

function rowClassName({ row }) {
  return row.id === selectedId.value ? 'is-selected' : ''
}

async function refreshList() {
  loading.value = true
  try {
    const data = await getCellModels()
    models.value = data.models || []
    selectedId.value = data.selectedId || ''
    runtimeSelectedId.value = data.runtimeSelectedId || ''
  } catch (e) {
    ElMessage.error(e.message || '加载电芯模型失败')
  } finally {
    loading.value = false
  }
}

async function loadModel(id) {
  if (!id) return
  try {
    const model = await getCellModel(id)
    isNew.value = false
    applyModel(model)
  } catch (e) {
    ElMessage.error(e.message || '加载电芯模型失败')
    if (models.value.length) return loadModel(selectedId.value || models.value[0].id)
  }
}

async function onRowClick(row) {
  if (!row || (row.id === form.id && !isNew.value)) return
  if (!(await confirmDiscard())) return
  await loadModel(row.id)
}

async function confirmDiscard() {
  if (!editorDirty.value) return true
  try {
    await ElMessageBox.confirm('当前有未保存的修改，切换后会被丢弃，是否继续？', '未保存的修改', {
      type: 'warning',
      confirmButtonText: '继续',
      cancelButtonText: '取消'
    })
    return true
  } catch {
    return false
  }
}

function newModel() {
  confirmDiscard().then(ok => {
    if (!ok) return
    isNew.value = true
    applyModel(emptyModel())
  })
}

function addOcv() {
  form.ocv.push({ socPercent: 50, voltage: 3.25 })
}

function removeOcv(index) {
  if (form.ocv.length <= 2) return
  form.ocv.splice(index, 1)
}

function sortOcv() {
  form.ocv.sort((a, b) => Number(a.socPercent) - Number(b.socPercent))
}

function addOffset(key) {
  form[key].push({ socPercent: 50, offsetVoltage: 0 })
}

function removeOffset(key, index) {
  form[key].splice(index, 1)
}

function payload() {
  const clean = (list, valueKey) => (list || [])
    .filter(p => Number.isFinite(Number(p.socPercent)) && Number.isFinite(Number(p[valueKey])))
    .map(p => ({ socPercent: Number(p.socPercent), [valueKey]: Number(p[valueKey]) }))
  return {
    id: (form.id || '').trim(),
    name: (form.name || '').trim(),
    chemistry: form.chemistry,
    manufacturer: form.manufacturer,
    description: form.description,
    nominalVoltage: Number(form.nominalVoltage),
    nominalCapacityAh: Number(form.nominalCapacityAh),
    minVoltage: Number(form.minVoltage),
    maxVoltage: Number(form.maxVoltage),
    internalResistanceOhm: Number(form.internalResistanceOhm),
    referenceCRate: Number(form.referenceCRate),
    massKg: Number(form.massKg),
    specificHeatJPerKgK: Number(form.specificHeatJPerKgK),
    thermalCoolingWPerK: Number(form.thermalCoolingWPerK),
    heatGenerationScale: Number(form.heatGenerationScale),
    coolingFactorRefCelsius: Number(form.coolingFactorRefCelsius),
    coolingFactorMinAtCelsius: Number(form.coolingFactorMinAtCelsius),
    coolingFactorMinFraction: Number(form.coolingFactorMinFraction),
    ocv: clean(form.ocv, 'voltage'),
    chargeOffset: clean(form.chargeOffset, 'offsetVoltage'),
    dischargeOffset: clean(form.dischargeOffset, 'offsetVoltage')
  }
}

function validateLocal(body) {
  if (!body.id) return '模型 Id 不能为空'
  if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/.test(body.id)) return '模型 Id 只能包含字母、数字、点、下划线、短横线'
  if (body.id.toLowerCase() === 'default') return '模型 Id 不能为 default'
  if (!body.name) return '名称不能为空'
  if (!(body.nominalCapacityAh > 0)) return '额定容量须大于 0'
  if (!(body.minVoltage < body.maxVoltage)) return '最低电压须小于最高电压'
  if (body.ocv.length < 2) return 'OCV 曲线至少需要 2 个点'
  const socs = body.ocv.map(p => p.socPercent)
  if (!socs.some(s => s <= 0.001)) return 'OCV 曲线必须包含 SOC=0 的点'
  if (!socs.some(s => s >= 99.999)) return 'OCV 曲线必须包含 SOC=100 的点'
  if (body.ocv.some(p => !(p.voltage >= 0.5 && p.voltage <= 5))) return 'OCV 电压须在 0.5~5.0 V'
  return ''
}

async function save() {
  const body = payload()
  const localError = validateLocal(body)
  if (localError) {
    ElMessage.warning(localError)
    return
  }
  saving.value = true
  try {
    const saved = await putCellModel(body)
    isNew.value = false
    applyModel(saved)
    dirtySinceApply.value = true
    await refreshList()
    ElMessage.success('电芯模型已保存；点「应用并重新初始化」后生效')
  } catch (e) {
    ElMessage.error(e.message || '保存失败')
  } finally {
    saving.value = false
  }
}

async function setAsDefault() {
  if (isNew.value || !form.id) return
  saving.value = true
  try {
    await selectCellModel(form.id)
    dirtySinceApply.value = true
    await refreshList()
    ElMessage.success(`已将「${form.name || form.id}」设为当前选择`)
  } catch (e) {
    ElMessage.error(e.message || '设置失败')
  } finally {
    saving.value = false
  }
}

async function onSelectDefault(id) {
  if (!id || id === selectedId.value) return
  if (!(await confirmDiscard())) {
    await refreshList()
    return
  }
  saving.value = true
  try {
    await selectCellModel(id)
    dirtySinceApply.value = true
    await refreshList()
    if (!isNew.value && form.id !== id) await loadModel(id)
    ElMessage.success('已切换当前选择；重新初始化后生效')
  } catch (e) {
    ElMessage.error(e.message || '切换失败')
    await refreshList()
  } finally {
    saving.value = false
  }
}

async function removeModel() {
  try {
    await ElMessageBox.confirm(
      `确定删除电芯模型「${form.name || form.id}」？对应 JSON 文件会被删除。`,
      '删除电芯模型',
      { type: 'warning', confirmButtonText: '删除', cancelButtonText: '取消' }
    )
  } catch {
    return
  }
  saving.value = true
  try {
    await deleteCellModel(form.id)
    dirtySinceApply.value = true
    await refreshList()
    if (models.value.length) await loadModel(selectedId.value || models.value[0].id)
    else newModel()
    ElMessage.success('已删除')
  } catch (e) {
    ElMessage.error(e.message || '删除失败')
  } finally {
    saving.value = false
  }
}

async function applyAndRestart() {
  if (editorDirty.value) {
    ElMessage.warning('当前编辑有未保存的修改，请先保存后再应用')
    return
  }
  const name = selectedModel.value?.name || selectedId.value
  try {
    await ElMessageBox.confirm(
      `将按电芯模型「${name}」重新初始化仿真。\n当前运行状态（SOC、断路器等）会丢失，后端将重启，是否继续？`,
      '应用电芯模型',
      { type: 'warning', confirmButtonText: '确认并重启', cancelButtonText: '取消' }
    )
  } catch {
    return
  }

  applying.value = true
  lockSystem('正在提交电芯模型…', 8, '提交配置')
  try {
    updateSystemProgress(18, '正在写入电芯模型选择…', '应用配置')
    let res = null
    try {
      res = await applyCellModels(true)
    } catch (e) {
      const msg = String(e?.message || '')
      if (!/Network|ECONN|Failed to fetch|timeout/i.test(msg)) {
        ElMessage.error(msg || '应用失败')
        return
      }
    }
    updateSystemProgress(35, res?.message || '配置已提交，准备重启后端…', '准备重启')
    const ok = await waitBackendReady()
    if (!ok) {
      ElMessage.error('等待后端重启超时，请检查终端或手动重启')
      return
    }
    updateSystemProgress(96, '正在刷新电芯模型状态…', '完成收尾')
    await refreshList()
    if (selectedId.value) await loadModel(selectedId.value)
    dirtySinceApply.value = false
    updateSystemProgress(100, '已按新电芯模型重新初始化', '完成')
    ElMessage.success('模拟器已按新电芯模型重新初始化')
  } catch (e) {
    ElMessage.error(e.message || '应用失败')
  } finally {
    applying.value = false
    unlockSystem()
  }
}

function renderChart() {
  if (!chartEl.value) return
  if (!chart) {
    chart = echarts.init(chartEl.value)
    window.addEventListener('resize', resizeChart)
  }
  const points = (form.ocv || [])
    .filter(p => Number.isFinite(Number(p.socPercent)) && Number.isFinite(Number(p.voltage)))
    .slice()
    .sort((a, b) => Number(a.socPercent) - Number(b.socPercent))
    .map(p => [Number(p.socPercent), Number(p.voltage)])
  chart.setOption({
    animation: false,
    grid: { left: 56, right: 20, top: 24, bottom: 36 },
    tooltip: {
      trigger: 'axis',
      valueFormatter: v => `${Number(v).toFixed(4)} V`
    },
    xAxis: {
      type: 'value',
      name: 'SOC (%)',
      nameLocation: 'middle',
      nameGap: 24,
      min: 0,
      max: 100,
      splitLine: { lineStyle: { color: '#f0f2f5' } }
    },
    yAxis: {
      type: 'value',
      name: 'OCV (V)',
      scale: true,
      splitLine: { lineStyle: { color: '#f0f2f5' } }
    },
    series: [{
      type: 'line',
      smooth: true,
      symbolSize: 6,
      data: points,
      lineStyle: { width: 2, color: '#1e6abc' },
      itemStyle: { color: '#1e6abc' },
      areaStyle: { color: 'rgba(30,106,188,.08)' }
    }]
  }, true)
}

function resizeChart() {
  chart?.resize()
}

watch(() => form.ocv, () => nextTick(renderChart), { deep: true })

onMounted(async () => {
  await refreshList()
  if (models.value.length) await loadModel(selectedId.value || models.value[0].id)
  else newModel()
  nextTick(renderChart)
})

onBeforeUnmount(() => {
  window.removeEventListener('resize', resizeChart)
  chart?.dispose()
  chart = null
})
</script>

<style scoped>
.cell-models-page { display: flex; flex-direction: column; gap: 12px; }
.run-bar { display: flex; flex-direction: column; gap: 8px; }
.run-row { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 12px; }
.run-actions { display: flex; gap: 8px; margin-left: auto; }
.meta { font-size: 13px; color: #909399; }
.option-meta { float: right; color: #909399; font-size: 12px; margin-left: 12px; }
.hint { margin: 0; color: #606266; font-size: 12px; line-height: 1.6; }
.hint code { background: #f4f4f5; padding: 1px 6px; border-radius: 3px; }

.cell-model-layout {
  display: grid;
  grid-template-columns: 420px minmax(0, 1fr);
  gap: 12px;
  align-items: start;
}
.list-card { position: sticky; top: 0; }
.list-head { display: flex; align-items: baseline; justify-content: space-between; margin-bottom: 8px; }
.model-name { font-weight: 600; color: #303133; }
.model-id { font-size: 12px; color: #909399; }

.editor-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 4px; }
.editor-form { margin-top: 4px; }
.form-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  column-gap: 18px;
}
.inline-hint { margin: -2px 0 8px; color: #909399; font-size: 12px; }
.curve-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; margin: 8px 0; }
.curve-actions { display: flex; gap: 8px; }
.ocv-chart { width: 100%; height: 220px; margin-bottom: 8px; }
.ocv-table { margin-bottom: 4px; }
.offset-collapse { margin-top: 10px; }
.offset-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 18px; }
.editor-actions { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-top: 14px; }
.cell-models-page :deep(.el-table .is-selected) { background: #ecf5ff; }

@media (max-width: 1200px) {
  .cell-model-layout { grid-template-columns: 1fr; }
  .list-card { position: static; }
  .form-grid, .offset-grid { grid-template-columns: 1fr; }
}
</style>
