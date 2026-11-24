using Microsoft.Extensions.Hosting;

namespace EssSimulator.Web
{
    /// <summary>
    /// 请求后端重新初始化：写 <c>.restart</c> 哨兵文件并停止 Host，
    /// 由启动脚本（start.bat / 开发脚本）检测后自动拉起，重建仿真设备与协议端口。
    /// </summary>
    public static class AppRestart
    {
        public const string SentinelFileName = ".restart";

        /// <summary>延迟 <paramref name="delayMs"/> 后停止应用；调用方应已把响应写回前端。</summary>
        public static void Request(IHostApplicationLifetime lifetime, int delayMs = 500)
        {
            ArgumentNullException.ThrowIfNull(lifetime);
            _ = Task.Run(async () =>
            {
                await Task.Delay(Math.Max(0, delayMs));
                WriteSentinel();
                lifetime.StopApplication();
            });
        }

        /// <summary>在程序目录写哨兵文件；失败不影响关闭流程。</summary>
        public static void WriteSentinel()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, SentinelFileName);
                File.WriteAllText(path, DateTime.UtcNow.ToString("O"));
            }
            catch
            {
                // 哨兵写入失败时只是不会自动拉起，不阻断停止流程。
            }
        }
    }
}
