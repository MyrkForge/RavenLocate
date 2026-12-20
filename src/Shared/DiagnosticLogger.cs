using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace ValheimModShared
{
    /// <summary>
    /// Reusable, minimal-dependency diagnostic logger for BepInEx 5 mods.
    /// Wraps BepInEx's ManualLogSource and optionally mirrors structured lines
    /// to a dedicated file under BepInEx/config/&lt;ModFolder&gt;/.
    /// </summary>
    public sealed class DiagnosticLogger : IDisposable
    {
        private readonly ManualLogSource _logSource;
        private readonly ConfigEntry<bool> _debugEnabled;
        private readonly ConfigEntry<bool> _fileLoggingEnabled;
        private readonly string _logFilePath;
        private readonly object _fileLock = new object();
        private bool _disposed;

        /// <summary>
        /// Full path to the optional diagnostic log file on disk.
        /// </summary>
        public string LogFilePath => _logFilePath;

        /// <summary>
        /// True when verbose debug logging is enabled via BepInEx config.
        /// </summary>
        public bool IsDebugEnabled => _debugEnabled.Value;

        public DiagnosticLogger(
            ManualLogSource logSource,
            string modFolderName,
            string logFileName,
            ConfigEntry<bool> debugEnabled,
            ConfigEntry<bool> fileLoggingEnabled)
        {
            _logSource = logSource ?? throw new ArgumentNullException(nameof(logSource));
            _debugEnabled = debugEnabled ?? throw new ArgumentNullException(nameof(debugEnabled));
            _fileLoggingEnabled = fileLoggingEnabled ?? throw new ArgumentNullException(nameof(fileLoggingEnabled));

            // Keep all mod config & diagnostic artifacts neatly inside BepInEx/config/<ModFolderName>/
            string modConfigDir = Path.Combine(Paths.ConfigPath, modFolderName);
            _logFilePath = Path.Combine(modConfigDir, logFileName);

            _debugEnabled.SettingChanged += OnLoggingConfigChanged;
            _fileLoggingEnabled.SettingChanged += OnLoggingConfigChanged;

            if (_fileLoggingEnabled.Value)
            {
                WriteSessionHeader();
            }
        }

        public void Info(string message)
        {
            _logSource.LogInfo(message);
            WriteFileLine("INFO", message);
        }

        public void Warn(string message)
        {
            _logSource.LogWarning(message);
            WriteFileLine("WARN", message);
        }

        public void Error(string message, Exception? ex = null)
        {
            string formatted = ex == null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";
            _logSource.LogError(formatted);
            WriteFileLine("ERROR", formatted);
        }

        /// <summary>
        /// Emits a debug line only when the mod's DebugLogging config toggle is true.
        /// Routed through LogInfo with a [DEBUG] tag so it remains visible even when
        /// BepInEx.cfg leaves global Debug-level logging disabled.
        /// </summary>
        public void Debug(string message)
        {
            if (!_debugEnabled.Value)
            {
                return;
            }

            _logSource.LogInfo($"[DEBUG] {message}");
            WriteFileLine("DEBUG", message);
        }

        private void OnLoggingConfigChanged(object? sender, EventArgs e)
        {
            string status = $"Logging config updated: DebugLogging={_debugEnabled.Value}, WriteDebugLogFile={_fileLoggingEnabled.Value}";
            _logSource.LogInfo(status);

            if (_fileLoggingEnabled.Value)
            {
                WriteFileLine("INFO", status);
            }
        }

        private void WriteSessionHeader()
        {
            WriteFileLine("INFO", $"========== Session started ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==========");
        }

        private void WriteFileLine(string level, string message)
        {
            if (!_fileLoggingEnabled.Value)
            {
                return;
            }

            string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";

            lock (_fileLock)
            {
                try
                {
                    string? directory = Path.GetDirectoryName(_logFilePath);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    File.AppendAllText(_logFilePath, line, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    // Never allow file I/O issues to interrupt Valheim's frame loop.
                    _logSource.LogWarning($"Failed writing diagnostic log file '{_logFilePath}': {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _debugEnabled.SettingChanged -= OnLoggingConfigChanged;
            _fileLoggingEnabled.SettingChanged -= OnLoggingConfigChanged;
            _disposed = true;
        }
    }
}
