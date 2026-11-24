using System.Text.Json;
using EssSimulator.Configuration;
using EssSimulator.EssDeviceSimModel.CellModels;
using Xunit;

namespace EssSimulator.Tests.CellModels;

/// <summary>
/// 电芯模型库：空目录播种、保存/选择/删除、校验与损坏文件隔离。
/// </summary>
public class CellModelCatalogTests
{
    private static void WithTempDir(Action<string> action)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ess-cellmodels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            action(dir);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void EmptyDirectory_SeedsBuiltInDefaultModelAndSelection()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);

            Assert.Equal(CellModelDefaults.DefaultId, catalog.SelectedId);
            Assert.Equal(CellModelDefaults.DefaultId, catalog.RuntimeSelectedId);
            Assert.Single(catalog.List());
            Assert.True(File.Exists(Path.Combine(dir, CellModelDefaults.DefaultId + ".json")));
            Assert.True(File.Exists(Path.Combine(dir, CellModelCatalog.SelectionFileName)));
        });
    }

    [Fact]
    public void SaveNewModel_KeepsCurrentSelection_AndCanBeSelected()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);
            var model = CellModelDefaults.CreateLfp314Ah().Clone();
            model.Id = "lfp-280ah";
            model.Name = "LFP 280Ah";
            model.NominalCapacityAh = 280;

            var saved = catalog.Save(model);

            Assert.Equal("lfp-280ah", saved.Id);
            Assert.Equal(2, catalog.List().Count);
            Assert.Equal(CellModelDefaults.DefaultId, catalog.SelectedId);
            Assert.True(File.Exists(Path.Combine(dir, "lfp-280ah.json")));

            catalog.Select("lfp-280ah");
            Assert.Equal("lfp-280ah", catalog.SelectedId);

            // 新实例（模拟重启）应读到同一选择与参数。
            var reopened = new CellModelCatalog(dir);
            Assert.Equal("lfp-280ah", reopened.SelectedId);
            Assert.Equal("lfp-280ah", reopened.RuntimeSelectedId);
            Assert.Equal(280, reopened.ResolveSelected().NominalCapacityAh);
        });
    }

    [Fact]
    public void MissingId_GeneratesSlugFromName()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);
            var model = CellModelDefaults.CreateLfp314Ah().Clone();
            model.Id = "";
            model.Name = "LFP 280Ah";
            model.NominalCapacityAh = 280;

            var saved = catalog.Save(model);

            Assert.Equal("lfp-280ah", saved.Id);
            Assert.True(File.Exists(Path.Combine(dir, "lfp-280ah.json")));
        });
    }

    [Fact]
    public void Delete_RejectsSelectedAndLastModel()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);

            Assert.Throws<InvalidOperationException>(() => catalog.Delete(CellModelDefaults.DefaultId));

            var second = CellModelDefaults.CreateLfp314Ah().Clone();
            second.Id = "lfp-280ah";
            second.Name = "LFP 280Ah";
            second.NominalCapacityAh = 280;
            catalog.Save(second);

            Assert.True(catalog.Delete("lfp-280ah"));
            Assert.Single(catalog.List());
            Assert.Throws<InvalidOperationException>(() => catalog.Delete(CellModelDefaults.DefaultId));
        });
    }

    [Fact]
    public void Save_InvalidModel_ThrowsWithUsefulMessage()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);
            var model = CellModelDefaults.CreateLfp314Ah().Clone();
            model.Id = "broken-curve";
            model.Ocv = model.Ocv.Where(p => p.SocPercent < 99.9).ToList();

            var ex = Assert.Throws<ArgumentException>(() => catalog.Save(model));
            Assert.Contains("SOC=100", ex.Message);
        });
    }

    [Fact]
    public void CorruptModelFile_IsSkippedWithoutBlockingOthers()
    {
        WithTempDir(dir =>
        {
            var catalog = new CellModelCatalog(dir);
            File.WriteAllText(Path.Combine(dir, "bad.json"), "{ not-json");

            var reopened = new CellModelCatalog(dir);

            Assert.Single(reopened.List());
            Assert.Null(reopened.Get("bad"));
        });
    }

    [Fact]
    public void RepositorySeedFile_IsValidAndMatchesBuiltInDefault()
    {
        var path = Path.Combine(FindRepoRoot(), "configs", CellModelCatalog.DirectoryName,
            CellModelDefaults.DefaultId + ".json");
        Assert.True(File.Exists(path), $"缺少种子文件: {path}");

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
        var model = JsonSerializer.Deserialize<CellModelConfig>(File.ReadAllText(path), options);

        Assert.NotNull(model);
        Assert.Equal(CellModelDefaults.DefaultId, model!.Id);
        Assert.Empty(model.NormalizeAndValidate());
        Assert.Equal(314, model.NominalCapacityAh);
        Assert.Equal(3.05, model.Ocv[0].Voltage, 3);
        Assert.Equal(3.33, model.Ocv[^1].Voltage, 3);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EssSimulator.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("找不到仓库根目录");
    }
}
