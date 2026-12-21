using System;
using System.Reflection;
using UnityEngine;
using UnityModManagerNet;

namespace ReRailRequirement
{
    /// <summary>
    /// Schnittstelle zu TrainServiceRework (optional): Ist TSR installiert, gilt der Wagenschaden des Krans – ab
    /// Settings.craneMaxDamage_pct ist der Kran nicht mehr nutzbar (er muss erst in die Werkstatt).
    /// Schaden = Wagenkasten-Schaden des Spiels (TrainCar.CarDamage). Reflection nur einmal beim ersten Zugriff.
    /// </summary>
    internal static class TsrCompat
    {
        private static bool? _installed;
        private static bool _resolved;
        private static FieldInfo _fDamage;
        private static PropertyInfo _pDamage;
        private static PropertyInfo _pPct;          // EffectiveHealthPercentage100Notation (0..100)
        private static FieldInfo _fCur, _fMax;      // currentHealth / maxHealth

        /// <summary>TrainServiceRework ist installiert und aktiv.</summary>
        public static bool Installed
        {
            get
            {
                if (_installed == null)
                {
                    var mod = UnityModManager.FindMod("TrainServiceRework");
                    _installed = mod != null && mod.Enabled;
                    ModLog.Info("TrainServiceRework: " + (_installed.Value ? "installiert – Kran-Schaden wird geprüft" : "nicht installiert"));
                }
                return _installed.Value;
            }
        }

        /// <summary>Kran zu stark beschädigt? damagePct = Schaden in % (0 = neu).</summary>
        public static bool TooDamaged(CraneUnit unit, out float damagePct)
        {
            damagePct = 0f;
            if (!Installed || unit?.Crane == null) return false;
            damagePct = DamagePercent(unit.Crane);
            return damagePct >= Main.S.craneMaxDamage_pct - 0.01f;
        }

        public static float DamagePercent(TrainCar car)
        {
            if (car == null) return 0f;
            try
            {
                Resolve(car);
                object dm = _fDamage != null ? _fDamage.GetValue(car) : _pDamage?.GetValue(car, null);
                if (dm == null) return 0f;
                if (_pPct != null) return Mathf.Clamp(100f - Convert.ToSingle(_pPct.GetValue(dm, null)), 0f, 100f);
                if (_fCur != null && _fMax != null)
                {
                    float max = Convert.ToSingle(_fMax.GetValue(dm));
                    float cur = Convert.ToSingle(_fCur.GetValue(dm));
                    return max > 0f ? Mathf.Clamp(100f * (1f - cur / max), 0f, 100f) : 0f;
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn("Kran-Schaden nicht lesbar: " + ex.Message);
                _fDamage = null; _pDamage = null;
            }
            return 0f;
        }

        private static void Resolve(TrainCar car)
        {
            if (_resolved) return;
            _resolved = true;
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type t = typeof(TrainCar);
            _fDamage = t.GetField("CarDamage", f);
            if (_fDamage == null) _pDamage = t.GetProperty("CarDamage", f);
            Type dt = _fDamage?.FieldType ?? _pDamage?.PropertyType;
            if (dt == null)
            {
                ModLog.Warn("TrainCar.CarDamage nicht gefunden – Kran-Schaden wird nicht geprüft");
                return;
            }
            _pPct = dt.GetProperty("EffectiveHealthPercentage100Notation", f);
            _fCur = dt.GetField("currentHealth", f);
            _fMax = dt.GetField("maxHealth", f);
            ModLog.Info($"Kran-Schaden über {dt.Name}.{(_pPct != null ? _pPct.Name : _fCur != null ? "currentHealth/maxHealth" : "?")}");
        }
    }
}
