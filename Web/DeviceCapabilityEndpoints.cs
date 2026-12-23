using System.Text.Json;
using System.Text.Json.Serialization;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel.Capabilities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace EssSimulator.Web
{
    /// <summary>通用设备模型卡片与当前运行设备的公开能力档案（只读）。</summary>
    public static class DeviceCapabilityEndpoints
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

        public static IEndpointRouteBuilder MapDeviceCapabilityEndpoints(this IEndpointRouteBuilder app)
        {
            app.MapGet("/api/device-models", () =>
                Results.Json(DeviceModelCardRegistry.All, JsonOptions));

            app.MapGet("/api/device-models/{modelId}", (string modelId) =>
            {
                var card = DeviceModelCardRegistry.Find(modelId);
                return card == null
                    ? Results.NotFound(new { message = $"未找到设备模型卡片: {modelId}" })
                    : Results.Json(card, JsonOptions);
            });

            app.MapGet("/api/device-capabilities", () =>
            {
                var ess = SimulatorHost.Instance.TryGetEss();
                var profiles = new List<DeviceCapabilityProfile>();
                if (ess != null)
                {
                    profiles.AddRange(ess._pcsList.Select(p => p.GetCapabilityProfile()));
                    profiles.AddRange(ess._bmsRackDevices.Select(b => b.GetCapabilityProfile()));
                    profiles.AddRange(ess.PvUnits.Select(p => p.GetCapabilityProfile()));
                    if (ess.DieselGenerator != null)
                        profiles.Add(ess.DieselGenerator.GetCapabilityProfile());
                    profiles.AddRange(ess.StsBranches.Select(s => s.Device.GetCapabilityProfile()));
                }
                return Results.Json(profiles, JsonOptions);
            });

            return app;
        }
    }
}
