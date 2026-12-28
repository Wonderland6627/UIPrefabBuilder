using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Indey.UIPrefabBuilder.Logging
{
    public enum LogLevel { Info, Warning, Error }

    [Serializable]
    public class LogEntry
    {
        public DateTime Timestamp;
        public LogLevel Level;
        public string Message;
        public string TimeLabel;
    }

    public static class ConsoleLogger
    {
        private static readonly List<LogEntry> _entries = new List<LogEntry>();
        private static readonly object _lock = new object();
        private static string _logFilePath;
        private static string _baseDirectory;
        private static string _currentSessionId;
        private static string _sessionStem;
        private static bool _initialized;

        public static string BaseDirectory => _baseDirectory;

        /// <summary>File stem shared by Sessions, Logs, and Attachments for the active chat.</summary>
        public static string SessionStem => _sessionStem;

        public static IReadOnlyList<LogEntry> Entries
        {
            get { lock (_lock) return _entries; }
        }

        public static event Action<LogEntry> OnLogAdded;

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            var projectRoot = ResolveProjectRoot();
            _baseDirectory = ResolveProjectDataDirectory(projectRoot);
            Directory.CreateDirectory(Path.Combine(_baseDirectory, "Sessions"));
            EnsureProjectPathMarker(projectRoot);

            LogVolatile($"Logger initialized. BaseDir: {_baseDirectory}");
        }

        public static string ResolveProjectDataDirectory(string projectRoot = null)
        {
            projectRoot = string.IsNullOrEmpty(projectRoot) ? ResolveProjectRoot() : Path.GetFullPath(projectRoot);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(appData))
                appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var projectKey = BuildProjectKey(projectRoot);
            return Path.Combine(appData, "UIPrefabBuilder", "Projects", projectKey);
        }

        public static void EnsureProjectPathMarker(string projectRoot = null)
        {
            if (string.IsNullOrEmpty(_baseDirectory)) return;
            try
            {
                projectRoot = string.IsNullOrEmpty(projectRoot) ? ResolveProjectRoot() : Path.GetFullPath(projectRoot);
                if (string.IsNullOrEmpty(projectRoot)) return;
                Directory.CreateDirectory(_baseDirectory);
                var markerPath = Path.Combine(_baseDirectory, "ProjectPath.txt");
                if (File.Exists(markerPath))
                {
                    var existing = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
                    if (string.Equals(existing, projectRoot, StringComparison.Ordinal))
                        return;
                }
                File.WriteAllText(markerPath, projectRoot + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static void SetSession(string sessionId, string storageName = null)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            if (string.IsNullOrEmpty(_baseDirectory))
                Initialize();
            else
                EnsureProjectPathMarker();

            var stem = string.IsNullOrEmpty(storageName) ? sessionId : storageName;
            var newPath = Path.Combine(_baseDirectory, "Sessions", stem, "session.log");
            bool same = string.Equals(_currentSessionId, sessionId, StringComparison.Ordinal)
                && string.Equals(_logFilePath, newPath, StringComparison.OrdinalIgnoreCase);
            _currentSessionId = sessionId;
            _sessionStem = stem;
            Directory.CreateDirectory(Path.GetDirectoryName(newPath));
            _logFilePath = newPath;
            if (!same)
                LogVolatile($"--- Session started: {sessionId} ({stem}) ---");
        }

        /// <summary>
        /// Point later file writes at Sessions/{storageName}/session.log without creating the file.
        /// </summary>
        public static void RetargetLog(string storageName)
        {
            if (string.IsNullOrEmpty(storageName) || string.IsNullOrEmpty(_baseDirectory)) return;
            var sessionDir = Path.Combine(_baseDirectory, "Sessions", storageName);
            Directory.CreateDirectory(sessionDir);
            _logFilePath = Path.Combine(sessionDir, "session.log");
            _sessionStem = storageName;
        }

        public static void Log(string message) => AddEntry(LogLevel.Info, message);

        /// <summary>
        /// Visible in the console panel, but not written to the session log file.
        /// Window startup uses this so merely opening the window does not create a chat log.
        /// </summary>
        public static void LogVolatile(string message) => AddEntry(LogLevel.Info, message, false);
        public static void Warning(string message) => AddEntry(LogLevel.Warning, message);
        public static void Error(string message) => AddEntry(LogLevel.Error, message);

        public static void LogBlock(string tag, string content)
        {
            if (string.IsNullOrEmpty(content)) return;
            var lines = content.Split('\n');
            var header = lines.Length > 1 ? $"[{tag}] ({lines.Length} lines, {content.Length} chars)" : $"[{tag}] {content}";
            AddEntry(LogLevel.Info, header);
            WriteRawToFile($"--- {tag} START ---\n{content}\n--- {tag} END ---");
        }

        /// <summary>
        /// Writes the complete tool arguments and result to the log file.
        /// The console panel keeps a short index line so a large payload does not have to be drawn.
        /// </summary>
        public static void LogToolCall(string toolName, string args, string result, string taskId, string stepId, string messageId, string toolCallId)
        {
            AddEntry(LogLevel.Info,
                $"[Tool] {toolName} task={taskId} step={stepId} message={messageId} tool={toolCallId} args={args?.Length ?? 0}c result={result?.Length ?? 0}c");
            WriteRawToFile(
                "--- TOOL " + toolName + " task=" + taskId + " step=" + stepId + " message=" + messageId + " tool=" + toolCallId + " START ---\n"
                + "ARGUMENTS\n" + (args ?? "") + "\nRESULT\n" + (result ?? "")
                + "\n--- TOOL " + toolName + " END ---");
        }

        public static void LogAudit(string kind, string taskId, string stepId, string messageId, string toolCallId, string body)
        {
            if (string.IsNullOrEmpty(body)) return;
            AddEntry(LogLevel.Info,
                $"[Audit] {kind} task={taskId} step={stepId} message={messageId} tool={toolCallId} ({body.Length} chars)");
            WriteRawToFile(
                "--- AUDIT " + kind + " task=" + taskId + " step=" + stepId + " message=" + messageId + " tool=" + toolCallId + " START ---\n"
                + body
                + "\n--- AUDIT " + kind + " END ---");
        }

        public static void Clear()
        {
            lock (_lock) _entries.Clear();
        }

        public static void OpenLogDirectory()
        {
            var dir = !string.IsNullOrEmpty(_sessionStem)
                ? Path.Combine(_baseDirectory ?? "", "Sessions", _sessionStem)
                : Path.Combine(_baseDirectory ?? "", "Sessions");
            if (!Directory.Exists(dir))
            {
                dir = Path.Combine(_baseDirectory ?? "", "Sessions");
                if (!Directory.Exists(dir))
                    dir = _baseDirectory;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            }
#if UNITY_EDITOR_WIN
            System.Diagnostics.Process.Start("explorer.exe", dir.Replace('/', '\\'));
#elif UNITY_EDITOR_OSX
            System.Diagnostics.Process.Start("open", dir);
#else
            System.Diagnostics.Process.Start("xdg-open", dir);
#endif
        }

        private static string ResolveProjectRoot()
        {
            var dir = Path.GetDirectoryName(Application.dataPath);
            return string.IsNullOrEmpty(dir) ? "" : Path.GetFullPath(dir);
        }

        private static string BuildProjectKey(string projectRoot)
        {
            var rawPackage = Application.identifier;
            if (string.IsNullOrWhiteSpace(rawPackage))
                rawPackage = Path.GetFileName(projectRoot?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? "");
            var safePackage = SanitizeSegment(rawPackage);
            if (string.IsNullOrEmpty(safePackage)) safePackage = "unity_project";
            var normalizedPath = (projectRoot ?? "").Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
            var hash = ComputeShortHash(normalizedPath);
            return safePackage + "_" + hash;
        }

        private static string SanitizeSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(value.Length);
            foreach (var c in value.Trim())
            {
                if (char.IsWhiteSpace(c) || c == '/' || c == '\\' || Array.IndexOf(invalid, c) >= 0)
                    sb.Append('_');
                else
                    sb.Append(c);
            }
            var result = sb.ToString().Trim('_', '.');
            return result.Length > 64 ? result.Substring(0, 64).Trim('_', '.') : result;
        }

        private static string ComputeShortHash(string input)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4; i++)
                    sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void AddEntry(LogLevel level, string message, bool persist = true)
        {
            if (string.IsNullOrEmpty(message)) return;

            var now = DateTime.Now;
            var entry = new LogEntry
            {
                Timestamp = now,
                Level = level,
                Message = message,
                TimeLabel = now.ToString("HH:mm:ss.ff")
            };

            lock (_lock)
            {
                _entries.Add(entry);
                if (_entries.Count > 2000)
                    _entries.RemoveRange(0, _entries.Count - 1500);
            }

            if (persist)
                WriteToFile(entry);
            OnLogAdded?.Invoke(entry);
        }

        private static void WriteToFile(LogEntry entry)
        {
            if (string.IsNullOrEmpty(_logFilePath)) return;
            try
            {
                var line = $"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Level.ToString().ToUpperInvariant()}] {entry.Message}";
                File.AppendAllText(_logFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private static void WriteRawToFile(string text)
        {
            if (string.IsNullOrEmpty(_logFilePath)) return;
            try
            {
                File.AppendAllText(_logFilePath, text + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
