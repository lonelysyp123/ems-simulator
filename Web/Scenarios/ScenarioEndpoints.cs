using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>场景复现：定义 CRUD、运行/停止与运行状态。</summary>
    public static class ScenarioEndpoints
    {
        public static IEndpointRouteBuilder MapScenarioEndpoints(this IEndpointRouteBuilder app)
        {
            var g = app.MapGroup("/api/scenarios");

            g.MapGet("", (ScenarioStore store) => Results.Ok(store.List()));

            g.MapGet("/status", (ScenarioRunner runner) => Results.Ok(runner.GetStatus()));

            g.MapGet("/{id}", (string id, ScenarioStore store) =>
            {
                var scenario = store.Get(id);
                return scenario == null
                    ? Results.NotFound(new { message = $"场景不存在: {id}" })
                    : Results.Ok(scenario);
            });

            g.MapPut("", (ScenarioDefinition scenario, ScenarioStore store) =>
            {
                if (scenario == null)
                    return Results.BadRequest(new { message = "场景内容为空" });

                try
                {
                    return Results.Ok(store.Save(scenario));
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
                catch (System.IO.IOException ex)
                {
                    return Results.Problem($"场景写入失败: {ex.Message}");
                }
            });

            g.MapDelete("/{id}", (string id, ScenarioStore store, ScenarioRunner runner) =>
            {
                if (!store.Delete(id))
                    return Results.NotFound(new { message = $"场景不存在: {id}" });

                // 删掉的正是正在跑的场景：停止推进，各量保持当前值
                if (string.Equals(runner.GetStatus().ScenarioId, id, StringComparison.OrdinalIgnoreCase))
                    runner.Stop();

                return Results.Ok(new { ok = true });
            });

            g.MapPost("/{id}/run", (string id, ScenarioRunRequest? req, ScenarioStore store, ScenarioRunner runner) =>
            {
                var scenario = store.Get(id);
                if (scenario == null)
                    return Results.NotFound(new { message = $"场景不存在: {id}" });

                try
                {
                    return Results.Ok(runner.Start(scenario, req?.Speed));
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
            });

            g.MapPost("/stop", (ScenarioRunner runner) => Results.Ok(runner.Stop()));

            return app;
        }
    }

    /// <summary>运行场景请求（POST /api/scenarios/{id}/run）；Speed 为空时用场景自带倍速。</summary>
    public sealed class ScenarioRunRequest
    {
        public double? Speed { get; set; }
    }
}
