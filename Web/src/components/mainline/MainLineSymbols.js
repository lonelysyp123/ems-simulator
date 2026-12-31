import { defineComponent, h } from 'vue'

export const TransformerSymbol = defineComponent({
  props: {
    x: Number,
    y: Number,
    span: { type: Number, default: 44 },
    scale: { type: Number, default: 1 },
    windings: { type: Number, default: 2 }
  },
  setup(p) {
    return () => {
      const r = 9 * (p.scale || 1)
      const gap = 7 * (p.scale || 1)
      const half = (p.span || 44) / 2
      const topLead = h('line', {
        x1: 0, y1: -half, x2: 0, y2: -gap - r,
        stroke: '#000', 'stroke-width': 2
      })
      const bottomY = p.windings >= 3 ? gap : gap + r
      const bottomLead = h('line', {
        x1: 0, y1: bottomY, x2: 0, y2: half,
        stroke: '#000', 'stroke-width': 2
      })
      const circles = p.windings >= 3
        ? [
            h('circle', { cx: 0, cy: -gap, r, fill: 'none', stroke: '#000', 'stroke-width': 2 }),
            h('circle', { cx: -r * 0.85, cy: gap, r: r * 0.85, fill: 'none', stroke: '#000', 'stroke-width': 2 }),
            h('circle', { cx: r * 0.85, cy: gap, r: r * 0.85, fill: 'none', stroke: '#000', 'stroke-width': 2 })
          ]
        : [
            h('circle', { cx: 0, cy: -gap, r, fill: 'none', stroke: '#000', 'stroke-width': 2 }),
            h('circle', { cx: 0, cy: gap, r, fill: 'none', stroke: '#000', 'stroke-width': 2 })
          ]
      return h('g', { transform: `translate(${p.x}, ${p.y})` }, [topLead, ...circles, bottomLead])
    }
  }
})

export const LoadSymbol = defineComponent({
  props: { x: Number, y: Number },
  setup(p) {
    return () => h('g', { transform: `translate(${p.x}, ${p.y})` }, [
      h('polyline', {
        points: '0,0 6,6 0,12 6,18 0,24 6,30 0,36',
        fill: 'none',
        stroke: '#000',
        'stroke-width': 2,
        'stroke-linejoin': 'round'
      }),
      h('line', { x1: 0, y1: 36, x2: 0, y2: 44, stroke: '#000', 'stroke-width': 2 }),
      h('polyline', {
        points: '-7,44 0,52 7,44',
        fill: 'none',
        stroke: '#000',
        'stroke-width': 2,
        'stroke-linejoin': 'round'
      })
    ])
  }
})

export const BreakerSymbol = defineComponent({
  props: { x: Number, y: Number, span: { type: Number, default: 28 }, closed: Boolean, tripped: Boolean },
  setup(p) {
    return () => {
      const color = p.tripped ? '#f56c6c' : p.closed ? '#67c23a' : '#f56c6c'
      const half = (p.span || 28) / 2
      const top = p.y - half + 2
      const bottom = p.y + half - 2
      const children = [
        h('line', { x1: p.x, y1: p.y - half, x2: p.x, y2: top, stroke: color, 'stroke-width': 2.5 }),
        h('line', { x1: p.x, y1: bottom, x2: p.x, y2: p.y + half, stroke: color, 'stroke-width': 2.5 }),
        h('circle', { cx: p.x, cy: top, r: 1.8, fill: color }),
        h('circle', { cx: p.x, cy: bottom, r: 1.8, fill: color })
      ]
      if (p.closed && !p.tripped) {
        children.push(h('line', { x1: p.x, y1: top, x2: p.x, y2: bottom, stroke: color, 'stroke-width': 2.5 }))
      } else {
        children.push(h('line', { x1: p.x, y1: top, x2: p.x + 8, y2: bottom, stroke: color, 'stroke-width': 2.5 }))
      }
      return h('g', children)
    }
  }
})
