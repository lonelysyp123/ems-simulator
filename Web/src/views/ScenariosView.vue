<template>
  <div class="scenarios-page">
    <div class="card run-bar">
      <div class="run-row">
        <span class="card-title" style="margin:0">场景复现</span>
        <el-tag :type="statusTagType" size="small">{{ statusText }}</el-tag>
        <span class="meta">选择场景</span>
        <el-select
          v-model="runId"
          style="width: 260px"
          placeholder="选择要运行的场景"
          :disabled="busy"
          no-data-text="还没有场景，先在下方新建并保存"
        >
          <el-option v-for="s in scenarios" :key="s.id" :label="s.name" :value="s.id">
            <span>{{ s.name }}</span>
            <span class="option-meta">{{ formatDuration(s.durationSeconds) }} · {{ s.speed }}x</span>
          </el-option>
        </el-select>
        <span class="meta">倍速</span>
        <el-input-number
          v-model="runSpeed"
          :min="SPEED_MIN"
          :max="SPEED_MAX"
          :step="1"
          :controls="false"
          style="width: 110px"
        />
        <div class="run-actions">
          <el-button type="primary" :loading="running" :disabled="busy || !runId" @click="runSelected">运行</el-button>
          <el-button :disabled="busy || !status.scenarioId" @click="stopRun">停止</el-button>
          <el-button :loading="loading" :disabled="busy" @click="refreshAll">刷新</el-button>
        </div>
      </div>

      <div v-if="status.scenarioId" class="run-progress">
        <el-progress
          :percentage="progress"
          :stroke-width="10"
          :status="status.completed ? 'success' : undefined"
        />
        <div class="run-values">
          <span class="meta">
            「{{ status.scenarioName }}」 {{ formatDuration(status.scenarioTimeSeconds) }} /
            {{ formatDuration(status.durationSeconds) }} · {{ status.speed }}x
          </span>
          <span class="meta">负载有功 {{ fmt(status.loadActiveKw) }} kW</span>
          <span class="meta">负载无功 {{ fmt(status.loadReactiveKvar) }} kvar</span>
          <span class="meta">光照 {{ fmt(status.irradianceWm2) }} W/㎡</span>
          <span class="meta">温度 {{ fmt(status.temperatureC) }} ℃</span>
        </div>
      </div>

      <p class="hint">
        场景按「开始后的时:分:秒」驱动负载有功/无功、全站光伏辐照和环境温度（光伏方阵与储能舱/PCS 同时受影响），点间线性插值。
        同一曲线内的时间必须按先后顺序排列，乱序的行会标红，保存时提示并失败。
        倍速把场景时间压缩到墙钟时间：60x 时 24 小时的曲线约 24 分钟跑完。播完停在末值；停止也保持当前值，不回滚。
      </p>
    </div>

    <div class="scenario-layout">
      <div class="card list-card">
        <div class="list-head">
          <span class="card-title">场景列表</span>
          <span class="meta">共 {{ scenarios.length }} 个</span>
        </div>
        <el-table
          :data="scenarios"
          v-loading="loading"
          highlight-current-row
          border
          size="small"
          empty-text="暂无场景"
          :row-class-name="rowClassName"
          @row-click="onRowClick"
        >
          <el-table-column prop="name" label="名称" min-width="140" show-overflow-tooltip />
          <el-table-column label="时长" width="96" align="right">
            <template #default="{ row }">{{ formatDuration(row.durationSeconds) }}</template>
          </el-table-column>
          <el-table-column label="倍速" width="64" align="right">
            <template #default="{ row }">{{ row.speed }}x</template>
          </el-table-column>
          <el-table-column label="曲线点" width="120" align="center">
            <template #default="{ row }">
              {{ row.loadActivePointCount }}/{{ row.loadReactivePointCount }}/{{ row.irradiancePointCount }}/{{ row.temperaturePointCount }}
            </template>
          </el-table-column>
        </el-table>
        <p class="inline-hint">曲线点一列依次为：负载有功 / 负载无功 / 光照 / 温度。点击一行进入编辑。</p>
        <div class="list-actions">
          <el-button size="small" type="primary" :disabled="busy" @click="newScenario">新建场景</el-button>
        </div>
      </div>

      <div class="card editor-card">
        <div class="editor-head">
          <span class="card-title">{{ isNew ? '新建场景' : `编辑：${form.name || form.id}` }}</span>
          <el-tag v-if="isNew" type="info" size="small">未保存</el-tag>
          <el-tag v-else-if="dirty" type="warning" size="small">有未保存的修改</el-tag>
          <el-tag v-if="!isNew && status.scenarioId === form.id" type="success" size="small">
            {{ status.completed ? '已播完' : '运行中' }}
          </el-tag>
        </div>

        <el-form label-width="110px" size="small" class="editor-form" :disabled="busy">
          <div class="form-grid">
            <el-form-item label="场景名称">
              <el-input v-model="form.name" maxlength="100" placeholder="如 迎峰度夏典型日" />
            </el-form-item>
            <el-form-item label="默认倍速">
              <el-input-number
                v-model="form.speed"
                :min="SPEED_MIN"
                :max="SPEED_MAX"
                :step="1"
                :controls="false"
                style="width: 100%"
              />
            </el-form-item>
          </div>
          <el-form-item label="说明">
            <el-input v-model="form.description" type="textarea" :rows="2" maxlength="500" placeholder="选填：场景来源、数据口径等" />
          </el-form-item>
        </el-form>

        <div class="chart-grid">
          <div class="chart-box">
            <div class="chart-title">负载曲线</div>
            <div ref="loadChartEl" class="curve-chart"></div>
          </div>
          <div class="chart-box">
            <div class="chart-title">光照与温度</div>
            <div ref="envChartEl" class="curve-chart"></div>
          </div>
        </div>

        <div class="curve-toolbar">
          <span class="curve-toolbar-title">曲线数据</span>
          <span class="meta">CSV 列：时间、负载有功、负载无功、光伏辐照、温度；时间按行序不能倒序</span>
          <div class="curve-toolbar-actions">
            <el-button size="small" :disabled="busy" @click="exportTemplate">导出模板</el-button>
            <el-button size="small" type="primary" plain :disabled="busy" @click="pickCsv">导入 CSV</el-button>
            <input
              ref="csvInput"
              type="file"
              accept=".csv,text/csv"
              class="hidden-file"
              @change="onCsvSelected"
            />
          </div>
        </div>

        <div class="curve-grid">
          <div v-for="spec in CURVE_SPECS" :key="spec.key" class="curve-box">
            <div class="curve-head">
              <span class="curve-name">
                <i class="curve-dot" :style="{ background: spec.color }"></i>
                {{ spec.label }} ({{ spec.unit }})
              </span>
              <el-button size="small" :disabled="busy" @click="addPoint(spec.key)">添加点</el-button>
            </div>
            <p class="inline-hint">{{ spec.hint }}；没有点表示场景不驱动该量。</p>
            <p v-if="orderIssue(spec.key)" class="order-warning">
              {{ describeOrderIssue(orderIssue(spec.key)) }}
            </p>
            <el-table
              :data="form[spec.key].points"
              size="small"
              border
              class="curve-table"
              empty-text="不驱动该量"
              :row-class-name="({ rowIndex }) => (orderIssue(spec.key)?.index === rowIndex ? 'is-out-of-order' : '')"
            >
              <el-table-column label="时间 (时 : 分 : 秒)" min-width="210">
                <template #default="{ row }">
                  <div class="time-inputs">
                    <el-input
                      v-model="row.hours"
                      class="time-part"
                      size="small"
                      maxlength="3"
                      inputmode="numeric"
                      :disabled="busy"
                      @input="v => onTimeInput(row, 'hours', v)"
                      @blur="onTimeBlur(row, 'hours')"
                    />
                    <span class="time-sep">:</span>
                    <el-input
                      v-model="row.minutes"
                      class="time-part"
                      size="small"
                      maxlength="2"
                      inputmode="numeric"
                      :disabled="busy"
                      @input="v => onTimeInput(row, 'minutes', v)"
                      @blur="onTimeBlur(row, 'minutes')"
                    />
                    <span class="time-sep">:</span>
                    <el-input
                      v-model="row.seconds"
                      class="time-part"
                      size="small"
                      maxlength="6"
                      inputmode="decimal"
                      :disabled="busy"
                      @input="v => onTimeInput(row, 'seconds', v)"
                      @blur="onTimeBlur(row, 'seconds')"
                    />
                  </div>
                </template>
              </el-table-column>
              <el-table-column :label="`数值 (${spec.unit})`" min-width="110">
                <template #default="{ row }">
                  <el-input-number
                    v-model="row.value"
                    :controls="false"
                    :step="1"
                    size="small"
                    style="width: 100%"
                  />
                </template>
              </el-table-column>
              <el-table-column label="折合" min-width="86">
                <template #default="{ row }">
                  <span class="meta">{{ formatDuration(pointTimeSeconds(row)) }}</span>
                </template>
              </el-table-column>
              <el-table-column label="" width="50" align="center">
                <template #default="{ $index }">
                  <el-button link type="danger" :disabled="busy" @click="removePoint(spec.key, $index)">删除</el-button>
                </template>
              </el-table-column>
            </el-table>
          </div>
        </div>

        <div class="editor-actions">
          <el-button type="primary" :loading="saving" :disabled="busy" @click="save(false)">保存</el-button>
          <el-button :disabled="busy" @click="save(true)">另存为新场景</el-button>
          <el-button :disabled="busy || isNew || !dirty" @click="revert">还原修改</el-button>
          <el-button type="danger" plain :disabled="busy || isNew" @click="remove">删除场景</el-button>
          <span class="meta">时长 {{ formatDuration(duration) }}；保存后可在顶部直接选择并运行。</span>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup>
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import * as echarts from 'echarts'
import {
  deleteScenario,
  getScenario,
  getScenarioStatus,
  getScenarios,
  putScenario,
  runScenario,
  stopScenario
} from '@/services/api.js'
import {
  CURVE_SPECS,
  SPEED_MAX,
  SPEED_MIN,
  buildTemplateCsv,
  decodeCsvBytes,
  describeOrderIssue,
  emptyScenario,
  findOrderIssues,
  formatDuration,
  normalizeTimePart,
  parseScenarioCsv,
  partsToSeconds,
  pointTimeSeconds,
  progressPercent,
  sanitizeTimePart,
  scenarioDuration,
  secondsToParts,
  templateScenario,
  toFiniteNumber,
  toSeriesData,
  validateScenario
} from '@/services/scenarioCurves.js'

const DEFAULT_POINT_VALUE = {
  loadActiveKw: -100,
  loadReactiveKvar: 0,
  irradianceWm2: 0,
  temperatureC: 25
}

const scenarios = ref([])
const runId = ref('')
const runSpeed = ref(1)
const status = ref({})
const loading = ref(false)
const saving = ref(false)
const running = ref(false)
const isNew = ref(false)
const snapshot = ref('')
const loadChartEl = ref(null)
const envChartEl = ref(null)
let loadChart = null
let envChart = null
let pollTimer = null
let pollInFlight = false

const form = reactive(emptyScenario())
const busy = computed(() => loading.value || saving.value)
const duration = computed(() => scenarioDuration(form))
const dirty = computed(() => JSON.stringify(buildPayload()) !== snapshot.value)
const progress = computed(() => Number(progressPercent(status.value).toFixed(1)))
const statusText = computed(() => {
  if (status.value?.running) return '运行中'
  if (status.value?.completed) return '已播完（停在末值）'
  return '空闲'
})
const statusTagType = computed(() => {
  if (status.value?.running) return 'warning'
  if (status.value?.completed) return 'success'
  return 'info'
})

function fmt(v) {
  const n = Number(v)
  return Number.isFinite(n) ? n.toFixed(2).replace(/\.?0+$/, '') : '—'
}

function buildPayload() {
  const payload = {
    id: form.id,
    name: form.name,
    description: form.description,
    speed: Number(form.speed)
  }
  // 保持表格里的行顺序：后端不再重排，乱序由保存前的检查拦下
  for (const spec of CURVE_SPECS)
    payload[spec.key] = {
      points: (form[spec.key]?.points || []).map(p => ({
        timeSeconds: partsToSeconds(p),
        value: toFiniteNumber(p.value)
      }))
    }
  return payload
}

function applyScenario(scenario) {
  const base = emptyScenario()
  Object.assign(form, base)
  form.id = scenario?.id || ''
  form.name = scenario?.name || ''
  form.description = scenario?.description || ''
  form.speed = Number.isFinite(Number(scenario?.speed)) ? Number(scenario.speed) : 1
  for (const spec of CURVE_SPECS)
    form[spec.key] = {
      points: (scenario?.[spec.key]?.points || [])
        .filter(p => p && typeof p === 'object')
        .map(p => ({ ...secondsToParts(p.timeSeconds), value: toFiniteNumber(p.value) }))
    }
  snapshot.value = JSON.stringify(buildPayload())
  nextTick(renderCharts)
}

function newScenario() {
  isNew.value = true
  applyScenario(templateScenario())
}

async function loadScenario(id) {
  if (!id) return
  try {
    const scenario = await getScenario(id)
    isNew.value = false
    applyScenario(scenario)
    runId.value = scenario.id
    runSpeed.value = scenario.speed
  } catch (e) {
    ElMessage.error(e.message || '加载场景失败')
  }
}

async function refreshList() {
  loading.value = true
  try {
    scenarios.value = await getScenarios()
    if (runId.value && !scenarios.value.some(s => s.id === runId.value))
      runId.value = ''
  } catch (e) {
    ElMessage.error(e.message || '加载场景列表失败')
  } finally {
    loading.value = false
  }
}

async function pollStatus() {
  if (pollInFlight) return
  pollInFlight = true
  try {
    status.value = await getScenarioStatus()
  } catch {
    /* 后端未就绪时静默，下一轮再试 */
  } finally {
    pollInFlight = false
  }
}

async function refreshAll() {
  await refreshList()
  await pollStatus()
}

async function save(asNew) {
  const payload = buildPayload()
  if (asNew) {
    payload.id = ''
    if (payload.name.trim()) payload.name = `${payload.name.trim()}-副本`
  }

  // 时间乱序：明确告诉用户哪一行早于上一行，本次保存失败（不静默重排）
  const issues = findOrderIssues(payload)
  if (issues.length) {
    try {
      await ElMessageBox.alert(describeOrderIssue(issues[0]), '时间顺序有误，未保存', {
        type: 'error',
        confirmButtonText: '知道了'
      })
    } catch {
      /* 关掉弹窗同样算保存失败 */
    }
    return
  }

  const errors = validateScenario(payload)
  if (errors.length) {
    ElMessage.error(errors[0])
    return
  }

  saving.value = true
  try {
    const saved = await putScenario(payload)
    await refreshList()
    isNew.value = false
    applyScenario(saved)
    runId.value = saved.id
    runSpeed.value = saved.speed
    ElMessage.success(asNew ? '已另存为新场景' : '场景已保存')
  } catch (e) {
    ElMessage.error(e.message || '保存失败')
  } finally {
    saving.value = false
  }
}

function revert() {
  if (isNew.value) return
  loadScenario(form.id)
}

async function remove() {
  if (isNew.value) return
  try {
    await ElMessageBox.confirm(`确定删除场景「${form.name}」？删除后不可恢复。`, '删除场景', {
      type: 'warning',
      confirmButtonText: '删除',
      cancelButtonText: '取消'
    })
  } catch {
    return
  }

  try {
    await deleteScenario(form.id)
    ElMessage.success('场景已删除')
    await refreshList()
    if (scenarios.value.length) await loadScenario(scenarios.value[0].id)
    else newScenario()
  } catch (e) {
    ElMessage.error(e.message || '删除失败')
  }
}

async function runSelected() {
  if (!runId.value) return
  running.value = true
  try {
    status.value = await runScenario(runId.value, Number(runSpeed.value))
    const name = scenarios.value.find(s => s.id === runId.value)?.name || ''
    ElMessage.success(`场景「${name}」已开始运行`)
  } catch (e) {
    ElMessage.error(e.message || '运行失败')
  } finally {
    running.value = false
  }
}

async function stopRun() {
  try {
    status.value = await stopScenario()
    ElMessage.info('已停止，各量保持当前值')
  } catch (e) {
    ElMessage.error(e.message || '停止失败')
  }
}

function onRowClick(row) {
  if (busy.value) return
  loadScenario(row.id)
}

function rowClassName({ row }) {
  return row.id === form.id ? 'is-selected' : ''
}

/** 新增的点默认 00:00:00，由用户自己改成需要的时刻。 */
function addPoint(key) {
  const points = form[key].points
  const last = points[points.length - 1]
  points.push({
    hours: '00',
    minutes: '00',
    seconds: '00',
    value: last && Number.isFinite(last.value) ? last.value : DEFAULT_POINT_VALUE[key]
  })
}

function removePoint(key, index) {
  form[key].points.splice(index, 1)
}

function onTimeInput(row, part, value) {
  row[part] = sanitizeTimePart(part, value)
}

function onTimeBlur(row, part) {
  row[part] = normalizeTimePart(part, row[part])
}

/** 各曲线第一处时间乱序（没有则为 null），用于标红和保存前的提示。 */
const orderIssues = computed(() => {
  const map = {}
  for (const issue of findOrderIssues(form)) map[issue.key] = issue
  return map
})

function orderIssue(key) {
  return orderIssues.value[key] || null
}

const csvInput = ref(null)

/** 导出模板：UTF-8 带 BOM 的 CSV，Excel 可直接打开；示例行按时间递增，可原样导回。 */
function exportTemplate() {
  const blob = new Blob([buildTemplateCsv()], { type: 'text/csv;charset=utf-8' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = '场景复现-曲线模板.csv'
  document.body.appendChild(link)
  link.click()
  link.remove()
  URL.revokeObjectURL(url)
  ElMessage.success('模板已导出')
}

function pickCsv() {
  if (!csvInput.value) return
  csvInput.value.value = ''   // 清空后允许连续选同一个文件
  csvInput.value.click()
}

function importFailure(message) {
  ElMessage({ type: 'error', message: `导入失败：${message}`, duration: 6000, showClose: true })
}

/** 导入只改编辑器里的四条曲线，不会自动保存。 */
async function onCsvSelected(event) {
  const file = event.target.files?.[0]
  if (!file) return

  let decoded
  try {
    decoded = decodeCsvBytes(await file.arrayBuffer())
  } catch (e) {
    importFailure(e.message || '读取文件失败')
    return
  }
  if (!decoded.ok) {
    importFailure(decoded.error)
    return
  }

  const parsed = parseScenarioCsv(decoded.text)
  if (!parsed.ok) {
    importFailure(parsed.error)
    return
  }

  // 覆盖前确认：编辑器里已有的曲线会被文件里的数据替换
  const hasPoints = CURVE_SPECS.some(spec => form[spec.key].points.length > 0)
  if (hasPoints) {
    try {
      await ElMessageBox.confirm('导入会用 CSV 里的数据覆盖当前四条曲线，未保存的修改会丢失。', '导入 CSV', {
        type: 'warning',
        confirmButtonText: '覆盖并导入',
        cancelButtonText: '取消'
      })
    } catch {
      return
    }
  }

  for (const spec of CURVE_SPECS) {
    form[spec.key] = {
      points: parsed.curves[spec.key].points.map(p => ({ ...secondsToParts(p.timeSeconds), value: p.value }))
    }
  }

  const counts = CURVE_SPECS.map(spec => `${spec.label} ${form[spec.key].points.length} 点`).join('、')
  ElMessage.success(`已导入 ${parsed.rowCount} 行：${counts}。核对无误后点保存`)
}

function chartOption(specs) {
  return {
    animation: false,
    grid: { left: 58, right: 58, top: 34, bottom: 42 },
    tooltip: {
      trigger: 'axis',
      valueFormatter: v => (v == null ? '—' : Number(v).toFixed(2))
    },
    legend: { top: 0, itemWidth: 14, itemHeight: 8 },
    xAxis: {
      type: 'value',
      name: '场景时间',
      nameLocation: 'middle',
      nameGap: 28,
      min: 0,
      splitLine: { lineStyle: { color: '#f0f2f5' } },
      axisLabel: { formatter: v => formatDuration(v) }
    },
    yAxis: specs.map((spec, i) => ({
      type: 'value',
      name: spec.unit,
      position: i === 0 ? 'left' : 'right',
      scale: true,
      splitLine: { show: i === 0, lineStyle: { color: '#f0f2f5' } }
    })),
    series: specs.map((spec, i) => {
      const data = toSeriesData(form[spec.key].points)
      return {
        name: `${spec.label} (${spec.unit})`,
        type: 'line',
        yAxisIndex: i,
        // 只画趋势，不画每个点；只有一个点时没有趋势可画，留个标记免得图上一片空白
        symbol: data.length >= 2 ? 'none' : 'circle',
        symbolSize: 6,
        data,
        lineStyle: { width: 2, color: spec.color },
        itemStyle: { color: spec.color }
      }
    })
  }
}

function renderCharts() {
  if (loadChartEl.value && !loadChart) {
    loadChart = echarts.init(loadChartEl.value)
    window.addEventListener('resize', resizeCharts)
  }
  if (envChartEl.value && !envChart)
    envChart = echarts.init(envChartEl.value)

  loadChart?.setOption(chartOption(CURVE_SPECS.slice(0, 2)), true)
  envChart?.setOption(chartOption(CURVE_SPECS.slice(2)), true)
}

function resizeCharts() {
  loadChart?.resize()
  envChart?.resize()
}

watch(
  () => CURVE_SPECS.map(spec => form[spec.key].points),
  () => nextTick(renderCharts),
  { deep: true }
)

watch(runId, id => {
  const s = scenarios.value.find(item => item.id === id)
  if (s) runSpeed.value = s.speed
})

onMounted(async () => {
  await refreshAll()
  if (scenarios.value.length) await loadScenario(scenarios.value[0].id)
  else newScenario()
  pollTimer = setInterval(pollStatus, 1000)
  nextTick(renderCharts)
})

onBeforeUnmount(() => {
  if (pollTimer) clearInterval(pollTimer)
  window.removeEventListener('resize', resizeCharts)
  loadChart?.dispose()
  envChart?.dispose()
  loadChart = null
  envChart = null
})
</script>

<style scoped>
.scenarios-page { display: flex; flex-direction: column; gap: 12px; }
.run-bar { display: flex; flex-direction: column; gap: 8px; }
.run-row { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 12px; }
.run-actions { display: flex; gap: 8px; margin-left: auto; }
.run-progress { display: flex; flex-direction: column; gap: 4px; }
.run-values { display: flex; flex-wrap: wrap; gap: 4px 16px; }
.meta { font-size: 13px; color: #909399; }
.option-meta { float: right; color: #909399; font-size: 12px; margin-left: 12px; }
.hint { margin: 0; color: #606266; font-size: 12px; line-height: 1.6; }
.inline-hint { margin: 0 0 6px; color: #909399; font-size: 12px; }

.scenario-layout {
  display: grid;
  grid-template-columns: 420px minmax(0, 1fr);
  gap: 12px;
  align-items: start;
}
.list-card { position: sticky; top: 0; }
.list-head { display: flex; align-items: baseline; justify-content: space-between; margin-bottom: 8px; }
.list-actions { margin-top: 8px; }

.editor-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 4px; }
.editor-form { margin-top: 4px; }
.form-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  column-gap: 18px;
}
.chart-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
  margin-bottom: 12px;
}
.chart-box { border: 1px solid #ebeef5; border-radius: 6px; padding: 8px 10px; }
.chart-title { font-size: 13px; font-weight: 600; color: #303133; }
.curve-chart { width: 100%; height: 220px; }
.curve-toolbar { display: flex; align-items: center; flex-wrap: wrap; gap: 6px 12px; margin-bottom: 8px; }
.curve-toolbar-title { font-size: 13px; font-weight: 600; color: #303133; }
.curve-toolbar-actions { display: flex; align-items: center; gap: 8px; margin-left: auto; }
.hidden-file { display: none; }
.curve-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}
.curve-box { border: 1px solid #ebeef5; border-radius: 6px; padding: 8px 10px; }
.curve-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-bottom: 4px; }
.curve-name { font-size: 13px; font-weight: 600; color: #303133; }
.curve-dot { display: inline-block; width: 10px; height: 10px; border-radius: 50%; margin-right: 6px; }
.curve-table { margin-bottom: 4px; }
.time-inputs { display: flex; align-items: center; gap: 2px; }
.time-part { width: 54px; }
.time-part :deep(.el-input__inner) { text-align: center; padding: 0 4px; font-variant-numeric: tabular-nums; }
.time-sep { color: #909399; padding: 0 1px; }
.order-warning { margin: 0 0 6px; color: #f56c6c; font-size: 12px; line-height: 1.5; }
.scenarios-page :deep(.el-table .is-out-of-order) { background: #fef0f0; }
.editor-actions { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-top: 14px; }
.scenarios-page :deep(.el-table .is-selected) { background: #ecf5ff; }

@media (max-width: 1200px) {
  .scenario-layout { grid-template-columns: 1fr; }
  .list-card { position: static; }
  .form-grid, .chart-grid, .curve-grid { grid-template-columns: 1fr; }
}
</style>
