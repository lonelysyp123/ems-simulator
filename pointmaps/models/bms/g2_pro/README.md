# G2 Pro BMS 聚合故障字

本目录的 `word-profiles.json` 用于 `model=bits` 点位。

## 点表写法

```text
FunctionCode=4
Address=88
Type=u16
Size=16
ModelSim=model=bits|arg1=G2Pro.RackFaultSummary1|arg2=bmsdeviceId.BatteryStacks[0].Cluseter[rackId].Alarms
```

运行时：

1. `arg1` 选择 Profile 中的 `wordKey`；
2. `arg2` 作为设备根路径；
3. 对 Profile 中每个 bit：
   - 读取 `{设备根路径}.{signal}` 的布尔值；
   - `ActiveLow=true` 时取反；
   - `Unsupported=true` 时跳过并保持 0；
   - 为真时置 `1 << bit`；
4. 组字结果写入该点的 Modbus 寄存器。

## 当前 Profile

- `G2Pro.RackFaultSummary1`：16 位，映射 `ClusterAlarms` 的 16 个故障布尔量；
- `G2Pro.RackFaultSummary2`：16 位字，仅使用 bit0–bit6。

`RackFaultSummary2` 的高位保持 0，用于兼容不同 BMS 型号“只使用部分位”的情况。

## 与旧 model=4 的关系

旧的：

```text
model=4|arg1=...Alarms.RackFaultSummary1
```

仍然可用；`model=bits` 只是把位定义从 C# 属性搬到 Profile，便于不同型号使用不同位表。
