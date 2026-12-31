import { defineComponent, h } from 'vue'

export function createStorageCards({ boxW, getDraft, setDraft, deviceHeadingParts }) {
  const PcsCard = defineComponent({
    props: { channel: Object, card: Object, x: Number, y: Number, h: Number },
    emits: ['pcs-start', 'pcs-stop', 'pcs-set-power', 'pcs-set-reactive'],
    setup(p, { emit }) {
      return () => {
        const ch = p.channel
        const halfW = boxW / 2
        const side = ch.slotInUnit === 1 ? 'B' : 'A'
        const heading = deviceHeadingParts(p.card, `PCS-${side} (PCS${ch.pcsNumber})`)
        const headingTitle = [heading.primary, heading.meta, `运行编号 PCS${ch.pcsNumber}`]
          .filter(Boolean).join(' · ')
        const lines = [
          ch.pcsDeviceState, ch.pcsStartStop, ch.pcsTargetP, ch.pcsActualP,
          ch.pcsTargetQ, ch.pcsActualQ, ch.pcsBlackStart,
          ch.pcsGridMode !== '—' ? `模式:${ch.pcsGridMode}` : null
        ].filter(Boolean)
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: boxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box pcs-box' }, [
              h('div', { class: 'box-title', title: headingTitle }, [
                heading.primary,
                heading.meta ? h('span', { class: 'box-title-meta' }, ` ${heading.meta}`) : null
              ]),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'P设(kW)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(ch, 'p', ch.targetActivePowerKw),
                    onInput: (e) => setDraft(ch, 'p', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kw = Number(getDraft(ch, 'p', ch.targetActivePowerKw))
                      if (!Number.isFinite(kw)) return
                      emit('pcs-set-power', {
                        pcsNumber: ch.pcsNumber, emuUnit: ch.emuUnitNumber, ytPoint: ch.activePowerYtPoint, powerKw: kw,
                        stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId
                      })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'Q设(kvar)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(ch, 'q', ch.targetReactivePowerKvar),
                    onInput: (e) => setDraft(ch, 'q', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kvar = Number(getDraft(ch, 'q', ch.targetReactivePowerKvar))
                      if (!Number.isFinite(kvar)) return
                      emit('pcs-set-reactive', {
                        pcsNumber: ch.pcsNumber, emuUnit: ch.emuUnitNumber, ytPoint: ch.reactivePowerYtPoint, reactiveKvar: kvar,
                        stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId
                      })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'box-actions' }, [
                  h('button', {
                    type: 'button', class: 'act-btn act-on',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('pcs-start', ch.stsBranchId ? { stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId } : ch.pcsNumber)
                    }
                  }, '启动'),
                  h('button', {
                    type: 'button', class: 'act-btn act-off',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('pcs-stop', ch.stsBranchId ? { stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId } : ch.pcsNumber)
                    }
                  }, '停机')
                ])
              ])
            ])
          ])
        ])
      }
    }
  })

  const BmsCard = defineComponent({
    props: { channel: Object, card: Object, x: Number, y: Number, h: Number },
    emits: ['bms-power-on', 'bms-power-off', 'bms-fault-clear', 'bms-set-soc'],
    setup(p, { emit }) {
      return () => {
        const ch = p.channel
        const halfW = boxW / 2
        const heading = deviceHeadingParts(p.card, `BMS${ch.compartmentNumber} 电池堆`)
        const headingTitle = [heading.primary, heading.meta, `运行编号 BMS${ch.compartmentNumber}`]
          .filter(Boolean).join(' · ')
        const lines = [
          ch.bmsCompact,
          ch.bmsRunStatus || '运行:—',
          ch.bmsAirConditioner,
          ch.bmsEnergy || `累计充 ${(ch.cumulativeChargeEnergyKwh ?? 0).toFixed(1)} / 放 ${(ch.cumulativeDischargeEnergyKwh ?? 0).toFixed(1)} kWh`,
          `并网:${ch.gridConnect}`,
          ch.bmsBlackStart
        ].filter(Boolean)
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: boxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box bms-box' }, [
              h('div', { class: 'box-title', title: headingTitle }, [
                heading.primary,
                heading.meta ? h('span', { class: 'box-title-meta' }, ` ${heading.meta}`) : null
              ]),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'SOC(%)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(ch, 'soc', ch.socPercent),
                    onInput: (e) => setDraft(ch, 'soc', e.target.value),
                    onKeydown: (e) => {
                      if (e.key === 'Enter') {
                        e.preventDefault()
                        const pct = Number(getDraft(ch, 'soc', ch.socPercent))
                        if (!Number.isFinite(pct)) return
                        emit('bms-set-soc', {
                          bmsNumber: ch.compartmentNumber, socPercent: pct,
                          stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId
                        })
                      }
                    }
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const pct = Number(getDraft(ch, 'soc', ch.socPercent))
                      if (!Number.isFinite(pct)) return
                      emit('bms-set-soc', {
                        bmsNumber: ch.compartmentNumber, socPercent: pct,
                        stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId
                      })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'box-actions' }, [
                  h('button', {
                    type: 'button', class: 'act-btn act-on',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('bms-power-on', ch.stsBranchId ? { stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId } : ch.compartmentNumber)
                    }
                  }, '上电'),
                  h('button', {
                    type: 'button', class: 'act-btn act-off',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('bms-power-off', ch.stsBranchId ? { stsBranchId: ch.stsBranchId, stsAssetId: ch.stsAssetId } : ch.compartmentNumber)
                    }
                  }, '下电')
                ]),
                h('div', { class: 'box-actions' }, [
                  h('button', { type: 'button', class: 'act-btn act-clear', onClick: (e) => { e.stopPropagation(); emit('bms-fault-clear', ch.compartmentNumber) } }, '故障清除')
                ])
              ])
            ])
          ])
        ])
      }
    }
  })

  return { PcsCard, BmsCard }
}
