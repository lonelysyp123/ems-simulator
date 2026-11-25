# GT BMS 点表模板

## 文件

- `bms_rack.csv`：按单体电压、单体温度、电池箱温度、单体 SOC、单体 SOH 分组展开的 Rack 级点表。
- `bms_bank.csv`：按《4-高特BMS-Cluster-2026.9.2-已确认.xlsx》参数列表导入的 Bank 级点表，合并 bit 点后共 431 行。
- `model.json`：模板元数据。

## bms_bank 内容

- 分组：real1~real4、alarm1~alarm4、set1~set6、new1~new4，共 18 组。
- 原 460 个参数中，同一功能码/地址的 bit 点已合并为 431 个寄存器点。
- 合并示例：地址 9 的 DI 状态字、地址 10 的 DO 状态字、地址 73 的系统状态字、地址 101 的 DO 控制字；Description 中列出 `bitN=含义`。
- 地址 100 的三个上下电命令合并为一个点，Description 说明 `85=上电, 170=下电`。
- 点位按功能码分类并重新编号：FC4 → `yc1..yc126`、FC2 → `yx1..yx162`、FC16 设置量 → `yt1..yt132`、FC16 控制量 → `yk1..yk11`；点名按原始协议顺序生成，不再按地址重新排序。
- 功能码：遥测 `4`、告警 `2`、写参数 `16`（工作簿 `WriteFunCode`）。
- 数据类型：`UInt_AB -> u16`、`Int_AB -> int16`、`Long_ABCD -> u32/32bit`、`yx -> bool/1bit`。
- 已绑定核心遥测：总压、总电流、总 SOC、总 SOH、绝缘 R+/R-、单体电压/SOC/SOH 极值、温度极值/平均、最大允许充放电电流/功率、可充放电量、累计充放电量等 42 点。
- 电池簇电流按工作簿公式 `(t)/10-1600` 配置为 `Scale=10, Offset=16000`：模型电流 50A → 寄存器 16500。
- 电池温度按 `(t)/10-40` 配置为 `Scale=10, Offset=400`；高压箱温度按 `(t)-40` 配置为 `Scale=1, Offset=40`。
- `Offset` 为可选列，未提供时默认 0；旧点表不需要修改。
- 电池组电流备用1/2 同样映射到总电流；`b2_124` 熔断器温度、`b2_126/127` 预留暂无对应 DTO 字段，保留 `ModelSim=0`。
- `b1_29/30/32/33/38/39/41/42` 等极值位置点按 `Scale=1, Offset=1` 映射，把模型 0-based Pack/Cell 索引转为协议 1-based。
- `MaxChargeCurrent/MaxDischargeCurrent/MaxChargePower/MaxDischargePower` 以及 `AvailableChargeCapacity/AvailableDischargeCapacity` 按 `Scale=10` 映射。
- 仍无法绑定的遥测主要是：SOE、DI/DO 状态字、内阻、SOC/SOH 位置号、单次/单日电量、版本号、心跳、液冷请求等，DTO 无对应字段或语义不确定。

## bms_rack 地址范围

| 分组 | 地址范围 | 点数 | 说明 |
|---|---|---:|---|
| 单体电压 1–100 | 1000–1099 | 100 | `CellVoltages[0..99]` |
| 单体电压 101–200 | 1100–1199 | 100 | `CellVoltages[100..199]` |
| 单体电压 201–260 | 1200–1259 | 60 | `CellVoltages[200..259]` |
| 单体温度 1–100 | 2000–2099 | 100 | `CellTemperatures[0..99]` |
| 单体温度 101–130 | 2100–2129 | 30 | `CellTemperatures[100..129]` |
| 电池箱温度 1–10 | 500–509 | 10 | `PositivePoleTemperatures[0..9]` |
| 单体 SOC 1–100 | 3000–3099 | 100 | `Measurements.SOC` |
| 单体 SOC 101–200 | 3100–3199 | 100 | `Measurements.SOC` |
| 单体 SOC 201–260 | 3200–3259 | 60 | `Measurements.SOC` |
| 单体 SOH 1–100 | 4000–4099 | 100 | `Measurements.SOH` |
| 单体 SOH 101–200 | 4100–4199 | 100 | `Measurements.SOH` |
| 单体 SOH 201–260 | 4200–4259 | 60 | `Measurements.SOH` |

## 说明

- 截图中「单体温度 101–130」的寄存器数量为 40，但只有 30 个单体温度点；本模板先填 2100–2129 的 30 个实际点，2130–2139 作为预留寄存器未写入 CSV。
- 当前 BMS DTO 没有单体级 SOC/SOH 字典，SOC/SOH 行暂时统一绑定到簇级 `Measurements.SOC` / `Measurements.SOH`；后续模型增加单体级字段后再替换 `ModelSim`。
- 单体电压/温度按 `int16`、缩放 1000/10 配置；SOC/SOH 按 `u16`、缩放 1000 配置。
