using System;
using System.Collections.Generic;

namespace ReRailRequirement
{
    /// <summary>
    /// Eine Settings-Zeile: Bezeichnung + "?"-Tooltip + angezeigter Wert, alles gecacht.
    /// - Bezeichnung und statische Tooltips werden nur bei Start/Sprachwechsel gebaut (Invalidate)
    /// - Tooltips/Werte mit Live-Zahlen werden nur neu formatiert, wenn sich eine Zahl ändert
    /// </summary>
    internal sealed class UiRow
    {
        public readonly string LabelKey, TipKey, SuffixKey;
        private readonly Func<float, float, float, object[]> _args;

        public string Label = "", ToggleLabel = "";
        private string _tip = "", _shown = "";
        private bool _tipValid;
        private float _a, _b, _c, _sv = float.NaN;

        public UiRow(string labelKey, string tipKey, Func<float, float, float, object[]> args = null, string suffixKey = null)
        {
            LabelKey = labelKey;
            TipKey = tipKey;
            _args = args;
            SuffixKey = suffixKey;
        }

        public void Invalidate()
        {
            Label = Loc.T(LabelKey);
            ToggleLabel = " " + Label;
            _tipValid = false;
            _sv = float.NaN;
        }

        /// <summary>Tooltip-Text: &lt;b&gt;Titel&lt;/b&gt; + Text (mit Live-Werten a/b/c).</summary>
        public string Tip(float a = 0f, float b = 0f, float c = 0f)
        {
            if (_tipValid && (_args == null || (a == _a && b == _b && c == _c))) return _tip;
            _a = a; _b = b; _c = c;
            string body = _args == null ? Loc.T(TipKey) : Loc.T(TipKey, _args(a, b, c));
            if (SuffixKey != null) body += "\n\n" + Loc.T(SuffixKey);
            _tip = "<b>" + Label + "</b>\n" + body;
            _tipValid = true;
            return _tip;
        }

        /// <summary>Angezeigter Wert hinter dem Regler – nur neu formatiert, wenn sich der Wert ändert.</summary>
        public string Shown(float v, Func<float, string> fmt)
        {
            if (v == _sv) return _shown;
            _sv = v;
            _shown = fmt(v);
            return _shown;
        }
    }

    /// <summary>
    /// Text-Cache für Settings und Funkgerät. Befüllt beim Start und bei Loc.LanguageChanged –
    /// OnGUI und die Funkgerät-Updates lesen nur noch hier.
    /// </summary>
    internal static class UiText
    {
        private static readonly List<UiRow> Rows = new List<UiRow>();

        private static UiRow R(string label, string tip, Func<float, float, float, object[]> args = null, string suffix = null)
        {
            var r = new UiRow(label, tip, args, suffix);
            Rows.Add(r);
            return r;
        }

        // ---------- Settings: Überschriften ----------
        public static string HeaderDm1u = "", HeaderCrane = "", HeaderImmersive = "", MpHost = "";

        // ---------- Settings: Zeilen ----------
        public static readonly UiRow DistNoBc = R("gui.dist", "tip.dist", (a, b, c) => new object[] { Settings.N0(a) }, "tip.noweight");
        public static readonly UiRow Dist = R("gui.dist", "tip.dist", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow Range = R("gui.range", "tip.range", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow Weight = R("gui.weight", "tip.weight", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow AllowCrane = R("gui.allowcrane", "tip.allowcrane");

        public static readonly UiRow CraneDist = R("gui.cranedist", "tip.cranedist", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow WreckRange = R("gui.wreckrange", "tip.wreckrange", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow Reach = R("gui.reach", "tip.reach", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow Capacity = R("gui.capacity", "tip.capacity", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow CraneDamage = R("gui.cranedamage", "tip.cranedamage", (a, b, c) => new object[] { Settings.N0(a) });
        public static readonly UiRow BaseMul = R("gui.basemul", "tip.basemul",
            (a, b, c) => new object[] { Settings.X(a), Settings.N0(500f * a) });
        public static readonly UiRow PpmMul = R("gui.ppmmul", "tip.ppmmul",
            (a, b, c) => new object[] { Settings.X(a), Settings.N0(150f * a), Settings.N0(500f * b + 1500f * a) });
        public static readonly UiRow Turret = R("gui.turret", "tip.turret");
        public static readonly UiRow Rope = R("gui.rope", "tip.rope");
        public static readonly UiRow Hoist = R("gui.hoist", "tip.hoist", (a, b, c) => new object[] { a.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), Settings.N0(5f / a) });
        public static readonly UiRow LoadHoist = R("gui.loadhoist", "tip.loadhoist", (a, b, c) => new object[] { a.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), Settings.N0(3f / a) });
        public static readonly UiRow LoadSlew = R("gui.loadslew", "tip.loadslew", (a, b, c) => new object[] { Settings.N1(a), Settings.N0(90f / a) });
        public static readonly UiRow Slew = R("gui.slew", "tip.slew", (a, b, c) => new object[] { Settings.N0(a), Settings.N0(90f / a) });

        public static readonly UiRow Enable = R("gui.enable", "tip.enable");
        public static readonly UiRow Obstacle = R("gui.obstacle", "tip.obstacle");
        public static readonly UiRow Dm1uSpeed = R("gui.dm1uspeed", "tip.dm1uspeed", (a, b, c) => new object[] { Settings.N1(a), Settings.N0(10f / a) });
        public static readonly UiRow CraneSpeed = R("gui.cranespeed", "tip.cranespeed", (a, b, c) => new object[] { Settings.N1(a), Settings.N0(10f / a) });
        public static readonly UiRow Volume = R("gui.volume", "tip.volume");
        public static readonly UiRow Delay = R("gui.delay", "tip.delay", (a, b, c) => new object[] { Settings.N0(a) });

        public static readonly UiRow DebugMain = R("gui.debugmain", "tip.debugmain");
        public static readonly UiRow DebugLog = R("gui.debug", "tip.debug");
        public static readonly UiRow OwnLog = R("gui.ownlog", "tip.ownlog");

        // ---------- Funkgerät (Vorlagen für string.Format) ----------
        public static string RadioNoHelper = "", RadioBusy = "", RadioBlocked = "", RadioNoRoom = "", RadioNeedCrane = "", RadioDrop = "", RadioAbort = "";
        public static string FmtTooHeavy = "", FmtTooFar = "", FmtTooFarCrane = "", FmtTooHeavyCrane = "", FmtCraneDamaged = "", FmtTrackFarCrane = "",
            FmtViaCrane = "", FmtInfo = "", FmtDropRot = "";

        /// <summary>Zähler – Funkgerät-Anzeigen bauen ihren Text neu, wenn er sich ändert.</summary>
        public static int Version { get; private set; }

        public static void Build()
        {
            HeaderDm1u = Loc.T("gui.dm1u");
            HeaderCrane = Loc.T("gui.crane");
            HeaderImmersive = Loc.T("gui.immersive");
            MpHost = "<i>" + Loc.T("gui.mphost") + "</i>";
            foreach (var r in Rows) r.Invalidate();

            RadioNoHelper = Loc.T("radio.nohelper");
            RadioBusy = Loc.T("radio.busy");
            RadioAbort = Loc.T("radio.abort");
            RadioBlocked = Loc.T("radio.blocked");
            RadioNoRoom = Loc.T("radio.noroom");
            RadioNeedCrane = Loc.T("radio.needcrane");
            RadioDrop = Loc.T("radio.drop");
            FmtTooHeavy = Loc.T("radio.tooheavy");
            FmtTooFar = Loc.T("radio.toofar");
            FmtTooFarCrane = Loc.T("radio.toofarcrane");
            FmtTooHeavyCrane = Loc.T("radio.tooheavycrane");
            FmtCraneDamaged = Loc.T("radio.cranedamaged");
            FmtTrackFarCrane = Loc.T("radio.trackfarcrane");
            FmtViaCrane = Loc.T("radio.viacrane");
            FmtInfo = Loc.T("radio.info");
            FmtDropRot = Loc.T("radio.droprot");
            Version++;
        }

        /// <summary>string.Format mit einer gecachten Vorlage – kaputte Übersetzung → Vorlage unverändert.</summary>
        public static string F(string fmt, params object[] args)
        {
            try { return string.Format(fmt, args); }
            catch (FormatException) { return fmt; }
        }
    }
}
