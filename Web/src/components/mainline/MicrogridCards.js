import { defineComponent, h } from 'vue'

export function createMicrogridCards({
  boxW,
  getDraft,
  setDraft,
  fmtVolt,
  fmtHz,
  fmtKw,
  fmtKvar,
  dgAlarmCompact,
  stsRunLabels,
  stsModeLabels,
  dgStateLabels
}) {
  /** STS 受保护负载实时调功卡片：对齐 .svg-device-box 规范，支持实时设定消耗 P（≥0）/ Q。 */
  const ProtectedLoadCard = defineComponent({
    props: { load: Object, entry: Object, x: Number, y: Number },
    emits: ['sts-load-set-power'],
    setup(p, { emit }) {
      return () => {
        const ld = p.entry?.load || {}
        const branchId = p.entry?.branchId || ''
        const assetId = ld.id || p.load?.id || ''
        const draftHost = { side: `stsload-${assetId}` }
        const halfW = boxW / 2
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: boxW, height: 102 }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box load-box' }, [
              h('div', { class: 'box-title', title: p.load?.label || ld.name || '受保护负载' },
                p.load?.label || ld.name || '受保护负载'),
              h('div', { class: 'box-line' }, `P:${fmtKw(ld.activePowerKw)} · Q:${fmtKvar(ld.reactivePowerKvar)}`),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'P(kW)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'p', ld.activePowerKw ?? 0),
                    onInput: (e) => setDraft(draftHost, 'p', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kw = Number(getDraft(draftHost, 'p', ld.activePowerKw))
                      if (!Number.isFinite(kw) || kw < 0) return
                      emit('sts-load-set-power', { branchId, assetId, activePowerKw: kw })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'Q(kvar)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'q', ld.reactivePowerKvar ?? 0),
                    onInput: (e) => setDraft(draftHost, 'q', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kvar = Number(getDraft(draftHost, 'q', ld.reactivePowerKvar))
                      if (!Number.isFinite(kvar)) return
                      emit('sts-load-set-power', { branchId, assetId, reactivePowerKvar: kvar })
                    }
                  }, '设定')
                ])
              ])
            ])
          ])
        ])
      }
    }
  })

  /** STS 主接线卡片：对齐全站设备卡规范（标题+状态徽标 / 分层数据行 / 贴底 .box-controls）。 */
  const StsCard = defineComponent({
    props: { card: Object, live: Object, x: Number, y: Number, w: Number, h: Number },
    emits: ['sts-transfer', 'sts-open', 'sts-reset'],
    setup(p, { emit }) {
      return () => {
        const c = p.card || {}
        const live = p.live || null
        const dev = live?.snapshot?.device
        const net = live?.snapshot?.protectedOutput
        const runState = dev != null ? Number(dev.runState) : null
        const runLabel = runState != null ? (stsRunLabels[runState] ?? '—') : ''
        const badgeClass = runState === 1 || runState === 2
          ? 'state-badge badge-on'
          : runState === 3
            ? 'state-badge badge-fault'
            : 'state-badge badge-off'
        const srcAText = c.sourceAText || c.sourceAId || '未绑定'
        const srcBText = c.sourceBText || c.sourceBId || '未绑定'

        const lines = [
          { text: `A路:${srcAText}`, active: runState === 1 },
          { text: `B路:${srcBText}`, active: runState === 2 }
        ]
        if (dev && net) {
          const modeLabel = stsModeLabels[net.supplyMode] || net.supplyMode || '—'
          lines.push({ text: `模式:${modeLabel}` })
          lines.push({ text: `母线:${fmtVolt(net.lineVoltageV)} / ${fmtHz(net.frequencyHz)}` })
          const unserved = Number(net.unservedLoadActivePowerKw) || 0
          lines.push({
            text: unserved > 0.05
              ? `负荷:供${fmtKw(net.servedLoadActivePowerKw)} / 缺${fmtKw(unserved)}`
              : `负荷:已供 ${fmtKw(net.servedLoadActivePowerKw)}`
          })
        } else {
          lines.push({ text: `输出:${c.protectedLoadLabel || '未接线'}` })
          lines.push({ text: `负荷:P ${fmtKw(c.protectedLoadActivePowerKw)} / Q ${fmtKvar(c.protectedLoadReactivePowerKvar)}` })
          if (c.protectedPvCount || c.protectedStorageCount) {
            lines.push({ text: `下挂:光伏 ${c.protectedPvCount || 0} · 储能 ${c.protectedStorageCount || 0}` })
          }
        }

        const controls = live
          ? h('div', { class: 'box-controls' }, [
              h('div', { class: 'box-actions' }, [
                h('button', {
                  type: 'button',
                  class: ['act-btn', 'act-on', runState === 1 ? 'act-active' : ''],
                  onClick: (e) => { e.stopPropagation(); emit('sts-transfer', 'A') }
                }, '切 A 路'),
                h('button', {
                  type: 'button',
                  class: ['act-btn', 'act-on', runState === 2 ? 'act-active' : ''],
                  onClick: (e) => { e.stopPropagation(); emit('sts-transfer', 'B') }
                }, '切 B 路')
              ]),
              h('div', { class: 'box-actions' }, [
                h('button', {
                  type: 'button', class: 'act-btn act-off',
                  onClick: (e) => { e.stopPropagation(); emit('sts-open') }
                }, '分闸'),
                h('button', {
                  type: 'button', class: 'act-btn act-clear',
                  onClick: (e) => { e.stopPropagation(); emit('sts-reset') }
                }, '复位')
              ])
            ])
          : h('div', { class: 'box-controls' }, [
              h('div', { class: 'box-line muted' }, '运行时未加载')
            ])

        return h('g', [
          h('foreignObject', { x: p.x, y: p.y, width: p.w, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box sts-box' }, [
              h('div', {
                class: 'box-title box-title-flex',
                title: `${c.label || 'STS'} · ${c.profileLabel || ''}`
              }, [
                h('span', { class: 'box-title-main' }, [
                  c.label || 'STS',
                  c.profileLabel ? h('span', { class: 'box-title-meta' }, ` ${c.profileLabel}`) : null
                ]),
                runLabel ? h('span', { class: badgeClass }, runLabel) : null
              ]),
              ...lines.map(item => h('div', {
                class: ['box-line', item.active ? 'line-active' : ''],
                title: item.text
              }, item.active ? `● ${item.text}` : item.text)),
              controls
            ])
          ])
        ])
      }
    }
  })

  /** 柴发主接线卡片：对齐全站设备卡规范（标题+容量 / 分层遥测行 / 贴底 .box-controls）。 */
  const DieselCard = defineComponent({
    props: { card: Object, live: Object, x: Number, y: Number, w: Number, h: Number },
    emits: ['diesel-start', 'diesel-stop', 'diesel-reset'],
    setup(p, { emit }) {
      return () => {
        const c = p.card || {}
        const live = p.live || null
        const runState = live != null ? Number(live.runState) : null
        const stateText = runState != null ? (dgStateLabels[runState] ?? '—') : ''
        const ratedText = Number(c.ratedPowerKw) > 0 ? `${Number(c.ratedPowerKw).toFixed(0)}kW` : ''
        const voltText = Number(c.voltageV) > 0 ? fmtVolt(c.voltageV) : '35.0 kV'
        const badgeClass = runState === 3 || runState === 7 || runState === 8
          ? 'state-badge badge-on'
          : runState === 6
            ? 'state-badge badge-fault'
            : 'state-badge badge-off'

        const lines = []
        if (live) {
          let brkText = `断路器:${live.breakerClosed ? '合' : '分'}`
          if (live.enableIslandMode) {
            brkText += live.islandGridForming
              ? ' · 构网'
              : live.reconnectReady ? ' · 可回并' : ''
          }
          lines.push({ text: brkText })
          lines.push({ text: `P实:${fmtKw(live.outputActivePowerKw)}` })
          lines.push({ text: `Q实:${fmtKvar(live.outputReactivePowerKvar)}` })
          const alarmText = dgAlarmCompact(live.alarms)
          if (alarmText) {
            lines.push({ text: `告警:${alarmText}`, danger: true })
          } else if (c.directToSts) {
            lines.push({ text: `接入:直连 STS ${c.directStsInput || 'B'}路` })
          } else {
            lines.push({ text: `PF:${Number(live.powerFactor || 0).toFixed(2)} · ${voltText}` })
          }
        } else {
          lines.push({ text: `额定:${fmtKw(c.ratedPowerKw)}` })
          lines.push({ text: `电压:${voltText}` })
          if (c.directToSts) lines.push({ text: `接入:直连 STS ${c.directStsInput || 'B'}路` })
        }

        const controls = live
          ? h('div', { class: 'box-controls' }, [
              h('div', { class: 'box-actions' }, [
                h('button', {
                  type: 'button', class: 'act-btn act-on',
                  onClick: (e) => { e.stopPropagation(); emit('diesel-start') }
                }, '启动'),
                h('button', {
                  type: 'button', class: 'act-btn act-off',
                  onClick: (e) => { e.stopPropagation(); emit('diesel-stop') }
                }, '停机'),
                h('button', {
                  type: 'button', class: 'act-btn act-clear',
                  onClick: (e) => { e.stopPropagation(); emit('diesel-reset') }
                }, '复位')
              ])
            ])
          : h('div', { class: 'box-controls' }, [
              h('div', { class: 'box-line muted' }, '运行时未加载')
            ])

        return h('g', [
          h('foreignObject', { x: p.x, y: p.y, width: p.w, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box diesel-box' }, [
              h('div', {
                class: 'box-title box-title-flex',
                title: `${c.label || '柴发机组'}${ratedText ? ` · ${ratedText}` : ''}`
              }, [
                h('span', { class: 'box-title-main' }, [
                  c.label || '柴发机组',
                  ratedText ? h('span', { class: 'box-title-meta' }, ` ${ratedText}`) : null
                ]),
                stateText ? h('span', { class: badgeClass }, stateText) : null
              ]),
              ...lines.map(item => h('div', {
                class: ['box-line', item.danger ? 'line-danger' : ''],
                title: item.text
              }, item.text)),
              controls
            ])
          ])
        ])
      }
    }
  })

  return { ProtectedLoadCard, StsCard, DieselCard }
}
