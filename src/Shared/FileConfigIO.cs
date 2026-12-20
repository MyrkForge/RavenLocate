using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;

namespace ValheimModShared
{
    /// <summary>
    /// Reusable, zero-dependency file I/O and lightweight JSON helper for BepInEx net472 mods.
    /// Provides atomic file writes (temp-file + replace), safe filename sanitization,
    /// and a minimal RFC-8259 JSON parser/writer using InvariantCulture.
    /// </summary>
    public static class FileConfigIO
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static void EnsureDirectory(string directoryPath)
        {
            if (directoryPath == null || string.IsNullOrWhiteSpace(directoryPath))
            {
                return;
            }

            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }

        public static string SanitizeFileName(string? rawName, string fallback = "unknown")
        {
            if (rawName == null || string.IsNullOrWhiteSpace(rawName))
            {
                return fallback;
            }

            var sb = new StringBuilder(rawName.Length);
            foreach (char c in rawName.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }

            string result = sb.ToString().Trim('_');
            return result.Length > 0 ? result : fallback;
        }

        public static bool TryReadAllText(string filePath, out string content, out string? error)
        {
            content = string.Empty;
            error = null;

            if (!File.Exists(filePath))
            {
                return false;
            }

            try
            {
                content = File.ReadAllText(filePath, Utf8NoBom);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Migrates a legacy BepInEx .cfg file to the current ConfigFile path if the new
        /// file does not exist yet and one of the legacy filenames is present in BepInEx/config/.
        /// Call this in Awake() BEFORE Config.Bind(...) so BepInEx loads the migrated values.
        /// </summary>
        public static bool TryMigrateBepInExConfig(
            ConfigFile targetConfig,
            IEnumerable<string> legacyFileNames,
            out string? migratedFromPath,
            out string? error,
            bool backupLegacyFile = true)
        {
            migratedFromPath = null;
            error = null;

            if (targetConfig == null || legacyFileNames == null)
            {
                return false;
            }

            string targetPath = targetConfig.ConfigFilePath;
            if (File.Exists(targetPath))
            {
                return false;
            }

            string? configDir = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrEmpty(configDir) || !Directory.Exists(configDir))
            {
                return false;
            }

            foreach (string legacyName in legacyFileNames)
            {
                if (string.IsNullOrWhiteSpace(legacyName))
                {
                    continue;
                }

                string candidatePath = Path.Combine(configDir, legacyName.Trim());
                if (string.Equals(candidatePath, targetPath, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(candidatePath))
                {
                    continue;
                }

                try
                {
                    File.Copy(candidatePath, targetPath, overwrite: false);
                    targetConfig.Reload();

                    if (backupLegacyFile)
                    {
                        string backupPath = candidatePath + ".migrated.bak";
                        if (!File.Exists(backupPath))
                        {
                            File.Move(candidatePath, backupPath);
                        }
                    }

                    migratedFromPath = candidatePath;
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }

            return false;
        }

        public static bool TryWriteAllTextAtomic(string filePath, string content, out string? error)
        {
            error = null;
            string tempPath = filePath + ".tmp";

            try
            {
                string? directory = Path.GetDirectoryName(filePath);
                if (directory != null)
                {
                    EnsureDirectory(directory);
                }

                File.WriteAllText(tempPath, content, Utf8NoBom);

                if (File.Exists(filePath))
                {
                    try
                    {
                        File.Replace(tempPath, filePath, destinationBackupFileName: null);
                    }
                    catch
                    {
                        File.Copy(tempPath, filePath, overwrite: true);
                        File.Delete(tempPath);
                    }
                }
                else
                {
                    File.Move(tempPath, filePath);
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                TryDeleteQuietly(tempPath);
                return false;
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore cleanup failures.
            }
        }

        public static object? ParseJson(string json)
        {
            var parser = new JsonParser(json ?? string.Empty);
            object? value = parser.ParseValue();
            parser.SkipWhitespace();

            if (!parser.IsAtEnd)
            {
                throw new FormatException($"Unexpected trailing character at position {parser.Position}.");
            }

            return value;
        }

        public static string ToPrettyJson(object? value)
        {
            var sb = new StringBuilder(256);
            WriteJsonValue(sb, value, indentLevel: 0);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void WriteJsonValue(StringBuilder sb, object? value, int indentLevel)
        {
            switch (value)
            {
                case null:
                    sb.Append("null");
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case string s:
                    WriteEscapedString(sb, s);
                    break;
                case int i:
                    sb.Append(i.ToString(CultureInfo.InvariantCulture));
                    break;
                case long l:
                    sb.Append(l.ToString(CultureInfo.InvariantCulture));
                    break;
                case float f:
                    sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("0.###", CultureInfo.InvariantCulture));
                    break;
                case double d:
                    sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("0.###", CultureInfo.InvariantCulture));
                    break;
                case IDictionary<string, object?> dict:
                    WriteJsonObject(sb, dict, indentLevel);
                    break;
                case IList<object?> list:
                    WriteJsonArray(sb, list, indentLevel);
                    break;
                default:
                    WriteEscapedString(sb, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                    break;
            }
        }

        private static void WriteJsonObject(StringBuilder sb, IDictionary<string, object?> dict, int indentLevel)
        {
            if (dict.Count == 0)
            {
                sb.Append("{}");
                return;
            }

            sb.Append("{\n");
            int index = 0;
            foreach (KeyValuePair<string, object?> kvp in dict)
            {
                AppendIndent(sb, indentLevel + 1);
                WriteEscapedString(sb, kvp.Key);
                sb.Append(": ");
                WriteJsonValue(sb, kvp.Value, indentLevel + 1);

                index++;
                if (index < dict.Count)
                {
                    sb.Append(',');
                }

                sb.Append('\n');
            }

            AppendIndent(sb, indentLevel);
            sb.Append('}');
        }

        private static void WriteJsonArray(StringBuilder sb, IList<object?> list, int indentLevel)
        {
            if (list.Count == 0)
            {
                sb.Append("[]");
                return;
            }

            sb.Append("[\n");
            for (int i = 0; i < list.Count; i++)
            {
                AppendIndent(sb, indentLevel + 1);
                WriteJsonValue(sb, list[i], indentLevel + 1);

                if (i < list.Count - 1)
                {
                    sb.Append(',');
                }

                sb.Append('\n');
            }

            AppendIndent(sb, indentLevel);
            sb.Append(']');
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level * 2; i++)
            {
                sb.Append(' ');
            }
        }

        private static void WriteEscapedString(StringBuilder sb, string text)
        {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class JsonParser
        {
            private readonly string _json;
            public int Position { get; private set; }
            public bool IsAtEnd => Position >= _json.Length;

            public JsonParser(string json)
            {
                _json = json;
            }

            public void SkipWhitespace()
            {
                while (Position < _json.Length && char.IsWhiteSpace(_json[Position]))
                {
                    Position++;
                }
            }

            public object? ParseValue()
            {
                SkipWhitespace();
                if (IsAtEnd)
                {
                    throw new FormatException("Unexpected end of JSON input.");
                }

                char c = _json[Position];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') return ParseLiteral("true", true);
                if (c == 'f') return ParseLiteral("false", false);
                if (c == 'n') return ParseLiteral("null", null);
                if (c == '-' || char.IsDigit(c)) return ParseNumber();

                throw new FormatException($"Unexpected character '{c}' at position {Position}.");
            }

            private Dictionary<string, object?> ParseObject()
            {
                var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                Position++;
                SkipWhitespace();

                if (!IsAtEnd && _json[Position] == '}')
                {
                    Position++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (IsAtEnd || _json[Position] != '"')
                    {
                        throw new FormatException($"Expected string key at position {Position}.");
                    }

                    string key = ParseString();
                    SkipWhitespace();

                    if (IsAtEnd || _json[Position] != ':')
                    {
                        throw new FormatException($"Expected ':' after key '{key}' at position {Position}.");
                    }

                    Position++;
                    dict[key] = ParseValue();

                    SkipWhitespace();
                    if (IsAtEnd)
                    {
                        throw new FormatException("Unterminated JSON object.");
                    }

                    char sep = _json[Position];
                    if (sep == '}')
                    {
                        Position++;
                        return dict;
                    }

                    if (sep != ',')
                    {
                        throw new FormatException($"Expected ',' or '}}' at position {Position}.");
                    }

                    Position++;
                }
            }

            private List<object?> ParseArray()
            {
                var list = new List<object?>();
                Position++;
                SkipWhitespace();

                if (!IsAtEnd && _json[Position] == ']')
                {
                    Position++;
                    return list;
                }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();

                    if (IsAtEnd)
                    {
                        throw new FormatException("Unterminated JSON array.");
                    }

                    char sep = _json[Position];
                    if (sep == ']')
                    {
                        Position++;
                        return list;
                    }

                    if (sep != ',')
                    {
                        throw new FormatException($"Expected ',' or ']' at position {Position}.");
                    }

                    Position++;
                }
            }

            private string ParseString()
            {
                Position++;
                var sb = new StringBuilder();

                while (!IsAtEnd)
                {
                    char c = _json[Position++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c == '\\')
                    {
                        if (IsAtEnd)
                        {
                            throw new FormatException("Unterminated escape sequence in JSON string.");
                        }

                        char esc = _json[Position++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (Position + 4 > _json.Length)
                                {
                                    throw new FormatException("Incomplete \\u escape in JSON string.");
                                }

                                string hex = _json.Substring(Position, 4);
                                Position += 4;
                                sb.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                break;
                            default:
                                throw new FormatException($"Invalid escape character '\\{esc}' at position {Position - 1}.");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                throw new FormatException("Unterminated JSON string.");
            }

            private object? ParseLiteral(string expected, object? result)
            {
                if (Position + expected.Length > _json.Length ||
                    !string.Equals(_json.Substring(Position, expected.Length), expected, StringComparison.Ordinal))
                {
                    throw new FormatException($"Expected '{expected}' at position {Position}.");
                }

                Position += expected.Length;
                return result;
            }

            private double ParseNumber()
            {
                int start = Position;
                if (_json[Position] == '-')
                {
                    Position++;
                }

                while (!IsAtEnd && char.IsDigit(_json[Position])) Position++;

                if (!IsAtEnd && _json[Position] == '.')
                {
                    Position++;
                    while (!IsAtEnd && char.IsDigit(_json[Position])) Position++;
                }

                if (!IsAtEnd && (_json[Position] == 'e' || _json[Position] == 'E'))
                {
                    Position++;
                    if (!IsAtEnd && (_json[Position] == '+' || _json[Position] == '-')) Position++;
                    while (!IsAtEnd && char.IsDigit(_json[Position])) Position++;
                }

                string raw = _json.Substring(start, Position - start);
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    throw new FormatException($"Invalid number '{raw}' at position {start}.");
                }

                return value;
            }
        }
    }

    public sealed class ConfigFileReloader
    {
        private readonly ConfigFile _config;
        private readonly DiagnosticLogger? _logger;
        private readonly double _pollIntervalSeconds;
        private readonly double _debounceSeconds;

        private DateTime _nextPollUtc;
        private DateTime _lastKnownWriteUtc;
        private DateTime? _pendingWriteUtc;
        private DateTime _pendingDetectedUtc;

        public ConfigFileReloader(
            ConfigFile config,
            DiagnosticLogger? logger = null,
            double pollIntervalSeconds = 0.5,
            double debounceSeconds = 0.15)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger;
            _pollIntervalSeconds = Math.Max(0.1, pollIntervalSeconds);
            _debounceSeconds = Math.Max(0.05, debounceSeconds);

            _lastKnownWriteUtc = GetWriteTimeUtc(_config.ConfigFilePath);
            _nextPollUtc = DateTime.UtcNow.AddSeconds(_pollIntervalSeconds);
        }

        public void Tick()
        {
            DateTime now = DateTime.UtcNow;
            if (now < _nextPollUtc)
            {
                return;
            }

            _nextPollUtc = now.AddSeconds(_pollIntervalSeconds);
            DateTime currentWriteUtc = GetWriteTimeUtc(_config.ConfigFilePath);

            if (currentWriteUtc == DateTime.MinValue)
            {
                return;
            }

            if (currentWriteUtc != _lastKnownWriteUtc)
            {
                if (!_pendingWriteUtc.HasValue || _pendingWriteUtc.Value != currentWriteUtc)
                {
                    _pendingWriteUtc = currentWriteUtc;
                    _pendingDetectedUtc = now;
                    return;
                }

                if ((now - _pendingDetectedUtc).TotalSeconds < _debounceSeconds)
                {
                    return;
                }

                _lastKnownWriteUtc = currentWriteUtc;
                _pendingWriteUtc = null;

                try
                {
                    _config.Reload();
                    _logger?.Info($"[Config] External edit detected -> reloaded '{Path.GetFileName(_config.ConfigFilePath)}'.");
                }
                catch (Exception ex)
                {
                    _logger?.Warn($"[Config] Failed reloading '{_config.ConfigFilePath}': {ex.Message}");
                }
            }
        }

        public void SyncWriteTime()
        {
            _lastKnownWriteUtc = GetWriteTimeUtc(_config.ConfigFilePath);
            _pendingWriteUtc = null;
        }

        private static DateTime GetWriteTimeUtc(string filePath)
        {
            try
            {
                return File.Exists(filePath) ? File.GetLastWriteTimeUtc(filePath) : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }
    }
}
