using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IslesBrowser.Core.Environments;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 在启动隔离 Chromium 环境前，将环境配置的预置书签非破坏性同步至 <c>&lt;user-data-dir&gt;/Default/Bookmarks</c>。
/// 所有由 Isles 管理的预置书签集中放置于书签栏内受管子文件夹（<c>Isles Presets</c>），
/// 完整保留用户在浏览器内自行添加的其他书签，并采用临时文件原子替换防止写入中断损坏原书签文件。
/// </summary>
public static class ChromiumBookmarksSeeder
{
    /// <summary>书签栏中用于隔离存放 Isles 预置书签的受管文件夹名称。</summary>
    public const string ManagedFolderName = "Isles Presets";

    private static readonly DateTimeOffset ChromeEpoch = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 将预置书签列表非破坏性写入指定用户资料目录的 Chromium <c>Default/Bookmarks</c> 文件；
    /// 当 <paramref name="bookmarks"/> 为空时，若存在旧的受管文件夹 <see cref="ManagedFolderName"/> 则安全移除而不触碰用户书签。
    /// </summary>
    /// <param name="userDataDirectory">环境隔离用户资料目录。</param>
    /// <param name="bookmarks">已校验的预置书签集合。</param>
    public static void Seed(string userDataDirectory, IReadOnlyList<ProfileBookmark>? bookmarks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        var clean = ProfileStartupValidator.NormalizeBookmarks(bookmarks);
        var defaultDir = Path.Combine(userDataDirectory, "Default");
        var bookmarksPath = Path.Combine(defaultDir, "Bookmarks");

        if (clean is null || clean.Count == 0)
        {
            if (!File.Exists(bookmarksPath))
            {
                return;
            }
        }
        else
        {
            Directory.CreateDirectory(defaultDir);
        }

        JsonObject rootObj = LoadOrCreateRootObject(bookmarksPath);
        var rootsObj = EnsureObject(rootObj, "roots");
        var bookmarkBarObj = EnsureFolderObject(rootsObj, "bookmark_bar", "Bookmarks bar", "1");
        _ = EnsureFolderObject(rootsObj, "other", "Other bookmarks", "2");
        _ = EnsureFolderObject(rootsObj, "synced", "Mobile bookmarks", "3");

        var nextId = ComputeMaxId(rootsObj) + 1;
        var barChildren = EnsureArray(bookmarkBarObj, "children");

        // 移除旧版 Isles 受管文件夹再按最新配置重建，不触碰用户手动保存的其他书签或文件夹。
        var removedExisting = false;
        for (var i = barChildren.Count - 1; i >= 0; i--)
        {
            if (barChildren[i] is JsonObject existing &&
                HasStringValue(existing, "type", "folder") &&
                HasStringValue(existing, "name", ManagedFolderName))
            {
                barChildren.RemoveAt(i);
                removedExisting = true;
            }
        }

        if (clean is null || clean.Count == 0)
        {
            if (!removedExisting)
            {
                return;
            }
        }
        else
        {
            var nowChromeTime = ToChromeTimestamp(DateTimeOffset.UtcNow);
            var managedChildren = new JsonArray();

            // 按可选 Folder 归类，无子目录的直接放在 Isles Presets 根下。
            var folders = new Dictionary<string, JsonArray>(StringComparer.OrdinalIgnoreCase);
            foreach (var bm in clean)
            {
                JsonNode urlNode = CreateUrlNode(ref nextId, bm.Title, bm.Url, nowChromeTime);
                if (string.IsNullOrWhiteSpace(bm.Folder))
                {
                    managedChildren.Add(urlNode);
                }
                else
                {
                    if (!folders.TryGetValue(bm.Folder, out var subChildren))
                    {
                        subChildren = new JsonArray();
                        folders[bm.Folder] = subChildren;
                        managedChildren.Add((JsonNode)CreateFolderNode(ref nextId, bm.Folder, subChildren, nowChromeTime));
                    }

                    subChildren.Add(urlNode);
                }
            }

            barChildren.Add((JsonNode)CreateFolderNode(ref nextId, ManagedFolderName, managedChildren, nowChromeTime));
        }

        rootObj["version"] = 1;
        rootObj.Remove("checksum");

        var json = rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var tmpPath = Path.Combine(defaultDir, $".Bookmarks.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmpPath, bookmarksPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try
                {
                    File.Delete(tmpPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>
    /// 读取既有 Chromium 书签根对象；仅当文件尚不存在时新建空根结构。
    /// 若文件已存在但无法读取、内容损坏或根节点不是 JSON 对象，则 Fail-Closed 抛出异常以保护用户既有书签不被静默覆盖。
    /// </summary>
    /// <param name="bookmarksPath">书签文件绝对路径。</param>
    /// <returns>根 <see cref="JsonObject"/>。</returns>
    private static JsonObject LoadOrCreateRootObject(string bookmarksPath)
    {
        if (!File.Exists(bookmarksPath))
        {
            return new JsonObject { ["version"] = 1 };
        }

        var raw = File.ReadAllText(bookmarksPath, Encoding.UTF8);
        try
        {
            if (JsonNode.Parse(raw) is JsonObject parsed)
            {
                return parsed;
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Existing Chromium Bookmarks file '{bookmarksPath}' contains invalid JSON; refusing to overwrite.", ex);
        }

        throw new InvalidDataException($"Existing Chromium Bookmarks file '{bookmarksPath}' does not contain a JSON object root; refusing to overwrite.");
    }

    /// <summary>判断属性是否为指定字符串（类型不符的异常节点视为不匹配）。</summary>
    /// <param name="node">JSON 对象。</param>
    /// <param name="key">属性名。</param>
    /// <param name="expected">期望值。</param>
    /// <returns>属性为相同字符串返回 <see langword="true"/>。</returns>
    private static bool HasStringValue(JsonObject node, string key, string expected) =>
        node[key] is JsonValue value &&
        value.TryGetValue<string>(out var text) &&
        string.Equals(text, expected, StringComparison.Ordinal);

    /// <summary>确保父对象下存在指定名称的嵌套 <see cref="JsonObject"/>。</summary>
    /// <param name="parent">父 JSON 对象。</param>
    /// <param name="key">属性名。</param>
    /// <returns>对应的嵌套对象。</returns>
    private static JsonObject EnsureObject(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        parent[key] = created;
        return created;
    }

    /// <summary>确保标准书签根文件夹节点（<c>bookmark_bar</c>/<c>other</c>/<c>synced</c>）结构完整。</summary>
    /// <param name="roots">根集合对象。</param>
    /// <param name="key">文件夹键名。</param>
    /// <param name="displayName">展示名称。</param>
    /// <param name="defaultId">默认节点 ID。</param>
    /// <returns>文件夹节点对象。</returns>
    private static JsonObject EnsureFolderObject(JsonObject roots, string key, string displayName, string defaultId)
    {
        var obj = EnsureObject(roots, key);
        obj["type"] ??= "folder";
        obj["name"] ??= displayName;
        obj["id"] ??= defaultId;
        obj["guid"] ??= Guid.NewGuid().ToString("D");
        obj["date_added"] ??= ToChromeTimestamp(DateTimeOffset.UtcNow);
        obj["date_modified"] ??= ToChromeTimestamp(DateTimeOffset.UtcNow);
        _ = EnsureArray(obj, "children");
        return obj;
    }

    /// <summary>确保对象下存在指定名称的 <see cref="JsonArray"/>。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="key">属性名。</param>
    /// <returns>数组节点。</returns>
    private static JsonArray EnsureArray(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray existing)
        {
            return existing;
        }

        var created = new JsonArray();
        parent[key] = created;
        return created;
    }

    /// <summary>递归扫描现有书签树中的最大数字 ID，避免新节点与已有书签 ID 冲突。</summary>
    /// <param name="node">起始 JSON 节点。</param>
    /// <returns>当前最大节点 ID（至少为 3）。</returns>
    private static long ComputeMaxId(JsonNode? node)
    {
        long max = 3;
        if (node is JsonObject obj)
        {
            if (obj["id"] is JsonValue idVal &&
                idVal.TryGetValue<string>(out var idStr) &&
                long.TryParse(idStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                max = Math.Max(max, parsed);
            }

            foreach (var kv in obj)
            {
                max = Math.Max(max, ComputeMaxId(kv.Value));
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                max = Math.Max(max, ComputeMaxId(item));
            }
        }

        return max;
    }

    /// <summary>构造 Chromium URL 类型书签节点。</summary>
    /// <param name="nextId">自增节点 ID 引用。</param>
    /// <param name="title">标题。</param>
    /// <param name="url">绝对 HTTP/HTTPS URL。</param>
    /// <param name="chromeTimestamp">Chrome 纪元微秒时间戳字符串。</param>
    /// <returns>JSON 对象节点。</returns>
    private static JsonObject CreateUrlNode(ref long nextId, string title, string url, string chromeTimestamp) =>
        new()
        {
            ["date_added"] = chromeTimestamp,
            ["date_last_used"] = "0",
            ["guid"] = Guid.NewGuid().ToString("D"),
            ["id"] = (nextId++).ToString(CultureInfo.InvariantCulture),
            ["name"] = title,
            ["type"] = "url",
            ["url"] = url,
        };

    /// <summary>构造 Chromium Folder 类型书签文件夹节点。</summary>
    /// <param name="nextId">自增节点 ID 引用。</param>
    /// <param name="name">文件夹名称。</param>
    /// <param name="children">子节点数组。</param>
    /// <param name="chromeTimestamp">Chrome 纪元微秒时间戳字符串。</param>
    /// <returns>JSON 对象节点。</returns>
    private static JsonObject CreateFolderNode(ref long nextId, string name, JsonArray children, string chromeTimestamp) =>
        new()
        {
            ["children"] = children,
            ["date_added"] = chromeTimestamp,
            ["date_last_used"] = "0",
            ["date_modified"] = chromeTimestamp,
            ["guid"] = Guid.NewGuid().ToString("D"),
            ["id"] = (nextId++).ToString(CultureInfo.InvariantCulture),
            ["name"] = name,
            ["type"] = "folder",
        };

    /// <summary>将 UTC 时间转换为 Chromium 书签使用的 1601 纪元微秒时间戳字符串。</summary>
    /// <param name="utc">UTC 时间。</param>
    /// <returns>十进制微秒字符串。</returns>
    private static string ToChromeTimestamp(DateTimeOffset utc)
    {
        var micros = (utc.ToUniversalTime() - ChromeEpoch).Ticks / 10L;
        return Math.Max(0L, micros).ToString(CultureInfo.InvariantCulture);
    }
}
