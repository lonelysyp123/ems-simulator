# 电芯模型库

每种电芯产品（型号）对应一个独立 JSON 文件：

```text
configs/cell-models/<id>.json
configs/cell-models/default.json   # 当前全局选择（本地运行态，已忽略）
```

整个仿真工程同一时刻只使用**一个**全局选中的电芯模型，所有 BMS 电池堆按它构建。
新增电芯产品不需要改代码：在 UI「电池系统 → 电芯模型」新建，或直接放一个 JSON 文件后刷新列表。

## 字段

| 字段 | 含义 |
|------|------|
| `id` / `name` / `chemistry` / `manufacturer` / `description` | 型号标识与展示信息 |
| `nominalVoltage` | 标称电压 V |
| `nominalCapacityAh` | 额定容量 Ah |
| `minVoltage` / `maxVoltage` | 电芯电压窗口 V |
| `internalResistanceOhm` | DCIR 内阻 Ω（决定端电压压降与 I²R 发热） |
| `referenceCRate` | 倍率电压偏移曲线的参考倍率 C |
| `massKg` / `specificHeatJPerKgK` | 质量与比热容，决定热时间常数 |
| `thermalCoolingWPerK` | 25℃ 附近基准等效散热系数 W/K |
| `heatGenerationScale` | 热损耗系数：发热功率 = I²R × 该系数，默认 1 |
| `coolingFactorRefCelsius` / `coolingFactorMinAtCelsius` / `coolingFactorMinFraction` | 高温散热衰减曲线 |
| `ocv` | `[{ "socPercent": 0, "voltage": 3.05 }, ...]`，必须有 0% 与 100% 点 |
| `chargeOffset` / `dischargeOffset` | 可选：参考倍率下充电/放电方向的最大电压偏移 V |

## 生效方式

1. 保存模型 / 切换默认模型只写文件，不会改动正在运行的电池；
2. 在「电芯模型」页点「应用并重新初始化」，或「工程配置 → 确认并重新初始化」；
3. 后端重启，所有 BMS 按新模型重建（运行状态 SOC 等会重置）。

未配置 `default.json` 或选中模型文件损坏时，回退到内置默认 LFP 314Ah，行为与改造前一致。
