using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EssSimulator.Configuration;

namespace EssSimulator.EssDeviceSimModel.CellModels
{
    /// <summary>
    /// 文件型电芯模型库：
    /// <list type="bullet">
    /// <item><c>configs/cell-models/&lt;id&gt;.json</c> — 每个电芯型号一个独立配置文件；</item>
    /// <item><c>configs/cell-models/default.json</c> — 当前全局选择（本地运行态，不入库）。</item>
    /// </list>
    /// 运行期由 BMS 在构建电池堆时读取选中的模型；新增/修改/选择通过 Web API 写文件，
    /// 重启（重新初始化）后由 BMS 重新绑定。
    /// </summary>
    public sealed class CellModelCatalog
    {
        public const string SelectionFileName = "default.json";
        public const string DirectoryName = "cell-models";

        private sealed class SelectionFile
        {
            public string CellModelId { get; set; } = "";
            public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly string _directory;
        private readonly string _selectionPath;
        private readonly object _gate = new();

        private Dictionary<string, CellModelConfig> _models = new(StringComparer.OrdinalIgnoreCase);
        private string _selectedId = CellModelDefaults.DefaultId;

        public CellModelCatalog(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("电芯模型目录不能为空", nameof(directory));

            _directory = Path.GetFullPath(directory);
            _selectionPath = Path.Combine(_directory, SelectionFileName);
            Directory.CreateDirectory(_directory);

            lock (_gate)
            {
                LoadModelsUnlocked();
                _selectedId = ReadSelectionUnlocked();
                RuntimeSelectedId = _selectedId;
            }
        }

        /// <summary>模型目录绝对路径。</summary>
        public string DirectoryPath => _directory;

        /// <summary>当前选择的模型 Id（可能尚未应用到正在运行的仿真）。</summary>
        public string SelectedId
        {
            get { lock (_gate) return _selectedId; }
        }

        /// <summary>本次进程启动时加载的模型 Id，即正在运行仿真实际使用的模型。</summary>
        public string RuntimeSelectedId { get; }

        /// <summary>模型数量。</summary>
        public int Count
        {
            get { lock (_gate) return _models.Count; }
        }

        /// <summary>列出全部模型摘要，选中的排在最前。</summary>
        public IReadOnlyList<CellModelSummary> List()
        {
            lock (_gate)
            {
                return _models.Values
                    .OrderByDescending(m => string.Equals(m.Id, _selectedId, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(ToSummary)
                    .ToList();
            }
        }

        /// <summary>读取模型副本；不存在返回 null。</summary>
        public CellModelConfig? Get(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_gate)
                return _models.TryGetValue(id.Trim(), out var model) ? model.Clone() : null;
        }

        /// <summary>解析运行期应使用的模型：选中的模型 → 任一模型 → 内置默认。</summary>
        public CellModelConfig ResolveSelected()
        {
            lock (_gate)
            {
                if (_models.TryGetValue(_selectedId, out var selected))
                    return selected.Clone();
                return _models.Values.FirstOrDefault()?.Clone() ?? CellModelDefaults.CreateLfp314Ah();
            }
        }

        /// <summary>新建或更新模型；返回规范化后的副本。校验失败抛 <see cref="ArgumentException"/>。</summary>
        public CellModelConfig Save(CellModelConfig model)
        {
            ArgumentNullException.ThrowIfNull(model);

            lock (_gate)
            {
                var candidate = model.Clone();
                candidate.Id = string.IsNullOrWhiteSpace(candidate.Id)
                    ? GenerateUniqueId(candidate.Name)
                    : candidate.Id.Trim();

                var errors = candidate.NormalizeAndValidate();
                if (errors.Count > 0)
                    throw new ArgumentException(string.Join("；", errors));

                candidate.UpdatedAtUtc = DateTime.UtcNow;
                WriteJsonAtomic(ModelPath(candidate.Id), candidate);

                LoadModelsUnlocked();
                if (!_models.ContainsKey(_selectedId))
                {
                    _selectedId = _models.Keys.First();
                    WriteSelectionUnlocked(_selectedId);
                }
                return candidate.Clone();
            }
        }

        /// <summary>删除模型。选中模型或最后一个模型不允许删除。</summary>
        public bool Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_gate)
            {
                id = id.Trim();
                if (!_models.ContainsKey(id)) return false;
                if (string.Equals(id, _selectedId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("不能删除当前选中的电芯模型；请先把其它模型设为默认");
                if (_models.Count <= 1)
                    throw new InvalidOperationException("至少需要保留一个电芯模型");

                var path = ModelPath(id);
                if (File.Exists(path)) File.Delete(path);

                LoadModelsUnlocked();
                if (!_models.ContainsKey(_selectedId) && _models.Count > 0)
                {
                    _selectedId = _models.Keys.First();
                    WriteSelectionUnlocked(_selectedId);
                }
                return true;
            }
        }

        /// <summary>把模型设为全局默认；返回模型副本。</summary>
        public CellModelConfig Select(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("电芯模型 Id 不能为空", nameof(id));

            lock (_gate)
            {
                if (!_models.TryGetValue(id.Trim(), out var model))
                    throw new ArgumentException($"电芯模型不存在: {id}");
                _selectedId = model.Id;
                WriteSelectionUnlocked(model.Id);
                return model.Clone();
            }
        }

        /// <summary>重新扫描目录并重读默认选择（供测试或外部改文件后刷新）。</summary>
        public void Reload()
        {
            lock (_gate)
            {
                LoadModelsUnlocked();
                var selected = ReadSelectionUnlocked();
                _selectedId = selected;
                WriteSelectionUnlocked(_selectedId);
            }
        }

        /// <summary>按内容根目录拼出电芯模型目录（configs/cell-models）。</summary>
        public static string ResolveDirectory(string contentRoot) =>
            Path.Combine(contentRoot, "configs", DirectoryName);

        private void LoadModelsUnlocked()
        {
            Directory.CreateDirectory(_directory);
            var models = new Dictionary<string, CellModelConfig>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
            {
                if (string.Equals(Path.GetFileName(path), SelectionFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var model = TryReadModel(path);
                if (model != null) models[model.Id] = model;
            }

            // 空目录：落一份内置默认模型，确保系统始终有可用电芯。
            if (models.Count == 0)
            {
                var seed = CellModelDefaults.CreateLfp314Ah();
                WriteJsonAtomic(ModelPath(seed.Id), seed);
                models[seed.Id] = seed;
            }

            _models = models;
        }

        private CellModelConfig? TryReadModel(string path)
        {
            try
            {
                var model = JsonSerializer.Deserialize<CellModelConfig>(File.ReadAllText(path), JsonOpts);
                if (model == null) return null;
                if (string.IsNullOrWhiteSpace(model.Id))
                    model.Id = Path.GetFileNameWithoutExtension(path);
                model.Id = model.Id.Trim();
                // 校验会重排曲线并刷新 UpdatedAtUtc；文件里的保存时间在界面更有意义，先存后还。
                var savedAt = model.UpdatedAtUtc;
                // 以文件内容为准；校验失败的单文件跳过，不影响其它型号。
                if (model.NormalizeAndValidate().Count > 0) return null;
                model.UpdatedAtUtc = savedAt == default ? DateTime.UtcNow : savedAt;
                return model;
            }
            catch
            {
                return null;
            }
        }

        private string ReadSelectionUnlocked()
        {
            string selected = "";
            try
            {
                if (File.Exists(_selectionPath))
                    selected = JsonSerializer.Deserialize<SelectionFile>(File.ReadAllText(_selectionPath), JsonOpts)?.CellModelId ?? "";
            }
            catch
            {
                selected = "";
            }

            if (string.IsNullOrWhiteSpace(selected) || !_models.ContainsKey(selected.Trim()))
            {
                selected = _models.ContainsKey(CellModelDefaults.DefaultId)
                    ? _models[CellModelDefaults.DefaultId].Id
                    : _models.Keys.First();
                WriteSelectionUnlocked(selected);
            }
            return _models[selected].Id;
        }

        private void WriteSelectionUnlocked(string id)
        {
            var selection = new SelectionFile { CellModelId = id, UpdatedAtUtc = DateTime.UtcNow };
            WriteJsonAtomic(_selectionPath, selection);
        }

        private CellModelSummary ToSummary(CellModelConfig model) => new()
        {
            Id = model.Id,
            Name = model.Name,
            Chemistry = model.Chemistry,
            Manufacturer = model.Manufacturer,
            NominalVoltage = model.NominalVoltage,
            NominalCapacityAh = model.NominalCapacityAh,
            MinVoltage = model.MinVoltage,
            MaxVoltage = model.MaxVoltage,
            InternalResistanceOhm = model.InternalResistanceOhm,
            IsSelected = string.Equals(model.Id, _selectedId, StringComparison.OrdinalIgnoreCase),
            IsRuntime = string.Equals(model.Id, RuntimeSelectedId, StringComparison.OrdinalIgnoreCase),
            UpdatedAtUtc = model.UpdatedAtUtc
        };

        private string GenerateUniqueId(string name)
        {
            var slug = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(slug)) slug = "cell-model";
            if (slug.Length > 48) slug = slug[..48];

            var candidate = slug;
            for (int suffix = 2; _models.ContainsKey(candidate); suffix++)
                candidate = $"{slug}-{suffix}";
            return candidate;
        }

        private string ModelPath(string id)
        {
            // Id 已经过白名单校验；再取文件名兜底，避免路径穿越。
            var safe = Path.GetFileName(id.Trim());
            return Path.Combine(_directory, safe + ".json");
        }

        private static void WriteJsonAtomic<T>(string path, T value)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>电芯模型列表摘要。</summary>
    public sealed class CellModelSummary
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Chemistry { get; set; } = "";
        public string? Manufacturer { get; set; }
        public double NominalVoltage { get; set; }
        public double NominalCapacityAh { get; set; }
        public double MinVoltage { get; set; }
        public double MaxVoltage { get; set; }
        public double InternalResistanceOhm { get; set; }
        /// <summary>是否为当前选择的模型。</summary>
        public bool IsSelected { get; set; }
        /// <summary>是否为正在运行仿真使用的模型。</summary>
        public bool IsRuntime { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
