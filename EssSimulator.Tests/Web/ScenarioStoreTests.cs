using System.Text.Json;
using EssSimulator.Web.Scenarios;

namespace EssSimulator.Tests.Web;

/// <summary>场景持久化：多场景增删查、往返、重名与非法 Id。</summary>
public class ScenarioStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "esssim-scenario-" + Guid.NewGuid().ToString("N"));
    private readonly ScenarioStore _store;

    public ScenarioStoreTests() => _store = new ScenarioStore(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    private static ScenarioDefinition Scenario(string name) => new()
    {
        Name = name,
        Speed = 60,
        LoadActiveKw = new ScenarioCurve
        {
            Points =
            {
                new ScenarioCurvePoint { TimeSeconds = 0, Value = -100 },
                new ScenarioCurvePoint { TimeSeconds = 120, Value = -500 }
            }
        },
        TemperatureC = new ScenarioCurve
        {
            Points = { new ScenarioCurvePoint { TimeSeconds = 0, Value = 25 } }
        }
    };

    [Fact]
    public void Save_AssignsId_AndRoundTripsThroughDisk()
    {
        var saved = _store.Save(Scenario("迎峰度夏"));

        Assert.False(string.IsNullOrWhiteSpace(saved.Id));
        Assert.True(File.Exists(Path.Combine(_dir, saved.Id + ".json")));

        var loaded = _store.Get(saved.Id)!;
        Assert.Equal("迎峰度夏", loaded.Name);
        Assert.Equal(60, loaded.Speed);
        Assert.Equal(2, loaded.LoadActiveKw.Points.Count);
        Assert.Equal(-500, loaded.LoadActiveKw.Points[1].Value);
        Assert.Single(loaded.TemperatureC.Points);
        Assert.Equal(saved.CreatedAtUtc, loaded.CreatedAtUtc);
    }

    [Fact]
    public void Save_MultipleScenarios_ListsAllWithSummary()
    {
        _store.Save(Scenario("A"));
        _store.Save(Scenario("B"));

        var list = _store.List();

        Assert.Equal(2, list.Count);
        Assert.Contains(list, s => s.Name == "A" && s.DurationSeconds == 120 && s.LoadActivePointCount == 2);
        Assert.Contains(list, s => s.Name == "B" && s.TemperaturePointCount == 1);
    }

    [Fact]
    public void Save_SameId_Overwrites_AndKeepsCreatedAt()
    {
        var saved = _store.Save(Scenario("原始"));
        var created = saved.CreatedAtUtc;

        var updated = _store.Save(new ScenarioDefinition
        {
            Id = saved.Id,
            Name = "改名",
            LoadActiveKw = saved.LoadActiveKw
        });

        Assert.Equal(saved.Id, updated.Id);
        Assert.Equal(created, updated.CreatedAtUtc);
        Assert.Single(_store.List());
        Assert.Equal("改名", _store.Get(saved.Id)!.Name);
    }

    [Fact]
    public void Save_DuplicateName_IsRejected()
    {
        _store.Save(Scenario("同名"));

        var ex = Assert.Throws<ArgumentException>(() => _store.Save(Scenario("同名")));
        Assert.Contains("同名场景", ex.Message);
    }

    [Fact]
    public void Save_DuplicateNameOfSelf_IsAllowed()
    {
        var saved = _store.Save(Scenario("自己"));
        saved.Speed = 10;

        var again = _store.Save(saved);

        Assert.Equal(10, again.Speed);
        Assert.Single(_store.List());
    }

    [Fact]
    public void Save_InvalidScenario_IsRejected()
    {
        var scenario = Scenario("坏场景");
        scenario.LoadActiveKw.Points[0].Value = 50;

        Assert.Throws<ArgumentException>(() => _store.Save(scenario));
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Save_OutOfOrderTimes_IsRejected_AndNothingIsWritten()
    {
        // 负载有功原有 0 s、120 s 两点，插一个 60 s 的点就成了 0 → 120 → 60
        var scenario = Scenario("乱序场景");
        scenario.LoadActiveKw.Points.Add(new ScenarioCurvePoint { TimeSeconds = 60, Value = -300 });

        var ex = Assert.Throws<ArgumentException>(() => _store.Save(scenario));

        Assert.Contains("没有按先后顺序排列", ex.Message);
        Assert.Empty(_store.List());
        Assert.Empty(Directory.GetFiles(_dir, "*.json"));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("a b")]
    public void Save_UnsafeId_IsRejected(string id)
    {
        var scenario = Scenario("越界");
        scenario.Id = id;

        Assert.Throws<ArgumentException>(() => _store.Save(scenario));
    }

    [Fact]
    public void Delete_RemovesFile_AndMissingIdReturnsFalse()
    {
        var saved = _store.Save(Scenario("待删除"));

        Assert.True(_store.Delete(saved.Id));
        Assert.False(_store.Delete(saved.Id));
        Assert.Null(_store.Get(saved.Id));
        Assert.Empty(_store.List());
    }

    [Fact]
    public void List_SkipsCorruptFile()
    {
        _store.Save(Scenario("好的"));
        File.WriteAllText(Path.Combine(_dir, "broken.json"), "{ not json");

        var list = _store.List();

        Assert.Single(list);
        Assert.Equal("好的", list[0].Name);
    }

    [Fact]
    public void Save_UsesCamelCaseJson()
    {
        var saved = _store.Save(Scenario("格式"));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, saved.Id + ".json")));
        Assert.True(doc.RootElement.TryGetProperty("loadActiveKw", out _));
        Assert.True(doc.RootElement.TryGetProperty("updatedAtUtc", out _));
    }
}
