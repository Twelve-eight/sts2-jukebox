# DEVLOG.md — SpireJukebox 变更日志

## 2026-12-18 — v1.1.0 24 首官方原名目录、全 12 首领分阶段追踪、跨源收藏与安全外链

- **官方 24 首 `v0.115.0` 原声目录与中文触发场景**：完整收录 `Main Menu`、`Game Over`、四幕 8 首常规层、全 12 首领专属曲、`Event — Wongos` 与 `Byrdlett Evolution`，保留未翻译官方英文原名并将 5 条旧版兼容路径转后台解析；新增中英文触发场景说明及首领中文名搜索。
- **全 12 首领与常规层动态分阶段追踪**：实时捕获全部 12 位首领战斗阶段变奏、`Main Menu ↔ Timeline` 切换及常规层房间/精英二阶段变奏；将 `ringing`、`beckon`、`kaiser_crab_direction` 辅助参数与主阶段分离还原防重复弹浮窗，并隔离常规层 `Progress` 防止覆盖首领曲阶段。
- **跨源收藏夹 `★`、严格 `https://` 外链 `↗` 与损坏配置备份**：支持游戏原声、模组音乐与本地歌曲统一收藏（离线/卸载残留项保留显示以便取消收藏清理）；原版曲目默认跳转作曲家 Clark Aboud 官方 Bandcamp，支持 `config.json` `track_links` 自定义 `https://` 外链；坏配置自动备份 `.corrupt.YYYYMMDD-HHMMSS.bak`。
- **文档与发版准备 `[C]`**：补充 `BaseLib.Utils.FmodAudio.PlayMusic` 可选纯反射静音/调音兼容与 `ModAudio.PlaySound` 空返回守卫；同步 [README.md](README.md) 与分发版 `dist/SpireJukebox/README.md`，新增 Steam Workshop 首发 VDF/文案/封面并接入 `.tooling/workshop-push-all.ps1` 门禁。`dotnet build -c Release` 0 警告 0 错误，`SpireJukebox.Tests` **`27/27 PASS`**，`--audit-pe` 11 条引用（0 外部 Mod 依赖）。实机与第三方音乐 Mod 联调标记 `[U]`。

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
