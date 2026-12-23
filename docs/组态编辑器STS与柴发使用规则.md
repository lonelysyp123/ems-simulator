# 组态编辑器与主接线图中的 STS / 柴发

## 放置与参数

- **柴发机组**模板：`diesel_generator`，分类「电源」。从组态左侧拖入，把 `ac_a/ac_b/ac_c` 三个端口连到站用 35 kV 母线；35 kV STS 场景也可将三相按相直连该 STS 的 B 路输入 `b_in_a/b_in_b/b_in_c`，无需再经过一台物理站用母线图元。
- **静态转换开关（STS）**模板：`sts`，分类「开关」。上侧左组 `a_in_a/b/c` 三相接 A 路电源母线的非电源侧（下侧）对应相端子，上侧右组 `b_in_a/b/c` 三相接 B 路电源母线的下侧对应相端子；下侧 `out_a/b/c` 可直连一台受保护 `load` 的顶部 A/B/C 端子，或接一台**专用受保护母线** `ac_bus` 上侧三相入口，再由该母线下侧挂一台或多台 `load`。旧工程没有 STS 端口连线时，仍可在属性中用 `sourceABusId`、`sourceBBusId` 和内置受保护负载参数。

## 保存时校验的使用规则

保存组态（`PUT /api/topology/project`）及运行时转换都会执行以下规则；违规工程不会保存或应用。

### 柴发

1. 整个工程最多放一台柴发（`DIESEL_DUPLICATE`）。
2. 额定功率、功率因数、时序等参数必须通过设备模型校验（`DIESEL_CONFIG_INVALID`）。
3. `ac_a/ac_b/ac_c` 三相必须接到同一台母线且该母线运行时映射到 `BUS_35`；或者分别直连同一台 `mv-35k` 档案 STS 的 `b_in_a/b_in_b/b_in_c`（`DIESEL_BUS35_ONLY`）。直连时柴发额定线电压须为 35 kV，运行时仍映射到孤岛母线 `BUS_35` 并沿用同一套 B 路接载容量许可。
4. 连线时交流端口电压须与母线电压匹配（`DIESEL_BUS_MISMATCH`）。

### STS

1. `voltageProfileId` 必须是有效的 `lv-690 / mv-35k / lv-380 / mv-10k` 电压档案（`STS_VOLTAGE_PROFILE`）。
2. 额定电流、额定损耗等设备参数必须有效；受保护负载有功必须非负、无功必须有限（`STS_CONFIG_INVALID` / `STS_LOAD_INVALID`）。
3. **端口接线模式**：任一 STS 端子存在连线时，9 个端子必须全部接线。A 路三相必须接到同一台 `ac_bus`；B 路三相必须接到同一台 `ac_bus`，或按相对应直连同一台 35 kV 柴发的 `ac_a/ac_b/ac_c`（`STS_PORT_INCOMPLETE` / `STS_PORT_BUS`）；输出三相必须接到同一台 `load` 或同一台专用保护母线 `ac_bus`（`STS_PORT_LOAD` / `STS_OUTPUT_BUS_SHARED`）。
4. 输出直连的 `load` 不能再接其他设备（`STS_LOAD_EXTRA_CONNECTION`）。输出接专用保护母线时，该母线只能由这一台 STS 的输出三相供电，下游只能直接挂 `load`；保护母线不能再接电源、其他 STS、母联、PCS、光伏、SVG、电表或其他设备。每台下游 `load` 必须三相齐接到该保护母线、额定电压匹配 STS 档案、`activePowerKw ≤0`、`reactivePowerKvar` 有限；多台负载的 P/Q 合计作为该 STS 的受保护负载（空载为 0/0），并全部从站用基础 Load 剔除，避免双重计量。
5. 35 kV STS 端口模式的 A/B 输入均接站用母线时：A 组映射为市电检测等值点 `BUS_35_MAINS`，B 组映射为实际 `BUS_35`；B 组直连柴发时直接映射为 `BUS_35`，由柴发提供 B 区电源。690 V STS 的 A/B 必须接两条不同的实际单元母线，B 路不接受直连柴发。
6. **属性兼容模式**（没有 STS 端口连线）：A/B 两路电源必须同时填写且不是同一路（`STS_SOURCE_MISSING` / `STS_SOURCE_SAME`）。
7. 属性模式的 A/B 引用母线必须存在于当前径向网络并具有可判断额定电压（`STS_SOURCE_A_UNSUPPORTED` / `STS_SOURCE_B_UNSUPPORTED`），且电压匹配档案（`STS_SOURCE_VOLTAGE_MISMATCH`）。
8. 属性模式的 `BUS_35_MAINS` 仅为市电检测等值点，只能用于 A 路且工程中必须存在站用 `BUS_35`；B 路必须引用实际母线。
9. 多台 STS 按画布 `(Y, X, Id)` 稳定排序生成运行支路 `sts1/sts2/...`。两种接线模式不能在同一台 STS 混用。

## 主接线图

- 柴发在主接线布局中按母线挂件定位，从所连母线引出竖线并绘制柴发状态卡；直连 STS B 路时置于对应 STS 卡片左侧并以短线相连，卡片标注“直连 STS B”。两种布局都不落入未知设备或从图中消失。运行时快照存在时显示柴发运行状态和实发有功。
- STS 在所有主设备下方单独排成一行；多台按卡片宽度与间距从左到右排列，卡片展示名称、电压档案、A/B 路绑定及受保护负载，避免覆盖母线、变压器和储能/光伏单元。端口接线时 A/B 显示实际所连母线名称；受保护负载直连 load 时显示其名称与 P/Q，接专用保护母线时显示“保护母线名称 · N 台负载”及下游合计 P/Q。旧属性模式继续显示参数绑定。
- 2D 主接线图输出 `diesels` 与 `stses` 布局集合；3D 数字孪生为柴发注册独立网格与端口，STS 使用控制柜网格。
