using BepInEx;
using HarmonyLib;
using RavenLocate.Config;
using RavenLocate.Tracking;
using RavenLocate.UI;
using ValheimModShared;

namespace RavenLocate
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "myrkforge.ravenlocate";
        public const string PluginName = "RavenLocate";
        public const string PluginVersion = "0.1.0";

        private Harmony? _harmony;
        private DiagnosticLogger? _logger;
        private ConfigFileReloader? _configReloader;
        private LocateConfig? _config;
        private DungeonVisitTracker? _dungeonVisits;
        private LocateDiscoveryTracker? _discovery;
        private LocatePinController? _pinController;
        private RavenLocateMenuTab? _menuTab;

        private void Awake()
        {
            _config = new LocateConfig(Config);

            _logger = new DiagnosticLogger(
                Logger,
                modFolderName: PluginName,
                logFileName: "ravenlocate-debug.log",
                debugEnabled: _config.DebugLogging,
                fileLoggingEnabled: _config.WriteDebugLogFile);

            _config.AttachLogger(_logger);
            _configReloader = new ConfigFileReloader(Config, _logger);

            _dungeonVisits = new DungeonVisitTracker(_logger);
            _discovery = new LocateDiscoveryTracker(_config, _logger);
            _pinController = new LocatePinController(_config, _discovery, _dungeonVisits, _logger);

            _menuTab = new RavenLocateMenuTab(_config, _discovery, _logger);

            _harmony = new Harmony(PluginGuid);
            LocateDiscoveryTracker.ApplySafePatches(_harmony, _logger);

            _logger.Info($"{PluginName} v{PluginVersion} ({PluginGuid}) initialized. Range={_config.ScanRangeMeters.Value}m");
        }

        private void Update()
        {
            _configReloader?.Tick();

            if (_config == null || !_config.Enabled.Value)
            {
                _pinController?.ClearAllPins();
                return;
            }

            Player? localPlayer = Player.m_localPlayer;
            ZNet? znet = ZNet.instance;
            if (localPlayer != null && znet != null)
            {
                _dungeonVisits?.Tick(localPlayer, znet.GetWorldUID());
            }

            _pinController?.Tick();
        }

        private void OnDestroy()
        {
            _menuTab?.Dispose();
            _menuTab = null;

            _pinController?.Dispose();
            _pinController = null;

            _discovery?.Dispose();
            _discovery = null;

            _dungeonVisits?.SaveNow();
            _dungeonVisits = null;

            _harmony?.UnpatchSelf();
            _harmony = null;

            NativeIconResolver.ClearCache();
            PinIconFallback.Dispose();

            _logger?.Info($"{PluginName} shutting down.");
            _logger?.Dispose();
            _logger = null;
            _configReloader = null;
        }
    }
}
