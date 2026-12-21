using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using I2.Loc;
using Newtonsoft.Json.Linq;

namespace ReRailRequirement
{
    /// <summary>
    /// Übersetzungen aus lang\&lt;code&gt;.json im Mod-Ordner (UTF-8 ohne BOM, eine Datei pro Spielsprache).
    /// - Sprache = IMMER die Spielsprache, keine eigene Sprach-Einstellung
    /// - Dateien werden beim Start EINMAL gelesen, nichts steckt in der DLL
    /// - Sprachwechsel nur über das I2-Event OnLocalizeEvent (Spieler ändert die Sprache und speichert)
    /// - T() ist eine reine Dictionary-Abfrage – keine Spiel-API, keine Reflection, keine Allokation
    /// </summary>
    public static class Loc
    {
        private static readonly Dictionary<string, Dictionary<string, string>> Langs =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, string> _english = new Dictionary<string, string>();
        private static Dictionary<string, string> _current = new Dictionary<string, string>();
        private static bool _subscribed;

        /// <summary>Aktiver Sprachcode (Dateiname in lang\).</summary>
        public static string Code { get; private set; } = "";

        /// <summary>Feuert nur, wenn sich die Sprache wirklich geändert hat.</summary>
        public static event Action LanguageChanged;

        public static void Init(string modPath)
        {
            Langs.Clear();
            LoadFiles(modPath);
            _english = Langs.TryGetValue("en", out var en) ? en : new Dictionary<string, string>();
            if (_english.Count == 0) ModLog.Warn("lang\\en.json fehlt oder ist leer – es werden die Schlüssel angezeigt");
            Code = "";
            Refresh();

            if (!_subscribed)
            {
                LocalizationManager.OnLocalizeEvent += Refresh;
                _subscribed = true;
            }
        }

        public static void Shutdown()
        {
            if (_subscribed)
            {
                LocalizationManager.OnLocalizeEvent -= Refresh;
                _subscribed = false;
            }
        }

        /// <summary>Nur aus dem I2-Event (und einmal in Init) aufrufen – nie aus Update/OnGUI.</summary>
        public static void Refresh()
        {
            string code = ResolveCode();
            if (code == Code)
                return;                         // nichts geändert → nichts tun

            Code = code;
            _current = Langs.TryGetValue(code, out var dict) ? dict : _english;
            ModLog.Info("Language: " + code);
            try { LanguageChanged?.Invoke(); }
            catch (Exception ex) { ModLog.Error("LanguageChanged", ex); }
        }

        public static string T(string key)
        {
            if (_current.TryGetValue(key, out var text))
                return text;
            if (_english.TryGetValue(key, out var en))
                return en;
            return key;
        }

        public static string T(string key, params object[] args)
        {
            try { return string.Format(T(key), args); }
            catch (FormatException) { return T(key); }
        }

        // immer die Spielsprache – keine eigene Mod-Sprache
        private static string ResolveCode()
        {
            string game = "";
            try { game = LocalizationManager.CurrentLanguageCode ?? ""; }
            catch { /* I2 noch nicht bereit */ }

            return Map(game);
        }

        // Spiel-Sprachcode → Dateiname in lang\ (nur hier, nie in T())
        private static string Map(string game)
        {
            if (string.IsNullOrEmpty(game))
                return "en";
            string g = game.ToLowerInvariant().Replace('_', '-');
            if (g.StartsWith("zh"))
                return g.Contains("tw") || g.Contains("hk") || g.Contains("hant") ? "zh-TW" : "zh-CN";
            if (g.StartsWith("pt"))
                return g.Contains("br") ? "pt-BR" : "pt-PT";
            if (g.StartsWith("nb") || g.StartsWith("nn"))
                return Langs.ContainsKey("no") ? "no" : "en";
            string two = g.Length >= 2 ? g.Substring(0, 2) : g;
            return Langs.ContainsKey(two) ? two : "en";
        }

        private static void LoadFiles(string modPath)
        {
            string dir = Path.Combine(modPath ?? "", "lang");
            if (!Directory.Exists(dir))
            {
                ModLog.Warn("Ordner lang\\ fehlt – es werden die Schlüssel angezeigt");
                return;
            }

            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    string code = Path.GetFileNameWithoutExtension(file);
                    string json = File.ReadAllText(file, new UTF8Encoding(false)).TrimStart('\uFEFF');
                    var dict = new Dictionary<string, string>();
                    foreach (var p in JObject.Parse(json).Properties())
                        dict[p.Name] = p.Value.ToString();
                    Langs[code] = dict;
                }
                catch (Exception e)
                {
                    // kaputte Datei stoppt die Mod nicht – für diese Sprache gilt Englisch
                    ModLog.Warn("Language file failed: " + Path.GetFileName(file) + " – " + e.Message);
                }
            }
        }
    }
}
