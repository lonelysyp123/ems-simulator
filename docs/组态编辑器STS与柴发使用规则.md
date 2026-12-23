# 组态编辑器与主接线图中的 STS / 柴发

## 放置与参数

- **柴发机组**模板：`diesel_generator`，分类「电源」。从组态左侧拖入，按常规方式把 `ac_a/ac_b/ac_c` 三个端口连到站用 35 kV 母线。
- **静态转换开关（STS）**模板：`sts`，分类「开关」。STS 没有电气端口，不画连线；通过属性中的 `sourceABusId`、`sourceBBusId` 选择 A/B 两路电源母线，并设置受保护负载与电压档案。

## 保存时校验的使用规则

保存组态（`PUT /api/topology/project`）及运行时转换都会执行以下规则；违规工程不会保存或应用。

### 柴发

1. 整个工程最多放一台柴发（`DIESEL_DUPLICATE`）。
2. 额定功率、功率因数、时序等参数必须通过设备模型校验（`DIESEL_CONFIG_INVALID`）。
3. `ac_a/ac_b/ac_c` 三相必须接到同一台母线，且该母线在运行时映射到 `BUS_35` 站用母线（`DIESEL_BUS35_ONLY`）。
4. 连线时交流端口电压须与母线电压匹配（`DIESEL_BUS_MISMATCH`）。

### STS

1. `voltageProfileId` 必须是有效的 `lv-690 / mv-35k / lv-380 / mv-10k` 电压档案（`STS_VOLTAGE_PROFILE`）。
2. 额定电流、额定损耗等设备参数必须有效；受保护负载有功必须非负、无功必须有限（`STS_CONFIG_INVALID` / `STS_LOAD_INVALID`）。
3. A/B 两路电源必须同时填写且不是同一路（`STS_SOURCE_MISSING` / `STS_SOURCE_SAME`）。
4. A/B 引用的运行时母线必须存在于当前径向网络，并具有可判断的额定电压（`STS_SOURCE_A_UNSUPPORTED` / `STS_SOURCE_B_UNSUPPORTED`）。
5. A/B 母线额定电压须与 STS 电压档案一致（`STS_SOURCE_VOLTAGE_MISMATCH`）。
6. `BUS_35_MAINS` 仅为市电检测等值点，只能用于 A 路，且工程中必须存在站用 `BUS_35`；B 路必须引用实际母线。
7. 多台 STS 按画布 `(Y, X, Id)` 稳定排序生成运行支路 `sts1/sts2/...`。

## 主接线图

- 柴发在主接线布局中按母线挂件定位，从所连母线引出竖线并绘制柴发状态卡；不再落入未知设备或从图中消失。运行时快照存在时显示柴发运行状态和实发有功。
- STS 不伪造一次连线，在所有主设备下方单独排成一行；多台按卡片宽度与间距从左到右排列，卡片展示名称、电压档案、A/B 路绑定及受保护负载，避免覆盖母线、变压器和储能/光伏单元。
- 2D 主接线图输出 `diesels` 与 `stses` 布局集合；3D 数字孪生为柴发注册独立网格与端口，STS 使用控制柜网格。
