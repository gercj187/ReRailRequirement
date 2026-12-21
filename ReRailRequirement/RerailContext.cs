using System.Collections.Generic;
using DV.ThingTypes;
using UnityEngine;

namespace ReRailRequirement
{
    public enum RerailSource : byte { None = 0, DM1U = 1, Crane = 2 }

    internal struct CarCheck
    {
        public bool Ok;
        public RerailSource Source;
        public CraneUnit Crane;
        public TrainCar Dm1u;
        public float HelperDistance; // Helfer ↔ Wrack
        public string Reason;
        public float WeightT;
    }

    /// <summary>
    /// Welche Helfer (DM1U / Kräne) sind beim Spieler, und darf ein Fahrzeug damit aufgegleist werden?
    /// Wird nur aktualisiert, solange der Rerail-Modus aktiv ist (max. 4× pro Sekunde).
    /// </summary>
    internal static class RerailContext
    {
        private static float _nextRefresh;
        private static readonly List<TrainCar> _dm1us = new List<TrainCar>();
        private static readonly List<CraneUnit> _cranes = new List<CraneUnit>();

        public static bool AnyHelperNear => _dm1us.Count > 0 || _cranes.Count > 0;

        public static float Dm1uDistanceLimit => CraneSupport.IsInstalled ? Main.S.bc_distanceToDM1U_m : Main.S.maxDistanceMeters;

        public static void Refresh(bool force = false)
        {
            if (!force && Time.time < _nextRefresh) return;
            _nextRefresh = Time.time + 0.25f;

            _dm1us.Clear();
            _cranes.Clear();

            Transform player = PlayerManager.PlayerTransform;
            if (player == null || CarSpawner.Instance == null) return;

            Vector3 p = player.position;
            float lim = Dm1uDistanceLimit;
            foreach (TrainCar car in CarSpawner.Instance.AllCars)
                if (car != null && !car.derailed && car.carType == TrainCarType.LocoDM1U &&
                    (car.transform.position - p).sqrMagnitude <= lim * lim)
                    _dm1us.Add(car);

            if (CraneSupport.IsInstalled)
            {
                float range = Main.S.craneDetectRange_m;
                foreach (CraneUnit unit in CraneSupport.FindValidCranes())
                    if (unit.DistanceTo(p) <= range) _cranes.Add(unit);
            }
        }

        public static TrainCar NearestDm1u(Vector3 pos, float maxDist)
        {
            if (CarSpawner.Instance == null) return null;
            TrainCar best = null;
            float bestSqr = maxDist * maxDist;
            foreach (TrainCar car in CarSpawner.Instance.AllCars)
            {
                if (car == null || car.derailed || car.carType != TrainCarType.LocoDM1U) continue;
                float d = (car.transform.position - pos).sqrMagnitude;
                if (d <= bestSqr)
                {
                    bestSqr = d;
                    best = car;
                }
            }
            return best;
        }

        public static float WeightTons(TrainCar car)
        {
            try
            {
                if (car.massController != null) return Mathf.Max(0f, car.massController.TotalMass) / 1000f;
            }
            catch { }
            return car.rb != null ? car.rb.mass / 1000f : 0f;
        }

        public static bool IsCraneOrFlat(TrainCar car)
        {
            string id = car.carLivery != null ? car.carLivery.id : null;
            return id == CraneSupport.CraneId || id == CraneSupport.FlatId;
        }

        private static string T1(float v) => v.ToString("0.0");
        private static string T0(float v) => v.ToString("0");

        /// <summary>
        /// Prüfung für das angezielte Fahrzeug (Spieler-Sicht, Funkgerät-Position).
        /// Jeder Helfer (jedes DM1U, jeder Kran) kann gleichzeitig ein eigenes Fahrzeug aufgleisen –
        /// gewählt wird der nächste freie Helfer, der das Fahrzeug schafft.
        /// </summary>
        public static CarCheck Check(TrainCar car, Vector3 radioPos)
        {
            Settings s = Main.S;
            var res = new CarCheck { WeightT = WeightTons(car) };
            Vector3 cp = car.transform.position;
            string dmReason = null, crReason = null;
            bool anyBusy = false;

            // ---- DM1U (alle beim Spieler) ----
            TrainCar bestDm = null;
            float bestDmDist = float.MaxValue;
            bool bypassWeight = s.bc_allowDM1U_rerailCrane && IsCraneOrFlat(car);
            foreach (TrainCar dm in _dm1us)
            {
                if (dm == null || dm == car) continue;
                if (RerailJob.IsHelperBusy(dm)) { anyBusy = true; continue; }
                if (CraneSupport.IsInstalled)
                {
                    float d = Vector3.Distance(radioPos, cp);
                    if (d > s.bc_rerailRange_m + 0.01f)
                    {
                        dmReason = UiText.F(UiText.FmtTooFar, T0(d), T0(s.bc_rerailRange_m));
                        continue;
                    }
                    if (!bypassWeight && res.WeightT > s.bc_maxWeight_t + 0.01f)
                    {
                        dmReason = UiText.F(UiText.FmtTooHeavy, T1(res.WeightT), T0(s.bc_maxWeight_t)) + "\n" + UiText.RadioNeedCrane;
                        continue;
                    }
                }
                float hd = Vector3.Distance(dm.transform.position, cp);
                if (hd < bestDmDist) { bestDmDist = hd; bestDm = dm; }
            }

            // ---- Kräne ----
            CraneUnit bestCr = null;
            float bestCrDist = float.MaxValue, bestFail = float.MaxValue;
            foreach (CraneUnit unit in _cranes)
            {
                if (unit.Crane == car || unit.Flat == car) continue;
                if (RerailJob.IsHelperBusy(unit.Crane)) { anyBusy = true; continue; }
                float reach = unit.HorizontalDistance(cp);
                if (reach > s.craneWreckRange_m)
                {
                    if (reach < bestFail)
                    {
                        bestFail = reach;
                        crReason = UiText.F(UiText.FmtTooFarCrane, T0(reach), T0(s.craneWreckRange_m));
                    }
                    continue;
                }
                if (res.WeightT > s.craneMaxWeight_t + 0.01f)
                {
                    crReason = UiText.F(UiText.FmtTooHeavyCrane, T1(res.WeightT), T0(s.craneMaxWeight_t));
                    bestFail = 0f;
                    continue;
                }
                if (TsrCompat.TooDamaged(unit, out float dmg))
                {
                    crReason = UiText.F(UiText.FmtCraneDamaged, unit.Crane.ID, T0(dmg), T0(s.craneMaxDamage_pct));
                    bestFail = 0f;
                    continue;
                }
                if (reach < bestCrDist) { bestCrDist = reach; bestCr = unit; }
            }

            // der nächste freie Helfer gewinnt
            if (bestDm != null && (bestCr == null || bestDmDist <= bestCrDist))
            {
                res.Ok = true;
                res.Source = RerailSource.DM1U;
                res.Dm1u = bestDm;
                res.HelperDistance = bestDmDist;
                return res;
            }
            if (bestCr != null)
            {
                res.Ok = true;
                res.Source = RerailSource.Crane;
                res.Crane = bestCr;
                res.HelperDistance = bestCrDist;
                return res;
            }

            res.Reason = crReason ?? dmReason ?? (anyBusy ? UiText.RadioBusy : UiText.RadioNoHelper);
            return res;
        }

        /// <summary>Anzeige des gewählten Helfers, z.B. "DM1U L-017" / "Kran C-001".</summary>
        public static string HelperLabel(CarCheck chk)
        {
            if (chk.Source == RerailSource.Crane && chk.Crane?.Crane != null) return UiText.F(UiText.FmtViaCrane, chk.Crane.Crane.ID);
            if (chk.Dm1u != null) return "DM1U " + chk.Dm1u.ID;
            return "";
        }

        /// <summary>
        /// Host im Multiplayer: Ein Client hat ein Aufgleisen angefordert – welcher Helfer passt zum Fahrzeug?
        /// (Der Client hat die Spieler-Prüfung schon gemacht, hier geht es nur um Animation und Preis.)
        /// </summary>
        public static void GuessSource(TrainCar car, out RerailSource source, out CraneUnit crane, out TrainCar dm1u)
        {
            Settings s = Main.S;
            crane = null;
            dm1u = null;
            source = RerailSource.DM1U;
            float t = WeightTons(car);
            Vector3 cp = car.transform.position;

            bool dmWeightOk = !CraneSupport.IsInstalled || t <= s.bc_maxWeight_t + 0.01f || (s.bc_allowDM1U_rerailCrane && IsCraneOrFlat(car));
            float dmReach = CraneSupport.IsInstalled ? s.bc_distanceToDM1U_m + s.bc_rerailRange_m : s.maxDistanceMeters + 100f;
            float bestDm = float.MaxValue;
            if (dmWeightOk && CarSpawner.Instance != null)
                foreach (TrainCar dm in CarSpawner.Instance.AllCars)
                {
                    if (dm == null || dm == car || dm.derailed || dm.carType != TrainCarType.LocoDM1U || RerailJob.IsHelperBusy(dm)) continue;
                    float d = Vector3.Distance(dm.transform.position, cp);
                    if (d <= dmReach && d < bestDm) { bestDm = d; dm1u = dm; }
                }

            float bestCr = float.MaxValue;
            if (CraneSupport.IsInstalled)
                foreach (CraneUnit unit in CraneSupport.FindValidCranes())
                {
                    if (unit.Crane == car || unit.Flat == car || RerailJob.IsHelperBusy(unit.Crane) || TsrCompat.TooDamaged(unit, out _)) continue;
                    float reach = unit.HorizontalDistance(cp);
                    if (reach <= s.craneWreckRange_m && t <= s.craneMaxWeight_t + 0.01f && reach < bestCr)
                    {
                        bestCr = reach;
                        crane = unit;
                    }
                }

            if (crane != null && (dm1u == null || bestCr < bestDm))
            {
                source = RerailSource.Crane;
                dm1u = null;
            }
            else crane = null;
        }
    }

    /// <summary>Was beim Auswählen des Fahrzeugs gewählt wurde (für Preis, Weg und Kran).</summary>
    internal static class Selection
    {
        public static TrainCar Car;
        public static RerailSource Source;
        public static CraneUnit Crane;
        public static TrainCar Dm1u;
        public static float WeightT;

        public static void Set(TrainCar car, CarCheck chk)
        {
            Car = car;
            Source = chk.Source;
            Crane = chk.Crane;
            Dm1u = chk.Dm1u;
            WeightT = chk.WeightT;
        }

        public static void Clear()
        {
            Car = null;
            Source = RerailSource.None;
            Crane = null;
            Dm1u = null;
            WeightT = 0f;
        }
    }
}
