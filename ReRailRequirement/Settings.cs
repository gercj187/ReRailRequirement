using System.Globalization;
using ReRailRequirement.Multiplayer;
using UnityEngine;
using UnityModManagerNet;

namespace ReRailRequirement
{
    public class Settings : UnityModManager.ModSettings
    {
        // ===== DM1U =====
        public float maxDistanceMeters = 50f;          // Spieler ↔ DM1U ohne BreakdownCrane (5..50 m)
        public float bc_distanceToDM1U_m = 10f;        // Spieler ↔ DM1U mit BreakdownCrane (5..25 m)
        public float bc_rerailRange_m = 25f;           // Funkgerät ↔ entgleistes Fahrzeug (10..50 m)
        public float bc_maxWeight_t = 35f;             // Gewichtslimit DM1U (10..50 t)
        public bool bc_allowDM1U_rerailCrane = false;  // DM1U darf Kran/Kran-Flachwagen unabhängig vom Gewicht aufgleisen

        // ===== Kran (BreakdownCrane) =====
        public float craneDetectRange_m = 35f;         // Spieler ↔ Kran/Flachwagen (10..150 m)
        public float craneWreckRange_m = 150f;         // Turm ↔ Wrack (10..150 m)
        public float craneReach_m = 20f;               // Auslegerradius: Turm ↔ Aufgleispunkt (8..25 m)
        public float craneMaxWeight_t = 150f;          // Traglast (30..250 t)
        public float craneMaxDamage_pct = 50f;         // nur mit TrainServiceRework: ab diesem Schaden ist der Kran nicht nutzbar (5..100 %)
        public float bcx_basePriceMul = 2.5f;          // 1..2.5
        public float bcx_pricePerMeterMul = 2.5f;      // 1..2.5
        public bool craneAnimateTurret = true;
        public bool craneShowRope = true;
        public float craneSlewSpeed = 10f;             // °/s (3..30)

        // ===== Immersives Aufgleisen =====
        public bool immersive = true;
        public float rerailDelay_s = 0f;               // ohne Animation: Dauer bis aufgegleist (0 = sofort, ..120 s)
        public bool obstacleCheck = true;
        public float dm1uPullSpeed = 0.5f;             // m/s (0.2..2)
        public float cranePullSpeed = 1.0f;            // m/s (0.2..3) – Ziehen mit Last
        public float craneHoistSpeed = 0.8f;           // m/s (0.1..2) – Hubwerk ohne Last
        public float craneLoadHoistSpeed = 0.2f;       // m/s (0.05..1) – Heben/Senken mit Last
        public float craneLoadSlewSpeed = 4f;          // °/s (1..15) – Drehen mit Last
        public float soundVolume = 1f;                 // 0..1 (100 % = früher 20 %, siehe RrrAudio.VolumeScale)
        public int volumeVersion = 0;                  // 0 = alte Skala → einmal umrechnen

        // ===== Debug (nicht vom Host übertragen) – ab Installation an =====
        public bool showDebug = false;                 // Debug-Hauptschalter (blendet nur die Debug-Optionen ein)
        public bool DebugLog = true;
        public bool OwnLogFile = true;

        public const float MulMin = 1f, MulMax = 2.5f;

        public void Clamp()
        {
            maxDistanceMeters = Mathf.Clamp(Mathf.Round(maxDistanceMeters), 5f, 50f);
            bc_distanceToDM1U_m = Mathf.Clamp(Mathf.Round(bc_distanceToDM1U_m), 5f, 25f);
            bc_rerailRange_m = Mathf.Clamp(Mathf.Round(bc_rerailRange_m), 10f, 50f);
            bc_maxWeight_t = Mathf.Clamp(Mathf.Round(bc_maxWeight_t), 10f, 50f);
            craneDetectRange_m = Mathf.Clamp(Mathf.Round(craneDetectRange_m), 10f, 150f);
            craneWreckRange_m = Mathf.Clamp(Mathf.Round(craneWreckRange_m), 10f, 150f);
            craneReach_m = Mathf.Clamp(Mathf.Round(craneReach_m), 8f, 25f);
            craneMaxWeight_t = Mathf.Clamp(Mathf.Round(craneMaxWeight_t / 5f) * 5f, 30f, 250f);
            craneMaxDamage_pct = Mathf.Clamp(Mathf.Round(craneMaxDamage_pct / 5f) * 5f, 5f, 100f);
            bcx_basePriceMul = Mathf.Clamp(Mathf.Round(bcx_basePriceMul * 10f) / 10f, MulMin, MulMax);
            bcx_pricePerMeterMul = Mathf.Clamp(Mathf.Round(bcx_pricePerMeterMul * 10f) / 10f, MulMin, MulMax);
            craneSlewSpeed = Mathf.Clamp(Mathf.Round(craneSlewSpeed), 3f, 30f);
            dm1uPullSpeed = Mathf.Clamp(Mathf.Round(dm1uPullSpeed * 10f) / 10f, 0.2f, 2f);
            cranePullSpeed = Mathf.Clamp(Mathf.Round(cranePullSpeed * 10f) / 10f, 0.2f, 3f);
            craneHoistSpeed = Mathf.Clamp(Mathf.Round(craneHoistSpeed * 20f) / 20f, 0.1f, 2f);
            craneLoadHoistSpeed = Mathf.Clamp(Mathf.Round(craneLoadHoistSpeed * 20f) / 20f, 0.05f, 1f);
            craneLoadSlewSpeed = Mathf.Clamp(Mathf.Round(craneLoadSlewSpeed * 2f) / 2f, 1f, 15f);
            rerailDelay_s = Mathf.Clamp(Mathf.Round(rerailDelay_s), 0f, 120f);
            if (volumeVersion < 1)
            {
                // neue Skala: das frühere 20 % ist jetzt 100 % (alte Werte einmal umrechnen)
                soundVolume = Mathf.Clamp01(soundVolume / RrrAudio.VolumeScale);
                volumeVersion = 1;
            }
            soundVolume = Mathf.Clamp01(Mathf.Round(soundVolume * 20f) / 20f);
        }

        /// <summary>Host-Vorgaben (Main.HostOverride) werden NIE gespeichert – nur die eigenen Einstellungen.</summary>
        public override void Save(UnityModManager.ModEntry modEntry)
        {
            if (ReferenceEquals(this, Main.HostOverride)) return;
            Save(this, modEntry);
        }

        // ------------------------------------------------------------------ GUI
        // Alle Texte kommen aus UiText (gecacht, bei Sprachwechsel neu gebaut) – hier wird nichts übersetzt.

        public void Draw()
        {
            TooltipOverlay.CaptureArea();

            // Multiplayer: Der Host gibt alles vor – Clients sehen nur diesen Hinweis (+ eigene Debug-Optionen)
            if (MpCompat.IsClientOnly)
            {
                GUILayout.Label(UiText.MpHost);
                DrawDebug();
                TooltipOverlay.DrawTooltip();
                return;
            }

            bool bc = CraneSupport.IsInstalled;

            Header(UiText.HeaderDm1u);
            if (!bc)
            {
                var r = UiText.DistNoBc;
                maxDistanceMeters = Mathf.Round(FloatSlider(r, maxDistanceMeters, 5f, 50f, r.Shown(maxDistanceMeters, M), r.Tip(maxDistanceMeters)));
            }
            else
            {
                var r = UiText.Dist;
                bc_distanceToDM1U_m = Mathf.Round(FloatSlider(r, bc_distanceToDM1U_m, 5f, 25f, r.Shown(bc_distanceToDM1U_m, M), r.Tip(bc_distanceToDM1U_m)));
                r = UiText.Range;
                bc_rerailRange_m = Mathf.Round(FloatSlider(r, bc_rerailRange_m, 10f, 50f, r.Shown(bc_rerailRange_m, M), r.Tip(bc_rerailRange_m)));
                r = UiText.Weight;
                bc_maxWeight_t = Mathf.Round(FloatSlider(r, bc_maxWeight_t, 10f, 50f, r.Shown(bc_maxWeight_t, Tons), r.Tip(bc_maxWeight_t)));
                bc_allowDM1U_rerailCrane = Toggle(bc_allowDM1U_rerailCrane, UiText.AllowCrane);

                Header(UiText.HeaderCrane);
                r = UiText.CraneDist;
                craneDetectRange_m = Mathf.Round(FloatSlider(r, craneDetectRange_m, 10f, 150f, r.Shown(craneDetectRange_m, M), r.Tip(craneDetectRange_m)));
                r = UiText.WreckRange;
                craneWreckRange_m = Mathf.Round(FloatSlider(r, craneWreckRange_m, 10f, 150f, r.Shown(craneWreckRange_m, M), r.Tip(craneWreckRange_m)));
                r = UiText.Reach;
                craneReach_m = Mathf.Round(FloatSlider(r, craneReach_m, 8f, 25f, r.Shown(craneReach_m, M), r.Tip(craneReach_m)));
                r = UiText.Capacity;
                craneMaxWeight_t = Mathf.Round(FloatSlider(r, craneMaxWeight_t, 30f, 250f, r.Shown(craneMaxWeight_t, Tons), r.Tip(craneMaxWeight_t)) / 5f) * 5f;
                if (TsrCompat.Installed)
                {
                    r = UiText.CraneDamage;
                    craneMaxDamage_pct = Mathf.Round(FloatSlider(r, craneMaxDamage_pct, 5f, 100f, r.Shown(craneMaxDamage_pct, Pct100), r.Tip(craneMaxDamage_pct)) / 5f) * 5f;
                }

                r = UiText.BaseMul;
                bcx_basePriceMul = Mathf.Round(FloatSlider(r, bcx_basePriceMul, MulMin, MulMax, r.Shown(bcx_basePriceMul, X),
                    r.Tip(bcx_basePriceMul)) * 10f) / 10f;
                r = UiText.PpmMul;
                bcx_pricePerMeterMul = Mathf.Round(FloatSlider(r, bcx_pricePerMeterMul, MulMin, MulMax, r.Shown(bcx_pricePerMeterMul, X),
                    r.Tip(bcx_pricePerMeterMul, bcx_basePriceMul)) * 10f) / 10f;

                if (immersive) craneAnimateTurret = Toggle(craneAnimateTurret, UiText.Turret);
                if (immersive && craneAnimateTurret)
                {
                    craneShowRope = Toggle(craneShowRope, UiText.Rope);
                    // Arbeitsgeschwindigkeiten des Krans (alle bremsen kurz vor dem Ziel weich ab)
                    r = UiText.Hoist;
                    craneHoistSpeed = Mathf.Round(FloatSlider(r, craneHoistSpeed, 0.1f, 2f, r.Shown(craneHoistSpeed, Ms2), r.Tip(craneHoistSpeed)) * 20f) / 20f;
                    r = UiText.Slew;
                    craneSlewSpeed = Mathf.Round(FloatSlider(r, craneSlewSpeed, 3f, 30f, r.Shown(craneSlewSpeed, Deg), r.Tip(craneSlewSpeed)));
                    r = UiText.CraneSpeed;
                    cranePullSpeed = Mathf.Round(FloatSlider(r, cranePullSpeed, 0.2f, 3f, r.Shown(cranePullSpeed, Ms), r.Tip(cranePullSpeed)) * 10f) / 10f;
                    r = UiText.LoadHoist;
                    craneLoadHoistSpeed = Mathf.Round(FloatSlider(r, craneLoadHoistSpeed, 0.05f, 1f, r.Shown(craneLoadHoistSpeed, Ms2), r.Tip(craneLoadHoistSpeed)) * 20f) / 20f;
                    r = UiText.LoadSlew;
                    craneLoadSlewSpeed = Mathf.Round(FloatSlider(r, craneLoadSlewSpeed, 1f, 15f, r.Shown(craneLoadSlewSpeed, Deg1), r.Tip(craneLoadSlewSpeed)) * 2f) / 2f;
                }
            }

            Header(UiText.HeaderImmersive);
            immersive = Toggle(immersive, UiText.Enable);
            obstacleCheck = Toggle(obstacleCheck, UiText.Obstacle);
            if (immersive)
            {
                var r = UiText.Dm1uSpeed;
                dm1uPullSpeed = Mathf.Round(FloatSlider(r, dm1uPullSpeed, 0.2f, 2f, r.Shown(dm1uPullSpeed, Ms), r.Tip(dm1uPullSpeed)) * 10f) / 10f;
                r = UiText.Volume;
                soundVolume = FloatSlider(r, soundVolume, 0f, 1f, r.Shown(soundVolume, Pct), r.Tip());
            }
            else
            {
                // ohne Animation: nur Bedingungen prüfen, nach dieser Dauer aufgleisen (0 = sofort)
                var r = UiText.Delay;
                rerailDelay_s = Mathf.Round(FloatSlider(r, rerailDelay_s, 0f, 120f, r.Shown(rerailDelay_s, Sec), r.Tip(rerailDelay_s)));
            }

            DrawDebug();

            // MUSS der letzte Aufruf sein
            TooltipOverlay.DrawTooltip();
        }

        /// <summary>
        /// Debug-Hauptschalter ganz unten rechts (wie in allen eigenen Mods). Erst wenn er an ist, erscheinen
        /// "Debug-Logs" und "Eigene Logdatei" – beide sind ab Installation an.
        /// </summary>
        private void DrawDebug()
        {
            GUILayout.Space(8);
            if (showDebug)
            {
                DebugLog = ToggleRight(DebugLog, UiText.DebugLog);
                OwnLogFile = ToggleRight(OwnLogFile, UiText.OwnLog);
            }
            showDebug = ToggleRight(showDebug, UiText.DebugMain);
        }

        // ------------------------------------------------------------------ Formatierung (nur bei Wertänderung aufgerufen)

        internal static string N0(float v) => v.ToString("N0", CultureInfo.CurrentCulture);
        internal static string N1(float v) => v.ToString("0.0", CultureInfo.CurrentCulture);
        internal static string X(float v) => "x" + v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string M(float v) => N0(v) + " m";
        private static string Tons(float v) => N0(v) + " t";
        private static string Ms(float v) => N1(v) + " m/s";
        private static string Deg(float v) => N0(v) + " °/s";
        private static string Deg1(float v) => N1(v) + " °/s";
        private static string Ms2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture) + " m/s";
        private static string Sec(float v) => v <= 0f ? "0 s" : N0(v) + " s";
        private static string Pct100(float v) => Mathf.RoundToInt(v).ToString(CultureInfo.InvariantCulture) + " %";
        private static string Pct(float v) => Mathf.RoundToInt(v * 100f).ToString(CultureInfo.InvariantCulture) + " %";

        // ------------------------------------------------------------------ Bausteine (wie LongerLoadingDelay / CareerRework)

        private static GUIStyle _tipStyle, _headerStyle;

        private static void Header(string text)
        {
            if (_headerStyle == null) _headerStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            GUILayout.Space(6);
            GUILayout.Label(text, _headerStyle);
        }

        /// <summary>Gelbes, fettes " ?" mit Tooltip – direkt hinter der Bezeichnung.</summary>
        private static void TipIcon(string tip)
        {
            if (string.IsNullOrEmpty(tip)) return;
            if (_tipStyle == null)
            {
                _tipStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
                _tipStyle.normal.textColor = new Color(1f, 0.8f, 0.3f);
            }
            _tipContent.text = " ?";
            _tipContent.tooltip = tip;
            GUILayout.Label(_tipContent, _tipStyle, GUILayout.ExpandWidth(false));
        }

        private static readonly GUIContent _tipContent = new GUIContent(" ?");

        private const float LabelWidth = 340f, SliderWidth = 220f, ValueWidth = 70f;

        private static bool Toggle(bool value, UiRow row)
        {
            GUILayout.BeginHorizontal();
            value = GUILayout.Toggle(value, row.ToggleLabel, GUILayout.ExpandWidth(false));
            TipIcon(row.Tip());
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return value;
        }

        /// <summary>Schalter ganz rechts im Fenster (Debug).</summary>
        private static bool ToggleRight(bool value, UiRow row)
        {
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            value = GUILayout.Toggle(value, row.ToggleLabel, GUILayout.ExpandWidth(false));
            TipIcon(row.Tip());
            GUILayout.Space(8);
            GUILayout.EndHorizontal();
            return value;
        }

        /// <summary>Beschriftung mit "?" direkt hinter dem Text, feste Breite – Regler stehen dadurch bündig.</summary>
        private static void SliderLabel(UiRow row, string tip)
        {
            GUILayout.BeginHorizontal(GUILayout.Width(LabelWidth));
            GUILayout.Label(row.Label, GUILayout.ExpandWidth(false));
            TipIcon(tip);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static float FloatSlider(UiRow row, float value, float min, float max, string shown, string tip)
        {
            GUILayout.BeginHorizontal();
            SliderLabel(row, tip);
            value = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(SliderWidth));
            GUILayout.Label(shown, GUILayout.Width(ValueWidth));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return value;
        }

        // ------------------------------------------------------------------ Multiplayer

        internal Settings CloneGameplay()
        {
            var c = new Settings();
            c.CopyGameplayFrom(this);
            return c;
        }

        internal void CopyGameplayFrom(Settings o)
        {
            maxDistanceMeters = o.maxDistanceMeters;
            bc_distanceToDM1U_m = o.bc_distanceToDM1U_m;
            bc_rerailRange_m = o.bc_rerailRange_m;
            bc_maxWeight_t = o.bc_maxWeight_t;
            bc_allowDM1U_rerailCrane = o.bc_allowDM1U_rerailCrane;
            craneDetectRange_m = o.craneDetectRange_m;
            craneWreckRange_m = o.craneWreckRange_m;
            craneReach_m = o.craneReach_m;
            craneMaxWeight_t = o.craneMaxWeight_t;
            craneMaxDamage_pct = o.craneMaxDamage_pct;
            bcx_basePriceMul = o.bcx_basePriceMul;
            bcx_pricePerMeterMul = o.bcx_pricePerMeterMul;
            craneAnimateTurret = o.craneAnimateTurret;
            craneShowRope = o.craneShowRope;
            craneSlewSpeed = o.craneSlewSpeed;
            immersive = o.immersive;
            rerailDelay_s = o.rerailDelay_s;
            obstacleCheck = o.obstacleCheck;
            dm1uPullSpeed = o.dm1uPullSpeed;
            cranePullSpeed = o.cranePullSpeed;
            craneHoistSpeed = o.craneHoistSpeed;
            craneLoadHoistSpeed = o.craneLoadHoistSpeed;
            craneLoadSlewSpeed = o.craneLoadSlewSpeed;
        }
    }
}
