# SpireJukebox（尖塔唱片机）v1.0.1 复盘修复、构建与依赖审计报告

- **Author Model**: Gemini 4 (subagent)
- **Date**: 2026-12-17
- **Project Root**: `G:\omp works\Sts\sts2-jukebox\`
- **Build Root**: `G:\omp works\.tmp\spirejukebox-build\`
- **Target Game API**: Slay the Spire 2 `v0.115.0` (`G:\steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64\{sts2.dll,0Harmony.dll}`, read-only)

## 1. 本轮金鱼盲审修复项核销（1 Blocker + 4 Major + 9 Minor）`[C]`

| 编号 | 问题与根因 | 落地修复 |
|---|---|---|
| **B1** | `AsciiPathBridge` 回退写模组/Steam 目录、跨卷副本堆积、只读文件二次桥接崩 | 彻底移除 `modAsciiCandidate`；同卷优先 `hl_<hash(path\|len\|mtime)>` NTFS 零拷贝硬链接（绝不改源只读属性），跨卷改单槽 `cp_<hash>` 副本并在 `File.Copy` 后与删除前清除 `ReadOnly`、`ReleaseFmodSound`/`Dispose` 自动清理；返回前复检 `IsPureAscii`，非纯 ASCII 干净返回 `null` 回退 Godot |
| **M1** | 坏文件 0.65s 死循环刷盘、FMOD 句柄泄漏、Godot 回退双倍 Master、无上限 `ReadAllBytes` | 校验 `load_file_as_music` 返回有效 `GodotObject`；`soundObj` 立即赋 `_fmodSound` 保证异常必释；`PollTrackEnded()` 立即清理 FMOD/Godot 句柄与流；`JukeboxController` 增加 `<1.5s` 连续 3 次短时结束自动切歌熔断；`ILocalAudioBackend` 拆传 `(masterVol, bgmVol, trackMult)`（FMOD 乘三者，Godot `"Master"` 总线仅乘 `bgm * trackMult`）；`ReadCappedBytes` 设 96 MB 上限 |
| **M2** | 实时钩子读旧 `SettingsSave`、BaseLib `UpdateVolumes` 覆盖静音、停曲残留倍率 | `ComputeEffectiveGameBgmVolumeForHook` / `OnMasterVolumeChanged` 直传实时值至本地后端与 `MuteOrScaleModAudio`；反射追加 Postfix `BaseLib.Audio.ModAudio.UpdateVolumes` 并读取 `_activeMusic` 直接按 `rawBgm * trackMult` 重算 `VolumeDb`；`OnGameTrackStopped()` 立即复位 FMOD BGM 倍率回 100% |
| **M3** | 512 KB 前缀截断藏在封面/`data` 后的标签、Vorbis 超大评论 `break`、ID3v2 边界、GBK 乱码 | WAV/FLAC/ID3v2 改为流式 `Seek` 跳过大块 `data`/`PICTURE`/`APIC`；Vorbis 超大评论（`>64KB` 如 `METADATA_BLOCK_PICTURE`）改为 `pos += len; continue`；补齐 ID3v2.2 `0x40` 压缩拒绝、v2.3 `long` 扩展头、压缩/加密/分组帧跳过、严格 `ReadSynchsafeInt32`；通过零依赖 `kernel32!MultiByteToWideChar(936, MB_ERR_INVALID_CHARS)`（`CharSet.Unicode`）实现 `UTF-8 -> GBK -> Latin1` 回退及 UTF-16 偶字节截齐与 `\uFEFF` 清理 |
| **M4** | 浮窗子控件触发父 `MouseExited` 淡出、低分辨率面板溢屏与边缘隐形偏移债、跨模式徽章错配 | `NowPlayingToast` 改为 `Visible && GetGlobalRect().HasPoint(GetViewport().GetMousePosition())`；`LayoutAll()` 按视口动态约束面板高度并写回 clamped 偏移且拖动顶边实时重锚；`RefreshNowPlayingCard` 依 `active.SourceKind` + `IsLocalAudioActive` 决定徽章 |
| **Minor** | 9 项工程卫生与稳健性细节 | `JukeboxOverlay` 回调先验 `IsInstanceValid && IsInsideTree`；`JukeboxPanel` 清空前 `RemoveChild`、复用 3 个 `StyleBoxFlat`、键盘滑条防抖延迟落盘；`ScanLocalFolders` 改 `EnumerationOptions(IgnoreInaccessible=true)`；`PlayLocalIndex` 成功后才提交索引/历史/落盘；`NAudioPlayMusicPatch` 加 `bool __runOriginal` 并补挂 `NRunMusicController.UpdateTrack`/`UpdateCustomTrack`；`JukeboxConfigStore.Save` 加锁+唯一 `.tmp`；`GameAudioBridge` 懒校验 `FmodServer.check_event_path` 安全回退 |

## 2. 交付产物与新校验哈希 `[C]`

| 文件 | 大小 | SHA-256 |
|---|---:|---|
| `G:\omp works\Sts\sts2-jukebox\dist\SpireJukebox\SpireJukebox.dll` | 151,040 bytes | `9cbd8db220152de7055b6a06d7669a50c76e3bcc9486b013ee6c17ea9639f334` |
| `G:\omp works\Sts\sts2-jukebox\dist\SpireJukebox\SpireJukebox.json` | 620 bytes | `v1.0.1`, `dependencies: []`, `has_pck: false`, `has_dll: true`, `affects_gameplay: false` |
| `G:\omp works\Sts\sts2-jukebox\dist\SpireJukebox\README.md` | 3,532 bytes | 安装与功能说明 |

## 3. PE `AssemblyRefs` 审计 `[C]`

最终 `dist\SpireJukebox\SpireJukebox.dll` 共 11 项引用，零 `BaseLib` / 零 `CodePages` / 零外部 Mod 依赖，与 `dependencies: []` 一致：
- `0Harmony (v2.4.2.0)`、`GodotSharp (v4.5.1.0)`、`sts2 (v0.1.0.0)`
- `System.Collections`、`System.Linq`、`System.Memory`、`System.Runtime`、`System.Security.Cryptography`、`System.Text.Encoding.Extensions`、`System.Text.Json`、`System.Threading`（均为 `v9.0.0.0`）

## 4. 构建与 25 项单元测试/回归测试结果 `[C]`

- `dotnet build mod/SpireJukebox.csproj -c Release -m:2` -> **Exit 0, 0 warnings, 0 errors**
- `dotnet build tests/SpireJukebox.Tests/SpireJukebox.Tests.csproj -c Release -m:2` -> **Exit 0, 0 warnings, 0 errors**
- `SpireJukebox.Tests.exe` -> **Exit 0, 25 passed, 0 failed**（含全部 B1/M1/M2/M3/Minor 回归用例）
- `SpireJukebox.Tests.exe --audit-pe dist/SpireJukebox/SpireJukebox.dll` -> **Exit 0, PASS**
- 源码目录残留 `bin`/`obj`/`.godot`：**0**

## 5. 待实机验证项 `[U]`

1. 1080p/720p/高分屏下的左下角黑胶旋转/唱臂落针动画、四角切换与顶边拖动无偏移债、浮窗悬停在路径文字上不提前淡出。
2. 主菜单与局内（探索/Boss/战后恢复/乐段切换）Bgm 捕获取消双触发与停曲 100% 复位。
3. 含中文路径及只读属性的 `.mp3`/`.ogg`/`.wav`/`.flac` 在实机 `FmodServer` 与 Godot 回退引擎下音量一致（无双倍 Master 衰减）、跨卷单槽清理与短时熔断。
4. 与 `BaseLib` 共存时拖动系统音量滑条确认 `BaseLib.Audio.ModAudio.UpdateVolumes` 不冲掉静音/单曲倍率，且 `SettingsSave.VolumeBgm` 存档零污染。
