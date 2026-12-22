using EssSimulator.Core;
using EssSimulator.Display;
using EssSimulator.EssSimModelApi.Mappers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EssSimulator.Web
{
    /// <summary>单台 35 kV 并网柴发的本地状态与控制接口；另由 simDg1 Modbus 从站提供点表。</summary>
    public static class DieselGeneratorEndpoints
    {
        public sealed class DieselPowerRequest
        {
            public double? ActivePowerKw { get; set; }
            public double? ReactivePowerKvar { get; set; }
        }

        public sealed class DieselFaultRequest
        {
            public string? Fault { get; set; }
        }

        public static IEndpointRouteBuilder MapDieselGeneratorEndpoints(this IEndpointRouteBuilder app)
        {
            var g = app.MapGroup("/api/diesel-generator");

            g.MapGet("", () =>
            {
                var ess = SimulatorHost.Instance.TryGetEss();
                var dg = ess?.DieselGenerator;
                if (dg == null)
                    return Results.Ok(new { configured = false, deviceId = "dg1", islandLoads = Array.Empty<object>() });
                return Results.Ok(new
                {
                    configured = true,
                    snapshot = dg.GetSnapshot(),
                    islandLoads = ess!.GetIslandLoadSnapshots()
                });
            });

            g.MapPost("/start", () => ToResult(DeviceControlFacade.TryStartDieselGenerator(out var message), message));
            g.MapPost("/stop", () => ToResult(DeviceControlFacade.TryStopDieselGenerator(out var message), message));
            g.MapPost("/emergency-stop", () =>
                ToResult(DeviceControlFacade.TryEmergencyStopDieselGenerator(out var message), message));
            g.MapPost("/reset", () => ToResult(DeviceControlFacade.TryResetDieselGenerator(out var message), message));
            g.MapPost("/reconnect", () =>
                ToResult(DeviceControlFacade.TryRequestDieselGridReconnect(out var message), message));
            g.MapPost("/fault", (DieselFaultRequest? req) =>
            {
                if (req == null)
                    return Results.Ok(CommandResult.Fail("请求体为空"));
                return ToResult(
                    DeviceControlFacade.TryInjectDieselFault(req.Fault ?? "", out var message),
                    message);
            });
            g.MapPost("/breaker/{closed:bool}", (bool closed) =>
                ToResult(DeviceControlFacade.TrySetDieselBreaker(closed, out var message), message));
            g.MapPost("/power", (DieselPowerRequest? req) =>
            {
                if (req == null)
                    return Results.Ok(CommandResult.Fail("请求体为空"));
                return ToResult(
                    DeviceControlFacade.TrySetDieselPower(req.ActivePowerKw, req.ReactivePowerKvar, out var message),
                    message);
            });

            return app;
        }

        private static IResult ToResult(bool ok, string message) =>
            Results.Ok(ok
                ? CommandResult.Ok($"执行成功: {message}")
                : CommandResult.Fail(message));
    }
}
