# STS 静态转换开关模型说明（核心模型阶段）

> **当前状态：设备核心模型、供电分区协调、径向潮流支路、运行时配置、本地 HTTP 接口、Web STS 页面、柴油机单源 B 区适配、`esscmd sts`、独立 Modbus 从站及组态图元/overlay 已实现。**
> 柴发工程可把 A 源接 `BUS_35_MAINS`（市电侧 35 kV 等值检测点）、B 源接 `BUS_35`（柴发孤岛母线），由 B 区在柴发孤岛带载且容量允许时给出接载许可；仍不支持柴油机＋储能的联合构网调度。

## 1. 首版范围

- STS 按 **静态转换开关（Static Transfer Switch）** 建模：两路交流输入 A/B，一路受保护负载，同一时刻最多接通一路。
- 首版只做主电源选择、先断后合、投入/退出判据和按故障选择。它不启动柴发、不控制 PCS 构网、不在 A/B 之间分配有功无功，也不模拟晶闸管换流波形。
- A 区可为市电电源分区（柴发工程使用 `BUS_35_MAINS` 等值检测母线）；B 区可由柴发孤岛 V/f 电源分区提供。STS 只消费 B 区给出的读数：
  `IsEnergized / LineVoltageV / FrequencyHz / CanAcceptLoad`。当前 B 区的柴油机单源适配已实现，PCS＋储能联合构网与功率调度尚未实现。
- `CanAcceptLoad` 是接载许可，只在选择要**投入**一路时检查；已经接通的电源是否保持，由电压、频率合格状态决定。B 区应先按自身 PCS、柴发、SOC 和余量计算该许可，不能只写一个调试布尔值。上游容量不足时集成层可调用内部容量退出入口主动断开 B 路，不由 STS 自行轮询该许可。

## 2. 四档电压档案

`StsVoltageProfileCatalog` 内置四档，单位均为线电压有效值：

| 档案 | 标称线电压 | 默认极数 | 说明 |
|---|---:|---:|---|
| `lv-380` | 380 V | 4 | 允许 3/4 极，支持是否切 N 的档案标志 |
| `lv-690` | 690 V | 3 | 储能 PCS 常用低压 |
| `mv-10k` | 10 kV | 3 | 中压 |
| `mv-35k` | 35 kV | 3 | 中压 |

每档独立保存投入电压/频率窗口、退出窗口、退出/投入确认时间、最小开路保持时间，不是按电压倍数统一缩放。数值是仿真联调默认值，不是设备的通用保护定值；现场应按设备和保护要求整定。

档案同时在 STS 校验中生效：额定电流、额定导通损耗、极数和首选电源在设备级配置中校验。额定电流和损耗不能由电压档案反推。当前三相平衡求解没有中性线电流和单相负荷，所以 4 极/切 N 目前只限制接线和选择逻辑，不代表能仿真单相负载。

## 3. 配置与读数

`StsDeviceConfig` 主要字段：

- `VoltageProfileId`、`Name`、`RatedCurrentA`、`RatedConductionLossKw`、`PoleCount`；
- `PreferredSource`：A 或 B；
- `AutoTransferEnabled`：默认开启，当前电源失去资格后是否自动选择另一路；
- `AutoRetransferEnabled`：默认关闭；开启时首选电源恢复并允许接载后，还需连续满足 `AutoRetransferDelaySec` 才回切；
- `AutoRetransferDelaySec`：自动回切确认时间（仿真秒）。

`StsDevice.Step(...)` 每步提交两路 `StsSourceReading`、模拟时间、步长和受保护负载的有功/无功需求。输入电压频率先经合格状态机处理：

- 未合格电源必须在投入窗口内连续达到 `QualifyConfirmSec`；
- 已合格电源在退出窗口内保持合格，掉出退出窗口并连续达到 `DropoutConfirmSec` 才失格；
- 投入窗口和退出窗口之间形成滞回，防止数值在门槛附近抖动；
- 实际负载电流按所选输入电压和负载 P/Q 换算，额定电流下的导通损耗按 `RatedConductionLossKw × (I/IN)²` 近似；没有铭牌数据时将损耗留为 0，不伪造损耗。

## 4. 状态与命令

状态：`Isolated / OnA / OnB / LockedOut`。`PendingSource` 表示已断开、正在等待目标电源合格并可接载；这期间两路都不导通。

命令均经 `StsDevice` 内部的同一把锁串行化：

- `RequestTransfer(A|B)`：人工转电，同时把目标置为首选；先立即断开当前通路，再等待目标合格及允许接载。目标不可用时保持断开，不回显为已接通。
- `Open()`：断开并保持，不自动重连。
- 容量不足保护（内部由上游分区调用）：`RequestAutomaticCapacityTransfer(A)` 立即断开当前 B 路并把 A 设为待投首选，`LastTransitionReason=AutomaticCapacityTransfer`；A 合格且允许接载后按正常先断后合投入。该动作不等同于人工转电，也不会由 STS 自身判断柴油机容量。
- `SetAutoTransfer(bool)`：允许或禁止自动切换；禁止自动不会取消已经受理的人工转电。
- `SetAutoRetransfer(bool)`：允许或禁止自动回切。
- `Trip()`：急停/内部故障立即断开并锁存 `LockedOut`、`EmergencyTrip`，必须 `Reset()`。
- `Reset()`：仅在已断开或锁存时受理，只清告警和锁存，保持断开；必须有下一次人工转电，或重新使能自动切换，才会再次接通。

自动逻辑：

- 当前有电时按首选电源自动投入；首选不可用则尝试另一路。
- 当前电源失格后立即断开，记录 `ActiveSourceLost`；开启自动切换时等待另一路合格且允许接载。
- 首选不是当前电源、自动回切开启且首选已合格允许接载时累计确认时间，达到后先断后合回切。
- 首次自动投入和从断开状态按人工命令恢复不计作“从一路切换到另一路”的 `TransferCount`；真正 A↔B 切换才增加。

安全不变量：

- 输出只有一个 `ActiveSource`，结构上不能同时为 A 和 B；
- 输出接通和原电源失格在同一状态更新内不会同时完成新电源投入，最小开路时间按档案控制；
- 失压、失频、允许接载状态及故障都保留在快照中，不把请求值当反馈；
- 所有命令返回受理结果，最终接通状态只从后续快照读取。

## 5. 供电分区协调器与功率归属接口

`IStsSupplyZone` 是上游供电分区对 STS 暴露的适配接口：读取本周期电压/频率/接载许可，并接收实际取自该分区的有功、无功。A 区可由市电等值检测母线（`BUS_35_MAINS`）提供，B 区可使用柴发孤岛 35 kV 母线；柴发升级后的站级适配在 `EnergyStorageSystem.InitializeStsBranches` 中注册 B 接载许可，不再由调用方手工布尔值决定。

`StsSubsystem` 把一台 STS 与 A/B 两个分区组合起来，固定顺序为：读两路分区读数 → 推进一步 STS → 计算功率归属 → 只把实际取电回写给当前电源分区。回写不参与本步选择，避免用切换后的结果反推本步是否应切换。分区 ID 不能为空或重复。`EnergyStorageSystem.InitializeStsBranches` 已把运行时支路挂到径向潮流；`BUS_35_MAINS` 作为 A 源的功率经 `RadialPowerSweepEngine` 汇入 `BUS_35` 账本。

`StsPowerFlowAllocator.Allocate(snapshot)` 把稳态负载和损耗仅记到当前实际电源：

- `OnA`：`SourceA` 承担 `InputActivePowerKw`、无功和 `LossKw`，`SourceB` 为 0；
- `OnB`：反之；
- 断开/锁存：两路取电和输出全为 0，负载功率计入 `UnservedActivePowerKw / UnservedReactivePowerKvar`，不会偷偷换到备用电源。

`StsProtectedLoadBranch` 是接入径向求解的程序化支路：A/B 输入引用两个现有求解母线，必须与设备电压档案同档且不是同一条母线；接载许可由调用方给出。`RadialNetworkGraph.AttachStsBranch(...)` 给两条母线各注册一个只读贡献者，`RadialPowerSweepEngine` 在汇总前推进一步 STS，因此本周期受保护负载只会加到实际选中的母线，未选中母线和断开状态为零。网络贡献沿用 `LoadDevice` 符号：负有功表示负荷消耗，其幅值等于负载与 STS 损耗之和；无功沿用调用方给定的负荷方向。

该支路可从 `SimulatorConfig.StsBranches` 自动创建，也可由集成层直接调用 `AttachStsBranch`。没有 STS 配置的工程不会改变原有求解。

## 6. 运行时配置与控制入口

`SimulatorConfig.StsBranches` 默认是空列表。每条配置包含 `Id`、`SourceABusId`、`SourceBBusId`、`ProtectedLoadActivePowerKw`、`ProtectedLoadReactivePowerKvar` 和内嵌的 `Device`（`StsDeviceConfig`）。两个输入母线必须是当前工程径向网络中已有的同档母线。示例：

```json
"StsBranches": [{
  "Id": "sts1",
  "SourceABusId": "BUS_690_U0",
  "SourceBBusId": "BUS_690_U1",
  "ProtectedLoadActivePowerKw": 300,
  "ProtectedLoadReactivePowerKvar": 100,
  "Device": {
    "Name": "1# STS",
    "VoltageProfileId": "lv-690",
    "RatedCurrentA": 500,
    "RatedConductionLossKw": 5,
    "PreferredSource": "A"
  }
}]
```

这里用两条 690 V 单元母线仅说明配置结构。柴发孤岛联动时，A 源应配置为 `BUS_35_MAINS`、B 源为 `BUS_35` 并使用 `mv-35k` 电压档案，示例见 [孤岛负荷设计方案](./孤岛负荷设计方案.md)。既有 690 V 两条母线配置仍可用于单元级验证，不代表柴发＋储能联合构网已完成。

`EnergyStorageSystem` 初始化时创建支路和设备。普通 A 路 `CanAcceptLoad` 由集成层按分区可接载处理为真；普通 B 路默认恒为假，必须由 B 区控制器的进程内回调 `RegisterStsSourceBAcceptance(branchId, Func<bool>)` 提供实时许可，未注册或传 `null` 撤销时 STS 不会切到 B。若工程配置了站用柴油机且 `SourceBBusId=BUS_35`，初始化会自动注册“柴发已 Islanded+IslandGridForming 且加入该支路净需求后容量足够”的 B 许可；可用 `RegisterStsSourceBAcceptance` 覆盖。直连 STS A 的柴油机使用专用 `BUS_35_MAINS` 分区，自动注册对应的 A 许可，可用 `RegisterStsSourceAAcceptance` 覆盖。许可没有 HTTP/Modbus 可写点，避免把真实容量判断替换成人工布尔值。

本地接口：

- `GET /api/sts`：每条支路的 ID、输入母线、受保护负载和 `StsSubsystemSnapshot`，含设备快照与功率归属；
- `GET /api/sts/profiles`：四档电压档案的判据和极数；
- `POST /api/sts/{id}/transfer`，请求体 `{"source":"A|B"}`；
- `POST /api/sts/{id}/open|reset|trip`；
- `POST /api/sts/{id}/auto-transfer`、`POST /api/sts/{id}/auto-retransfer`，请求体 `{"enabled":true|false}`。

控制命令统一走 `DeviceControlFacade.Try*Sts` 并受 `ExternalControlGate` 限制。命令回执只说明受理，实际接通以 `GET /api/sts` 的设备快照为准；快照在读取时按当前设备状态重新计算归属，不等待下一步电气周期才反映断开。状态查询提供每台支路的 A/B 合格与接载许可、当前供电、输出量、告警和四档档案；控制走 HTTP API、Modbus、CLI 或站级控制器，不再提供独立 STS 子菜单/控制页面。

`esscmd` 控制入口：

```text
esscmd sts list
esscmd sts <id> status
esscmd sts <id> transfer A|B
esscmd sts <id> open|reset|trip
esscmd sts <id> auto on|off
esscmd sts <id> retransfer on|off
```

每台运行时支路按配置顺序注册独立 Modbus TCP 从站 `simStsN`，点表为 `pointmaps/models/sts/standard/sts.csv`（类型 `sts`）。默认基础端口 `Protocol.BaseStsModbusPort=2501`，按 `StsPortStep=1` 递增，可在「协议端口」页单独覆盖。与柴发单台从站 `simDg1` 分属不同端口。

- FC4 只读遥测：运行状态、实际/首选/待投电源、自动切换与回切使能、人工断开保持、告警字、切换次数、A/B 合格与接载许可、输出电压/频率/电流/有功/无功、取用有功、损耗、未供电负载及两路输入电压频率。
- FC6 脉冲遥控地址 0～8：`TripCommand`、`OpenCommand`、`ResetCommand`、`TransferACommand`、`TransferBCommand`、`AutoTransferEnableCommand`、`AutoTransferDisableCommand`、`AutoRetransferEnableCommand`、`AutoRetransferDisableCommand`。写 1 触发，若存在任一非零命令则整批复位为 0；多个命令同时为 1 按上面顺序只执行最前一个，只有 1 触发动作。命令仍经过 `DeviceControlFacade`，不直接写状态位。遥测与命令分别占 FC4/FC6 地址空间，允许各自从 0 开始。

## 7. 组态接入

组态编辑「开关」分类提供 `sts`「静态转换开关（STS）」图元，具备 9 个可连线端子：上侧左组 `a_in_a/b/c` 为 A 路三相输入，上侧右组 `b_in_a/b/c` 为 B 路三相输入，下侧 `out_a/b/c` 为受保护负载三相输出。A/B 输入可连线到 35 kV/690 V 实际交流母线下侧端子；35 kV STS 的 A 或 B 输入也可按相对应直连一台 35 kV 柴发（A 路映射专用 `BUS_35_MAINS`，B 路映射 `BUS_35`）。输出可直接连一台 `load` 的顶部三相端子，也可接到一台**专用受保护输出母线** `ac_bus` 的上侧，由该母线带负荷、储能 `pcs`、旧式 `pv_unit` 或经专用箱变换算的现代 `pvu/pv_pcs/pv_array`。端口接线优先于旧属性表：

- `voltageProfileId`：四档档案；当前径向网络只映射到 35 kV 站用母线和 690 V 单元母线，选 380 V/10 kV 会在保存时被拒绝；
- 端口接线模式下 `sourceABusId` / `sourceBBusId` 从实际输入母线解析。输出直连 `load` 时，该负载有功 `activePowerKw ≤ 0` 转成非负消耗功率；输出接专用保护母线时，该母线只能由本 STS 三相输出供电，下游可同时接负载、储能 PCS、光伏；PCS/PV/负载分别成为受保护输出网络资产，运行时真实计算净功率、储能 SOC、PV 出力与未供电，不再只是个静态 P/Q 合计。所有输出侧资产自动从站用基础 Load/PvUnits/EssUnits 剔除，避免双重计量；专用保护母线不会注册为站用径向母线。35 kV A 路接站用母线时等值映射为 `BUS_35_MAINS`；A 路直连柴发时由该柴发独占建压 `BUS_35_MAINS`；B 路既可从站用母线映射实际 `BUS_35`，也可由一台 35 kV 柴发按 `ac_a→b_in_a / ac_b→b_in_b / ac_c→b_in_c` 直连，运行时映射为 `BUS_35` 并使用对应侧的柴油机容量许可；
- 未使用任何 STS 端口的旧工程继续兼容属性表：`sourceABusId` / `sourceBBusId` 通过 `POST /api/topology/bus-options` 选择已映射母线，两路必须不同且电压匹配档案；`protectedLoadActivePowerKw/Kvar` 仍作为内置受保护负载；
- 两种模式均支持额定电流、额定导通损耗、A/B 首选、自动切换/回切和延时。

保存和生成运行时 overlay 时都会调用 `ValidateStsNodes`，错误码包括 `STS_VOLTAGE_PROFILE`、`STS_CONFIG_INVALID`、`STS_LOAD_INVALID`、`STS_SOURCE_MISSING/SAME`、`STS_SOURCE_A_UNSUPPORTED`、`STS_SOURCE_B_UNSUPPORTED`、`STS_SOURCE_VOLTAGE_MISMATCH`，以及端口模式专用的 `STS_PORT_INCOMPLETE`、`STS_PORT_BUS`、`STS_PORT_LOAD`、`STS_OUTPUT_BUS_SHARED`、`STS_OUTPUT_ASSET_VOLTAGE_MISMATCH`、`STS_OUTPUT_ASSET_CONFIG_INVALID`、`STS_OUTPUT_ASSET_INCOMPLETE`、`STS_OUTPUT_ASSET_INVALID`、`STS_OUTPUT_ASSET_UNSUPPORTED`、`STS_LOAD_EXTRA_CONNECTION`、`STS_LOAD_VOLTAGE_MISMATCH`。只要 STS 任一端口已接线，就要求 A/B 各路三相分别接到同一台母线，或其中一路对应直连同一台 35 kV 柴发，输出三相接到同一台 `load` 或同一台专用保护母线；保护母线上的负载、储能 PCS、光伏资产须三相齐接、同相且电压匹配，不能混接不允许的电源/母联/表计；部分接线、错相或下游再并到其他母线都会在保存时拒绝。合法节点按画布 Y/X/Id 排序生成 `sts1/sts2/...`，写入 `TopologyRuntimeOverlay.StsBranches`，工程模式启动时替换 `SimulatorConfig.StsBranches`；带 `OutputNetwork` 的支路创建真实的受保护输出网络平衡器，其余旧支路保持静态负载行为。未放置 STS 的工程 overlay 中该数组为空，不影响原行为。

## 8. 当前未实现

- 柴油机＋储能联合构网的实际功率分配/SOC 与 BMS 限流约束（已支持柴油机单源 B 区和 PCS 已构网时的互斥/跟网，不等同于联合调度）；
- 现场厂商 STS 专属 Modbus 点表（当前 `standard/sts.csv` 为项目通用独立点表，不代表任何厂商寄存器）；
- 自动回切所需的真实同期条件（当前不计算两路相角差，回切依靠 B 区 `CanAcceptLoad` 许可）；
- 过载反时限、晶闸管开路/短路故障注入、超温、机械检修旁路与隔离联锁、现场共用母联闭锁；
- 暂态电流、电压跌落、电动机残压和毫秒切换波形。模型是准稳态选择/联调模型。

## 9. 验证

- `EssSimulator.Tests/Sts/StsVoltageProfileTests.cs`：四档电压、独立参数和窗口顺序；
- `EssSimulator.Tests/Sts/StsDeviceTests.cs`：投入/退出确认、滞回、A 失电等待 B 接载、先断后合、人工转电、自动回切、断开保持、锁存复位、功耗归属和配置校验。
- `EssSimulator.Tests/Sts/StsSubsystemTests.cs`：供电分区协调顺序、两路取电回写、未供电负载、命令与物理反馈。
- `EssSimulator.Tests/Sts/StsProtectedLoadBranchTests.cs`：同档母线校验、负载只进入选中母线、失电等待 B 接载后归属切换，以及 `SolveCycle` 调用顺序。
- `EssSimulator.Tests/Sts/StsRuntimeIntegrationTests.cs`：运行时配置挂接、非法配置拒绝、B 接载许可默认不可用及运行中注册。
- `EssSimulator.Tests/Sts/StsControlFacadeTests.cs`：控制门面、外部控制权拦截、无配置拒绝和命令状态反馈。
- `EssSimulator.Tests/Protocol/StsModbusTests.cs`：点表地址与读写功能码、每支路端口计划、模拟量写出、脉冲自动复位、多命令优先级及通过门面改变物理通路。
- `EssSimulator.Tests/Topology/StsTopologyIntegrationTests.cs`：组态模板、同档母线选项、合法 35 kV overlay 转换、多台排序、非法配置拒绝及无 STS 工程不变。
- `EssSimulator.Tests/Sts/StsDieselIslandIntegrationTests.cs`：柴发 B 区自动注册接载许可、主断隔离后 A→B 转移、容量不足拒绝 B、V/f 母线及有功账本；B 路带载后柴发过载先切可调岛负荷、仍不足自动退出 B 并在 A 恢复后回切。
- `cd Web && npm test && npm run build`：验证前端主接线/状态呈现与构建；原独立 STS 控制页面已移除。

本环境 `dotnet test` 的 VSTest testhost 在启动时因父进程句柄访问被拒（Win32 错误 5）无法运行；同一编译产物已用 xUnit 控制台 runner 跑通上述 STS 测试。全量测试与平台验证需在可运行 VSTest 的环境补跑。
