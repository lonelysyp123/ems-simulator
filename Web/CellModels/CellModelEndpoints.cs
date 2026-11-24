using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.CellModels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace EssSimulator.Web.CellModels
{
    /// <summary>电芯模型库 CRUD、全局默认选择与「重新初始化」应用入口。</summary>
    public static class CellModelEndpoints
    {
        public static IEndpointRouteBuilder MapCellModelEndpoints(this IEndpointRouteBuilder app)
        {
            var g = app.MapGroup("/api/cell-models");

            g.MapGet("", (CellModelCatalog catalog) => Results.Ok(new
            {
                selectedId = catalog.SelectedId,
                runtimeSelectedId = catalog.RuntimeSelectedId,
                directory = catalog.DirectoryPath,
                models = catalog.List()
            }));

            g.MapGet("/{id}", (string id, CellModelCatalog catalog) =>
            {
                var model = catalog.Get(id);
                return model == null
                    ? Results.NotFound(new { message = $"电芯模型不存在: {id}" })
                    : Results.Ok(model);
            });

            g.MapPut("", (CellModelConfig model, CellModelCatalog catalog) =>
            {
                if (model == null)
                    return Results.BadRequest(new { message = "电芯模型内容为空" });
                try
                {
                    return Results.Ok(catalog.Save(model));
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
                catch (IOException ex)
                {
                    return Results.Problem($"电芯模型写入失败: {ex.Message}");
                }
            });

            g.MapDelete("/{id}", (string id, CellModelCatalog catalog) =>
            {
                try
                {
                    return catalog.Delete(id)
                        ? Results.Ok(new { ok = true })
                        : Results.NotFound(new { message = $"电芯模型不存在: {id}" });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
            });

            g.MapPost("/{id}/select", (string id, CellModelCatalog catalog) =>
            {
                try
                {
                    var model = catalog.Select(id);
                    return Results.Ok(new { ok = true, selectedId = model.Id, model });
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
            });

            // 与「工程配置 → 确认并重新初始化」同一动作：保存的是文件，重启后才重建 BMS 电池堆。
            g.MapPost("/apply", (CellModelsApplyRequest? req, IHostApplicationLifetime lifetime) =>
            {
                if (req?.ConfirmRestart == true)
                {
                    AppRestart.Request(lifetime);
                    return Results.Ok(new
                    {
                        ok = true,
                        restarting = true,
                        message = "已提交，模拟器即将重新初始化"
                    });
                }

                return Results.Ok(new
                {
                    ok = true,
                    restarting = false,
                    message = "电芯模型已保存；重新初始化后生效"
                });
            });

            return app;
        }
    }

    /// <summary>应用电芯模型请求（POST /api/cell-models/apply）。</summary>
    public sealed class CellModelsApplyRequest
    {
        public bool ConfirmRestart { get; set; }
    }
}
