# SpireJukebox / 尖塔唱片机（Slay the Spire 2）

《杀戮尖塔 2》（Slay the Spire 2）零外部依赖原生风格黑胶唱片机模组（`affects_gameplay: false`）：在屏幕一角常驻可旋转黑胶唱机图标，支持**游戏原声 + 本地自定义目录**双来源播放、**GalGame 风格切歌浮窗（显示曲名与本地/资源路径）**以及**单曲独立音量持久化记忆**。

> **English**: Zero-dependency, Loadout-inspired native Spire corner jukebox for Slay the Spire 2. Monitors all vanilla & modded BGM alongside custom local music folders (`.mp3`/`.ogg`/`.wav`/`.flac`), displays a GalGame-style Now-Playing toast with track title and exact resource/local path, and persists independent per-track volume multipliers.

- **Current Version**: `1.0.1`（built & statically audited against Slay the Spire 2 **`v0.115.0`**; `min_game_version: 0.114.0`）
- **Runtime Dependencies**: 无（`dependencies: []`，PE `AssemblyRefs` 仅含 `0Harmony` / `GodotSharp` / `sts2` / `.NET 9` BCL；可选纯反射兼容 `BaseLib.Audio.ModAudio`）
- **Live Playtest Status**: 离线编译、25/25 单元测试、PE 依赖审计与零锚定独立盲审全部通过 `[C]`；游戏内视觉观感与 FMOD 流式播放待实机验证 `[U]`。

---

## 核心功能 / Features

1. **原生 Loadout 风格常驻黑胶图标与展开面板**
   - 深岩灰底色（`#15171A` / `#212326`）、暖金镶边（`#C7A663`）与羊皮纸文字（`#EBE5D6`），程序化 2× 超采样抗锯齿黑胶图标（播放时旋转黑胶 + 金色唱臂动画），**零 `.pck` 依赖**。
   - 默认停靠**左下角**（避开主菜单按钮与右下角 Mod 提示），支持面板内一键切换四角（`↙` `↖` `↗` `↘`）与鼠标拖动微调（自动钳位并持久化偏移）。
2. **双来源全覆盖（游戏原声 + 本地自定义目录）**
   - **游戏原声监测**：Harmony 钩子监测 `NAudioManager`、`NRunMusicController`（含局内乐段切换）及可选反射兼容 `BaseLib.Audio.ModAudio`，内置实测 `v0.115.0` 全 23 首 FMOD 音乐中英文曲名映射表与未知路径智能美化。
   - **本地音乐目录**：默认监测 `<user_data>/SpireJukebox/Music/`，可在面板添加任意本地绝对路径，递归扫描 `.mp3` / `.ogg` / `.wav` / `.flac`（支持单曲循环 / 列表循环 / 随机播放 / 历史上一首 / 实时搜索）。
   - **FMOD + Godot 双引擎与中文路径零拷贝桥接**：优先使用宿主 `FmodServer` 流式播放；遇中文/非 ASCII 路径时，优先在源文件同盘符创建版本化纯 ASCII 硬链接（0 字节拷贝，绝不改动只读源文件属性），跨盘则使用单槽临时副本并在停播/退出时自动清理（绝不写入模组/Steam 目录或无上限堆积系统盘）；FMOD 不可用时无缝回退 Godot 4.5 `AudioStreamPlayer`。
   - **无感静音与恢复**：播放本地歌单时静音游戏原声而不改写 `SettingsSave.VolumeBgm` 存档值，暂停或切回原声时即时恢复。
3. **GalGame 风格切歌浮窗（Now-Playing Toast）**
   - 每次开始播放曲目时，在唱片机旁平滑滑出双行半透明浮窗：
     - 第一行：`♪ 曲目名称`（纯 C# 流式读取 ID3v2.2/2.3/2.4、ID3v1、Ogg Vorbis/Opus、FLAC、WAV RIFF INFO，含 UTF-8 / UTF-16 / Windows CP936 GBK 中文回退；自动跳过大图封面与 `data` 块）。
     - 第二行：来源标注 + 本地完整路径或游戏资源路径（鼠标悬停浮窗任意区域暂停淡出并查看完整路径）。
4. **单曲独立音量记忆（`0% ~ 150%`）**
   - 每首游戏曲目与本地音频均可单独设置音量倍率（默认 `100%`），按归一化路径/事件 ID 持久化至 `<user_data>/SpireJukebox/config.json`，下次播放该曲自动生效。

---

## 安装 / Installation

将构建产物（`SpireJukebox.dll` 与 `SpireJukebox.json`）放入 `<Slay the Spire 2>/mods/SpireJukebox/` 即可。无需 `.pck`，无需 BaseLib。

---

## 从源码构建与测试 / Building & Testing

前置要求：**.NET 9 SDK** 与已安装的《杀戮尖塔 2》（`v0.115.0`）。

```powershell
# 构建 Mod（严格不写入游戏目录）
dotnet build mod/SpireJukebox.csproj -c Release -p:Sts2Path="<path-to-Slay-the-Spire-2>"

# 运行 25 项核心与回归测试
dotnet run --project tests/SpireJukebox.Tests/SpireJukebox.Tests.csproj -c Release

# 审计编译产物 PE AssemblyRefs
dotnet run --project tests/SpireJukebox.Tests/SpireJukebox.Tests.csproj -c Release -- `
  --audit-pe "<path-to-built-SpireJukebox.dll>"
```

架构设计与审查历程详见 [DEVELOP.md](DEVELOP.md)、[DEVLOG.md](DEVLOG.md) 与 [docs/BUILD-AND-AUDIT-REPORT.md](docs/BUILD-AND-AUDIT-REPORT.md)。
