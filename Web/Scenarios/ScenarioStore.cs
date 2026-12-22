using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;

namespace EssSimulator.Web.Scenarios
{
    /// <summary>
    /// 场景复现定义的 JSON 文件持久化。
    /// 目录：{ContentRoot}/configs/scenarios/{id}.json，一个场景一个文件，可创建多个。
    /// </summary>
    public sealed class ScenarioStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly object _gate = new();
        private readonly string _dir;

        public ScenarioStore(IWebHostEnvironment env)
            : this(Path.Combine(env.ContentRootPath, "configs", "scenarios"))
        {
        }

        /// <summary>指定目录的构造，供测试使用。</summary>
        public ScenarioStore(string directory)
        {
            _dir = directory ?? throw new ArgumentNullException(nameof(directory));
            Directory.CreateDirectory(_dir);
        }

        public string DirectoryPath => _dir;

        public IReadOnlyList<ScenarioSummary> List()
        {
            lock (_gate)
            {
                var list = new List<ScenarioSummary>();
                foreach (string path in Directory.EnumerateFiles(_dir, "*.json"))
                {
                    var scenario = TryRead(path);
                    if (scenario != null)
                        list.Add(ToSummary(scenario));
                }

                return list.OrderByDescending(s => s.UpdatedAtUtc).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        public ScenarioDefinition? Get(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;

            lock (_gate)
            {
                string path = PathOf(id);
                return File.Exists(path) ? TryRead(path) : null;
            }
        }

        /// <summary>新增或覆盖保存；校验不通过或重名时抛 <see cref="ArgumentException"/>。</summary>
        public ScenarioDefinition Save(ScenarioDefinition scenario)
        {
            if (scenario == null)
                throw new ArgumentNullException(nameof(scenario));

            lock (_gate)
            {
                var errors = ScenarioValidator.NormalizeAndValidate(scenario);
                if (errors.Count > 0)
                    throw new ArgumentException(string.Join("；", errors));

                if (string.IsNullOrEmpty(scenario.Id))
                    scenario.Id = Guid.NewGuid().ToString("N");
                else if (!IsSafeId(scenario.Id))
                    throw new ArgumentException("场景 Id 只能包含字母、数字、短横线或下划线");

                var conflict = List().FirstOrDefault(s =>
                    string.Equals(s.Name, scenario.Name, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(s.Id, scenario.Id, StringComparison.OrdinalIgnoreCase));
                if (conflict != null)
                    throw new ArgumentException($"已存在同名场景「{scenario.Name}」");

                var existing = Get(scenario.Id);
                scenario.CreatedAtUtc = existing?.CreatedAtUtc ?? (scenario.CreatedAtUtc == default ? DateTime.UtcNow : scenario.CreatedAtUtc);
                scenario.UpdatedAtUtc = DateTime.UtcNow;

                File.WriteAllText(PathOf(scenario.Id), JsonSerializer.Serialize(scenario, JsonOpts));
                return scenario;
            }
        }

        public bool Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !IsSafeId(id))
                return false;

            lock (_gate)
            {
                string path = PathOf(id);
                if (!File.Exists(path))
                    return false;

                File.Delete(path);
                return true;
            }
        }

        private static bool IsSafeId(string id) =>
            id.Length > 0
            && id.Length <= 64
            && id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');

        private string PathOf(string id) => Path.Combine(_dir, id + ".json");

        private static ScenarioDefinition? TryRead(string path)
        {
            try
            {
                return JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(path), JsonOpts);
            }
            catch
            {
                // 损坏的文件不阻塞列表与启动
                return null;
            }
        }

        private static ScenarioSummary ToSummary(ScenarioDefinition s) => new()
        {
            Id = s.Id,
            Name = s.Name,
            Description = s.Description,
            Speed = s.Speed,
            DurationSeconds = ScenarioCurveEvaluator.DurationSeconds(s),
            LoadActivePointCount = s.LoadActiveKw?.Points?.Count ?? 0,
            LoadReactivePointCount = s.LoadReactiveKvar?.Points?.Count ?? 0,
            IrradiancePointCount = s.IrradianceWm2?.Points?.Count ?? 0,
            TemperaturePointCount = s.TemperatureC?.Points?.Count ?? 0,
            CreatedAtUtc = s.CreatedAtUtc,
            UpdatedAtUtc = s.UpdatedAtUtc
        };
    }
}
