# SpireJukebox / 尖塔唱片机（Slay the Spire 2）

《杀戮尖塔 2》（Slay the Spire 2）零外部依赖原生风格黑胶唱片机模组（`affects_gameplay: false`）：在屏幕角落常驻可旋转黑胶唱机图标，内置严格保留官方英文原名的 **24 首 `v0.115.0` 实装原声目录**、**官方中文触发场景与全 12 首领动态分阶段追踪**，支持 **游戏原声 + 本地自定义歌单（FMOD + Godot 双引擎与中文路径零拷贝桥接）**、**跨源收藏夹 `★`**、**安全 `https://` 外链跳转 `↗`**、**GalGame 风格切歌浮窗** 与 **单曲独立音量持久化记忆**。

> **English**: Zero-dependency native corner vinyl jukebox for Slay the Spire 2 (`affects_gameplay: false`). Features a complete 24-track `v0.115.0` vanilla BGM catalog (preserving official English titles, bilingual trigger scenarios, and live phase tracking across all 12 Bosses and regular Act rooms), custom local music playback (`.mp3`/`.ogg`/`.wav`/`.flac` via FMOD + Godot dual-engine with 0-byte NTFS hard-link CJK path bridging), cross-source `★` favorites (with offline entry cleanup), strict `https://` external links `↗`, GalGame-style Now-Playing toasts, and per-track persistent volume memory (`0% ~ 150%`).

- **Current Version**: `1.1.0`（适配 Slay the Spire 2 **`v0.115.0`**；`min_game_version: 0.114.0`）
- **Runtime Dependencies**: 无（`dependencies: []`，无需 `.pck`，无需 BaseLib；PE `AssemblyRefs` 仅含 `0Harmony` / `GodotSharp` / `sts2` / `.NET 9` BCL，同时可选纯反射兼容 `BaseLib.Audio.ModAudio`）
- **Gameplay & Save Safety**: `affects_gameplay: false`（零玩法改动，静音与单曲调音绝不改写游戏存档 `SettingsSave.VolumeBgm`）

---

## 核心功能 / Features

### 1. 原生尖塔风格常驻黑胶唱机与自适应面板
- 深岩灰底色（`#15171A`）、暖金镶边（`#C7A663`）与羊皮纸字体配色，程序化 2× 超采样抗锯齿绘制黑胶底座、旋转唱片与金色唱臂落针动画，**零外部贴图与 `.pck` 依赖**。
- 默认停靠**左下角**（避开主菜单交互区与右下角 Mod 信息），支持面板顶栏一键切换四角（`↙` `↖` `↗` `↘`）、鼠标拖拽自由微调位置（自动屏幕边界钳位并持久化）及 `⌖` 一键复位偏移。

### 2. 24 首 `v0.115.0` 官方英文原名 BGM 目录、中文场景检索与全 12 首领分阶段追踪（`v1.1.0`）
- **严格保留官方英文原名的 24 首实装目录**：直接核验《杀戮尖塔 2》 `v0.115.0` 程序集与本地化数据，完整收录全部 **24 首**实装音乐（含主菜单 `Main Menu`、阵亡结算 `Game Over`、四幕 8 首常规层曲目、全 12 首领战曲、特殊事件 `Event — Wongos` 与动画配乐 `Byrdlett Evolution`），严格保留官方英文原名，绝不臆造非官方中文曲名；5 条旧版兼容事件路径仅在后台静默解析，不在可见目录产生重复项。
- **官方中文触发场景与按首领中文名搜索**：选中任意原声曲目即可查看完整的中英文触发条件与阶段变奏说明；在原声搜索框直接输入首领或事件的官方中文名（如 **女王**、**永世沙漏**、**墨影幻灵** / **墨灵**、**实验体**、**仪式兽**、**同族小队**、**乐加维林族母**、**灵魂异鱼**、**瀑布巨兽**、**帝皇蟹**、**知识恶魔**、**无厌沙虫**、**旺购百货**、**异鸟宝宝**）即可直接定位对应英文曲目。
- **全 12 首领与常规层动态分阶段追踪**：
  - 实时捕捉全部 **12 位首领**的战斗阶段变奏（如墨影幻灵 4 段推进、实验体假死与重生形态、女王激怒、无厌沙虫沙坑压迫升温等）、主菜单 `主菜单 ↔ 历史时间线` 切换，以及常规层房间变奏（普通战斗、商店/离开商店、营火休息、未知事件、宝箱房、**精英战**、**精英战·二阶段**、战后缓和），并在关键阶段推进时同步更新正在播放卡片与切歌浮窗。
  - **辅助参数分离还原与去重保护**：将仪式兽 `ringing`（昏眩失真）、灵魂异鱼 `beckon`（呼唤变奏）、帝皇蟹 `kaiser_crab_direction`（朝向切换）作为独立辅助状态叠加展示，效果结束时自动无损还原主阶段标注且不重复弹出浮窗；同时严格隔离常规层 `Progress` 更新，防止覆盖首领曲阶段信息。

### 3. 本地音乐歌单：FMOD + Godot 双引擎与中文路径零拷贝桥接
- **多目录递归扫描与播放控制**：默认自动创建并扫描 `%APPDATA%\SlayTheSpire2\SpireJukebox\Music\`，支持在面板内粘贴添加任意本地音乐文件夹路径（如 `D:\Music`），递归识别 `.mp3` / `.ogg` / `.wav` / `.flac`；支持列表循环 `🔁`、单曲循环 `🔂`、随机播放 `🔀`（带历史栈回退上一首）、实时搜索（曲名/歌手/路径），以及连续 3 首播放不足 `1.5s` 的损坏文件自动熔断保护。
- **FMOD + Godot 4.5 双引擎与中文路径安全桥接**：
  - 优先使用游戏内置 `FmodServer` 流式播放（完整支持 `.flac`/`.mp3`/`.ogg`/`.wav`）；遇到含中文等非 ASCII 字符的目录或文件名时，同盘符下优先建立 **0 字节拷贝的版本化纯 ASCII NTFS 硬链接**（绝不修改只读源文件属性），跨盘符则使用纯 ASCII 缓存目录中的**单槽临时副本**并在切歌/退出时自动清理（绝不向游戏/Steam/模组目录写缓存，亦不在系统盘累积副本）。
  - 当 FMOD 不可用或无纯 ASCII 桥接路径时，自动回退至原生支持 Unicode 路径的 Godot 4.5 `AudioStreamPlayer`（支持 `.mp3`/`.ogg`/`.wav`，单文件缓冲上限 96 MB，并自动适配宿主 `"Master"` 总线避免主音量双重衰减）。
- **无感静音与即时恢复**：开启本地歌单播放时自动静音游戏与模组原声，暂停本地播放或切回「游戏原声模式」时立即恢复原声。

### 4. 跨源收藏夹 `★`、严格 `https://` 外链 `↗` 与单曲独立音量记忆（`v1.1.0`）
- **跨源收藏夹 `★`（含离线残留项清理）**：支持对游戏原声、第三方模组音乐与本地歌曲一键点亮 `★` 收藏；点击搜索栏旁的 **`★ 收藏(N)`** 可跨模式汇总查看全部收藏（自动标注 `[原声]` / `[本地]`）。即使某首已收藏的本地文件被移走或对应模组已停用离线，该条目仍会在收藏视图中显示，确保收藏计数与列表完全一致，方便玩家随时检查或点击 `★` 取消收藏清理。
- **严格 `https://` 外链跳转 `↗`**：原版游戏曲目默认可点击 `↗` 在浏览器打开《杀戮尖塔 2》作曲家 **Clark Aboud** 官方 Bandcamp 主页（官方独立 OST 尚未上架前绝不捆绑非官方搬运链接）；同时支持在 `config.json` 的 `track_links` 中为任意原声或本地曲目绑定自定义 `https://` 链接（内置严格协议白名单校验，自动拒绝 `http://`、`file://`、`javascript:`、控制字符及含账号信息的链接）。
- **单曲独立音量持久化记忆（`0% ~ 150%`）**：每首曲目均可单独调节并记忆音量倍率（默认 `100%`，点击 `100%` 按钮一键复位），实时联动系统主音量与音乐滑条；遇到损坏的 `config.json` 时自动生成带时间戳的 `.corrupt.YYYYMMDD-HHMMSS.bak` 备份后再安全回退默认配置。

### 5. GalGame 风格切歌浮窗与纯 C# 流式标签解析
- 切歌或进入重要战斗新阶段时，在黑胶图标旁平滑滑出半透明双行浮窗（第一行显示 `♪ 曲名 - 歌手` 或阶段变奏，第二行显示来源标签与路径；鼠标悬停浮窗自动暂停淡出并提示完整路径，面板内可循环切换 `浮窗 5s / 8s / 3s / 关`）。
- 纯 C# 流式解析 ID3v2.2/2.3/2.4、ID3v1、Ogg Vorbis、FLAC 与 WAV RIFF INFO 标签，`Seek` 跳过大图封面与 `data` 音频块，支持 UTF-8、UTF-16 及 Windows GBK（CP936）中文标签无乱码回退。

---

## 内置 24 首 `v0.115.0` 官方英文原名 BGM 目录

| # | 官方英文原名 | FMOD 事件路径 | 中文触发场景与动态阶段说明 |
|---:|---|---|---|
| 1 | `Main Menu` | `event:/music/menu_update` | 主菜单 / 历史时间线界面（`menu_progress`: `main ↔ timeline` 动态切换） |
| 2 | `Game Over` | `event:/temp/sfx/game_over` | 阵亡结算界面（角色阵亡停止局内 BGM 后触发） |
| 3 | `Act 1 — Overgrowth I` | `event:/music/act1_a1_v1` | 第一幕·密林常规层随机池 1/2（随房间类型与精英二阶段无缝变奏） |
| 4 | `Act 1 — Overgrowth II` | `event:/music/act1_a2_v2` | 第一幕·密林常规层随机池 2/2（随房间类型与精英二阶段无缝变奏） |
| 5 | `Act 1 Boss — Ceremonial Beast` | `event:/music/act1_boss_ceremonial_beast` | 第一幕·密林首领「仪式兽」战曲（开场 → 二阶段仪式升温 → 击破；叠加 `ringing` 昏眩失真） |
| 6 | `Act 1 Boss — The Kin` | `event:/music/act1_boss_the_kin` | 第一幕·密林首领「同族小队」战曲（开场 → 成员阵亡 → 全灭击破） |
| 7 | `Act 1 Boss — Vantom` | `event:/music/act1_boss_vantom` | 第一幕·密林首领「墨影幻灵（墨灵）」战曲（开场 → 蓄墨/墨迹 → 墨水长枪 → 肢解重斩 → 击破） |
| 8 | `Act 1B — Underdocks I` | `event:/music/act1_b1_v1` | 第一幕支线·暗港常规层随机池 1/2（随房间类型与精英二阶段无缝变奏） |
| 9 | `Act 1B — Underdocks II` | `event:/music/act1_b2_v1` | 第一幕支线·暗港常规层随机池 2/2（随房间类型与精英二阶段无缝变奏） |
| 10 | `Act 1B Boss — Lagavulin Matriarch` | `event:/music/act1_b_boss_lagavulin_matriarch` | 第一幕·暗港首领「乐加维林族母」战曲（沉睡 → 醒来交战 → 击破） |
| 11 | `Act 1B Boss — Soul Fysh` | `event:/music/act1_b_boss_soul_fysh` | 第一幕·暗港首领「灵魂异鱼」战曲（开场 → 消逝无形 → 尖叫现形 → 击破；叠加 `beckon` 呼唤变奏） |
| 12 | `Act 1B Boss — Waterfall Giant` | `event:/music/act1_b_boss_waterfall_giant` | 第一幕·暗港首领「瀑布巨兽」战曲（开场 → 增压蓄力 → 即将爆发 → 爆发/击破） |
| 13 | `Act 2 — Hive I` | `event:/music/act2_a1_v2` | 第二幕·巢穴常规层随机池 1/2（随房间类型与精英二阶段无缝变奏） |
| 14 | `Act 2 — Hive II` | `event:/music/act2_a2_v2` | 第二幕·巢穴常规层随机池 2/2（随房间类型与精英二阶段无缝变奏） |
| 15 | `Act 2 Boss — Kaiser Crab` | `event:/music/act2_boss_kaiser_crab` | 第二幕·巢穴首领「帝皇蟹」战曲（双钳 → 火箭/碾碎爪击破 → 全灭；叠加 `kaiser_crab_direction` 朝向） |
| 16 | `Act 2 Boss — Knowledge Demon` | `event:/music/act2_boss_knowledge_demon` | 第二幕·巢穴首领「知识恶魔」战曲（开场 → 知识过载 → 思考变奏 → 击破） |
| 17 | `Act 2 Boss — The Insatiable` | `event:/music/act2_boss_the_insatiable` | 第二幕·巢穴首领「无厌沙虫」战曲（随沙坑层数连续升温 → 击破） |
| 18 | `Act 3 — Glory I` | `event:/music/act3_a1_v1` | 第三幕·荣耀常规层随机池 1/2（随房间类型与精英二阶段无缝变奏） |
| 19 | `Act 3 — Glory II` | `event:/music/act3_a2_v1` | 第三幕·荣耀常规层随机池 2/2（随房间类型与精英二阶段无缝变奏） |
| 20 | `Act 3 Boss — The Queen` | `event:/music/act3_boss_queen` | 第三幕·荣耀首领「女王」战曲（护卫在场 → 女王激怒 → 击破） |
| 21 | `Act 3 Boss — Aeonglass` | `event:/music/act3_boss_aeonglass` | 第三幕·荣耀首领「永世沙漏」战曲（主战阶段 → 击破） |
| 22 | `Act 3 Boss — Test Subject` | `event:/music/act3_boss_test_subject` | 第三幕·荣耀首领「实验体」战曲（一形态 → 击倒假死 → 重生进阶形态 → 彻底击破） |
| 23 | `Event — Wongos` | `event:/music/event_wongos` | 特殊事件「欢迎来到旺购百货」进房专属曲（离开事件后切回当前幕常规 BGM） |
| 24 | `Byrdlett Evolution` | `event:/music/byrdlett_evolution_music` | 特殊动画「异鸟宝宝 / 小异鸟进化」演出专属配乐 |

---

## 安装与配置说明 / Installation & Configuration

### 1. 安装方法
- **Steam 创意工坊**：订阅后启动游戏即可在屏幕左下角看到黑胶唱片机图标，无需任何前置依赖。
- **手动安装**：
  1. 在 Steam 库中右键 **Slay the Spire 2** → **管理 → 浏览本地文件** 打开游戏根目录。
  2. 进入 `mods` 文件夹（若无则新建），创建 `SpireJukebox` 子文件夹。
  3. 将 `SpireJukebox.dll` 与 `SpireJukebox.json` 放入其中（Windows 默认路径示例：`C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\mods\SpireJukebox\`）。

### 2. 本地音乐目录与 `config.json`（含自定义 `track_links`）
- **默认数据与音乐目录**：首次启动会在 `%APPDATA%\SlayTheSpire2\SpireJukebox\` 下自动生成 `Music\` 文件夹与 `config.json`（可在 Windows 资源管理器地址栏直接粘贴 `%APPDATA%\SlayTheSpire2\SpireJukebox` 打开）。将音频文件放入 `Music\`，或在游戏面板「本地歌单模式」下粘贴任意本地文件夹路径并点击 **「+ 添加」** 即可。
- **自定义单曲外链（`track_links`）**：如需为特定原声或本地歌曲绑定点击 `↗` 按钮打开的网页链接，可在关闭游戏后编辑 `%APPDATA%\SlayTheSpire2\SpireJukebox\config.json` 中的 `"track_links"` 字段（键名使用正斜杠小写路径，网址**必须以 `https://` 开头**）：

```json
{
  "track_links": {
    "event:/music/act3_boss_queen": "https://clarkaboudmusic.bandcamp.com/",
    "d:/music/my_song.flac": "https://store.steampowered.com/app/2868840/Slay_the_Spire_2/"
  }
}
```

- **损坏配置自动备份**：若手工编辑导致 `config.json` 语法损坏，模组启动时会自动将原文件备份为同目录下的 `config.json.corrupt.YYYYMMDD-HHMMSS.bak`，随后以安全默认配置启动，方便随时找回记录。

---

## 从源码构建与测试 / Building & Testing

前置要求：**.NET 9 SDK** 与已安装的《杀戮尖塔 2》（`v0.115.0`）。若游戏安装在其他盘符，请将示例中的 `Sts2Path` 替换为实际游戏根目录：

```powershell
# 1. 编译 Mod（Release 模式，严格不写入游戏目录）
dotnet build mod/SpireJukebox.csproj -c Release -p:Sts2Path="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"

# 2. 运行核心单元与回归测试套件（覆盖标签流式解析、24 首曲目与首领阶段、收藏/外链校验、中文路径桥接与音量状态机）
dotnet run --project tests/SpireJukebox.Tests/SpireJukebox.Tests.csproj -c Release
```

架构设计与变更日志详见 [DEVELOP.md](DEVELOP.md) 与 [DEVLOG.md](DEVLOG.md)。
