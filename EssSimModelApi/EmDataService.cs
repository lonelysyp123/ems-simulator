using System;
using System.Collections.Generic;
using EssSimulator.Configuration;
using EssSimulator.Core;
using EssSimulator.EssDeviceSimModel;
using EssSimulator.EssDeviceSimModel.Model;
using EssSimulator.EssSimModelApi.ElectricMeter;
using EssSimulator.EssSimModelApi.Mappers;
using Microsoft.Extensions.Options;

namespace EssSimulator.EssSimModelApi
{
    /// <summary>
    /// 电表协议镜像：构造时注册 DTO，投影由 <see cref="ProtocolProjectionService"/> 在物理步进末尾调用。
    /// </summary>
    public class EmDataService
    {
        private sealed class MeterMirror
        {
            public required EmData Data { get; init; }
        }

        private readonly EmData _emData;
        private readonly List<MeterMirror> _meters = new();
        private double _forwardKWh;
        private double _reverseKWh;

        public EmDataService(IOptions<MeterConfig>? meterOptions = null)
        {
            _emData = EmDataGenerator.GenerateSampleData();
            SimulatorHost.Instance.Register("em", _emData);
            EnsureMeterMirrors(meterOptions?.Value?.Meters?.Count ?? 0);
        }

        public void Project(EnergyStorageSystem ess)
        {
            EmMapper.MapEssToEmData(ess, _emData, TimeSpan.Zero,
                ref _forwardKWh, ref _reverseKWh);

            var runtimeMeters = ess.ElectricalNetwork.Meters;
            EnsureMeterMirrors(runtimeMeters.Count);
            for (int i = 0; i < runtimeMeters.Count; i++)
            {
                var mirror = _meters[i];
                EmMapper.MapMeterToEmData(runtimeMeters[i], mirror.Data);
            }
        }

        private void EnsureMeterMirrors(int count)
        {
            while (_meters.Count < count)
            {
                int index = _meters.Count + 1;
                var data = EmDataGenerator.GenerateSampleData();
                SimulatorHost.Instance.Register($"meter{index}", data);
                _meters.Add(new MeterMirror { Data = data });
            }
        }
    }
}
