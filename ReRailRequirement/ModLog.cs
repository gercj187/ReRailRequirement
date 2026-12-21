using System;
using System.IO;
using UnityEngine;

namespace ReRailRequirement
{
    /// <summary>
    /// Logging nach den Grundregeln:
    /// - Info nur mit "Debug-Logs" (Standard: an); Warnungen/Fehler immer
    /// - "Eigene Logdatei" (Standard: an): alles zusätzlich nach ...\AppData\LocalLow\Altfuture\Derail Valley\ReRailRequirement.log,
    ///   die Datei der vorherigen Runde bleibt als ReRailRequirement-prev.log erhalten
    /// - alles steht weiterhin auch in der Player.log
    /// - nur Ereignisse und Zustandswechsel loggen, nie pro Frame
    /// Öffentlich, damit auch ReRailRequirement.Multiplayer.dll darüber loggt.
    /// </summary>
    public static class ModLog
    {
        private const string FileName = "ReRailRequirement";
        private static StreamWriter _writer;
        private static bool _rotated;

        private static bool Debug => Main.Local == null || Main.Local.DebugLog;
        private static bool OwnFile => Main.Local == null || Main.Local.OwnLogFile;

        public static void Info(string msg)
        {
            if (!Debug) return;
            Main.Mod?.Logger.Log(msg);
            ToFile("INFO", msg);
        }

        public static void Warn(string msg)
        {
            Main.Mod?.Logger.Warning(msg);
            ToFile("WARN", msg);
        }

        public static void Error(string msg, Exception ex = null)
        {
            string text = ex == null ? msg : $"{msg}: {ex}";
            Main.Mod?.Logger.Error(text);
            ToFile("ERROR", text);
        }

        /// <summary>Beim Spielstart einmal aufrufen: alte Logdatei → -prev.log.</summary>
        internal static void Rotate()
        {
            if (_rotated) return;
            _rotated = true;
            try
            {
                string dir = Application.persistentDataPath;
                string path = Path.Combine(dir, FileName + ".log");
                string prev = Path.Combine(dir, FileName + "-prev.log");
                if (File.Exists(path))
                {
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(path, prev);
                }
            }
            catch
            {
                // Logdatei nicht verfügbar – Player.log reicht
            }
        }

        private static void ToFile(string level, string msg)
        {
            if (!OwnFile) return;
            try
            {
                if (_writer == null)
                {
                    Rotate();
                    string path = Path.Combine(Application.persistentDataPath, FileName + ".log");
                    _writer = new StreamWriter(path, true, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                }
                _writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {msg}");
            }
            catch
            {
                // Logdatei nicht verfügbar – Player.log reicht
            }
        }

        public static void Close()
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }
}
