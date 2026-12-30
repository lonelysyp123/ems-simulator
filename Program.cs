using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.DataExchange.Config;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.CellModels;
using EssSimulator.EssSimModelApi;
using EssSimulator.LocalControl;
using EssSimulator.Protocol.Modbus;
using EssSimulator.Web;
using EssSimulator.Web.Topology;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Repository.Hierarchy;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;

namespace EssSimulator
{
    public class Program
    {
        private static Stream? LoadJsonWithCommentsAsStream(string path, bool optional)
        {
            if (!File.Exists(path))
            {
                if (optional) return null;
                throw new FileNotFoundException($"未找到配置文件: {path}", path);
            }

            var json = File.ReadAllText(path, Encoding.UTF8);
            var docOptions = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };

            using var doc = JsonDocument.Parse(json, docOptions);
            var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                doc.RootElement.WriteTo(writer);
            }
            ms.Position = 0;
            return ms;
        }

        private static bool IsSimulatorReady(int expectedServerCount, bool expectLocalControl, SimulatorConfig cfg)
        {
            var store = SimulatorHost.Instance;
            if (!store.Contains("ess") ||
                !store.Contains("em") ||
                !store.Contains("simEm"))
            {
                return false;
            }

            int topologyMeterCount = cfg.Meters?.Count ?? 0;
            for (int i = 1; i <= topologyMeterCount; i++)
            {
                if (!store.Contains($"meter{i}"))
                    return false;
            }

            if (cfg.EffectiveEssUnitCount > 0 &&
                (!store.Contains("bms1") ||
                 !store.Contains("emu1") ||
                 !store.Contains("simBms1") ||
                 !store.Contains("simEmu1")))
            {
                return false;
            }

            if (cfg.PvUnitCount > 0 &&
                (!store.Contains("pv1") || !store.Contains("simPv1")))
            {
                return false;
            }

            foreach (var endpoint in PvInverterProtocolLayout.Enumerate(cfg))
            {
                if (store.Get<ModbusSimServer>(endpoint.ServerName) is not { IsDataPathReady: true, IsOnline: true })
                    return false;
            }

            if (expectLocalControl && !store.Contains("simLc1"))
                return false;

            if (SimServer.serverListenInfo.Count < expectedServerCount)
                return false;

            try
            {
                var totalActivePower = SimServer.GetExtIfVariableVal("em.TotalActivePower");
                if (totalActivePower == null)
                    return false;

                if (cfg.EffectiveEssUnitCount > 0)
                {
                    var soc = SimServer.GetExtIfVariableVal("bms1.BatteryStacks[0].SOC");
                    var pcsList = SimServer.GetExtIfVariableVal("ess._pcsList") as System.Collections.ICollection;
                    if (soc == null || pcsList == null || pcsList.Count == 0)
                        return false;
                }

                if (cfg.PvUnitCount > 0)
                {
                    var pvPower = SimServer.GetExtIfVariableVal("pv1.ActivePowerKw");
                    if (pvPower == null)
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static async Task WaitForSimulatorReadyAsync(SimulatorConfig cfg, CancellationToken cancellationToken)
        {
            int expectedServerCount = EssSimulator.Protocol.Modbus.ProtocolPortPlan.ExpectedListenCount(cfg);
            var timeout = TimeSpan.FromSeconds(60);
            var start = DateTime.UtcNow;

            while ((DateTime.UtcNow - start) < timeout)
            {
                if (IsSimulatorReady(expectedServerCount, cfg.Protocol.EnableLocalControl, cfg))
                {
                    using var proc = System.Diagnostics.Process.GetCurrentProcess();
                    LogManager.GetLogger(typeof(Program)).Info(
                        $"[Program] 仿真器已就绪（进程线程 {proc.Threads.Count}，工作集 {proc.WorkingSet64 / 1024 / 1024} MB）");
                    return;
                }
                try { await Task.Delay(500, cancellationToken); }
                catch (TaskCanceledException) { return; }
            }

            LogManager.GetLogger(typeof(Program)).Warn("初始化等待超时，仍将启动 Web 服务。若 dpc 初始读取异常，请稍后重试。");
        }

        /// <summary>旧 overlay 没有断路器清单时，按当前工程补上。工程 Id 不一致则保持空清单。</summary>
        private static List<MvBreakerEndpoint> LoadMvBreakersFromActiveProject(string contentRoot, string? sourceProjectId)
        {
            var path = Path.Combine(contentRoot, "configs", "topology", "project.json");
            if (!File.Exists(path))
                return new List<MvBreakerEndpoint>();

            try
            {
                var project = JsonSerializer.Deserialize<TopologyProject>(File.ReadAllText(path), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                if (project == null)
                    return new List<MvBreakerEndpoint>();
                if (!string.IsNullOrWhiteSpace(sourceProjectId)
                    && !string.Equals(project.Id, sourceProjectId, StringComparison.OrdinalIgnoreCase))
                    return new List<MvBreakerEndpoint>();

                return MvBreakerProtocolLayout.Enumerate(project);
            }
            catch (Exception ex)
            {
                LogManager.GetLogger(typeof(Program)).Warn($"读取组态断路器清单失败：{path}", ex);
                return new List<MvBreakerEndpoint>();
            }
        }

        private static void LogProtocolCreateInfo(SimulatorConfig cfg)
        {
            var log = LogManager.GetLogger(typeof(Program));
            log.Info("==== 协议模拟器创建 ====");
            // 端口计划：appsettings 默认值 + protocol-ports.json 手动覆盖
            var plan = EssSimulator.Protocol.Modbus.ProtocolPortPlan.Load(cfg, out var overridesError);
            if (overridesError != null)
                log.Warn(overridesError);
            foreach (var entry in plan.Entries)
            {
                string overrideMark = entry.IsDefault ? string.Empty : "（手动覆盖）";
                string rackMark = entry.RackCount > 0 ? $"，簇从站号 {entry.SlaveId + 1}-{entry.SlaveId + entry.RackCount}" : string.Empty;
                log.Info($"{entry.Name,-12}: Modbus TCP 端口 {entry.Port}，从站号 {entry.SlaveId}{rackMark}{overrideMark}");
            }

            var bindings = EssSimulator.Protocol.Iec61850.ProtocolBindings.Load();
            var emuEndpoints = EmuProtocolLayout.Enumerate(cfg);
            for (int i = 0; i < emuEndpoints.Count; i++)
            {
                var ep = emuEndpoints[i];
                if (!bindings.Allows(ep.ServerName, EssSimulator.Protocol.Iec61850.Iec61850Protocols.Iec61850))
                    continue;
                int port = bindings.PortOverride(ep.ServerName)
                           ?? EssSimulator.Protocol.Iec61850.ProtocolBindings.DefaultIec61850Port(
                               ep.SimIndex1Based, cfg.Protocol.BaseEmuIec61850Port, cfg.Protocol.EmuIec61850PortStep);
                string ied = EssSimulator.Protocol.Iec61850.Iec61850Mapping.IedNameFor(ep.ServerName);
                log.Info($"{ep.ServerName,-12}: IEC 61850 MMS {ied} 端口 {port}");
            }
            log.Info("=======================");
        }

        static async Task Main(string[] args)
        {
            // 配置 log4net
            try
            {
                var logCfgPath = Path.Combine(AppContext.BaseDirectory, "log4net.config");
                if (File.Exists(logCfgPath))
                    XmlConfigurator.Configure(new FileInfo(logCfgPath));
                else if (File.Exists("log4net.config"))
                    XmlConfigurator.Configure(new FileInfo("log4net.config"));
            }
            catch (Exception ex)
            {
                BasicConfigurator.Configure();
                Console.WriteLine($"[log4net] 配置加载失败：{ex.Message}，已启用基础配置");
            }
            LogManager.GetLogger(typeof(Program)).Info("[Program] 应用启动（B/S 架构）");

            // 编程式注册 LogHubAppender：把日志推送到 SignalR（无需修改 log4net.config）
            try
            {
                var repo = LogManager.GetRepository() as Hierarchy;
                if (repo != null)
                {
                    var hubAppender = new LogHubAppender { Name = "LogHubAppender", Threshold = log4net.Core.Level.Info };
                    hubAppender.ActivateOptions();
                    repo.Root.AddAppender(hubAppender);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[log4net] 注册 LogHubAppender 失败：{ex.Message}");
            }

            var builder = WebApplication.CreateBuilder(args);

            // Windows 上 ".NET Runtime" 事件日志源可能不可写，默认 EventLog provider 在写 Warning
            // 时会抛异常直接终止启动。业务日志本来就走 log4net，这里只保留控制台/调试/EventSource。
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole();
            builder.Logging.AddDebug();
            builder.Logging.AddEventSourceLogger();

            // 替换默认配置加载为支持 JSON 注释/尾随逗号的版本
            builder.Configuration.Sources.Clear();
            string baseDir = Directory.GetCurrentDirectory();
            string envName = builder.Environment.EnvironmentName;
            var baseStream = LoadJsonWithCommentsAsStream(Path.Combine(baseDir, "appsettings.json"), optional: false);
            if (baseStream != null) builder.Configuration.AddJsonStream(baseStream);
            var envStream = LoadJsonWithCommentsAsStream(Path.Combine(baseDir, $"appsettings.{envName}.json"), optional: true);
            if (envStream != null) builder.Configuration.AddJsonStream(envStream);
            builder.Configuration.AddEnvironmentVariables();
            if (args is { Length: > 0 }) builder.Configuration.AddCommandLine(args);

            // 组态工程模式：若已应用 overlay，则覆盖 EssUnits / Pcc / 变压器等
            var topologyOverlay = TopologyOverlayLoader.TryLoad(builder.Environment.ContentRootPath);
            if (topologyOverlay != null)
            {
                Console.WriteLine(
                    $"[Topology] 工程模式已启用：{topologyOverlay.SourceProjectName}（储能 {topologyOverlay.EssUnits.Count} / 光伏 {topologyOverlay.PvUnits.Count} / 柴发 {(topologyOverlay.DieselGenerator != null ? 1 : 0)} / STS {topologyOverlay.StsBranches.Count}）");
            }

            // 绑定配置节
            builder.Services.Configure<SimulatorConfig>(builder.Configuration.GetSection(SimulatorConfig.Section));
            builder.Services.PostConfigure<SimulatorConfig>(opt =>
            {
                var units = builder.Configuration.GetSection(EssUnitsConfig.Section).Get<List<EssUnitConfig>>();
                if (units is { Count: > 0 }) opt.Devices = units;

                if (topologyOverlay != null)
                {
                    if (topologyOverlay.EssUnits is { Count: > 0 })
                        opt.Devices = topologyOverlay.EssUnits;
                    else if (topologyOverlay.PvUnits is { Count: > 0 })
                        opt.Devices = new List<EssUnitConfig>();
                    if (topologyOverlay.HasStsProtectedOutputNetworks)
                    {
                        opt.Devices = topologyOverlay.EssUnits ?? new List<EssUnitConfig>();
                        opt.PvUnits = topologyOverlay.PvUnits ?? new List<PvUnitRuntimeConfig>();
                        opt.HasStationGeneration = topologyOverlay.HasStationGeneration;
                    }

                    if (topologyOverlay.PvUnits != null)
                        opt.PvUnits = topologyOverlay.PvUnits;
                    opt.DieselGenerator = topologyOverlay.DieselGenerator;
                    opt.StsBranches = topologyOverlay.StsBranches ?? new List<StsBranchRuntimeConfig>();

                    opt.EnableSvg = topologyOverlay.EnableSvg;
                    if (topologyOverlay.EnableSvg && topologyOverlay.SvgRatedCapacityKvar > 0)
                        opt.SvgRatedCapacityKvar = topologyOverlay.SvgRatedCapacityKvar;
                    if (Mw300EssStation.IsThis(topologyOverlay.SourceProjectId))
                        opt.StationProfileId = Mw300EssStation.Id;

                    opt.MvBreakers = topologyOverlay.MvBreakers ?? new List<MvBreakerEndpoint>();
                    if (opt.MvBreakers.Count == 0)
                        opt.MvBreakers = LoadMvBreakersFromActiveProject(
                            builder.Environment.ContentRootPath, topologyOverlay.SourceProjectId);
                    opt.Meters = topologyOverlay.Meter?.Meters?.ToList()
                        ?? new List<EssSimulator.EssDeviceSimModel.Model.MeterInstanceConfig>();
                    opt.StationSections = topologyOverlay.StationSections?.ToList()
                        ?? new List<StationSectionRuntimeConfig>();
                }

                Mw300EssStation.ApplyRuntimePolicy(opt.StationProfileId);
            });
            builder.Services.Configure<PcsPhysicalConfig>(builder.Configuration.GetSection(PcsPhysicalConfig.Section));
            builder.Services.Configure<TransformerConfig>(builder.Configuration.GetSection(TransformerConfig.Section));
            builder.Services.Configure<UnitTransformerConfig>(builder.Configuration.GetSection(UnitTransformerConfig.Section));
            builder.Services.Configure<LoadConfig>(builder.Configuration.GetSection(LoadConfig.Section));
            builder.Services.Configure<PccConfig>(builder.Configuration.GetSection(PccConfig.Section));
            builder.Services.Configure<EssSimulator.EssDeviceSimModel.Model.MeterConfig>(
                builder.Configuration.GetSection(EssSimulator.EssDeviceSimModel.Model.MeterConfig.Section));
            builder.Services.Configure<DataExchangeOptions>(builder.Configuration.GetSection(DataExchangeOptions.Section));
            builder.Services.Configure<WebConfig>(builder.Configuration.GetSection(WebConfig.Section));

            if (topologyOverlay != null)
            {
                if (topologyOverlay.Pcs != null)
                    builder.Services.PostConfigure<PcsPhysicalConfig>(pcs => CopyPcs(topologyOverlay.Pcs, pcs));
                if (Mw300EssStation.IsThis(topologyOverlay.SourceProjectId) && topologyOverlay.Pcs != null)
                    builder.Services.PostConfigure<PcsPhysicalConfig>(pcs => pcs.MaxCurrent = topologyOverlay.Pcs.MaxCurrent);
                if (topologyOverlay.Transformer != null)
                    builder.Services.PostConfigure<TransformerConfig>(t => CopyTransformer(topologyOverlay.Transformer, t));
                if (topologyOverlay.UnitTransformer != null)
                    builder.Services.PostConfigure<UnitTransformerConfig>(t => CopyUnitTransformer(topologyOverlay.UnitTransformer, t));
                if (topologyOverlay.Pcc != null)
                    builder.Services.PostConfigure<PccConfig>(p => CopyPcc(topologyOverlay.Pcc, p));
                if (topologyOverlay.Meter != null)
                    builder.Services.PostConfigure<EssSimulator.EssDeviceSimModel.Model.MeterConfig>(m =>
                    {
                        m.Meters = topologyOverlay.Meter.Meters ?? new List<EssSimulator.EssDeviceSimModel.Model.MeterInstanceConfig>();
                        // 新转换器仅在组态中存在可自动判定的并网点表时给出 SourceBusId；
                        // 没有时保留 appsettings 默认 PccMeter，保持旧配置兼容。
                        if (!string.IsNullOrWhiteSpace(topologyOverlay.Meter.PccMeter?.SourceBusId))
                            m.PccMeter = topologyOverlay.Meter.PccMeter;
                    });
                if (topologyOverlay.Load != null)
                {
                    builder.Services.PostConfigure<LoadConfig>(load =>
                    {
                        // 组态负载：有功仅消耗（≤0）
                        load.ActivePowerPlan = Math.Min(0, topologyOverlay.Load.ActivePowerPlan);
                        load.ReactivePowerPlan = topologyOverlay.Load.ReactivePowerPlan;
                        load.SourceBusId = topologyOverlay.Load.SourceBusId ?? "";
                    });
                }
            }

            // 配置 Kestrel 监听端口
            var webCfgEarly = builder.Configuration.GetSection(WebConfig.Section).Get<WebConfig>() ?? new WebConfig();
            string url = $"{webCfgEarly.HttpBaseUrl.Replace("0.0.0.0", "*")}:{webCfgEarly.HttpPort}";
            builder.WebHost.UseUrls(url);

            // CORS：允许前端 dev 代理与配置的来源
            var corsOrigins = webCfgEarly.CorsOrigins ?? new List<string>();
            // dev 模式默认放行 Vite 默认端口
            var devOrigins = new[] { "http://localhost:5173", "http://127.0.0.1:5173", "http://localhost:5050", "http://localhost:5000" };
            var allOrigins = corsOrigins.Concat(devOrigins).Distinct().ToArray();
            builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
            {
                p.WithOrigins(allOrigins)
                 .AllowAnyHeader()
                 .AllowAnyMethod()
                 .AllowCredentials();
            }));

            // SignalR。PayloadSerializerOptions 与 HTTP JsonOptions 是两份，都要收非有限数。
            builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 64 * 1024)
                .AddJsonProtocol(o => FiniteNumberJson.Apply(o.PayloadSerializerOptions));

            // JSON 序列化：保留枚举名/数值，camelCase 由 System.Text.Json 默认处理
            builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o =>
            {
                o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
                o.SerializerOptions.IncludeFields = true;
                FiniteNumberJson.Apply(o.SerializerOptions);
            });

            // 电芯模型库（configs/cell-models）：启动时加载；BMS 电池堆按全局选中的模型构建。
            var cellModelCatalog = new CellModelCatalog(
                CellModelCatalog.ResolveDirectory(builder.Environment.ContentRootPath));
            builder.Services.AddSingleton(cellModelCatalog);

            // 核心仿真模型（单例 + 托管服务）
            builder.Services.AddSingleton<EnergyStorageSystem>(sp =>
            {
                var simCfg   = sp.GetRequiredService<IOptions<SimulatorConfig>>().Value;
                var pcsCfg   = sp.GetRequiredService<IOptions<PcsPhysicalConfig>>().Value;
                var transCfg = sp.GetRequiredService<IOptions<TransformerConfig>>().Value;
                var unitTransCfg = sp.GetRequiredService<IOptions<UnitTransformerConfig>>().Value;
                var loadCfg  = sp.GetRequiredService<IOptions<LoadConfig>>().Value;
                var pccCfg   = sp.GetRequiredService<IOptions<PccConfig>>().Value;
                var meterCfg = sp.GetRequiredService<IOptions<EssSimulator.EssDeviceSimModel.Model.MeterConfig>>().Value;
                var ess = new EnergyStorageSystem(
                    simCfg, pcsCfg, transCfg, unitTransCfg, loadCfg, pccCfg, meterCfg,
                    sp.GetRequiredService<CellModelCatalog>());
                SimulatorHost.Instance.Register("ess", ess);
                for (int i = 0; i < ess.PvUnits.Count; i++)
                    SimulatorHost.Instance.Register($"pv{i + 1}", ess.PvUnits[i]);
                if (ess.DieselGenerator != null)
                    SimulatorHost.Instance.Register("dg1", ess.DieselGenerator);
                if (ess.SvgProtocol != null)
                    SimulatorHost.Instance.Register("svg", ess.SvgProtocol);
                return ess;
            });
            builder.Services.AddHostedService(sp => sp.GetRequiredService<EnergyStorageSystem>());

            builder.Services.AddSingleton<BmsDataService>(sp =>
            {
                var cfg = sp.GetRequiredService<IOptions<SimulatorConfig>>().Value;
                return new BmsDataService(cfg, sp.GetRequiredService<CellModelCatalog>());
            });

            builder.Services.AddHostedService<BmsLinkService>();

            builder.Services.AddSingleton<PcsDataServer>();
            builder.Services.AddSingleton<EmDataService>();
            builder.Services.AddSingleton<ProtocolProjectionService>();
            builder.Services.AddSingleton<EssSimulator.EmsStrategy.Adapter.EmsStrategyRuntime>();
            builder.Services.AddSingleton<EssSimulator.EmsStrategy.Adapter.EmsStrategyPlantAdapter>();

            bool enableLocalControl = builder.Configuration.GetSection(SimulatorConfig.Section)
                .GetSection(nameof(SimulatorConfig.Protocol))
                .GetValue<bool>(nameof(ProtocolConfig.EnableLocalControl));
            if (enableLocalControl)
            {
                builder.Services.AddHostedService<LocalControlHostedService>();
            }

            builder.Services.AddHostedService<ModbusHostedService>();
            builder.Services.AddHostedService<MvBreakerHostedService>();
            builder.Services.AddHostedService<EssSimulator.Protocol.Modbus.DieselGeneratorModbusHostedService>();
            builder.Services.AddHostedService<EssSimulator.Protocol.Modbus.StsModbusHostedService>();
            builder.Services.AddHostedService<EssSimulator.Protocol.Iec61850.Iec61850HostedService>();
            builder.Services.AddHostedService<EssSimulator.Protocol.Ptp.PtpHostedService>();
            if (builder.Configuration.GetSection(SimulatorConfig.Section)
                .GetSection(nameof(SimulatorConfig.Protocol)).GetValue<bool>(nameof(ProtocolConfig.EnableSel)))
                builder.Services.AddHostedService<EssSimulator.SiteControl.SelHostedService>();

            // Web 层服务
            builder.Services.AddSingleton<WebCommandExecutor>();
            builder.Services.AddSingleton<EssSimulator.Web.ThirdPartyEms.ThirdPartyEmsSession>();
            builder.Services.AddSingleton<EssSimulator.Web.DroopSlices.DroopSliceStore>();
            builder.Services.AddSingleton<EssSimulator.Web.Topology.TopologyStore>();
            builder.Services.AddSingleton<EssSimulator.Web.Scenarios.ScenarioStore>();
            builder.Services.AddSingleton<EssSimulator.Web.Scenarios.ScenarioRunner>();
            builder.Services.AddHostedService<SnapshotService>();
            builder.Services.AddHostedService<LogHubDispatcher>();

            var app = builder.Build();

            // 确保切片 Store 在控制管道写入前完成静态挂载
            _ = app.Services.GetRequiredService<EssSimulator.Web.DroopSlices.DroopSliceStore>();
            // 协议镜像投影挂到 PlantEngine.Step 末尾（不再各自 100ms 循环）
            var proto = app.Services.GetRequiredService<ProtocolProjectionService>();
            var emsAdapter = app.Services.GetRequiredService<EssSimulator.EmsStrategy.Adapter.EmsStrategyPlantAdapter>();
            // 场景复现排在最前：EMS 策略与协议投影在同一物理步里看到的是本步新下发的负载/光照/温度
            var scenarioRunner = app.Services.GetRequiredService<EssSimulator.Web.Scenarios.ScenarioRunner>();
            AfterPlantStep.Current = new CompositeAfterPlantStep(scenarioRunner, emsAdapter, proto);

            var simCfg = app.Services.GetRequiredService<IOptions<SimulatorConfig>>().Value;
            BmsLimitRuntime.Active = simCfg.Runtime?.BmsLimit ?? new BmsLimitConfig();
            BlackStartSafety.Register(app.Services.GetRequiredService<IHostApplicationLifetime>());

            // 订阅 FatalSystemAlert 事件，通过 SignalR 推送前端
            var hub = app.Services.GetRequiredService<IHubContext<RealtimeHub>>();
            FatalSystemAlert.AlertTriggered += async (e) =>
            {
                try
                {
                    await hub.Clients.All.SendAsync(RealtimeMethods.ReceiveAlert, new
                    {
                        isActive = true,
                        message = e.Message,
                        detail = e.Detail,
                        secondsUntilExit = (int)e.ExitDelay.TotalSeconds
                    });
                }
                catch { /* 推送失败忽略 */ }
            };

            EssSimulator.Protocol.Iec61850.Iec61850TrafficLog.MessageAppended += msg =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await hub.Clients.Group(RealtimeChannels.Iec61850)
                            .SendAsync(RealtimeMethods.ReceiveIec61850Message, new
                            {
                                msg.Id,
                                utc = msg.Utc.ToString("o"),
                                localTime = msg.Utc.ToLocalTime().ToString("HH:mm:ss.fff"),
                                msg.Direction,
                                msg.Protocol,
                                service = msg.Service,
                                server = msg.ServerName,
                                iedName = msg.IedName,
                                clientPeer = msg.ClientPeer,
                                paramName = msg.ParamName,
                                objectRef = msg.ObjectRef,
                                orCat = msg.OrCat,
                                ctlNum = msg.CtlNum,
                                appId = msg.AppId,
                                goCbRef = msg.GoCbRef,
                                goId = msg.GoId,
                                datSet = msg.DatSet,
                                stNum = msg.StNum,
                                sqNum = msg.SqNum,
                                isTest = msg.IsTest,
                                simulation = msg.IsTest,
                                ndsCom = msg.NeedsCommission,
                                confRev = msg.ConfRev,
                                timeAllowedToLive = msg.TimeAllowedToLive,
                                t = msg.GooseTimestampUtc,
                                numDatSetEntries = msg.NumDatSetEntries,
                                msg.Result,
                                msg.Summary,
                                writes = msg.Writes,
                                values = msg.Values,
                                allData = msg.AllData?.Select(e => new
                                {
                                    e.Index,
                                    paramName = e.ParamName,
                                    type = e.Type,
                                    value = e.Value,
                                    description = e.Description
                                })
                            });
                    }
                    catch { /* ignore */ }
                });
            };

            // 中间件
            app.UseCors();
            app.UseMiddleware<EssSimulator.Web.ApiKeyAuthMiddleware>();
            if (webCfgEarly.StaticFiles)
            {
                app.UseDefaultFiles();
                app.UseStaticFiles();
            }

            // 端点
            app.MapHub<RealtimeHub>("/hub/realtime");
            app.MapSimulatorEndpoints();
            app.MapDeviceCapabilityEndpoints();

            // SPA 回退：非 /api 与 /hub 开头的请求回退到 index.html
            app.MapFallback(context =>
            {
                if (context.Request.Path.StartsWithSegments("/api") ||
                    context.Request.Path.StartsWithSegments("/hub"))
                {
                    context.Response.StatusCode = 404;
                    return Task.CompletedTask;
                }
                var indexPath = Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html");
                if (!File.Exists(indexPath))
                {
                    context.Response.StatusCode = 404;
                    return Task.CompletedTask;
                }
                context.Response.ContentType = "text/html; charset=utf-8";
                return context.Response.SendFileAsync(indexPath);
            });

            // 启动
            await app.StartAsync();
            LogManager.GetLogger(typeof(Program)).Info($"[Program] Web 服务已启动：{url}（前端访问根路径）");
            LogProtocolCreateInfo(simCfg);

            _ = WaitForSimulatorReadyAsync(simCfg, app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);

            await app.WaitForShutdownAsync();
        }

        private static void CopyPcs(PcsPhysicalConfig src, PcsPhysicalConfig dst)
        {
            dst.RatedPower = src.RatedPower;
            dst.MaxPower = src.MaxPower;
            dst.Efficiency = src.Efficiency;
            dst.DcVoltageRangeMin = src.DcVoltageRangeMin;
            dst.DcVoltageRangeMax = src.DcVoltageRangeMax;
            dst.AcVoltageNominal = src.AcVoltageNominal;
        }

        private static void CopyTransformer(TransformerConfig src, TransformerConfig dst)
        {
            dst.Present = src.Present;
            dst.RatedPower = src.RatedPower;
            dst.PrimaryVoltage = src.PrimaryVoltage;
            dst.SecondaryVoltage = src.SecondaryVoltage;
            dst.NoLoadLoss = src.NoLoadLoss;
            dst.LoadLoss = src.LoadLoss;
            dst.ImpedancePercent = src.ImpedancePercent;
        }

        private static void CopyUnitTransformer(UnitTransformerConfig src, UnitTransformerConfig dst)
        {
            dst.RatedPower = src.RatedPower;
            dst.PrimaryVoltage = src.PrimaryVoltage;
            dst.SecondaryVoltage = src.SecondaryVoltage;
        }

        private static void CopyPcc(PccConfig src, PccConfig dst)
        {
            dst.NominalLineVoltage = src.NominalLineVoltage;
            dst.ShortCircuitMva = src.ShortCircuitMva;
            dst.StationBusNominalLineVoltage = src.StationBusNominalLineVoltage;
        }
    }
}
