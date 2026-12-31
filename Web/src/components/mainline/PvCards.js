import { defineComponent, h } from 'vue'

export function createPvCards({ boxW, xfmrBoxW, getDraft, setDraft, capPanel, pvConfigLayoutText }) {
  const PvXfmrCard = defineComponent({
    props: { unit: Object, live: Object, x: Number, y: Number, h: Number },
    emits: ['pv-start', 'pv-stop', 'pv-set-power', 'pv-set-reactive'],
    setup(p, { emit }) {
      return () => {
        const u = p.unit || {}
        const live = p.live || {}
        const pvNumber = live.pvNumber || ((u.pvIndex ?? 0) + 1)
        const draftHost = { pvNumber }
        const halfW = xfmrBoxW / 2
        const pKw = live.activePowerKw
        const qKvar = live.reactivePowerKvar
        const running = live.running === true || Number(live.onOff) === 1
        const standby = running && (live.standby === true
          || (Math.abs(Number(live.targetActivePowerKw) || 0) <= 0.01
            && Math.abs(Number(pKw) || 0) <= 0.01))
        const invCount = Number(u.inverterCount)
        const gridCount = invCount > 0
          ? invCount
          : (live.gridConnectedDeviceCount != null ? live.gridConnectedDeviceCount : null)
        const lines = [
          `${u.unitXfLabel || ''} · ${Number(u.xfRatedKva || 0).toFixed(0)} kVA`,
          `逆变器 ${u.inverterCount}×${Number(u.inverterRatedKw || 0).toFixed(0)} kW`,
          `实时 P ${pKw == null ? '—' : `${Number(pKw).toFixed(1)} kW`}`,
          `实时 Q ${qKvar == null ? '—' : `${Number(qKvar).toFixed(1)} kvar`}`,
          `可发 ${live.maximumDischargePowerKw == null ? '—' : `${Number(live.maximumDischargePowerKw).toFixed(1)} kW`}`,
          `状态 ${standby ? '待机' : (running ? '运行' : '停机')}${gridCount != null ? ` · 并网 ${gridCount}` : ''}`
        ]
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: xfmrBoxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box pv-xfmr-box' }, [
              h('div', { class: 'box-title' }, '箱变'),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'P设(kW)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'p', live.targetActivePowerKw ?? u.totalRatedKw),
                    onInput: (e) => setDraft(draftHost, 'p', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kw = Number(getDraft(draftHost, 'p', live.targetActivePowerKw))
                      if (!Number.isFinite(kw)) return
                      emit('pv-set-power', { pvNumber, powerKw: kw })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'Q设(kvar)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'q', live.targetReactivePowerKvar ?? 0),
                    onInput: (e) => setDraft(draftHost, 'q', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const kvar = Number(getDraft(draftHost, 'q', live.targetReactivePowerKvar))
                      if (!Number.isFinite(kvar)) return
                      emit('pv-set-reactive', { pvNumber, reactiveKvar: kvar })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'box-actions' }, [
                  h('button', {
                    type: 'button', class: 'act-btn act-on',
                    onClick: (e) => { e.stopPropagation(); emit('pv-start', pvNumber) }
                  }, '启动'),
                  h('button', {
                    type: 'button', class: 'act-btn act-off',
                    onClick: (e) => { e.stopPropagation(); emit('pv-stop', pvNumber) }
                  }, '停机')
                ])
              ])
            ])
          ])
        ])
      }
    }
  })

  const PvArrayCard = defineComponent({
    props: { group: Object, live: Object, pvNumber: Number, x: Number, y: Number, h: Number },
    emits: ['pv-set-temp', 'pv-set-angle', 'pv-set-albedo'],
    setup(p, { emit }) {
      return () => {
        const g = p.group || {}
        const live = p.live || {}
        const side = g.side || live.side || 'A'
        const pvNumber = p.pvNumber || 0
        const draftHost = { pvNumber, side }
        const halfW = boxW / 2
        const gPoa = live.planeOfArrayWm2
        const tCell = live.cellTemperatureC
        const pNow = live.activePowerKw
        const pAvail = live.availableAcPowerKw
        const vdc = live.dcVoltageV
        const idc = live.dcCurrentA
        const layout = pvConfigLayoutText(g.modulesPerString, g.stringCount, g.inverterCount)
        const irr = gPoa == null ? '—' : `${Number(gPoa).toFixed(0)} W/㎡`
        const cell = tCell == null ? '—' : `${Number(tCell).toFixed(1)}℃`
        const lines = [
          `有功 ${pNow == null ? '—' : `${Number(pNow).toFixed(0)}`}  可发 ${pAvail == null ? '—' : `${Number(pAvail).toFixed(0)}`}`,
          `直流 ${vdc == null ? '—' : `${Number(vdc).toFixed(0)}V`} / ${idc == null ? '—' : `${Number(idc).toFixed(0)}A`}`,
          `辐照 ${irr}  组件 ${cell}`
        ]
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: boxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box pv-array-box' }, [
              h('div', { class: 'box-title' }, [
                `光伏方阵${side}`,
                layout ? h('span', { class: 'box-title-meta' }, ` ${layout}`) : null
              ]),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, '环境℃'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 't', live.ambientTemperatureC ?? 25),
                    onInput: (e) => setDraft(draftHost, 't', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const temperatureC = Number(getDraft(draftHost, 't', live.ambientTemperatureC))
                      if (!Number.isFinite(temperatureC)) return
                      emit('pv-set-temp', { pvNumber, side, temperatureC })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, '入射角°'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'ang', live.incidenceAngleDeg ?? 90),
                    onInput: (e) => setDraft(draftHost, 'ang', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const angleDeg = Number(getDraft(draftHost, 'ang', live.incidenceAngleDeg))
                      if (!Number.isFinite(angleDeg)) return
                      emit('pv-set-angle', { pvNumber, side, angleDeg })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, '反照率'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'alb', live.albedo ?? 0),
                    onInput: (e) => setDraft(draftHost, 'alb', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const albedo = Number(getDraft(draftHost, 'alb', live.albedo))
                      if (!Number.isFinite(albedo)) return
                      emit('pv-set-albedo', { pvNumber, side, albedo })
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

  const PvChainPcsCard = defineComponent({
    props: { card: Object, live: Object, pvNumber: Number, x: Number, y: Number, h: Number },
    emits: ['pv-pcs-set-power', 'pv-pcs-set-reactive', 'pv-pcs-start', 'pv-pcs-stop'],
    setup(p, { emit }) {
      return () => {
        const c = p.card || {}
        const live = p.live
        const pvNumber = p.pvNumber || 0
        const inverterNumber = (c.inverterIndex ?? 0) + 1
        const draftHost = { pvNumber, side: `pcs${c.inverterIndex ?? 0}` }
        const halfW = (c.w || boxW) / 2
        const num = (v, digits, suffix) => (live == null || v == null || v === '' ? '—' : `${Number(v).toFixed(digits)}${suffix}`)
        const pvStandby = live != null
          && (live.running === true || Number(live.onOff) === 1)
          && Math.abs(Number(live.activePowerSettingKw) || 0) <= 0.01
          && Math.abs(Number(live.activePowerKw) || 0) <= 0.01
        const lines = [
          `状态:${pvStandby ? '待机' : (live?.stateText || '—')}`,
          `启停:${live == null ? '—' : live.onOff}`,
          `P设:${num(live?.activePowerSettingKw, 1, 'kW')}`,
          `P实:${num(live?.activePowerKw, 1, 'kW')}`,
          `Q设:${num(live?.reactivePowerSettingKvar, 1, 'kvar')}`,
          `Q实:${num(live?.reactivePowerKvar, 1, 'kvar')}`,
          `可发:${num(live?.availableAcPowerKw, 1, 'kW')}`
        ]
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: c.w || boxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box pcs-box' }, [
              h('div', { class: 'box-title' }, c.title || `光伏PCS${inverterNumber}`),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'P设(kW)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'p', live?.activePowerSettingKw ?? 0),
                    onInput: (e) => setDraft(draftHost, 'p', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const powerKw = Number(getDraft(draftHost, 'p', live?.activePowerSettingKw))
                      if (!Number.isFinite(powerKw) || powerKw < 0) return
                      emit('pv-pcs-set-power', {
                        pvNumber, inverterNumber, powerKw,
                        stsBranchId: live?.stsBranchId, stsAssetId: live?.stsAssetId
                      })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'power-row' }, [
                  h('label', { class: 'power-label' }, 'Q设(kvar)'),
                  h('input', {
                    type: 'text', inputMode: 'decimal', class: 'power-input',
                    value: getDraft(draftHost, 'q', live?.reactivePowerSettingKvar ?? 0),
                    onInput: (e) => setDraft(draftHost, 'q', e.target.value)
                  }),
                  h('button', {
                    type: 'button', class: 'act-btn act-set',
                    onClick: (e) => {
                      e.stopPropagation()
                      const reactiveKvar = Number(getDraft(draftHost, 'q', live?.reactivePowerSettingKvar))
                      if (!Number.isFinite(reactiveKvar)) return
                      emit('pv-pcs-set-reactive', {
                        pvNumber, inverterNumber, reactiveKvar,
                        stsBranchId: live?.stsBranchId, stsAssetId: live?.stsAssetId
                      })
                    }
                  }, '设定')
                ]),
                h('div', { class: 'box-actions' }, [
                  h('button', {
                    type: 'button', class: 'act-btn act-on',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('pv-pcs-start', {
                        pvNumber, inverterNumber,
                        stsBranchId: live?.stsBranchId, stsAssetId: live?.stsAssetId
                      })
                    }
                  }, '启动'),
                  h('button', {
                    type: 'button', class: 'act-btn act-off',
                    onClick: (e) => {
                      e.stopPropagation()
                      emit('pv-pcs-stop', {
                        pvNumber, inverterNumber,
                        stsBranchId: live?.stsBranchId, stsAssetId: live?.stsAssetId
                      })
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

  const PvChainArrayCard = defineComponent({
    props: { card: Object, live: Object, inverterLive: Object, pvNumber: Number, x: Number, y: Number, h: Number },
    emits: ['pv-set-max', 'pv-clear-max', 'pv-set-temp', 'pv-set-angle'],
    setup(p, { emit }) {
      return () => {
        const c = p.card || {}
        const live = p.live
        const pvNumber = p.pvNumber || 0
        const side = c.side || 'A'
        const inverterIndex = Number.isInteger(c.inverterIndex) ? c.inverterIndex : 0
        const inverterNumber = inverterIndex + 1
        const inv = p.inverterLive
        const panel = capPanel(pvNumber, inverterIndex, inv)
        const draftHost = { pvNumber, side }
        const halfW = (c.w || boxW) / 2
        const dash = (v, digits, suffix = '') => (v == null || v === '' ? '—' : `${Number(v).toFixed(digits)}${suffix}`)
        const lines = [
          `有功 ${dash(inv?.activePowerKw ?? live?.activePowerKw, 0)}  可发 ${dash(inv?.availableAcPowerKw ?? live?.availableAcPowerKw, 0)}`,
          `直流 ${dash(live?.dcVoltageV, 0, 'V')} / ${dash(live?.dcCurrentA, 0, 'A')}`,
          `辐照 ${dash(live?.planeOfArrayWm2, 0, ' W/㎡')}  组件 ${dash(live?.cellTemperatureC, 1, '℃')}`
        ]
        const climateLocked = panel.open
        const climateRow = (label, kind, fallback, emitName, payloadKey) => h('div', { class: ['power-row', climateLocked ? 'climate-locked' : ''] }, [
          h('label', { class: 'power-label' }, label),
          h('input', {
            type: 'text', inputMode: 'decimal', class: 'power-input',
            value: getDraft(draftHost, kind, fallback),
            disabled: climateLocked,
            onInput: (e) => { if (!climateLocked) setDraft(draftHost, kind, e.target.value) }
          }),
          h('button', {
            type: 'button', class: 'act-btn act-set',
            disabled: climateLocked,
            onClick: (e) => {
              e.stopPropagation()
              if (climateLocked) return
              const value = Number(getDraft(draftHost, kind, fallback))
              if (!Number.isFinite(value)) return
              emit(emitName, {
                pvNumber, side, [payloadKey]: value,
                stsBranchId: inv?.stsBranchId, stsAssetId: inv?.stsAssetId
              })
            }
          }, '设定')
        ])
        return h('g', { transform: `translate(${p.x}, 0)` }, [
          h('foreignObject', { x: -halfW, y: p.y, width: c.w || boxW, height: p.h }, [
            h('div', { xmlns: 'http://www.w3.org/1999/xhtml', class: 'svg-device-box pv-array-box' }, [
              h('div', { class: 'box-title' }, [
                c.title || '方阵',
                h('span', { class: 'box-title-meta' }, ` ${side} ${c.stringCount}串×${c.modulesPerString}块`)
              ]),
              h('div', { class: 'box-line' }, c.moduleModel || '—'),
              ...lines.map(t => h('div', { class: 'box-line' }, t)),
              h('div', { class: 'box-controls' }, [
                h('label', { class: 'power-row power-label' }, [
                  h('input', {
                    type: 'checkbox',
                    class: 'cap-switch',
                    checked: panel.open,
                    onChange: (e) => {
                      panel.open = !!e.target.checked
                      if (!panel.open) emit('pv-clear-max', {
                        pvNumber, inverterNumber,
                        stsBranchId: inv?.stsBranchId, stsAssetId: inv?.stsAssetId
                      })
                    }
                  }),
                  '最大放电'
                ]),
                panel.open
                  ? h('div', { class: 'power-row' }, [
                    h('label', { class: 'power-label' }, 'kW'),
                    h('input', {
                      type: 'text', inputMode: 'decimal', class: 'power-input',
                      value: panel.draft,
                      onInput: (e) => { panel.draft = e.target.value }
                    }),
                    h('button', {
                      type: 'button', class: 'act-btn act-set',
                      onClick: (e) => {
                        e.stopPropagation()
                        const powerKw = Number(panel.draft)
                        if (!Number.isFinite(powerKw) || powerKw < 0) return
                        emit('pv-set-max', {
                          pvNumber, inverterNumber, powerKw,
                          stsBranchId: inv?.stsBranchId, stsAssetId: inv?.stsAssetId
                        })
                      }
                    }, '设定')
                  ])
                  : h('div', { class: 'power-row cap-reserve' }),
                climateRow('环境℃', 't', live?.ambientTemperatureC ?? 25, 'pv-set-temp', 'temperatureC'),
                climateRow('入射角°', 'ang', live?.incidenceAngleDeg ?? 90, 'pv-set-angle', 'angleDeg')
              ])
            ])
          ])
        ])
      }
    }
  })

  return { PvXfmrCard, PvArrayCard, PvChainPcsCard, PvChainArrayCard }
}
