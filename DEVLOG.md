# DEVLOG.md — SpireJukebox 变更日志

## 2026-12-17 — v1.0.0 初始构建与 v1.0.1 零锚定金鱼盲审收口

### v1.0.0 初始构建
- 对齐 live Slay the Spire 2 `v0.115.0` `sts2.dll` 完成 Loadout 风格常驻黑胶图标、23 首原版 FMOD 曲目中英映射、双引擎本地播放、GalGame 切歌浮窗与单曲独立音量持久化（`18/18` 单测通过，PE 11 条零外部 Mod 依赖）。

### v1.0.1 零锚定金鱼盲审（1 Blocker / 4 Major / 9 Minor）全量修复
- **B1**：彻底移除向模组/Steam 目录写缓存逻辑；`AsciiPathBridge` 改为同卷优先零拷贝版本化硬链接 + 跨卷单槽临时副本自动清理，仅对复制副本清 `ReadOnly` 属性（解决只读文件二次播崩与系统盘堆积）。
- **M1**：严格校验 `load_file_as_music` 返回并前置 `_fmodSound` 赋值防句柄泄漏；新增 `< 1.5s × 3` 坏流熔断；消除 Godot `"Master"` 总线回退双倍 Master 衰减；加 96 MB 读入保护上限。
- **M2**：系统音量滑条钩子直传实时值给本地后端与 BaseLib `ModAudio`；反射增挂 `BaseLib.Audio.ModAudio.UpdateVolumes` Postfix；停曲复位 FMOD BGM 倍率。
- **M3**：WAV/FLAC/ID3v2 改流式 `Seek` 跳过大块 `data`/`PICTURE`/`APIC`；Vorbis `>64 KB` 封面跳过不丢 `TITLE`；补零依赖 Win32 CP936 GBK 中文回退、严格 synchsafe 与 UTF-16 偶字节截齐。
- **M4 & Minor**：`NowPlayingToast` 改 `GetGlobalRect().HasPoint` 解决悬停路径行反触发淡出；面板按视口动态限高并消除拖边偏移债；修复跨模式徽章、`IsInstanceValid` 判序、`RemoveChild`、键盘滑条防抖落盘、`IgnoreInaccessible` 扫描、失败曲目不污染历史、`__runOriginal` 守卫、`UpdateTrack` 监听与锁内原子落盘。

### 终验结果 `[C]`
- `dotnet build mod/SpireJukebox.csproj -c Release`：0 警告，0 错误。
- `SpireJukebox.Tests.exe`：**25/25 PASS**；`--audit-pe`：11 条引用，0 外部 Mod 依赖。
- 实机视觉、中文 FMOD 流播与 BaseLib 联动标记 `[U]` 待实机验证。
