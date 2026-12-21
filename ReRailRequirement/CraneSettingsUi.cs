using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace ReRailRequirement
{
    /// <summary>
    /// Settings der BreakdownCrane-Mod (Cruzer): Alles, was das Aufgleisen betrifft, übernimmt ReRailRequirement.
    /// Darum werden dort ausgeblendet und nicht beachtet:
    ///   • "Furthest crane distance to player to enable rerailing" (craneDistance)  → RRR: "Max. Entfernung Spieler ↔ Kran"
    ///   • "Disable crane rerail functionality (crane becomes purely cosmetic)" (noFunction)
    /// Sichtbar bleiben: "Enable logging", "Deliver crane to selected location upon purchase" und die Lieferort-Auswahl.
    ///
    /// Umsetzung: Prefix auf BreakdownCrane.Settings.DrawGUI zeichnet nur diese Zeilen. Feldzugriffe werden EINMAL
    /// beim Start als FieldRef aufgelöst (keine Reflection pro Frame). Fehlt etwas (andere Kran-Version), bleibt das
    /// Original-Menü unverändert.
    /// </summary>
    internal static class CraneSettingsUi
    {
        private static AccessTools.FieldRef<object, bool> _logging, _autoDeliver;
        private static AccessTools.FieldRef<object, int> _location;
        private static string[] _locations;
        private static bool _patched;

        public static void Patch(Harmony harmony, UnityModManager.ModEntry craneMod)
        {
            if (_patched || harmony == null || craneMod?.Assembly == null) return;
            try
            {
                Type settings = craneMod.Assembly.GetType("BreakdownCrane.Settings", false);
                MethodInfo draw = settings?.GetMethod("DrawGUI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                if (draw == null || settings.GetField("isLoggingEnabled", all) == null || settings.GetField("autoDeliver", all) == null
                    || settings.GetField("selectedLocationIndex", all) == null)
                {
                    ModLog.Warn("BreakdownCrane-Settings: Aufbau unbekannt – Original-Menü bleibt unverändert");
                    return;
                }

                _logging = AccessTools.FieldRefAccess<bool>(settings, "isLoggingEnabled");
                _autoDeliver = AccessTools.FieldRefAccess<bool>(settings, "autoDeliver");
                _location = AccessTools.FieldRefAccess<int>(settings, "selectedLocationIndex");
                _locations = settings.GetField("deliveryLocations", all)?.GetValue(null) as string[]
                             ?? new[] { "Harbor A-02-P", "Nearest player location" };

                harmony.Patch(draw, prefix: new HarmonyMethod(typeof(CraneSettingsUi), nameof(DrawPrefix)));
                _patched = true;
                ModLog.Info("BreakdownCrane-Settings: Aufgleis-Optionen ausgeblendet (übernimmt ReRailRequirement)");
            }
            catch (Exception ex)
            {
                ModLog.Warn("BreakdownCrane-Settings konnten nicht angepasst werden: " + ex.Message);
            }
        }

        /// <summary>Ersetzt DrawGUI der Kran-Mod – gleiche Optik wie das Original, nur ohne die Aufgleis-Zeilen.</summary>
        private static bool DrawPrefix(object __instance)
        {
            try
            {
                GUILayout.Label("Options");
                ref bool logging = ref _logging(__instance);
                logging = GUILayout.Toggle(logging, " Enable logging", GUILayout.ExpandWidth(false));
                ref bool deliver = ref _autoDeliver(__instance);
                deliver = GUILayout.Toggle(deliver, " Deliver crane to selected location upon purchase", GUILayout.ExpandWidth(false));

                GUILayout.BeginVertical(GUILayout.MinWidth(800), GUILayout.ExpandWidth(false));
                GUILayout.Label("Select location to deliver the crane to");
                GUILayout.BeginHorizontal(GUILayout.Width(350));
                ref int loc = ref _location(__instance);
                UnityModManager.UI.PopupToggleGroup(ref loc, _locations, "Available delivery locations");
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
                return false;
            }
            catch
            {
                return true; // im Fehlerfall lieber das Original zeigen
            }
        }
    }
}
