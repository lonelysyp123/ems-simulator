using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssDeviceSimModel.Sts;
using EssSimulator.EssSimModelApi.Mappers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EssSimulator.Web
{
    /// <summary>STS 本地状态与控制接口。默认工程没有 StsBranches 时返回空列表。</summary>
    public static class StsEndpoints
    {
        public sealed class StsTransferRequest
        {
            public string? Source { get; set; }
        }

        public sealed class StsEnabledRequest
        {
            public bool Enabled { get; set; }
        }

        public sealed class StsPowerRequest
        {
            public double? PowerKw { get; set; }
        }

        public sealed class StsReactiveRequest
        {
            public double ReactiveKvar { get; set; }
        }

        public sealed class StsSocRequest
        {
            public double SocPercent { get; set; }
        }

        public sealed class StsMaxDischargeRequest
        {
            public bool Enabled { get; set; } = true;
            public double PowerKw { get; set; }
        }

        public sealed class StsLoadPowerRequest
        {
            public double? ActivePowerKw { get; set; }
            public double? ReactivePowerKvar { get; set; }
        }

        public sealed class StsClimateRequest
        {
            public double? TemperatureC { get; set; }
            public double? AngleDeg { get; set; }
        }

        public static IEndpointRouteBuilder MapStsEndpoints(this IEndpointRouteBuilder app)
        {
            var g = app.MapGroup("/api/sts");

            g.MapGet("", () =>
            {
                var ess = SimulatorHost.Instance.TryGetEss();
                var branches = ess?.StsBranches ?? Array.Empty<EssSimulator.EssDeviceSimModel.Propagation.StsProtectedLoadBranch>();
                return Results.Ok(new
                {
                    configured = branches.Count > 0,
                    branches = branches.Select(b => new
                    {
                        id = b.BranchId,
                        sourceABusId = b.SourceABusId,
                        sourceBBusId = b.SourceBBusId,
                        protectedLoadActivePowerKw = b.ProtectedLoadActivePowerKw,
                        protectedLoadReactivePowerKvar = b.ProtectedLoadReactivePowerKvar,
                        snapshot = b.GetSnapshot()
                    }).ToArray()
                });
            });

            g.MapGet("/profiles", () => Results.Ok(new
            {
                profiles = StsVoltageProfileCatalog.All.Select(p => new
                {
                    p.Id,
                    p.DisplayName,
                    p.NominalLineVoltageV,
                    p.NominalFrequencyHz,
                    p.QualifyVoltageMinPu,
                    p.QualifyVoltageMaxPu,
                    p.DropoutVoltageMinPu,
                    p.DropoutVoltageMaxPu,
                    p.QualifyFrequencyMinHz,
                    p.QualifyFrequencyMaxHz,
                    p.DropoutFrequencyMinHz,
                    p.DropoutFrequencyMaxHz,
                    p.QualifyConfirmSec,
                    p.DropoutConfirmSec,
                    p.MinOpenIntervalSec,
                    p.AllowedPoleCounts,
                    p.DefaultPoleCount,
                    p.SupportsNeutralSwitching
                }).ToArray()
            }));

            g.MapPost("/{id}/transfer", (string id, StsTransferRequest? req) =>
                ToResult(
                    DeviceControlFacade.TryTransferSts(id, req?.Source ?? "", out var message),
                    message));
            g.MapPost("/{id}/open", (string id) =>
                ToResult(DeviceControlFacade.TryOpenSts(id, out var message), message));
            g.MapPost("/{id}/reset", (string id) =>
                ToResult(DeviceControlFacade.TryResetSts(id, out var message), message));
            g.MapPost("/{id}/trip", (string id) =>
                ToResult(DeviceControlFacade.TryTripSts(id, out var message), message));
            g.MapPost("/{id}/auto-transfer", (string id, StsEnabledRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : ToResult(
                        DeviceControlFacade.TrySetStsAutoTransfer(id, req.Enabled, out var message),
                        message));
            g.MapPost("/{id}/auto-retransfer", (string id, StsEnabledRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : ToResult(
                        DeviceControlFacade.TrySetStsAutoRetransfer(id, req.Enabled, out var message),
                        message));

            // 受保护输出网络下的负载实时调功
            g.MapPost("/{id}/loads/{assetId}/power", (string id, string assetId, StsLoadPowerRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetLoadPower(assetId, req.ActivePowerKw, req.ReactivePowerKvar, out var msg);
                        return (ok, msg);
                    }));

            // 受保护输出网络下的储能控制
            g.MapPost("/{id}/storages/{assetId}/start", (string id, string assetId) =>
                WithProtectedNetwork(id, net =>
                {
                    bool ok = net.TrySetStorageRunning(assetId, true, out var msg);
                    return (ok, msg);
                }));
            g.MapPost("/{id}/storages/{assetId}/stop", (string id, string assetId) =>
                WithProtectedNetwork(id, net =>
                {
                    bool ok = net.TrySetStorageRunning(assetId, false, out var msg);
                    return (ok, msg);
                }));
            g.MapPost("/{id}/storages/{assetId}/power", (string id, string assetId, StsPowerRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetStoragePower(assetId, req.PowerKw, out var msg);
                        return (ok, msg);
                    }));
            g.MapPost("/{id}/storages/{assetId}/reactive", (string id, string assetId, StsReactiveRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetStorageReactive(assetId, req.ReactiveKvar, out var msg);
                        return (ok, msg);
                    }));
            g.MapPost("/{id}/storages/{assetId}/soc", (string id, string assetId, StsSocRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetStorageSoc(assetId, req.SocPercent, out var msg);
                        return (ok, msg);
                    }));

            // 受保护输出网络下的光伏控制
            g.MapPost("/{id}/pvs/{assetId}/start", (string id, string assetId) =>
                WithProtectedNetwork(id, net =>
                {
                    bool ok = net.TrySetPvRunning(assetId, true, out var msg);
                    return (ok, msg);
                }));
            g.MapPost("/{id}/pvs/{assetId}/stop", (string id, string assetId) =>
                WithProtectedNetwork(id, net =>
                {
                    bool ok = net.TrySetPvRunning(assetId, false, out var msg);
                    return (ok, msg);
                }));
            g.MapPost("/{id}/pvs/{assetId}/power", (string id, string assetId, StsPowerRequest? req) =>
                req == null || !req.PowerKw.HasValue
                    ? Results.Ok(CommandResult.Fail("缺少有功设定值"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetPvActivePower(assetId, req.PowerKw.Value, out var msg);
                        return (ok, msg);
                    }));
            g.MapPost("/{id}/pvs/{assetId}/reactive", (string id, string assetId, StsReactiveRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetPvReactivePower(assetId, req.ReactiveKvar, out var msg);
                        return (ok, msg);
                    }));
            g.MapPost("/{id}/pvs/{assetId}/max-discharge", (string id, string assetId, StsMaxDischargeRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetPvMaxDischarge(assetId, req.Enabled, req.PowerKw, out var msg);
                        return (ok, msg);
                    }));
            g.MapPost("/{id}/pvs/{assetId}/climate", (string id, string assetId, StsClimateRequest? req) =>
                req == null
                    ? Results.Ok(CommandResult.Fail("请求体为空"))
                    : WithProtectedNetwork(id, net =>
                    {
                        bool ok = net.TrySetPvClimate(assetId, req.TemperatureC, req.AngleDeg, out var msg);
                        return (ok, msg);
                    }));
            return app;
        }

        private static IResult WithProtectedNetwork(
            string branchId,
            Func<EssSimulator.EssDeviceSimModel.Propagation.StsProtectedOutputNetwork, (bool Ok, string Message)> action)
        {
            var ess = SimulatorHost.Instance.TryGetEss();
            var branch = ess?.StsBranches.FirstOrDefault(
                b => string.Equals(b.BranchId, branchId, StringComparison.OrdinalIgnoreCase));
            if (branch?.OutputNetwork == null)
                return Results.Ok(CommandResult.Fail($"未找到 STS 受保护输出网络 {branchId}"));
            var (ok, message) = action(branch.OutputNetwork);
            return ToResult(ok, message);
        }

        private static IResult ToResult(bool ok, string message) =>
            Results.Ok(ok
                ? CommandResult.Ok($"执行成功: {message}")
                : CommandResult.Fail(message));
    }
}
