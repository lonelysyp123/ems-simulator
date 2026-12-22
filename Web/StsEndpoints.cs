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
            return app;
        }

        private static IResult ToResult(bool ok, string message) =>
            Results.Ok(ok
                ? CommandResult.Ok($"执行成功: {message}")
                : CommandResult.Fail(message));
    }
}
