using System.Globalization;
using System.Text;

namespace SpireJukebox.Core;

/// <summary>
/// Built-in catalog of verified Slay the Spire 2 v0.115.0 FMOD music tracks (preserving
/// official untranslated English names — never inventing unauthorized Chinese translations),
/// plus fallback beautification for custom mod tracks and GalGame-style Toast formatting.
/// </summary>
public static class GameTrackCatalog
{
    // Verified official pages for Slay the Spire 2 and its composer Clark Aboud (no unofficial reupload links).
    public const string OfficialComposerBandcampUrl = "https://clarkaboudmusic.bandcamp.com/";
    public const string OfficialComposerSpotifyUrl = "https://open.spotify.com/artist/57mdkacEJxJnOP3yDQzQYT";
    public const string OfficialComposerYoutubeUrl = "https://www.youtube.com/@clarkaboud5617";
    public const string OfficialGameSteamUrl = "https://store.steampowered.com/app/2868840/Slay_the_Spire_2/";

    public sealed record TrackNameEntry(
        string EventPath,
        string OfficialName,
        string TriggerScenarioZh,
        string TriggerScenarioEn,
        bool HasDynamicPhases = false,
        string? OfficialUrl = null);

    // Verified directly from live v0.115.0 sts2.dll IL + SlayTheSpire2.pck localization/zhs/*.json.
    // Official StS2 music events only provide English identifiers/names; keep OfficialName untranslated.
    private static readonly TrackNameEntry[] VanillaCatalogEntries =
    [
        new("event:/music/menu_update",
            "Main Menu",
            "主菜单 / 历史时间线界面（menu_progress: main ↔ timeline 动态切换）",
            "Main Menu & Timeline screen (menu_progress: main ↔ timeline)",
            HasDynamicPhases: true),

        new("event:/temp/sfx/game_over",
            "Game Over",
            "阵亡结算界面（角色阵亡停止局内 BGM 后触发）",
            "Defeat / Game Over screen (plays on player death after stopping run BGM)",
            HasDynamicPhases: false),

        // Act 1A — Overgrowth (密林)
        new("event:/music/act1_a1_v1",
            "Act 1 — Overgrowth I",
            "第一幕·密林（Overgrowth）常规层随机池 1/2；按全局 Progress 参数在常规战/精英/精英二阶段/营火/商店/宝箱/事件/战后无缝变奏",
            "Act 1 Overgrowth regular pool (1/2); dynamic Progress layers across Enemy/Elite/Elite2/Rest/Merchant/Treasure/Event",
            HasDynamicPhases: true),
        new("event:/music/act1_a2_v2",
            "Act 1 — Overgrowth II",
            "第一幕·密林（Overgrowth）常规层随机池 2/2；按全局 Progress 参数在常规战/精英/精英二阶段/营火/商店/宝箱/事件/战后无缝变奏",
            "Act 1 Overgrowth regular pool (2/2); dynamic Progress layers across Enemy/Elite/Elite2/Rest/Merchant/Treasure/Event",
            HasDynamicPhases: true),
        new("event:/music/act1_boss_ceremonial_beast",
            "Act 1 Boss — Ceremonial Beast",
            "第一幕·密林首领「仪式兽」专属战曲；分阶段（ceremonial_beast_progress: 0 开场 → 1 血量≤33%或二阶段 → 5 击破；昏眩 Debuff 时叠加 ringing=1）",
            "Act 1 Overgrowth Boss 'Ceremonial Beast'; phases (ceremonial_beast_progress: 0→1 HP<=33%/P2→5 Death; ringing=1 on Ringing debuff)",
            HasDynamicPhases: true),
        new("event:/music/act1_boss_the_kin",
            "Act 1 Boss — The Kin",
            "第一幕·密林首领「同族小队（同族神官 / 同族信徒）」专属战曲；分阶段（the_kin_progress: 0 开场 → 1 成员阵亡 → 5 全灭击破）",
            "Act 1 Overgrowth Boss 'The Kin'; phases (the_kin_progress: 0→1 Member defeated→5 All defeated)",
            HasDynamicPhases: true),
        new("event:/music/act1_boss_vantom",
            "Act 1 Boss — Vantom",
            "第一幕·密林首领「墨影幻灵（墨灵）」专属战曲；4 段进阶（vantom_progress: 0 开场 → 1 准备/墨迹 → 2 墨水长枪 → 3 肢解 → 5 击破）",
            "Act 1 Overgrowth Boss 'Vantom'; 4 combat phases (vantom_progress: 0→1 Prepare/Ink Blot→2 Inky Lance→3 Dismember→5 Death)",
            HasDynamicPhases: true),

        // Act 1B — Underdocks (暗港)
        new("event:/music/act1_b1_v1",
            "Act 1B — Underdocks I",
            "第一幕（支线）·暗港（Underdocks）常规层随机池 1/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 1B Underdocks regular pool (1/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act1_b2_v1",
            "Act 1B — Underdocks II",
            "第一幕（支线）·暗港（Underdocks）常规层随机池 2/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 1B Underdocks regular pool (2/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act1_b_boss_lagavulin_matriarch",
            "Act 1B Boss — Lagavulin Matriarch",
            "第一幕·暗港首领「乐加维林族母」专属战曲；分阶段（lagavulin_progress: 0 沉睡 → 1 醒来交战 → 5 击破）",
            "Act 1B Underdocks Boss 'Lagavulin Matriarch'; phases (lagavulin_progress: 0 Asleep→1 Awakened→5 Death)",
            HasDynamicPhases: true),
        new("event:/music/act1_b_boss_soul_fysh",
            "Act 1B Boss — Soul Fysh",
            "第一幕·暗港首领「灵魂异鱼」专属战曲；分阶段（soulfysh_progress: 0 开场 → 1 消逝无形 → 2 尖叫现形 → 5 击破；伴随呼唤 beckon 参数）",
            "Act 1B Underdocks Boss 'Soul Fysh'; phases (soulfysh_progress: 0→1 Fade→2 Scream→5 Death; beckon parameter)",
            HasDynamicPhases: true),
        new("event:/music/act1_b_boss_waterfall_giant",
            "Act 1B Boss — Waterfall Giant",
            "第一幕·暗港首领「瀑布巨兽」专属战曲；分阶段（waterfall_giant_progress: 0 开场 → 1 增压蓄力 → 2 即将爆发 → 5 爆炸/击破）",
            "Act 1B Underdocks Boss 'Waterfall Giant'; phases (waterfall_giant_progress: 0→1 Build-Up→2 About to Blow→5 Explode/Death)",
            HasDynamicPhases: true),

        // Act 2 — Hive (巢穴)
        new("event:/music/act2_a1_v2",
            "Act 2 — Hive I",
            "第二幕·巢穴（Hive）常规层随机池 1/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 2 Hive regular pool (1/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act2_a2_v2",
            "Act 2 — Hive II",
            "第二幕·巢穴（Hive）常规层随机池 2/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 2 Hive regular pool (2/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act2_boss_kaiser_crab",
            "Act 2 Boss — Kaiser Crab",
            "第二幕·巢穴首领「帝皇蟹（火箭 / 碾碎爪）」专属战曲；分阶段（kaiser_crab_progress: 0 双钳 → 1 火箭击破 / 2 碾碎爪击破 → 5 全灭；kaiser_crab_direction 随朝向切换 1/2）",
            "Act 2 Hive Boss 'Kaiser Crab'; phases (kaiser_crab_progress: 0→1 Rocket down / 2 Crusher down→5 Death; kaiser_crab_direction 1/2)",
            HasDynamicPhases: true),
        new("event:/music/act2_boss_knowledge_demon",
            "Act 2 Boss — Knowledge Demon",
            "第二幕·巢穴首领「知识恶魔」专属战曲；分阶段（knowledge_demon_progress: 0 开场 → 1 知识过载 → 2 思考变奏 → 5 击破离场）",
            "Act 2 Hive Boss 'Knowledge Demon'; phases (knowledge_demon_progress: 0→1 Knowledge Overwhelming→2 Ponder→5 Defeated)",
            HasDynamicPhases: true),
        new("event:/music/act2_boss_the_insatiable",
            "Act 2 Boss — The Insatiable",
            "第二幕·巢穴首领「无厌沙虫」专属战曲；动态升温（insatiable_progress 随沙坑 Sandpit 层数连续推进 → 10 击破）",
            "Act 2 Hive Boss 'The Insatiable'; dynamic progression (insatiable_progress scales with Sandpit stacks → 10 Death)",
            HasDynamicPhases: true),

        // Act 3 — Glory (荣耀)
        new("event:/music/act3_a1_v1",
            "Act 3 — Glory I",
            "第三幕·荣耀（Glory）常规层随机池 1/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 3 Glory regular pool (1/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act3_a2_v1",
            "Act 3 — Glory II",
            "第三幕·荣耀（Glory）常规层随机池 2/2；按全局 Progress 参数随房间类型与精英二阶段无缝变奏",
            "Act 3 Glory regular pool (2/2); dynamic Progress layers across room types & Elite Phase 2",
            HasDynamicPhases: true),
        new("event:/music/act3_boss_queen",
            "Act 3 Boss — The Queen",
            "第三幕·荣耀首领「女王」专属战曲；分阶段（queen_progress: 1 入场开战 → 2 火炬头聚合体阵亡/女王激怒 → 5 击破）",
            "Act 3 Glory Boss 'The Queen'; phases (queen_progress: 1 Enter→2 Torch Head Amalgam defeated / Enraged→5 Death)",
            HasDynamicPhases: true),
        new("event:/music/act3_boss_aeonglass",
            "Act 3 Boss — Aeonglass",
            "第三幕·荣耀首领「永世沙漏」专属战曲；分阶段（aeonglass_progress: 1 入场开战 → 5 击破）",
            "Act 3 Glory Boss 'Aeonglass'; phases (aeonglass_progress: 1 Enter→5 Death)",
            HasDynamicPhases: true),
        new("event:/music/act3_boss_test_subject",
            "Act 3 Boss — Test Subject",
            "第三幕·荣耀首领「实验体」专属战曲；多命重生分阶段（test_subject_progress: 0 一形态 → 1 击倒假死 → 2 重生二/三头形态 → 5 彻底击破）",
            "Act 3 Glory Boss 'Test Subject'; multi-revive phases (test_subject_progress: 0 Phase 1→1 Knocked Out→2 Respawn→5 Final Death)",
            HasDynamicPhases: true),

        // Special Events & Cutscenes
        new("event:/music/event_wongos",
            "Event — Wongos",
            "特殊未知事件「欢迎来到旺购百货」进房专属曲；离开事件切回当前幕常规 BGM",
            "Special Event 'Welcome to Wongos' custom room BGM; returns to Act BGM on exit",
            HasDynamicPhases: false),
        new("event:/music/byrdlett_evolution_music",
            "Byrdlett Evolution",
            "特殊动画「异鸟宝宝 / 小异鸟进化」演出专属配乐；演出结束停止",
            "Special cutscene 'Byrdlett Evolution' VFX music",
            HasDynamicPhases: false)
    ];

    // Legacy/alias paths kept ONLY in lookup (never shown as duplicate entries in the visible catalog).
    private static readonly TrackNameEntry[] LegacyAliasEntries =
    [
        new("event:/music/act1_a2_v1", "Act 1 — Overgrowth II",
            "第一幕·密林常规层兼容别名（旧版事件路径）", "Act 1 Overgrowth legacy alias", HasDynamicPhases: true),
        new("event:/music/act2_a1_v1", "Act 2 — Hive I",
            "第二幕·巢穴常规层兼容别名（旧版事件路径）", "Act 2 Hive I legacy alias", HasDynamicPhases: true),
        new("event:/music/act2_a2_v1", "Act 2 — Hive II",
            "第二幕·巢穴常规层兼容别名（旧版事件路径）", "Act 2 Hive II legacy alias", HasDynamicPhases: true),
        new("event:/music/main_menu", "Main Menu",
            "主菜单兼容别名（旧版事件路径）", "Main Menu legacy alias", HasDynamicPhases: true),
        new("event:/music/credits", "Credits",
            "制作人员名单兼容别名", "Credits legacy alias", HasDynamicPhases: false)
    ];

    private static readonly Dictionary<string, TrackNameEntry> LookupByNormalizedPath =
        VanillaCatalogEntries
            .Concat(LegacyAliasEntries)
            .ToDictionary(e => NormalizeEventKey(e.EventPath), StringComparer.Ordinal);

    public static IReadOnlyList<TrackNameEntry> GetVanillaCatalog() => VanillaCatalogEntries;

    public static string? ResolveTriggerScenario(string? rawPath, bool isChinese)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        string key = NormalizeEventKey(rawPath);
        if (LookupByNormalizedPath.TryGetValue(key, out var entry))
        {
            return isChinese ? entry.TriggerScenarioZh : entry.TriggerScenarioEn;
        }

        return null;
    }

    public static bool HasDynamicPhases(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string key = NormalizeEventKey(rawPath);
        return LookupByNormalizedPath.TryGetValue(key, out var entry) && entry.HasDynamicPhases;
    }

    public static string? FormatStringParameterNote(string? parameter, string? value, bool isChinese, out bool shouldToast)
    {
        shouldToast = true;
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string p = (parameter ?? string.Empty).Trim();
        string v = value.Trim();

        if (string.Equals(p, "menu_progress", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(v, "timeline", StringComparison.OrdinalIgnoreCase))
            {
                shouldToast = true;
                return isChinese ? "历史时间线" : "Timeline";
            }
            if (string.Equals(v, "main", StringComparison.OrdinalIgnoreCase))
            {
                shouldToast = false;
                return isChinese ? "主菜单" : "Main Menu";
            }
        }

        return string.IsNullOrEmpty(p) ? v : $"{p}: {v}";
    }

    public static string? FormatPhaseParameterNote(string? parameter, float value, bool isChinese, out bool shouldToast)
    {
        shouldToast = false;
        if (string.IsNullOrWhiteSpace(parameter) || float.IsNaN(value) || float.IsInfinity(value))
            return null;

        string p = parameter.Trim();
        int iv = (int)MathF.Round(value);

        switch (p.ToLowerInvariant())
        {
            case "progress":
                switch (iv)
                {
                    case 0: return isChinese ? "层初始" : "Init";
                    case 1: shouldToast = false; return isChinese ? "普通战斗" : "Enemy";
                    case 2: shouldToast = false; return isChinese ? "商店" : "Merchant";
                    case 3: shouldToast = false; return isChinese ? "营火休息" : "Rest";
                    case 4: shouldToast = false; return isChinese ? "未知事件" : "Unknown";
                    case 5: shouldToast = false; return isChinese ? "宝箱房" : "Treasure";
                    case 6: shouldToast = true; return isChinese ? "精英战" : "Elite";
                    case 7: shouldToast = false; return isChinese ? "战后缓和" : "Combat End";
                    case 8: shouldToast = true; return isChinese ? "精英战·二阶段" : "Elite Phase 2";
                    case 9: shouldToast = false; return isChinese ? "离开商店" : "Merchant End";
                    default: return $"Progress {iv}";
                }

            case "vantom_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "开场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段一 · 蓄墨/墨迹" : "Phase 1 · Ink Blot";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 墨水长枪" : "Phase 2 · Inky Lance";
                    case 3: shouldToast = true; return isChinese ? "阶段三 · 肢解重斩" : "Phase 3 · Dismember";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "test_subject_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "一形态" : "Phase 1";
                    case 1: shouldToast = true; return isChinese ? "击倒假死" : "Knocked Out";
                    case 2: shouldToast = true; return isChinese ? "重生 · 进阶形态" : "Respawn Phase";
                    case 5: return isChinese ? "彻底击破" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "queen_progress":
                switch (iv)
                {
                    case 1: return isChinese ? "阶段一 · 护卫在场" : "Phase 1";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 女王激怒" : "Phase 2 · Enraged";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv >= 2; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "aeonglass_progress":
                switch (iv)
                {
                    case 1: return isChinese ? "主战阶段" : "Main Phase";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv >= 2; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "ceremonial_beast_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "阶段一" : "Phase 1";
                    case 1: shouldToast = true; return isChinese ? "阶段二 · 仪式升温" : "Phase 2";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "the_kin_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "开场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段二 · 成员阵亡" : "Phase 2 · Kin Fallen";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "lagavulin_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "沉睡" : "Asleep";
                    case 1: shouldToast = true; return isChinese ? "阶段二 · 醒来交战" : "Phase 2 · Awakened";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "soulfysh_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "开场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段一 · 消逝无形" : "Phase 1 · Fade";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 尖叫现形" : "Phase 2 · Scream";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "waterfall_giant_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "开场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段一 · 增压蓄力" : "Phase 1 · Build-Up";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 即将爆发" : "Phase 2 · About to Blow";
                    case 5: return isChinese ? "爆发/击破" : "Explode / Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "kaiser_crab_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "双钳在场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段二 · 火箭击破" : "Phase 2 · Rocket Down";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 碾碎爪击破" : "Phase 2 · Crusher Down";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "knowledge_demon_progress":
                switch (iv)
                {
                    case 0: return isChinese ? "开场" : "Phase 0";
                    case 1: shouldToast = true; return isChinese ? "阶段一 · 知识过载" : "Phase 1 · Knowledge Overwhelming";
                    case 2: shouldToast = true; return isChinese ? "阶段二 · 思考变奏" : "Phase 2 · Ponder";
                    case 5: return isChinese ? "击破尾声" : "Defeated";
                    default: shouldToast = iv > 0; return isChinese ? $"阶段 {iv}" : $"Phase {iv}";
                }

            case "insatiable_progress":
                if (iv >= 10) return isChinese ? "击破尾声" : "Defeated";
                if (iv <= 0) return isChinese ? "开场" : "Phase 0";
                shouldToast = iv is 2 or 4 or 5;
                return isChinese ? $"沙坑压迫 Lv.{iv}" : $"Sandpit Lv.{iv}";

            case "ringing":
                return iv > 0 ? (isChinese ? "昏眩失真" : "Ringing") : null;

            case "kaiser_crab_direction":
                return iv == 1
                    ? (isChinese ? "面向火箭侧" : "Facing Rocket")
                    : (isChinese ? "面向碾碎爪侧" : "Facing Crusher");

            case "beckon":
                return iv > 0 ? (isChinese ? "呼唤变奏" : "Beckon") : null;

            default:
                shouldToast = iv > 0;
                return $"{p}: {value:0.##}";
        }
    }

    public static bool IsAuxiliaryPhaseParameter(string? parameter)
    {
        if (string.IsNullOrWhiteSpace(parameter))
            return false;

        return parameter.Trim().ToLowerInvariant() is "ringing" or "beckon" or "kaiser_crab_direction";
    }

    public static bool IsChineseLanguage(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return true;
        return languageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    public static string? TrySanitizeExternalUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return null;

        string trimmed = rawUrl.Trim();
        if (trimmed.Length > 2048)
            return null;

        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
                return null;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
            return null;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return null;

        if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
            return null;

        return uri.AbsoluteUri;
    }

    public static string? ResolveOfficialTrackUrl(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        string key = NormalizeEventKey(rawPath);
        if (LookupByNormalizedPath.TryGetValue(key, out var entry))
        {
            return TrySanitizeExternalUrl(entry.OfficialUrl);
        }

        return null;
    }

    public static string ResolveGameTrackTitle(string rawPath, bool isChinese)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return isChinese ? "未知曲目" : "Unknown Track";

        string key = NormalizeEventKey(rawPath);
        if (LookupByNormalizedPath.TryGetValue(key, out var entry))
        {
            return entry.OfficialName;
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

        return cleanLeaf;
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
