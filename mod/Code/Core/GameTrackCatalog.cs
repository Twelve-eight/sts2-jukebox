using System.Globalization;
using System.Text;

namespace SpireJukebox.Core;

/// <summary>
/// Built-in bilingual (ZH/EN) catalog of verified Slay the Spire 2 v0.115.0 FMOD music tracks,
/// plus intelligent fallback beautification for custom mod tracks and GalGame-style Toast formatting.
/// </summary>
public static class GameTrackCatalog
{
    public sealed record TrackNameEntry(string EventPath, string ZhName, string EnName);

    // Verified directly from live v0.115.0 sts2.dll UTF-16 string tables (all 23 music events) + common aliases.
    private static readonly TrackNameEntry[] KnownEntries =
    [
        new("event:/music/menu_update", "主菜单主题曲 · 尖塔苏醒", "Main Menu — Spire Awakening"),

        // Act 1A — Overgrowth (蔓生密林)
        new("event:/music/act1_a1_v1", "第一幕 · 蔓生密林 I", "Act 1 — Overgrowth I"),
        new("event:/music/act1_a2_v2", "第一幕 · 蔓生密林 II", "Act 1 — Overgrowth II"),
        new("event:/music/act1_boss_ceremonial_beast", "第一幕首领 · 仪式巨兽", "Act 1 Boss — Ceremonial Beast"),
        new("event:/music/act1_boss_the_kin", "第一幕首领 · 同族众", "Act 1 Boss — The Kin"),
        new("event:/music/act1_boss_vantom", "第一幕首领 · 幽影魔像", "Act 1 Boss — Vantom"),

        // Act 1B — Underdocks (底层船坞)
        new("event:/music/act1_b1_v1", "第一幕 · 底层船坞 I", "Act 1B — Underdocks I"),
        new("event:/music/act1_b2_v1", "第一幕 · 底层船坞 II", "Act 1B — Underdocks II"),
        new("event:/music/act1_b_boss_lagavulin_matriarch", "第一幕首领 · 乐加维林母皇", "Act 1B Boss — Lagavulin Matriarch"),
        new("event:/music/act1_b_boss_soul_fysh", "第一幕首领 · 噬魂灵鱼", "Act 1B Boss — Soul Fysh"),
        new("event:/music/act1_b_boss_waterfall_giant", "第一幕首领 · 瀑布巨人", "Act 1B Boss — Waterfall Giant"),

        // Act 2 — Hive (巢穴)
        new("event:/music/act2_a1_v2", "第二幕 · 巢穴 I", "Act 2 — The Hive I"),
        new("event:/music/act2_a2_v2", "第二幕 · 巢穴 II", "Act 2 — The Hive II"),
        new("event:/music/act2_boss_kaiser_crab", "第二幕首领 · 帝王巨蟹", "Act 2 Boss — Kaiser Crab"),
        new("event:/music/act2_boss_knowledge_demon", "第二幕首领 · 知识恶魔", "Act 2 Boss — Knowledge Demon"),
        new("event:/music/act2_boss_the_insatiable", "第二幕首领 · 永饥巨饕", "Act 2 Boss — The Insatiable"),

        // Act 3 — Glory (荣光圣殿)
        new("event:/music/act3_a1_v1", "第三幕 · 荣光圣殿 I", "Act 3 — Glory I"),
        new("event:/music/act3_a2_v1", "第三幕 · 荣光圣殿 II", "Act 3 — Glory II"),
        new("event:/music/act3_boss_aeonglass", "第三幕首领 · 永劫沙漏", "Act 3 Boss — Aeonglass"),
        new("event:/music/act3_boss_queen", "第三幕首领 · 女王", "Act 3 Boss — The Queen"),
        new("event:/music/act3_boss_test_subject", "第三幕首领 · 实验体", "Act 3 Boss — Test Subject"),

        // Special Events
        new("event:/music/event_wongos", "奇遇事件 · 旺戈斯集市", "Event — Wongos"),
        new("event:/music/byrdlett_evolution_music", "特殊演出 · 幼鸟蜕变", "Special — Byrdlett Evolution"),

        // Legacy/common aliases for robustness across updates & mods
        new("event:/music/act1_a2_v1", "第一幕 · 蔓生密林 II", "Act 1 — Overgrowth II"),
        new("event:/music/act2_a1_v1", "第二幕 · 巢穴 I", "Act 2 — The Hive I"),
        new("event:/music/act2_a2_v1", "第二幕 · 巢穴 II", "Act 2 — The Hive II"),
        new("event:/music/main_menu", "主菜单主题曲", "Main Menu Theme"),
        new("event:/music/credits", "制作人员名单", "Credits Theme")
    ];

    private static readonly Dictionary<string, TrackNameEntry> LookupByNormalizedPath =
        KnownEntries.ToDictionary(e => NormalizeEventKey(e.EventPath), StringComparer.Ordinal);

    public static IReadOnlyList<TrackNameEntry> GetVanillaCatalog() => KnownEntries;

    public static bool IsChineseLanguage(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return true;
        return languageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveGameTrackTitle(string rawPath, bool isChinese)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return isChinese ? "未知曲目" : "Unknown Track";

        string key = NormalizeEventKey(rawPath);
        if (LookupByNormalizedPath.TryGetValue(key, out var entry))
        {
            return isChinese ? entry.ZhName : entry.EnName;
        }

        // Prefix match without version suffix (e.g. event:/music/act2_a1_v3 -> act2_a1_v2)
        return BeautifyUnknownTrackPath(rawPath, isChinese);
    }

    public static string BeautifyUnknownTrackPath(string rawPath, bool isChinese)
    {
        string trimmed = rawPath.Trim();

        // Strip common prefixes: event:/music/, event:/, res://, user://
        string body = trimmed;
        if (body.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase))
            body = body.Substring("event:/music/".Length);
        else if (body.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
            body = body.Substring("event:/".Length);
        else if (body.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            body = body.Substring("res://".Length);
        else if (body.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
            body = body.Substring("user://".Length);

        // Extract last path segment & strip file extension
        int lastSlash = body.LastIndexOfAny(['/', '\\']);
        string leaf = lastSlash >= 0 ? body.Substring(lastSlash + 1) : body;
        string? parent = lastSlash > 0 ? body.Substring(0, lastSlash) : null;

        int dot = leaf.LastIndexOf('.');
        if (dot > 0)
            leaf = leaf.Substring(0, dot);

        string cleanLeaf = HumanizeIdentifier(leaf);
        if (string.IsNullOrWhiteSpace(cleanLeaf))
            return trimmed;

        if (!string.IsNullOrWhiteSpace(parent))
        {
            int pSlash = parent.LastIndexOfAny(['/', '\\']);
            string modOrGroup = pSlash >= 0 ? parent.Substring(0, parent.IndexOfAny(['/', '\\']) > 0 ? parent.IndexOfAny(['/', '\\']) : parent.Length) : parent;
            if (!modOrGroup.Equals("music", StringComparison.OrdinalIgnoreCase)
                && !modOrGroup.Equals("audio", StringComparison.OrdinalIgnoreCase)
                && !modOrGroup.Equals("bgm", StringComparison.OrdinalIgnoreCase))
            {
                string groupClean = HumanizeIdentifier(modOrGroup);
                if (!string.IsNullOrWhiteSpace(groupClean))
                    return $"{groupClean} · {cleanLeaf}";
            }
        }

        return isChinese && rawPath.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            ? $"模组曲目 · {cleanLeaf}"
            : cleanLeaf;
    }

    /// <summary>
    /// Truncates the middle of a long local or resource path while preserving root/prefix,
    /// parent folder, and filename.
    /// </summary>
    public static string FormatPathForDisplay(string rawPath, int maxChars = 56)
    {
        if (string.IsNullOrEmpty(rawPath) || maxChars < 12 || rawPath.Length <= maxChars)
            return rawPath ?? string.Empty;

        string path = rawPath.Trim();
        if (path.Length <= maxChars)
            return path;

        // Preserve leading scheme/drive (e.g. "D:\" or "event:/" or "res://")
        int prefixEnd = 0;
        int schemeIdx = path.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0)
        {
            prefixEnd = schemeIdx + 3;
        }
        else if (path.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
        {
            prefixEnd = "event:/".Length;
        }
        else if (path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
        {
            prefixEnd = 3;
        }

        // Preserve trailing parent/filename when possible
        int lastSep = path.LastIndexOfAny(['\\', '/']);
        if (lastSep > prefixEnd)
        {
            int prevSep = path.LastIndexOfAny(['\\', '/'], lastSep - 1);
            string tail = prevSep >= prefixEnd ? path.Substring(prevSep) : path.Substring(lastSep);
            string head = path.Substring(0, Math.Min(path.Length, Math.Max(prefixEnd, 10)));

            const string ellipsis = "...";
            if (head.Length + ellipsis.Length + tail.Length <= maxChars)
            {
                return head + ellipsis + tail;
            }

            // Try just filename
            string fileTail = path.Substring(lastSep);
            int remainingForHead = maxChars - ellipsis.Length - fileTail.Length;
            if (remainingForHead >= Math.Max(prefixEnd, 4))
            {
                return path.Substring(0, remainingForHead) + ellipsis + fileTail;
            }
        }

        // Generic balanced middle ellipsis
        const string mid = "...";
        int avail = maxChars - mid.Length;
        int leftLen = (avail + 1) / 2;
        int rightLen = avail - leftLen;
        return path.Substring(0, leftLen) + mid + path.Substring(path.Length - rightLen);
    }

    public static ToastDisplayData BuildToastData(
        JukeboxTrackInfo track,
        bool isChinese,
        float durationSeconds,
        int maxPathChars = 58)
    {
        string sourceTag = track.SourceKind switch
        {
            TrackSourceKind.LocalFile => isChinese ? "本地音乐" : "Local",
            TrackSourceKind.GameModAudio => isChinese ? "模组原声" : "Mod BGM",
            _ => isChinese ? "游戏原声" : "Game BGM"
        };

        string titleCore = string.IsNullOrWhiteSpace(track.DisplayTitle)
            ? (isChinese ? "未知曲目" : "Unknown Track")
            : track.DisplayTitle.Trim();

        if (!string.IsNullOrWhiteSpace(track.VariantNote))
        {
            titleCore = $"{titleCore} ({track.VariantNote.Trim()})";
        }

        string titleLine = $"♪ {titleCore}";
        string fullPath = track.RawPath ?? string.Empty;
        string displayPath = FormatPathForDisplay(fullPath, maxPathChars);
        string pathLine = $"[{sourceTag}] {displayPath}";

        return new ToastDisplayData(
            TitleLine: titleLine,
            PathLine: pathLine,
            FullPath: fullPath,
            SourceTag: sourceTag,
            SourceKind: track.SourceKind,
            DurationSeconds: Math.Clamp(durationSeconds, 1.0f, 30.0f));
    }

    private static string NormalizeEventKey(string path) =>
        path.Trim().Replace('\\', '/').ToLowerInvariant();

    private static string HumanizeIdentifier(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var parts = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c is '_' or '-' or ' ' or '.')
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (char.IsUpper(c) && current.Length > 0 && char.IsLower(current[current.Length - 1]))
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            current.Append(c);
        }

        if (current.Length > 0)
            parts.Add(current.ToString());

        for (int i = 0; i < parts.Count; i++)
        {
            string p = parts[i];
            if (p.Length == 0) continue;
            if (p.All(char.IsDigit))
                continue;
            parts[i] = char.ToUpper(p[0], CultureInfo.InvariantCulture) + p.Substring(1).ToLower(CultureInfo.InvariantCulture);
        }

        return string.Join(' ', parts);
    }
}
