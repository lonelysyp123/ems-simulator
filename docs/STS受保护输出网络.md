# STS 受保护输出网络：负荷、光伏、储能混合接入

## 1. 目标与边界

旧实现把 STS 后面的所有设备压缩成一个静态 `P/Q` 受保护负载，输出只允许挂 `load`。这无法表示负荷、光伏和储能同时并联的真实场景，也无法表示电网全失后由输出侧构网 PCS 建立电压。

本实现把端口接线的 STS 输出升级为独立的受保护输出网络配置 `StsBranchRuntimeConfig.OutputNetwork`：

- A/B 只区分两路电源分区，不固定为“市电/柴发”，不按模板类型筛选输入电源；运行时只接受实际有压、频率合格且接载策略允许的分区。
- 输出可以同时包含任意数量的 `load`、`pcs`、光伏，以及按需组合。不同 STS 的专用输出母线彼此独立。
- 网络每个电气周期独立计算母线带电状态、负荷、光伏、储能功率和 SOC。STS 合闸时与所选输入做有符号净交换；断开时本地构网储能可以独立建压。
- 旧工程（STS 没有任何端口连线）仍走静态 `ProtectedLoadActivePowerKw/Kvar` 兼容路径，行为不变。

这不是电磁暂态模型：没有断路器电弧、相角摇摆、切换毫秒波形或半导体损耗曲线。输出侧构网恢复按稳态周期结算，不提供无缝不间断供电承诺。

## 2. 组态拓扑

STS 的 9 个端子保持原有规则：A/B 输入各三相，输出 `out_a/b/c` 三相。

输出可直接接一台受保护端点设备（`load`、`pv_unit`、`pcs`、通用 `transformer`，或绑定 `pvu` 的专用光伏箱变），也可直接或经一台三相合闸断路器接一台**专用受保护输出母线** `ac_bus`。直连模式与保护母线模式二选一，不能在同一组 STS 输出端口上同时展开；需要同时带多台负载、储能、光伏或变压器支路时，应先接保护母线。

直连模式规则：

- 三相必须按相从 `out_a/out_b/out_c` 接到同一台端点设备的对应三相受电端口，不能错相或分接多台设备。
- 负载、`pv_unit` 和 `pcs` 的交流额定电压须与 STS 电压档案一致；`pv_unit` 的内部箱变一次电压也必须一致。直连 `pcs` 允许保留其直流 BMS 连线。
- 直接接通用变压器时，一次侧三相接 STS 输出，二次侧按通用变压器规则继续校验直挂负载/PCS/光伏或二次母线；变压器不得绑定站级 EMU/分组。
- 直接接绑定 `pvu` 的专用光伏箱变时，按原有“箱变 + 二次 690 V 母线 + pv_pcs/方阵”规则折叠为独立 `PvUnit` 运行时配置。
- 上述直连资产的受保护运行时配置会从站级 `Load/PvUnits/EssUnits` 中剔除；分闸的输出总断路器仍返回 `STS_OUTPUT_BREAKER_OPEN`。

保护母线规则：

- 只能由这一台 STS 的三相输出（直接或经其总输出断路器）供电；可直接或经各自的三相馈线断路器接多台 `load`、`pcs`、`pv_unit`、绑定 `pvu` 的专用光伏箱变，或通用变压器支路。
- 通用变压器可按端口能力在保护母线下游继续形成受保护二次网络：一次侧 `pri_a/b/c` 接所在保护母线或经一台馈线断路器接入；二次侧 `sec_a/b/c` 可直接带一台负载、`pcs` 或 `pv_unit`，也可接一台三相二次母线，在二次母线上继续接多台负载/储能/光伏、馈线断路器或下级通用变压器。
- 断路器必须有完整且同侧的三相进出线，只允许串联一级；不能三相交错、缺相、串联多台，也不能把母线经断路器接到另一台母线/其它电源/母联/STS。
- 资产三相必须齐接、相位对应，并且额定电压匹配 STS 档案；缺相/错相/错压会在保存时拒绝。
- 受保护母线不注册为站级径向母线，下游资产不会同时计入站级 `Load/PvUnits/EssUnits`。

### 通用变压器支路

- 保护网络中的普通 `transformer`（未绑定 `pvuId`、`emuId` 或站级分组）按受保护支路建模，不进入站级主变/箱变径向模型。
- 一次电压必须与所在保护母线电压一致；二次电压须为正且低于一次电压；额定容量、空载损耗、负载损耗和短路阻抗必须为有效有限值。二次侧直挂或二次母线上的资产额定电压必须与二次电压匹配。
- 违反上述规则分别返回 `STS_OUTPUT_ASSET_VOLTAGE_MISMATCH` / `STS_OUTPUT_ASSET_CONFIG_INVALID` / `STS_OUTPUT_ASSET_INCOMPLETE`；不会仅因设备类型是“变压器”而拒绝。
- 现代光伏单元带 `pvuId` 的专用箱变仍走原有“绑定光伏单元 + 690 V 汇集 + pv_pcs/方阵”折叠路径；通用变压器直挂当前支持 `load`、`pcs`、`pv_unit`。
- 配置模型 `StsOutputTransformerConfig` 可递归嵌套。运行时把各支路负载、储能、光伏纳入同一个受保护能量平衡，并按从叶子到根汇总的二次侧潮流计算空载铁损、随负载率平方变化的铜损以及短路阻抗无功损耗；内部净潮流反送时损耗仍从本地电源扣除。
- 快照 `protectedOutput.transformers` 给出每台受保护变压器的上级 Id、一次/二次母线、二次母线带电状态与电压、二次侧有功/无功、损耗、一次侧需求、负载率和上级变压器 Id；`transformerLossActivePowerKw/Kvar` 给出全网支路损耗合计。二次侧构网储能、光伏和负载参与同一 SOC/功率平衡，不占用站级设备通道。
- **边界**：这是准稳态功率汇总，不建模分接头/有载调压、相移、温升、三相不平衡、励磁涌流或保护跳闸；负载率可超过 100% 供监视，当前不会自动甩负荷或跳闸。二次侧电压在带电时按额定二次电压报告，不做线路压降或潮流迭代。

### 断路器规则（按应用组态时的状态）

- **STS 上游电源断路器**：电源出口先经一台或多台合闸串联的三相 `ac_breaker`，再到 STS A 或 B 输入。上游电源不再按设备模板写白名单：35 kV 母线、柴发出口、35 kV 变压器二次侧 `sec_a/b/c`、电网出口或可注入的 PCS/PV 交流口只要端口能力匹配即可通过结构校验；最终运行时绑定仍需有对应运行母线适配器。当前变压器支持站用主变副边（站用分段）与绑定有效 EMU 的普通单元变副边（单元 690 V 母线）。变压器必须使用二次侧，一次侧作为受电端会被拒绝。输入断路器分闸时保存返回 `STS_INPUT_BREAKER_OPEN`，提示合闸后再应用。
- **STS 输出总断路器**：STS 三相输出经一台合闸的三相 `ac_breaker` 接负载或专用保护母线。输出总断路器分闸时保存返回 `STS_OUTPUT_BREAKER_OPEN`。因此该断路器当前不能作为运行中分合的输出隔离开关，动态操作仍需后续运行时支持。
- **受保护母线馈线断路器**：从保护母线下侧 A'/B'/C' 经同一台三相 `ac_breaker` 接一台负载、PCS、光伏单元、专用光伏箱变或通用变压器。馈线断路器可以在组态中设为分闸，工程仍可保存；应用时该支路及变压器下游整棵子树不投入运行——负载不取电，PCS/PV 不发电，同时仍从站级资产中排除，不会错误回落到站用母线。合闸时按正常保护支路运行。
- 保护母线的总进线、馈线断路器分合状态目前均在**保存并应用组态时**读取为运行配置。站点中其它断路器协议的运行期遥控不会动态改动这条受保护输出网络的资产表；如需改变其投退，必须先在组态中改分合状态并重新应用。输入/输出总断路器因运行模型尚未支持带载分断，应用时要求合闸。
- 断路器只作为串联通路，不新增独立限流/保护动作模型；额定电压等参数仍按三相断路器模板填写。主接线/3D 仍照常绘制断路器，但运行页的受保护网络负载/PV/储能为按合闸资产计算后的结果。

### 支持的输出侧资产

1. **静态负荷 `load`**
   - 每台独立保存为 `StsOutputLoadConfig`。
   - `activePowerKw ≤ 0` 为消耗，运行时取 `-activePowerKw`；无功沿用 `reactivePowerKvar` 符号。
   - 目前为稳态计划值，不建模单台负荷的随机曲线。
2. **储能 `pcs`**
   - 直接接保护母线的 `pcs` 不需要填写站级 EMU 归属，仍可沿原有 DC 连线找到一台 `bms` 配对；找不到时用默认 BMS 参数。
   - 配置 `allowGridForming`（模板参数，默认 true）表示该 PCS 在外部输入全失时是否允许转为构网建压。
   - 运行时为每条 PCS 建立 `StsOutputStorageConfig`：额定/最大功率、PCS 效率、配套电池能量、初始 SOC、SOC 窗口和最大充放电倍率。默认 BMS 参数下，能量由簇数 × 并数 × 串联电芯数 × 标称电压 × 电芯容量计算，最大充放电还受 PCS 最大功率与 0.5C 限制。
   - **边界**：输出侧储能是能量/SOC 聚合模型，不等同于完整站级 PCS+BMS 机内热/保护模型，也不占用站级 `pcs_u*` Modbus 通道。原站级 PCS/BMS 仿真保持不变。
3. **光伏**
   - 旧式 `pv_unit` 可直接接保护母线，运行时创建独立 `PvUnitDevice`。
   - 当前编辑器使用的现代光伏 `pvu`：可用一台绑定该 `pvu` 的专用箱变接保护母线，箱变二次母线上只允许该单元的 `pv_pcs` 支路（每支路接自己的 `pv_array`）。组态转换会将该专用箱变、二次母线和支路折叠为带独立 `PvUnitDevice` 的受保护光伏资产。
   - 保护母线光伏使用同一套组件、MPPT、辐照/温度、逆变器限发模型；`ApplyPvClimate` 同时作用于站级与保护母线光伏。受保护光伏和站级光伏不会重复接入。

## 3. 运行时原则

### 3.1 STS 接通的并网模式

设受保护负荷 `P_load,Q_load`，光伏可用 `P_pv,Q_pv`，储能充/放电分别为 `P_chg,P_dis`（都为非负）：

```text
P_exchange = P_load + P_chg - P_dis - P_pv
Q_exchange = Q_load - Q_pv
```

`P_exchange > 0` 表示从所选 A/B 输入消耗有功；`< 0` 表示经 STS 向输入侧反送。默认允许反送；`AllowReversePower=false` 时将多余光伏限发，使净交换不为负。

`AutoBalanceStorageInGridMode` 默认为 true：

- 光伏先供本地负荷；
- 缺额由可放电的本地储能补足，直到 SOC 下限/功率上限；
- 光伏富余先给本地储能充电，直到 SOC 上限/充电功率上限，剩余部分可反送或限发。

若设为 false，并网时储能不主动充放，负荷差额直接由所选输入承担（或光伏全额反送）。储能仅在离网时承担平衡。

并网时：

- 输出母线电压/频率跟随当前选中的输入母线；本地 PCS 为跟网型，不另行建压。
- 反送时 `StsProtectedLoadBranch` 给对应输入母线的贡献为负负荷（即实际注入）；正向取电时为正负荷。STS 导通损耗仍按设备额定电流计算，计入输入侧需求。
- 站级电源模板类型不参与 A/B 判断；A/B 只要求所在运行时母线已带电、电压/频率满足档案并经过确认。配置了站用柴油机不再把受保护网络支路的 B 路固定封锁：当柴发未处于孤岛建压/带载时，B 路仍可由电网或其它实际电源分区供电；只有柴发实际构网并托管该 B 支路时才启用柴油容量准入，且按当前下游 PV/储能后的净交换功率预测，防止漏算充电或高估净需求。柴发直连 STS A 时，其容量许可与过载退出对称作用于该 A 路；柴发只建立独立的 BUS_35_MAINS 电源分区，与站用 BUS_35 的电网、PCS、基础负载和 IslandLoads 相互隔离。

### 3.2 外部输入全失：输出侧构网

当 STS 没有接通 A/B 且输出侧至少一台储能满足：

- `GridFormingEnabled=true`；
- SOC 高于下限且有可用放电功率；

则由这些构网储能建立输出母线额定电压/频率。其余跟网储能也可以在已建压的输出母线上充放电。此时：

1. 光伏根据方阵/MPPT 得到可用功率；先供受保护负荷。
2. 仍有富余：向 SOC 未满、功率允许的储能充电；再富余则限发光伏，不能通过断开的 STS 向 A/B 反送。
3. 负荷高于光伏：储能按可用功率放电补缺额，SOC 随放电量与效率积分下降；达到功率或 SOC 下限后不再多放。
4. 储能仍不足以覆盖的负荷记入 `UnservedLoadActivePowerKw/Kvar`，`ServedLoad` 按可供电量计算，不伪造已供功率。
5. 没有任何可构网且可放电的储能时，输出母线失电，光伏不注入，全部受保护负荷未供电。

该模式不依赖 A/B 原本是市电还是柴发。电网失电、柴发未能启动或停机的场景都可由输出侧构网储能独立维持；SOC 不足、PCS 无构网许可或禁止构网时仍会失电/未供电。

输出侧能量积分（每周期 `Δt_h` 小时）：

```text
充电: ΔSOC = +P_chg × η × Δt_h / E_rated
放电: ΔSOC = -P_dis × Δt_h / (η × E_rated)
```

SOC 在每个周期后钳制在配置窗口内，可用功率同时受当前剩余可充/可放电量约束。

### 3.3 输入恢复与回并

`AutoReconnectWhenInputRestored=true`（默认）时：

- 输出侧构网期间不会直接把外部输入并联到本地构网母线；
- 当 A/B 原始电压/频率回到档案窗口，允许 STS 正常评价输入合格与接载许可；确认时间与最小开路时间仍由 `StsDevice` 控制；
- 合闸成功的这个周期仍由本地构网承担，下一周期开始按所选输入跟网，本地储能回到并网模式。

这是周期级简化，不含真实相角差/同期表/无缝切换。若要求严格不能带压合闸，可将 `AutoReconnectWhenInputRestored=false`，外部恢复后需要人工确认或外部控制器处理。当前没有新增独立的本地同期/相角差装置。

## 4. 观测与接口

`GET /api/sts` 的每条支路 `snapshot.protectedOutput` 在存在受保护网络时返回：

- `busId,name,supplyMode,outputBusEnergized,localGridFormingActive,lineVoltageV,frequencyHz`
- `loadActivePowerKw/loadReactivePowerKvar,servedLoad*,unservedLoad*`
- `pvAvailableActivePowerKw,pvUsedActivePowerKw,pvCurtailedActivePowerKw,pvReactivePowerKvar`
- `storageChargePowerKw,storageDischargePowerKw,weightedSoc,totalStorageEnergyKwh,totalStorageRatedEnergyKwh`
- `storages[]`：每台 PCS 的 SOC、能量、充放功率、是否允许/正在构网
- `netExchangeActivePowerKw/netExchangeReactivePowerKvar`：相对 STS 输入侧的有符号净需求；本地孤岛时为 0

`allocation.sourceA/sourceB` 是实际回写到径向母线的贡献（反送可为负）；输出侧构网时 `allocation.output` 为本地供出，不再把未供负载误记为 0。这些字段通过 `/api/sts` 与运行日志返回；界面不再提供专用 STS 子菜单或状态页。

## 5. 主要代码与测试

- 配置：`Configuration/StsProtectedOutputConfig.cs`、`Configuration/StsBranchRuntimeConfig.cs`
- 运行时：`EssDeviceSimModel/Propagation/StsProtectedOutputNetwork.cs`、`StsProtectedLoadBranch.cs`
- 组态：`Web/Topology/TopologyStsConnections.cs`、`TopologyStsOutputAssets.cs`、`TopologyRuntimeConverter.cs`
- 主接线卡片：`Web/src/components/topology/topologyMainLineLayout.js`；STS 受保护网络状态通过 `GET /api/sts` 查询。
- 测试：`EssSimulator.Tests/Sts/StsProtectedOutputNetworkTests.cs` 覆盖电网失电后本地构网带载、SOC 限制与未供电、无构网许可失电、PV+储能+负荷并网/离网、PV 充电/限发、反送开关、A/B 任意一侧供电与自动回并。
- `EssSimulator.Tests/Topology/StsTopologyIntegrationTests.cs` 覆盖专用输出母线混接 PV/PCS/负荷、现代光伏 `pvu` 专用箱变折叠及非法母线接线拒绝。
