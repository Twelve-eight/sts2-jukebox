using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using SpireJukebox.Audio;
using SpireJukebox.Core;
using SpireJukebox.Patches;
using SpireJukebox.UI;

namespace SpireJukebox;

/// <summary>
/// Runtime bootstrap & singleton coordinator for SpireJukebox.
/// </summary>
internal static class SpireJukeboxRuntime
{
    public const string ModId = "SpireJukebox";
    public const string ModVersion = "1.1.0";

    private static readonly object InitGate = new();
    private static bool _initialized;
    private static Harmony? _harmony;

    internal static JukeboxConfigStore? ConfigStore { get; private set; }
    internal static LocalAudioEngine? LocalEngine { get; private set; }
    internal static GameAudioBridge? GameAudioBridge { get; private set; }
    internal static JukeboxController? Controller { get; private set; }
    internal static JukeboxOverlay? Overlay { get; private set; }

    internal static void Initialize()
    {
        lock (InitGate)
        {
            if (_initialized)
                return;
            _initialized = true;
        }

        try
        {
            string dataRoot = ResolveJukeboxDataDir();
            string defaultMusicDir = Path.Combine(dataRoot, "Music");
            string configPath = Path.Combine(dataRoot, "config.json");

            Directory.CreateDirectory(dataRoot);
            Directory.CreateDirectory(defaultMusicDir);

            // Never write caches inside mod/Steam install directories: only pass user_data cache dir if pure ASCII;
            // AsciiPathBridge handles same-volume 0-byte hard links and pure-ASCII TEMP/TMP fallback automatically.
            string userDataCacheCandidate = Path.Combine(dataRoot, "ascii_cache");
            string? preferredAsciiCache = AsciiPathBridge.ResolveAsciiCacheDirectory(userDataCacheCandidate);
            AsciiPathBridge.CleanupAllTempCopies(preferredAsciiCache);

            ConfigStore = new JukeboxConfigStore(configPath, msg => Log.Warn(msg));
            ConfigStore.Load(defaultMusicDir);
            ConfigStore.Save();

            LocalEngine = new LocalAudioEngine(preferredAsciiCache);
            GameAudioBridge = new GameAudioBridge();
            Controller = new JukeboxController(
                ConfigStore,
                LocalEngine,
                GameAudioBridge,
                isChineseProvider: JukeboxTheme.IsChineseRuntime,
                logInfo: msg => Log.Info(msg),
                logWarn: msg => Log.Warn(msg));

            int scanned = Controller.ScanLocalFolders();

            _harmony = new Harmony(ModId);
            AudioMonitorPatches.InstallAll(_harmony);
            GameLifecyclePatches.InstallAll(_harmony);

            if (NGame.Instance != null && GodotObject.IsInstanceValid(NGame.Instance) && NGame.Instance.IsInsideTree())
            {
                AttachOverlay(NGame.Instance);
            }

            Log.Info($"[SpireJukebox] v{ModVersion} initialized. DataDir='{dataRoot}', LocalTracks={scanned}");
        }
        catch (Exception ex)
        {
            Log.Error($"[SpireJukebox] Initialization failed: {ex}");
        }
    }

    internal static void AttachOverlay(NGame game)
    {
        if (game == null || !GodotObject.IsInstanceValid(game) || Controller == null || GameAudioBridge == null)
            return;

        if (Overlay != null && GodotObject.IsInstanceValid(Overlay))
            return;

        if (_harmony != null)
        {
            AudioMonitorPatches.TryInstallOptionalBaseLibHook(_harmony);
            AudioMonitorPatches.TryInstallOptionalBaseLibFmodAudioHook(_harmony);
        }

        try
        {
            var overlay = new JukeboxOverlay(Controller, GameAudioBridge);
            Overlay = overlay;
            LocalEngine?.AttachGodotHost(overlay);
            game.CallDeferred(Node.MethodName.AddChild, overlay);
            Log.Info("[SpireJukebox] JukeboxOverlay scheduled on NGame (CanvasLayer Layer=95).");
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] AttachOverlay failed: {ex.Message}");
        }
    }

    internal static void Shutdown()
    {
        try
        {
            LocalEngine?.Dispose();
            ConfigStore?.Save();
            Log.Info("[SpireJukebox] Shutdown complete.");
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] Shutdown error: {ex.Message}");
        }
    }

    private static string ResolveJukeboxDataDir()
    {
        try
        {
            string userData = Godot.OS.GetUserDataDir();
            if (!string.IsNullOrWhiteSpace(userData))
                return Path.Combine(userData, "SpireJukebox");
        }
        catch
        {
            // Fallback outside Godot runtime
        }

        return Path.Combine(AppContext.BaseDirectory, "SpireJukebox");
    }
}

[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public static void Initialize()
    {
        SpireJukeboxRuntime.Initialize();
    }
}
