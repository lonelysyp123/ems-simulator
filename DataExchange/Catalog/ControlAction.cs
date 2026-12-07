namespace EssSimulator.DataExchange.Catalog
{
    /// <summary>
    /// 控制点的业务动作。与 <see cref="ControlSemantics"/> 分工：
    /// ControlAction 说明“写入代表什么动作”，ControlSemantics 说明“何时触发”。
    /// </summary>
    public enum ControlAction
    {
        /// <summary>无特殊动作，按普通设定值直接写入目标字段。</summary>
        None,

        /// <summary>直接设置数值/模式（与 None 类似，语义更明确）。</summary>
        SetValue,

        /// <summary>直接设置模式值。</summary>
        SetMode,

        /// <summary>直接设置运行状态 0/1。</summary>
        SetRunState,

        /// <summary>启动命令：有效写入时置运行状态为 true。</summary>
        Start,

        /// <summary>停机命令：有效写入时置运行状态为 false。</summary>
        Stop,

        /// <summary>切换命令：有效写入时翻转当前布尔状态。</summary>
        Toggle,

        /// <summary>复位命令：有效写入时触发一次复位。</summary>
        Reset,

        /// <summary>急停命令：有效写入时触发一次急停。</summary>
        EmergencyStop,

        /// <summary>待机命令：有效写入时进入待机。</summary>
        Standby,

        /// <summary>使能命令：有效写入时置为 true。</summary>
        Enable,

        /// <summary>禁用命令：有效写入时置为 false。</summary>
        Disable
    }
}
