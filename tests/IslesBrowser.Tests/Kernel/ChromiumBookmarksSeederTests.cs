using System.Text.Json.Nodes;
using IslesBrowser.Core.Environments;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 验证 <see cref="ChromiumBookmarksSeeder"/> 无损写入、更新与移除 Chromium <c>Default/Bookmarks</c> 预置文件夹的单元测试。
/// </summary>
public sealed class ChromiumBookmarksSeederTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-bmk-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证在空白资料目录写入预置书签后，二次更新仅覆盖 <c>Isles Presets</c> 文件夹，完整保留用户手动添加的书签；清空预置后自动移除该文件夹。
    /// </summary>
    [Fact]
    public void Seed_NonDestructivelyCreatesUpdatesAndRemovesPresetsFolder()
    {
        var userDataDir = Path.Combine(_tempDir, "user-data");
        var bookmarksPath = Path.Combine(userDataDir, "Default", "Bookmarks");

        // 1. 首次创建（含根书签与子目录书签）
        ChromiumBookmarksSeeder.Seed(
            userDataDir,
            [
                new ProfileBookmark("Dashboard", "https://dash.example.com"),
                new ProfileBookmark("FX", "https://xe.com", "Tools"),
            ]);

        Assert.True(File.Exists(bookmarksPath));
        var doc1 = JsonNode.Parse(File.ReadAllText(bookmarksPath))!.AsObject();
        var barChildren1 = doc1["roots"]!["bookmark_bar"]!["children"]!.AsArray();
        var presets1 = Assert.Single(barChildren1)!.AsObject();
        Assert.Equal("Isles Presets", presets1["name"]!.GetValue<string>());
        Assert.Equal(2, presets1["children"]!.AsArray().Count);

        // 2. 模拟用户手动在书签栏加入一条个人书签
        barChildren1.Add((JsonNode)new JsonObject
        {
            ["id"] = "999",
            ["name"] = "My Personal Bookmark",
            ["type"] = "url",
            ["url"] = "https://personal.example.org",
        });
        File.WriteAllText(bookmarksPath, doc1.ToJsonString());

        // 3. 重新同步更新预置书签：个人书签必须保持完好，且 Isles Presets 替换为新条目
        ChromiumBookmarksSeeder.Seed(
            userDataDir,
            [new ProfileBookmark("Updated Only", "https://updated.example.com")]);

        var doc2 = JsonNode.Parse(File.ReadAllText(bookmarksPath))!.AsObject();
        var barChildren2 = doc2["roots"]!["bookmark_bar"]!["children"]!.AsArray();
        Assert.Equal(2, barChildren2.Count);
        Assert.Contains(barChildren2, n => n?["name"]?.GetValue<string>() == "My Personal Bookmark");
        var presets2 = barChildren2.Single(n => n?["name"]?.GetValue<string>() == "Isles Presets")!.AsObject();
        var presetEntry = Assert.Single(presets2["children"]!.AsArray())!.AsObject();
        Assert.Equal("Updated Only", presetEntry["name"]!.GetValue<string>());

        // 4. 清空预置列表后仅移除 Isles Presets，保留个人书签
        ChromiumBookmarksSeeder.Seed(userDataDir, null);
        var doc3 = JsonNode.Parse(File.ReadAllText(bookmarksPath))!.AsObject();
        var barChildren3 = doc3["roots"]!["bookmark_bar"]!["children"]!.AsArray();
        var remaining = Assert.Single(barChildren3)!.AsObject();
        Assert.Equal("My Personal Bookmark", remaining["name"]!.GetValue<string>());
    }

    /// <summary>
    /// 回归测试（P1-4）：当现有 <c>Default/Bookmarks</c> 文件被截断、包含损坏 JSON 或非对象根节点时，
    /// <see cref="ChromiumBookmarksSeeder.Seed"/> 必须 Fail-Closed 抛出 <see cref="InvalidDataException"/>
    /// 且原文件字节一字不改，绝不可静默用空根节点覆盖用户已有书签。
    /// </summary>
    /// <param name="corruptPayload">损坏或结构非法的既有书签文件内容。</param>
    [Theory]
    [InlineData("{ \"roots\": { \"bookmark_bar\": { \"children\": [")]
    [InlineData("not-json-at-all")]
    [InlineData("[]")]
    public void Seed_CorruptOrInvalidExistingBookmarksFile_FailsClosedAndPreservesOriginalBytes(string corruptPayload)
    {
        var userDataDir = Path.Combine(_tempDir, $"corrupt-{Guid.NewGuid():N}");
        var defaultDir = Path.Combine(userDataDir, "Default");
        Directory.CreateDirectory(defaultDir);
        var bookmarksPath = Path.Combine(defaultDir, "Bookmarks");
        var originalBytes = System.Text.Encoding.UTF8.GetBytes(corruptPayload);
        File.WriteAllBytes(bookmarksPath, originalBytes);

        Assert.Throws<InvalidDataException>(() =>
            ChromiumBookmarksSeeder.Seed(
                userDataDir,
                [new ProfileBookmark("Should Not Overwrite", "https://example.com")]));

        Assert.Equal(originalBytes, File.ReadAllBytes(bookmarksPath));
    }

    /// <summary>
    /// 验证书签栏中存在字段类型异常的节点时仍可写入预置书签，且异常节点原样保留。
    /// </summary>
    [Fact]
    public void Seed_ToleratesNodesWithUnexpectedFieldTypes()
    {
        var userDataDir = Path.Combine(_tempDir, "odd-types");
        var bookmarksPath = Path.Combine(userDataDir, "Default", "Bookmarks");
        Directory.CreateDirectory(Path.GetDirectoryName(bookmarksPath)!);
        File.WriteAllText(bookmarksPath, """{"roots":{"bookmark_bar":{"children":[{"type":7,"name":["x"]}]}}}""");

        ChromiumBookmarksSeeder.Seed(userDataDir, [new ProfileBookmark("Dashboard", "https://dash.example.com")]);

        var children = JsonNode.Parse(File.ReadAllText(bookmarksPath))!["roots"]!["bookmark_bar"]!["children"]!.AsArray();
        Assert.Equal(2, children.Count);
        Assert.Equal(7, children[0]!["type"]!.GetValue<int>());
        Assert.Equal("Isles Presets", children[1]!["name"]!.GetValue<string>());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
