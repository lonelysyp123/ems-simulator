import { getHealth } from './api.js'
import { updateSystemProgress } from './systemLock.js'

/**
 * 等待后端重启完成：先等旧进程下线，再轮询 /api/health 直到 status=ok。
 * 与「工程配置 → 确认并重新初始化」相同的等待节奏，供其它需要重启的配置页复用。
 */
export async function waitBackendReady(timeoutMs = 90000) {
  const start = Date.now()

  updateSystemProgress(38, '正在停止当前仿真进程…', '等待后端下线')
  for (let i = 0; i < 40; i++) {
    try {
      await getHealth()
      updateSystemProgress(38 + Math.min(12, Math.round((i / 40) * 12)), '正在停止当前仿真进程…', '等待后端下线')
      await new Promise(r => setTimeout(r, 300))
    } catch {
      break
    }
  }

  updateSystemProgress(52, '后端已停止，正在重新拉起…', '等待后端就绪')
  while (Date.now() - start < timeoutMs) {
    const elapsed = Date.now() - start
    const t = Math.min(1, elapsed / Math.max(timeoutMs * 0.45, 1))
    updateSystemProgress(
      Math.min(88, 52 + Math.round(t * 36)),
      '正在等待模拟器就绪（设备与 Modbus 重建中）…',
      '等待后端就绪'
    )
    try {
      const h = await getHealth()
      if (h?.status === 'ok') {
        updateSystemProgress(92, '后端已就绪，正在同步配置…', '同步配置')
        return true
      }
    } catch { /* still down */ }
    await new Promise(r => setTimeout(r, 800))
  }
  return false
}
