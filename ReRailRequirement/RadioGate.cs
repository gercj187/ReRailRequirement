using DV;
using HarmonyLib;
using UnityEngine;

namespace ReRailRequirement
{
    /// <summary>
    /// Aufgleis-Modus des Funkgeräts nur anbieten, wenn ein DM1U oder ein Kran in der Nähe ist – sonst wird er beim
    /// Durchschalten übersprungen. Läuft gerade ein Aufgleisen, bleibt der Modus da (zum Abbrechen).
    /// Prüfung alle 0,5 s (Helfer bewegen sich bzw. der Spieler), Umschalten nur bei Änderung.
    /// </summary>
    internal sealed class RadioGate : MonoBehaviour
    {
        private CommsRadioController _radio;
        private float _next;
        private int _state = -1; // -1 unbekannt, 0 aus, 1 an

        [HarmonyPatch(typeof(CommsRadioController), "Awake")]
        private static class AwakePatch
        {
            private static void Postfix(CommsRadioController __instance)
            {
                if (__instance != null && __instance.GetComponent<RadioGate>() == null)
                    __instance.gameObject.AddComponent<RadioGate>()._radio = __instance;
            }
        }

        private void Update()
        {
            if (Time.time < _next || _radio == null) return;
            _next = Time.time + 0.5f;
            bool want = true;
            if (Main.Ready)
            {
                RerailContext.Refresh();
                want = RerailContext.AnyHelperNear || RerailJob.All.Count > 0;
            }
            try
            {
                if (_radio.IsModeActivated<RerailController>() == want) return; // nichts zu tun (auch falls das Spiel umschaltet)
                if (want) _radio.ActivateMode<RerailController>();
                else _radio.DeactivateMode<RerailController>();
                _state = want ? 1 : 0;
                ModLog.Info("Funkgerät: Aufgleis-Modus " + (want ? "verfügbar" : "ausgeblendet (kein DM1U/Kran in der Nähe)"));
            }
            catch (System.Exception ex)
            {
                ModLog.Warn("Aufgleis-Modus konnte nicht umgeschaltet werden: " + ex.Message);
                enabled = false; // nicht jede halbe Sekunde erneut versuchen
            }
        }

        private void OnDestroy()
        {
            // Mod aus/entladen: Modus wieder freigeben
            try { if (_radio != null && _state == 0) _radio.ActivateMode<RerailController>(); } catch { }
        }
    }
}
