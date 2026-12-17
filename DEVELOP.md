# DEVELOP.md — SpireJukebox 架构与契约

## 1. 设计目标与边界
- **零外部 Mod 依赖**：`SpireJukebox.json` 声明 `"dependencies": []`，PE `AssemblyRefs` 严格仅含 `0Harmony`、`GodotSharp`、`sts2` 与 `.NET 9` BCL（`SpireJukebox.Tests.exe --audit-pe` 门禁校验）；对 `BaseLib.Audio.ModAudio` 采用纯运行时反射兼容。
- **零玩法改动 & 零存档污染**：`affects_gameplay: false`；本地静音原声仅通过 `NAudioManager.SetBgmVol` 作用到 FMOD 实例，永不修改 `SaveManager.Instance.SettingsSave.VolumeBgm`。
- **构建输出隔离**：`mod/Directory.Build.props` 钉死输出与中间目录，`.csproj` 无任何自动写入游戏目录目标。

## 2. 分层架构
- **`mod/Code/Core/`（纯 C#，零 Godot/StS2 依赖，直供 `.NET 9` 单测）**：
  - `AudioTagReader.cs`：可寻址流式标签解析器（ID3v2.2/2.3/2.4、ID3v1、Ogg Vorbis/Opus、FLAC、WAV RIFF INFO），`Seek` 跳过大块 `data`/`PICTURE`/`APIC` 与 `>64 KB` Vorbis 封面，含严格 synchsafe 校验、UTF-16 偶字节对齐与零依赖 Win32 `MultiByteToWideChar(936)` GBK 中文回退。
  - `GameTrackCatalog.cs`：实测 `v0.115.0` `sts2.dll` 全部 23 条 `event:/music/...` 中英曲名映射 + 路径美化与中间省略截断 + GalGame 浮窗格式化。
  - `JukeboxConfigStore.cs`：路径斜杠/大小写归一化、`0.0~1.5` 音量裁剪、锁内唯一临时文件原子落盘与坏 JSON 自恢复。
  - `AsciiPathBridge.cs`：同盘优先创建版本化纯 ASCII NTFS 硬链接（0 字节拷贝、绝不改动只读源文件属性）；跨盘使用单槽临时副本并在释放/退出时清理，仅清除副本 `ReadOnly` 属性；绝不写入模组/Steam 目录；返回前复检 `IsPureAscii`。
  - `JukeboxController.cs`：游戏原声/本地歌单双模切换、实时钩子音量同步、`< 1.5s × 3` 损坏音频自动切歌熔断、随机历史与循环模式状态机。
- **`mod/Code/Audio/` & `mod/Code/Patches/`**：
  - `LocalAudioEngine.cs`：主引擎 `FmodServer`（`load_file_as_music` + `create_sound_instance`，立即赋值句柄防异常泄漏，切歌/播完同步释放）；回退引擎 Godot 4.5 `AudioStreamPlayer`（96 MB 读入上限；因宿主 `"Master"` 总线已乘 `VolumeMaster`，回退路径仅乘 `bgm * trackMult` 防双倍衰减）。
  - `GameAudioBridge.cs` & `AudioMonitorPatches.cs`：Hook `NAudioManager`（含 `[ThreadStatic]` 重入保护与 `__runOriginal` 守卫）、`NRunMusicController`（含 `UpdateTrack`/`UpdateCustomTrack`）及反射 Hook `BaseLib.Audio.ModAudio`（含 `UpdateVolumes` Postfix）。
- **`mod/Code/UI/`**：
  - `VinylIconFactory.cs`（2× 超采样抗锯齿程序化唱机/黑胶/唱臂 `ImageTexture`）、`NowPlayingToast.cs`（`GetGlobalRect().HasPoint` 悬停防误淡出）、`JukeboxPanel.cs`（缓存复用 `StyleBoxFlat`、防抖持久化）、`JukeboxOverlay.cs`（`CanvasLayer Layer = 95`，视口动态高度约束与无偏移债拖动）。
