using System;
using System.Reflection;
using DV.Common;
using HarmonyLib;
using ReRailRequirement.Multiplayer;
using UnityModManagerNet;

namespace ReRailRequirement
{
    public static class Main
    {
        public static UnityModManager.ModEntry Mod;

        /// <summary>Eigene, gespeicherte Einstellungen.</summary>
        public static Settings Local = new Settings();

        /// <summary>Multiplayer-Client: Einstellungen des Hosts – NUR im Speicher, werden nie gespeichert.</summary>
        public static Settings HostOverride;

        /// <summary>Aktuell gültige Einstellungen (Host-Vorgabe im MP, sonst die eigenen).</summary>
        public static Settings S => HostOverride ?? Local;

        public static bool Ready;
        private static Harmony _harmony;

        // UMM-Einstieg (info.json: ReRailRequirement.Main.Load)
        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            Mod = modEntry;
            ModLog.Rotate(); // alte Logdatei → ReRailRequirement-prev.log
            try { Local = UnityModManager.ModSettings.Load<Settings>(modEntry) ?? new Settings(); }
            catch (Exception ex)
            {
                modEntry.Logger.Warning("Settings konnten nicht geladen werden, Standardwerte: " + ex.Message);
                Local = new Settings();
            }
            Local.Clamp();

            // Übersetzungen einmal aus lang\ lesen, Texte cachen; neu nur bei Sprachwechsel im Spiel
            Loc.Init(modEntry.Path);
            UiText.Build();
            Loc.LanguageChanged -= UiText.Build;
            Loc.LanguageChanged += UiText.Build;

            modEntry.OnGUI = entry => Local.Draw();
            modEntry.OnSaveGUI = entry =>
            {
                Local.Clamp();
                Local.Save(entry);
                MpCompat.OnLocalSettingsSaved();
            };
            // BreakdownCrane + Multiplayer erst einbinden, wenn alle Mods geladen sind (Ladereihenfolge nicht garantiert)
            modEntry.OnLateUpdate += LateInit;
            modEntry.OnUnload = Unload;
            modEntry.OnUpdate = (entry, dt) => TraverseProp.Tick(); // Traverse auf die Kran-Flachwagen legen

            // PatchAll genau EINMAL (Performance-Hinweis aus der Community)
            if (_harmony == null)
            {
                try
                {
                    _harmony = new Harmony(modEntry.Info.Id);
                    _harmony.PatchAll(Assembly.GetExecutingAssembly());
                }
                catch (Exception ex)
                {
                    ModLog.Error("Harmony-Patches fehlgeschlagen", ex);
                    _harmony = null;
                    return false;
                }
            }

            SaveGameManager.AboutToSave += OnAboutToSave;
            Ready = true;
            ModLog.Info($"geladen (v{modEntry.Info.Version}, Sprache {Loc.Code})");
            return true;
        }

        private static void LateInit(UnityModManager.ModEntry modEntry, float dt)
        {
            modEntry.OnLateUpdate -= LateInit;
            CraneSupport.Init(_harmony);
            MpCompat.Init(modEntry);
            ModLog.Info($"BreakdownCrane: {CraneSupport.IsInstalled}, Multiplayer available: {MpCompat.Present}");
        }

        /// <summary>Nie ein Fahrzeug speichern, das gerade in der Luft hängt.</summary>
        private static void OnAboutToSave(SaveType _) => RerailJob.PrepareForSave();

        private static bool Unload(UnityModManager.ModEntry modEntry)
        {
            Ready = false;
            RerailJob.CompleteActiveNow();
            SaveGameManager.AboutToSave -= OnAboutToSave;
            CraneSupport.ResetAll();
            TraverseProp.RemoveAll();
            TooltipOverlay.DestroyInstance();
            Loc.LanguageChanged -= UiText.Build;
            Loc.Shutdown();
            _harmony?.UnpatchAll(modEntry.Info.Id);
            _harmony = null;
            ModLog.Close();
            return true;
        }
    }
}