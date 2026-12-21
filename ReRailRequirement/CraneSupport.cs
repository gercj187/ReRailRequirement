using System;
using System.Collections.Generic;
using System.Reflection;
using DV;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using VerletRope;

namespace ReRailRequirement
{
    /// <summary>
    /// Anbindung an Cruzers BreakdownCrane-Mod (Kran "Crane" + Flachwagen "CraneFlat").
    /// - erkennt ALLE Kräne in der Welt (nicht nur den ersten)
    /// - schaltet BreakdownCranes eigene Rerail-Logik ab (Grab-Handler + CraneDistanceWatcher + 100→200-Transpiler),
    ///   damit sich beide Mods nicht gegenseitig den Rerail-Modus ein-/ausschalten
    /// - deren Settings "craneDistance" und "noFunction" werden ausgeblendet und nicht beachtet (CraneSettingsUi)
    /// Stand Kran-Quellcode: CruzersCustomCars main 20.12.2026 (BreakdownCrane 1.0.2 + CraneCableAttachOverrider)
    /// </summary>
    internal static class CraneSupport
    {
        public const string CraneId = "Crane";
        public const string FlatId = "CraneFlat";
        public const string ModId = "BreakdownCrane";

        private static bool? _installed;
        private static readonly Dictionary<TrainCar, CraneUnit> Units = new Dictionary<TrainCar, CraneUnit>();
        private static readonly List<CraneUnit> Valid = new List<CraneUnit>();
        private static float _validTime = -1f;

        public static bool IsInstalled
        {
            get
            {
                if (_installed == null)
                {
                    var mod = UnityModManager.FindMod(ModId);
                    _installed = mod != null && mod.Enabled;
                }
                return _installed.Value;
            }
        }

        /// <summary>Nach dem Laden aller Mods (OnLateUpdate) – BreakdownCranes Patches gibt es dann sicher.</summary>
        public static void Init(Harmony harmony)
        {
            _installed = null;
            if (!IsInstalled || harmony == null) return;

            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Unpatch(harmony, typeof(CommsRadioController).GetMethod("Awake", all));
            Unpatch(harmony, typeof(RerailController).GetMethod("OnUpdate", all));
            // Aufgleis-Optionen der Kran-Mod (Entfernung, "rein kosmetisch") ausblenden – gelten hier nicht
            CraneSettingsUi.Patch(harmony, UnityModManager.FindMod(ModId));
        }

        private static void Unpatch(Harmony harmony, MethodBase method)
        {
            if (method == null) return;
            try
            {
                var info = Harmony.GetPatchInfo(method);
                if (info == null || !info.Owners.Contains(ModId)) return;
                harmony.Unpatch(method, HarmonyPatchType.All, ModId);
                ModLog.Info($"BreakdownCrane-Patch auf {method.DeclaringType?.Name}.{method.Name} deaktiviert (Rerail übernimmt ReRailRequirement)");
            }
            catch (Exception ex)
            {
                ModLog.Warn($"BreakdownCrane-Patch auf {method.Name} konnte nicht entfernt werden: {ex.Message}");
            }
        }

        /// <summary>Alle Kräne, die mit ihrem Flachwagen gekuppelt und nicht entgleist sind (max. 4×/s neu ermittelt).</summary>
        public static List<CraneUnit> FindValidCranes()
        {
            if (Time.time - _validTime < 0.25f) return Valid;
            _validTime = Time.time;
            Valid.Clear();
            if (CarSpawner.Instance == null) return Valid;

            foreach (TrainCar car in CarSpawner.Instance.AllCars)
            {
                if (car == null || car.carLivery == null || car.carLivery.id != CraneId) continue;
                if (!Units.TryGetValue(car, out var unit))
                    Units[car] = unit = new CraneUnit(car);
                if (unit.Refresh()) Valid.Add(unit);
            }

            // zerstörte Kräne vergessen
            if (Units.Count > Valid.Count + 4)
            {
                var dead = new List<TrainCar>();
                foreach (var kv in Units) if (kv.Key == null) dead.Add(kv.Key);
                foreach (var k in dead) Units.Remove(k);
            }
            return Valid;
        }

        public static CraneUnit FindByCar(TrainCar crane)
        {
            if (crane == null) return null;
            FindValidCranes();
            return Units.TryGetValue(crane, out var unit) ? unit : null;
        }

        public static void ResetAll()
        {
            foreach (var unit in Units.Values)
            {
                if (unit?.Crane == null) continue;
                var rig = unit.Crane.GetComponent<CraneRig>();
                if (rig != null) UnityEngine.Object.Destroy(rig);
            }
            Units.Clear();
            Valid.Clear();
        }

        internal static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var t = FindDeep(root.GetChild(i), name);
                if (t != null) return t;
            }
            return null;
        }
    }

    /// <summary>Ein Kran mit seinem Flachwagen.</summary>
    internal sealed class CraneUnit
    {
        public readonly TrainCar Crane;
        public TrainCar Flat { get; private set; }
        private Transform _pivot;

        public CraneUnit(TrainCar crane) { Crane = crane; }

        /// <summary>Regel wie in BreakdownCrane: vordere Kupplung des Krans ↔ hintere des CraneFlat.</summary>
        public bool Refresh()
        {
            Flat = null;
            if (Crane == null || Crane.derailed) return false;
            var fc = Crane.frontCoupler;
            if (fc == null || !fc.IsCoupled() || fc.coupledTo == null) return false;
            TrainCar other = fc.coupledTo.train;
            if (other == null || other.carLivery == null || other.carLivery.id != CraneSupport.FlatId || other.derailed) return false;
            if (other.rearCoupler == null || other.rearCoupler.coupledTo == null || other.rearCoupler.coupledTo.train != Crane) return false;
            Flat = other;
            return true;
        }

        /// <summary>Drehpunkt des Turms (Prefab: "pivot_body").</summary>
        public Transform Pivot
        {
            get
            {
                if (_pivot == null && Crane != null)
                    _pivot = CraneSupport.FindDeep(Crane.transform, "pivot_body") ?? Crane.transform;
                return _pivot;
            }
        }

        public float HorizontalDistance(Vector3 p)
        {
            Vector3 a = Pivot.position;
            a.y = p.y;
            return Vector3.Distance(a, p);
        }

        public float DistanceTo(Vector3 p)
        {
            float d = Vector3.Distance(Crane.transform.position, p);
            if (Flat != null) d = Mathf.Min(d, Vector3.Distance(Flat.transform.position, p));
            return d;
        }
    }

    /// <summary>
    /// Schwenkt den Kranturm. Der Turm wird von CCLs CoupledAttachment gesteuert (pivot_body / pivot_arm,
    /// Modus "Rigid" = jedes Update MovedObject.LookAt(_target), Ziel = "CraneArmTarget" am Flachwagen).
    /// Wir ersetzen _target kurzzeitig durch einen eigenen Zielpunkt – CCL und BreakdownCranes
    /// CranePassiveMovementFilter (Turm: nur Y, Ausleger: nur X) erledigen den Rest.
    ///
    /// Haken: liegt als "crane_hook" auf dem Flachwagen, die Hubseile der Auslegerspitze hängen per CCL (Modus "Attach")
    /// an den Tags "CraneHookTarget1..6" unter "cable_targets" (ebenfalls am Flachwagen). Während der Arbeit heben wir
    /// Haken + cable_targets gemeinsam vom Wagen ab und lassen sie senkrecht 1 m unter der Auslegerspitze hängen –
    /// die Seile folgen automatisch.
    /// </summary>
    internal sealed class CraneRig : MonoBehaviour
    {
        private const string CcAssembly = "CCL.Importer";
        private const string CcType = "CCL.Importer.Components.CoupledAttachmentInternal";
        // Ausleger neigt sich so, dass der Haken mittig über dem Wrack hängt
        private const float MinPitch = CraneGeo.MinPitch; // flachster Auslegerwinkel beim Arbeiten
        private const float MaxPitch = CraneGeo.MaxPitch; // steilster Auslegerwinkel (Fahrzeug direkt am Kran)
        private const float TravelPitch = 65f; // Winkel beim Anheben und Zurückschwenken (Haken hoch über dem Wagen)
        private const float WorkDist = 12f;
        internal const float HookBelowTip = 1f;
        internal const float TipGap = 0.5f; // Traverse ↔ Unterseite Ausleger mindestens 0,5 m (Wunsch) // Haken hängt 1 m unter der Auslegerspitze (Grundstellung)
        private const float HookMinDrop = 0.5f; // Hubwerk: höchstens so weit an die Spitze heranziehen
        private const float HookSpeed = 0.6f;  // Abheben/Ablegen in ~1,7 s
        internal const float HookTowardTip = 0.35f; // Haken hängt so viel weiter Richtung Auslegerspitze
        private const float SlingRaise = 0.40f;    // Anschlagseile zum Wrack: so viel über der Hakenunterkante (im Hakenmaul)
        private const float SlingSplit = 0.10f;    // Anschlagseile ± entlang des Hakenmauls – wirken wie um den Haken gelegt

        // Mesh "cranehook_LOD0" liegt waagerecht auf dem Wagen: Mitte (0, 1.69, 0.93), Länge entlang Z (±1.22).
        // Die Seile greifen am +Z-Ende an (cable_targets) → das ist beim Hängen OBEN, das −Z-Ende ist der Haken unten.
        private static readonly Vector3 HookTopDefault = new Vector3(0f, 1.69f, 2.15f);
        private static readonly Vector3 HookBottomLocal = new Vector3(0f, 1.69f, -0.29f);

        private static Type _caType;
        private static FieldInfo _fTarget, _fMoved;
        private static bool _searched;

        private CraneUnit _unit;
        private Component[] _comps;
        private Transform _orig, _proxy, _ref;
        private Vector3 _tipLocal;
        private float _restYaw, _restPitch, _restDist;
        private float _yaw, _pitch, _dist;
        private bool _releasing, _restored;

        // Verlet-Seile des Krans (Hubseile, Seile Turm ↔ Ausleger): Länge wird an den Abstand der Enden angepasst,
        // sonst hängen sie beim Anheben des Auslegers durch
        private sealed class RopeInfo
        {
            public RopeBehaviour Behaviour;
            public Transform A, B;
            public int Segments;
            public float[] Original;
        }
        private readonly List<RopeInfo> _ropes = new List<RopeInfo>();

        // 4 physikalische Anschlagseile Haken ↔ Ecken des Wracks (Kopien eines Kran-Hubseils)
        private RopeLine[] _slings;
        private LoopSound _engine, _pneumatic;

        // Haken
        private Transform _hook, _cables;
        private Vector3 _hookRestPos, _cablesRestPos;
        private Quaternion _hookRestRot, _cablesRestRot;
        private Vector3 _cablesInHookPos;
        private Quaternion _cablesInHookRot;
        private float _hookT; // 0 = liegt auf dem Wagen, 1 = hängt senkrecht unter der Spitze
        private Vector3 _hookTop = HookTopDefault;
        private float _armLen = 12.7f;
        private float _ropeT;  // 1 = alle benötigten Seile angeschlagen und auf Spannung
        public const int MaxRopes = 10; // 2 Zugseile (Puffer Stirnseite) + 8 Hubseile (Tragschlaufen an den Drehgestellen)
        private readonly RopeCarry[] _carry = MakeCarries();
        private readonly bool[] _slingWant = new bool[MaxRopes];

        // ---- Traverse (Spreizbalken): liegt auf dem Flachwagen, wird nach dem Ziehen geholt und trägt das Wrack ----
        private TraverseProp _tv;
        private enum Tv { Stowed, Fetch, Park, ToTv, Grab, Raise, Carried, Return, Set, Rise, ToHook, Unpark }
        private Tv _tvState = Tv.Stowed;
        private float _tvT, _tvYaw, _yawTrim, _pitchTrim;
        private Vector3 _tvFromPos;
        private Quaternion _tvFromRot = Quaternion.identity;
        private Vector3? _override;       // Ausleger zielt gerade auf die Traverse statt auf Target
        private float _dropOverride = -1f; // Hubwerk beim Aufnehmen/Ablegen der Traverse
        private bool _cablesFree;          // Haken liegt auf dem Flachwagen, die Hubseile hängen ohne ihn (an der Traverse)
        private bool _parkLowered;         // Ablegen: Haken ist bis knapp über den Wagen abgesenkt
        private float _unparkK;            // Seil-Anschläge gleiten zurück an den abgelegten Haken
        private float _effDrop = HookBelowTip; // tatsächlich angesteuerter Hubwerk-Abstand (inkl. Mindestabstand der Traverse)
        private const float HookParkSpeed = 0.3f; // Haken langsam hinlegen (~3,5 s)
        private Vector3 _hangFwd = Vector3.forward;

        /// <summary>Job: Traverse verwenden (wenn vorhanden).</summary>
        public bool UseTraverse;
        /// <summary>Job: Längsrichtung, nach der die Traverse über dem Wrack ausgerichtet wird.</summary>
        public Vector3? TraverseYaw;
        /// <summary>Job: Länge der Zugseile (Haken direkt am Wrack anschlagen, dann zieht der Ausleger sie straff).</summary>
        public float PullRopeLength;
        public bool HasTraverse => _tv != null && _tv.Root != null && _hook != null && _cables != null;
        public bool TraverseCarried => HasTraverse && _tvState == Tv.Carried;
        /// <summary>Traverse statt Haken im Einsatz (Mindestabstand zum Wrack: Traverse 0,6 m statt Haken 1 m).</summary>
        public bool TraverseMode => HasTraverse && UseTraverse;
        /// <summary>Hier greift das Hubseil zu einem Anschlagpunkt an: nächste Traversen-Ecke bzw. Hakenmaul.</summary>
        public Vector3 SlingAnchor(Vector3 target) => TraverseOnRope ? _tv.NearestCorner(target) : HookMouth;

        private static RopeCarry[] MakeCarries()
        {
            var a = new RopeCarry[MaxRopes];
            for (int i = 0; i < a.Length; i++) a[i] = new RopeCarry();
            return a;
        }

        /// <summary>Seil i ist am Fahrzeug angebracht (wird gespannt oder ist gespannt).</summary>
        public bool IsRopeAttached(int i) => i >= 0 && i < _carry.Length &&
            (TvRope(i) ? AnchorFixed(i) : (_carry[i].Tensioning || _carry[i].IsReady));

        /// <summary>Am Anschlagpunkt (Spanngurt) i ist ein Traversenseil befestigt.</summary>
        private bool AnchorFixed(int anchor)
        {
            for (int k = 2; k < 6; k++) if (_tvr[k] == TvR.Fixed && _tvAnchor[k] == anchor) return true;
            return false;
        }
        private readonly int[] _tvAnchor = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };

        // ---- Traversenseile: 4 × 5 m, hängen an den Ösen der Traverse und werden an die Spanngurte geführt ----
        public const float TvRopeLen = 5f;
        private enum TvR { Hang, Guide, Follow, Fixed, Free }
        private readonly TvR[] _tvr = new TvR[MaxRopes];
        private readonly float[] _tvS = new float[MaxRopes];
        private readonly Vector3[] _tvFrom = new Vector3[MaxRopes];
        private bool TvRope(int i) => i >= 2 && TraverseMode;
        /// <summary>Job: Traverse noch nicht anheben (Seile werden erst gespannt).</summary>
        public bool HoldLift;
        /// <summary>Job: Haken genau über das Ziel führen (Feinausrichtung beim Ziehen).</summary>
        public bool PreciseTarget;
        /// <summary>Beide Zugseile sind wirklich gespannt.</summary>
        public bool PullRopesTight => _carry[0].IsTight && _carry[1].IsTight;
        private bool _wasPrecise;
        /// <summary>Job: Hubwerk-Geschwindigkeit (m/s), 0 = normal.</summary>
        public float HoistSpeed;
        /// <summary>Alle benötigten Traversenseile hängen außen am Wagen und werden nur noch herabgelassen bzw. sind fest.</summary>
        public bool TvRopesGuided => TvRopesAtLeast(TvR.Follow);
        public bool TvRopesFixed => TvRopesAtLeast(TvR.Fixed);
        public bool TvRopesStarted => TvRopesAtLeast(TvR.Guide);
        private bool TvRopesAtLeast(TvR st)
        {
            if (!TraverseMode || RopeTargets == null) return false;
            for (int i = Mathf.Max(2, RopeFrom); i < RopeTo && i < RopeTargets.Length && i < MaxRopes; i++)
                if (_tvr[i] == TvR.Free || _tvr[i] < st) return false;
            return true;
        }
        private bool AnyTvRopeOut()
        {
            for (int i = 2; i < MaxRopes; i++) if (_tvr[i] != TvR.Hang) return true;
            return false;
        }

        /// <summary>Ein Seil ist angebracht und wird gerade von der Winde auf Spannung gezogen.</summary>
        public bool Tensioning
        {
            get
            {
                foreach (var c in _carry) if (c.Tensioning) return true;
                return false;
            }
        }
        private Vector3[] _lastRopeTargets;

        public Vector3? Target;       // Weltposition, auf die der Ausleger zeigen soll
        public Vector3[] RopeTargets; // Anschlagpunkte am Fahrzeug (4 Pufferstößel; die ersten 2 = Stirnseite zum Kran)
        public int RopeFrom = 0, RopeTo = 4; // welche Seile (Index in RopeTargets) angeschlagen sein sollen
        public bool RopesTaut;        // Seile tragen/ziehen gerade Last → straff
        public bool Retension;        // lockere, schon angebrachte Seile wieder auf Spannung ziehen (vor dem Anheben)
        /// <summary>Hubwerk: gewünschter Abstand Auslegerspitze → Haken (m); ≤ 0 = Grundstellung (1 m).</summary>
        public float HookDropTarget;
        private float _hookDrop = HookBelowTip;
        /// <summary>Länge des Hakens (oben → Maul).</summary>
        public float HookLength => (_hookTop - _hookBottom).magnitude;
        private bool _alignedNow;
        public float MinPitchLimit;   // Ausleger nicht flacher als das (Haken ≥ 1 m über Hindernissen)
        public bool Working;          // Fahrzeug wird gerade bewegt
        public float Motion { get; private set; } // 0..1 – Turm schwenkt

        public bool Aligned
        {
            get
            {
                if (!(_override ?? Target).HasValue || Busy) return false;
                Desired(out float ty, out float tp, out _);
                return (_hookT >= 0.999f || _hook == null || _cablesFree) &&
                       Mathf.Abs(Mathf.DeltaAngle(_yaw, ty)) < 1.5f && Mathf.Abs(Mathf.DeltaAngle(_pitch, tp)) < 1.5f;
            }
        }

        /// <summary>Ausgerichtet UND Seil am Fahrzeug angeschlagen – jetzt darf gehoben werden.</summary>
        /// <summary>Kran bringt noch die Traverse vom letzten Auftrag zurück bzw. hängt den Haken wieder an.</summary>
        public bool Busy => _tvState == Tv.Return || _tvState == Tv.Set || _tvState == Tv.Rise || _tvState == Tv.ToHook || _tvState == Tv.Unpark;

        public bool ReadyToLift => !Busy && Aligned && (_ropeT >= 0.999f || !Main.S.craneShowRope) && !HoldLift &&
                                   (RopeFrom < 2 || !UseTraverse || !HasTraverse || (_tvState == Tv.Carried && TvRopesFixed));

        /// <summary>Spitze des Auslegers (Umlenkrolle der Hubseile).</summary>
        public Vector3 Tip => _ref.TransformPoint(_tipLocal);

        public static float EstimateSlewSeconds(CraneUnit unit, Vector3 target)
        {
            if (unit?.Crane == null) return 0f;
            Vector3 local = unit.Crane.transform.InverseTransformDirection(target - unit.Pivot.position);
            float yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            return Mathf.Abs(Mathf.DeltaAngle(0f, yaw)) / Mathf.Max(1f, Main.S.craneSlewSpeed) * 2f + 2f / HookSpeed;
        }

        internal static Type CaType => EnsureTypes() ? _caType : null;
        internal static FieldInfo MovedField => EnsureTypes() ? _fMoved : null;

        private static bool EnsureTypes()
        {
            if (_searched) return _caType != null && _fTarget != null;
            _searched = true;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != CcAssembly) continue;
                _caType = asm.GetType(CcType, false);
                break;
            }
            if (_caType == null)
            {
                ModLog.Warn("CCL CoupledAttachmentInternal nicht gefunden – Kranturm wird nicht animiert");
                return false;
            }
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _fTarget = _caType.GetField("_target", f);
            _fMoved = _caType.GetField("MovedObject", f);
            if (_fTarget == null) ModLog.Warn("CCL CoupledAttachmentInternal._target nicht gefunden – Kranturm wird nicht animiert");
            return _fTarget != null;
        }

        public static CraneRig Acquire(CraneUnit unit)
        {
            if (unit?.Crane == null || !EnsureTypes()) return null;
            var rig = unit.Crane.GetComponent<CraneRig>();
            if (rig != null)
            {
                rig._releasing = false;
                return rig;
            }
            rig = unit.Crane.gameObject.AddComponent<CraneRig>();
            if (rig.Begin(unit)) return rig;
            Destroy(rig);
            return null;
        }

        private bool Begin(CraneUnit unit)
        {
            _unit = unit;
            var list = new List<Component>();
            foreach (var c in GetComponentsInChildren(_caType, true))
                if (c != null && c.gameObject.name.StartsWith("pivot_")) list.Add(c);
            if (list.Count == 0) return false;
            _comps = list.ToArray();

            _orig = _fTarget.GetValue(_comps[0]) as Transform;
            if (_orig == null) return false; // nicht gekuppelt → CCL hat kein Ziel

            foreach (var c in _comps)
            {
                if (!c.gameObject.name.Contains("arm")) continue;
                _ref = (_fMoved?.GetValue(c) as Transform) ?? c.transform;
            }
            if (_ref == null) _ref = unit.Pivot;

            Vector3 d = _orig.position - _ref.position;
            _restDist = Mathf.Max(0.5f, d.magnitude);
            Vector3 local = unit.Crane.transform.InverseTransformDirection(d / _restDist);
            _restYaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            _restPitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
            _yaw = _restYaw;
            _pitch = _restPitch;
            _dist = _restDist;

            _tipLocal = _ref.InverseTransformPoint(FindTip(unit.Crane.transform, _orig.position));
            _armLen = Mathf.Max(3f, _tipLocal.magnitude);
            FindHook(unit.Flat);
            _tv = TraverseProp.Ensure(unit.Flat);

            _proxy = new GameObject("RRR_CraneTarget").transform;
            _proxy.SetParent(unit.Crane.transform, true);
            UpdateProxy();
            foreach (var c in _comps) _fTarget.SetValue(c, _proxy);

            CollectRopes();
            _engine = RrrAudio.Play(unit.Pivot.gameObject, "crane_engine");
            _pneumatic = RrrAudio.Play(unit.Pivot.gameObject, "crane_pneumatic", 0.8f);
            ModLog.Info($"Kran {unit.Crane.ID}: Turm übernommen (Haken {(_hook != null ? "gefunden" : "nicht gefunden")})");
            return true;
        }

        /// <summary>Umlenkrolle: Startpunkte der Hubseile "[ropes]/1" und "/2" unter "armholder"; sonst Ausleger-Ruheziel.</summary>
        internal static Vector3 FindTip(Transform crane, Vector3 fallback)
        {
            // "armholder" gibt es mehrfach (auch unter [colliders]) – nur der mit den Hubseilen zählt
            Transform ropes = null;
            foreach (Transform t in crane.GetComponentsInChildren<Transform>(true))
            {
                if (t.name != "[ropes]" || t.parent == null || t.parent.name != "armholder") continue;
                ropes = t;
                break;
            }
            if (ropes == null) return fallback;
            Transform r1 = ropes.Find("1"), r2 = ropes.Find("2");
            if (r1 != null && r2 != null) return (r1.position + r2.position) * 0.5f;
            return r1 != null ? r1.position : fallback;
        }

        private void FindHook(TrainCar flat)
        {
            if (flat == null) return;
            _hook = CraneSupport.FindDeep(flat.transform, "crane_hook");
            _cables = CraneSupport.FindDeep(flat.transform, "cable_targets");
            if (_hook == null) return;
            _hookRestPos = _hook.localPosition;
            _hookRestRot = _hook.localRotation;
            if (_cables != null)
            {
                _cablesRestPos = _cables.localPosition;
                _cablesRestRot = _cables.localRotation;
                // Lage der Seil-Anschlagpunkte relativ zum Haken – bleibt beim Hängen erhalten
                _cablesInHookPos = _hook.InverseTransformPoint(_cables.position);
                _cablesInHookRot = Quaternion.Inverse(_hook.rotation) * _cables.rotation;
                _hookTop = _cablesInHookPos; // Seil-Anschlagpunkte = oberes Ende des hängenden Hakens
                _cableKids.Clear();
                _cableKidPos.Clear();
                foreach (Transform k in _cables)
                {
                    _cableKids.Add(k);
                    _cableKidPos.Add(k.localPosition);
                }
            }
            _hookBottom = HookBottomLocal;
            MeasureHookMesh();
        }

        private Vector3 _hookBottom = HookBottomLocal;
        // Anschlagpunkte der 6 Hubseile (CraneHookTarget1..6): am Haken verteilt, an der Traverse alle durch die Lasche
        private readonly List<Transform> _cableKids = new List<Transform>();
        private readonly List<Vector3> _cableKidPos = new List<Vector3>();
        private bool _kidsMoved;
        private int[] _kidOrder, _cornerOrder;
        private float _kidT;                 // 0 = Hubseile hängen einzeln, 1 = an Lasche/Querträgern befestigt
        private float _ropeSlack = 1.02f;    // Durchhang der Kran-Hubseile
        private const float KidMoveTime = 2.5f, TensionTime = 2f;

        /// <summary>
        /// Zuordnung Hubseil → Traverse: die 2 Seile, die am Haken innen liegen, zur Lasche; die 4 äußeren nach ihrer
        /// Winkellage den 4 Querträger-Enden (gleiche Reihenfolge rundherum → keine überkreuzten Seile).
        /// </summary>
        private void BuildKidOrder()
        {
            int n = _cableKids.Count;
            Vector3 mid = Vector3.zero;
            foreach (var p in _cableKidPos) mid += p;
            mid /= Mathf.Max(1, n);
            var idx = new List<int>();
            for (int i = 0; i < n; i++) idx.Add(i);
            idx.Sort((x, y) => (_cableKidPos[x] - mid).sqrMagnitude.CompareTo((_cableKidPos[y] - mid).sqrMagnitude));
            var outer = idx.GetRange(2, Mathf.Min(4, n - 2));
            outer.Sort((x, y) => Ang(_cableKidPos[x] - mid).CompareTo(Ang(_cableKidPos[y] - mid)));
            var order = new List<int> { idx[0], idx[1] };
            order.AddRange(outer);
            for (int i = 6; i < n; i++) order.Add(idx[i]);
            _kidOrder = order.ToArray();
            var co = new List<int> { 0, 1, 2, 3 };
            co.Sort((x, y) => Ang(TraverseAsset.Corners[x]).CompareTo(Ang(TraverseAsset.Corners[y])));
            _cornerOrder = co.ToArray();
        }

        private static float Ang(Vector3 v) => Mathf.Atan2(v.x, v.z);

        private void PlaceCableKids(bool free)
        {
            if (!free)
            {
                if (!_kidsMoved) return;
                for (int i = 0; i < _cableKids.Count; i++) if (_cableKids[i] != null) _cableKids[i].localPosition = _cableKidPos[i];
                _kidsMoved = false;
                return;
            }
            int n = _cableKids.Count;
            bool onTv = HasTraverse && n >= 6 && _kidT > 0f &&
                        (_tvState == Tv.Grab || _tvState == Tv.Raise || _tvState == Tv.Carried || _tvState == Tv.Return ||
                         _tvState == Tv.Set || _tvState == Tv.Rise);
            if (onTv && _kidOrder == null) BuildKidOrder();
            float k = _kidT * _kidT * (3f - 2f * _kidT);
            Vector3 c = CablesPoint;
            Vector3 across = HasTraverse ? _tv.Root.right : Vector3.right;
            for (int j = 0; j < n; j++)
            {
                int i = onTv ? _kidOrder[j] : j;
                if (_cableKids[i] == null) continue;
                // ohne Haken hängen die Seilenden einzeln – so verteilt, wie sie am Haken saßen
                Vector3 spread = _cables.TransformPoint(_cableKidPos[i]);
                if (!onTv)
                {
                    _cableKids[i].position = spread;
                    continue;
                }
                // 2 Seile durch die Lasche, 4 Seile oben an die Enden der Querträger
                Vector3 att = j == 0 ? c - across * 0.03f : j == 1 ? c + across * 0.03f : j < 6 ? _tv.TopCorner(_cornerOrder[j - 2]) : c;
                _cableKids[i].position = Vector3.Lerp(spread, att, k);
            }
            _kidsMoved = true;
        }

        /// <summary>
        /// Echte Längsachse des Haken-Meshes (im Haken-Raum, auch wenn das Mesh ein gedrehtes Kind ist):
        /// oberes Ende = das näher an den Seil-Anschlagpunkten, unteres Ende = Hakenmaul.
        /// </summary>
        private void MeasureHookMesh()
        {
            try
            {
                MeshFilter best = null;
                float bestSize = 0f;
                foreach (var mf in _hook.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf?.sharedMesh == null) continue;
                    float size = mf.sharedMesh.bounds.size.sqrMagnitude;
                    if (size > bestSize) { bestSize = size; best = mf; }
                }
                if (best == null) return;
                Bounds mb = best.sharedMesh.bounds;
                // BreakdownCrane-Haken: Das Modell liegt im Mesh leicht schräg (Schaft ~8° gegen die Z-Achse geneigt).
                // Achse aus den Vertices ermittelt: Mitte Seilrolle oben → Mitte Hakenmaul unten.
                if ((mb.center - new Vector3(0f, 1.69f, 0.93f)).sqrMagnitude < 0.01f && Mathf.Abs(mb.extents.z - 1.22f) < 0.05f &&
                    best.transform.localRotation == Quaternion.identity && best.transform.localPosition.sqrMagnitude < 0.0001f)
                {
                    _hookTop = new Vector3(0f, 1.71f, 2.05f);
                    _hookBottom = new Vector3(0f, 1.40f, -0.20f);
                    ModLog.Info("Haken-Achse (BreakdownCrane-Modell): oben " + _hookTop + ", unten " + _hookBottom);
                    return;
                }
                Vector3 e = mb.extents;
                Vector3 dirMesh = e.x >= e.y && e.x >= e.z ? Vector3.right : e.y >= e.z ? Vector3.up : Vector3.forward;
                float half = Vector3.Dot(e, dirMesh);
                Vector3 a = _hook.InverseTransformPoint(best.transform.TransformPoint(mb.center + dirMesh * half));
                Vector3 b = _hook.InverseTransformPoint(best.transform.TransformPoint(mb.center - dirMesh * half));
                Vector3 cables = _cables != null ? _cablesInHookPos : HookTopDefault;
                bool aTop = (a - cables).sqrMagnitude <= (b - cables).sqrMagnitude;
                _hookTop = aTop ? a : b;
                _hookBottom = aTop ? b : a;
                ModLog.Info($"Haken-Achse: oben {_hookTop}, unten {_hookBottom}, Seile {cables}");
            }
            catch (Exception ex)
            {
                ModLog.Warn("Haken-Mesh nicht messbar: " + ex.Message);
            }
        }

        /// <summary>Zurück in die Grundstellung schwenken, Haken ablegen, danach CCL wieder übergeben.</summary>
        public void Release()
        {
            Target = null;
            RopeTargets = null;
            RopesTaut = false;
            HookDropTarget = 0f;
            MinPitchLimit = 0f;
            HoistSpeed = 0f;   // Rückweg mit leerer Traverse/leerem Haken: Hubgeschwindigkeit ohne Last
            HoldLift = false;
            Working = false;
            _releasing = true;
        }

        /// <summary>Auslegerwinkel, bei dem der Haken über dem Punkt hängt (soweit der Ausleger reicht).</summary>
        private float PitchFor(Vector3 world)
        {
            Vector3 d = world - _ref.position;
            d.y = 0f;
            float c = Mathf.Clamp(d.magnitude / _armLen, Mathf.Cos(MaxPitch * Mathf.Deg2Rad), Mathf.Cos(MinPitch * Mathf.Deg2Rad));
            return Mathf.Acos(c) * Mathf.Rad2Deg;
        }

        private void Desired(out float yaw, out float pitch, out float dist)
        {
            Vector3? tgt = _override ?? Target;
            if (tgt.HasValue && _unit?.Crane != null)
            {
                bool ov = _override.HasValue || PreciseTarget;
                Vector3 local = _unit.Crane.transform.InverseTransformDirection(tgt.Value - _ref.position);
                yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg + (ov ? _yawTrim : 0f);
                pitch = Mathf.Clamp(Mathf.Max(PitchFor(tgt.Value) + (ov ? _pitchTrim : 0f), _override.HasValue ? 0f : MinPitchLimit), MinPitch, MaxPitch);
                dist = WorkDist;
            }
            else
            {
                yaw = _restYaw;
                pitch = _restPitch;
                dist = _restDist;
            }
        }

        private void Update()
        {
            if (_unit?.Crane == null || _proxy == null)
            {
                Restore();
                return;
            }

            float dt = Time.deltaTime;
            float oldYaw = _yaw, oldPitch = _pitch;
            // ohne Last: Einstellung „Drehgeschwindigkeit“; mit Last gibt der Ablauf das Tempo vor – der Ausleger muss
            // dann mindestens so schnell folgen können (Spitze der weichen Bewegung = 1,5 × Einstellung)
            float slew = Mathf.Max(Main.S.craneSlewSpeed, Main.S.craneLoadSlewSpeed * 1.6f);
            float pitchSpeed = slew * 0.6f;
            TraverseLogic(dt);
            // Ziehen: Haken genau auf den Zugpunkt nachführen (Ausleger-Geometrie ist nur angenähert)
            if (PreciseTarget != _wasPrecise) { _yawTrim = 0f; _pitchTrim = 0f; _wasPrecise = PreciseTarget; }
            if (PreciseTarget && !_override.HasValue && Target.HasValue && _hookT >= 0.999f && (_alignedNow || RopesTaut))
                Trim(Target.Value, dt);
            Desired(out float ty, out float tp, out float td);

            if (RopeTargets != null) _lastRopeTargets = RopeTargets;
            bool home = false;

            // Traverse wird zurückgebracht / Haken wieder angeschlagen: erst fertig machen, auch wenn schon ein neuer
            // Auftrag wartet (der neue Auftrag beginnt danach mit dem Haken)
            bool tvBack = _tvState == Tv.Return || _tvState == Tv.Set || _tvState == Tv.Rise || _tvState == Tv.ToHook || _tvState == Tv.Unpark;
            bool restMove = _tvState == Tv.ToHook || _tvState == Tv.Unpark;
            if ((Target.HasValue || _override.HasValue) && !restMove)
            {
                bool lifted = _hookT >= 0.999f || _hook == null || _cablesFree || _tvState == Tv.Park;
                if (!lifted)
                {
                    // 1) Ausleger anheben und gleichzeitig den Haken abheben und aufrichten (Turm steht noch)
                    _hookT = Mathf.MoveTowards(_hookT, 1f, HookSpeed * dt);
                    _pitch = Mathf.MoveTowardsAngle(_pitch, Mathf.Max(tp, TravelPitch), pitchSpeed * dt);
                }
                else
                {
                    // 2) zum Fahrzeug drehen, Ausleger so neigen, dass der Haken darüber hängt.
                    //    Größere Schwenks immer mit hochgestelltem Ausleger (über benachbarte Fahrzeuge hinweg):
                    //    erst hoch, dann drehen, erst am Ziel absenken. Beim Ziehen (Seile straff) folgt er direkt.
                    bool bigSlew = Mathf.Abs(Mathf.DeltaAngle(_yaw, ty)) > 5f && !RopesTaut;
                    float wantPitch = bigSlew ? Mathf.Max(tp, TravelPitch) : tp;
                    // kurz vor dem Ziel langsamer werden
                    float pitchEase = Mathf.Lerp(0.2f, 1f, Mathf.Clamp01(Mathf.Abs(Mathf.DeltaAngle(_pitch, wantPitch)) / 6f));
                    float yawEase = Mathf.Lerp(0.2f, 1f, Mathf.Clamp01(Mathf.Abs(Mathf.DeltaAngle(_yaw, ty)) / 12f));
                    if (RopesTaut) yawEase = pitchEase = 1f; // beim Ziehen dem Wrack direkt folgen
                    _pitch = Mathf.MoveTowardsAngle(_pitch, wantPitch, pitchSpeed * pitchEase * dt);
                    if (!bigSlew || _pitch >= TravelPitch - 2f || tp >= TravelPitch)
                        _yaw = Mathf.MoveTowardsAngle(_yaw, ty, slew * yawEase * dt);
                }
                _dist = Mathf.MoveTowards(_dist, td, 4f * dt);

                // 3) Seil zum Wrack binden
                bool aligned = lifted && Mathf.Abs(Mathf.DeltaAngle(_yaw, ty)) < 1.5f && Mathf.Abs(Mathf.DeltaAngle(_pitch, tp)) < 1.5f;
                _alignedNow = aligned;
                int n = RopeTargets != null ? Mathf.Min(RopeTargets.Length, _carry.Length) : 0;
                bool all = RopeTo > RopeFrom && n > 0;
                for (int i = 0; i < _carry.Length; i++)
                {
                    bool need = Target.HasValue && i < n && i >= RopeFrom && i < RopeTo;
                    bool want = need && !tvBack && !(i < 2 && _cablesFree);
                    // Seil gebraucht, aber (noch) nicht angebracht – z. B. weil die Traverse vom letzten Auftrag noch
                    // zurückgebracht wird: dann ist NICHT alles bereit (sonst lief der neue Auftrag ohne Seile los)
                    if (need && !TvRope(i) && !_carry[i].IsReady) all = false;
                    if (TvRope(i))
                    {
                        // Traversenseile: erst wenn die Traverse über dem Wrack hängt und der Ausleger steht
                        if (_tvState != Tv.Carried) want = false;
                        _slingWant[i] = false;
                        if (want && aligned && TvYawSettled() && _tvr[i] == TvR.Hang && WreckEdges != null && i < WreckEdges.Length) StartTvGuide(i);
                        if (!want && (_tvr[i] == TvR.Guide || _tvr[i] == TvR.Follow || _tvr[i] == TvR.Fixed)) FreeTvRope(i);
                        continue; // bereit zum Heben gibt der Job frei (HoldLift), wenn die Seile gespannt sind
                    }
                    // erst anschlagen, wenn der Ausleger steht; ein angefangenes Seil wird fertig angebracht
                    _slingWant[i] = want && (aligned || _carry[i].Visible);
                    if (want && !_carry[i].IsReady) all = false;
                }
                _ropeT = all ? 1f : 0f;
            }
            else if (_releasing || restMove)
            {
                float any = 0f;
                for (int i = 0; i < _carry.Length; i++)
                {
                    _slingWant[i] = false; // lösen und zurückholen
                    if (_carry[i].Visible) any = 1f;
                    if (i >= 2 && (_tvr[i] == TvR.Guide || _tvr[i] == TvR.Follow || _tvr[i] == TvR.Fixed)) FreeTvRope(i);
                    if (i >= 2 && _tvr[i] != TvR.Hang) any = 1f;
                }
                _ropeT = any;
                if (any > 0f)
                {
                    // a) Seile vom Fahrzeug lösen
                }
                else if (Mathf.Abs(Mathf.DeltaAngle(_yaw, _restYaw)) > 0.2f)
                {
                    // b) mit angehobenem Ausleger und hängendem Haken zurück über den Flachwagen drehen
                    _pitch = Mathf.MoveTowardsAngle(_pitch, Mathf.Max(TravelPitch, _restPitch), pitchSpeed * dt);
                    if (_pitch >= TravelPitch - 2f || _pitch >= _restPitch)
                        _yaw = Mathf.MoveTowardsAngle(_yaw, _restYaw, slew * dt);
                }
                else
                {
                    // c) erst jetzt Ausleger absenken und den Haken ablegen
                    _yaw = _restYaw;
                    _pitch = Mathf.MoveTowardsAngle(_pitch, _restPitch, pitchSpeed * dt);
                    _dist = Mathf.MoveTowards(_dist, _restDist, 4f * dt);
                    float down = Mathf.Abs(Mathf.DeltaAngle(_pitch, _restPitch));
                    float span = Mathf.Max(1f, Mathf.Abs(Mathf.DeltaAngle(TravelPitch, _restPitch)));
                    _hookT = Mathf.Min(_hookT, Mathf.Clamp01(down / span)); // Haken senkt sich mit dem Ausleger
                    home = down < 0.2f && Mathf.Abs(_dist - _restDist) < 0.05f;
                    if (home) _hookT = 0f;
                }
            }
            UpdateProxy();

            float moved = Mathf.Abs(Mathf.DeltaAngle(oldYaw, _yaw)) + Mathf.Abs(Mathf.DeltaAngle(oldPitch, _pitch));
            Motion = Mathf.MoveTowards(Motion, dt > 0f && moved / dt > 0.5f ? 1f : 0f, dt * 2f);
            float pitchMul = 1f + 0.08f * Motion + (Working ? 0.05f : 0f);
            if (_engine != null) _engine.Pitch = pitchMul;
            if (_pneumatic != null) _pneumatic.Pitch = 1f + 0.05f * Motion;

            if (_releasing && home && _hookT <= 0f && _tvState == Tv.Stowed) Restore();
        }

        // ------------------------------------------------------------------ Traverse

        /// <summary>
        /// Ablauf mit Traverse (statt Haken): Zugseile eingeholt → über den Haken-Ablageplatz schwenken, Haken ablegen →
        /// Hubseile (ohne Haken) über die Traverse, absenken, an der Lasche anschlagen → Traverse hochziehen →
        /// (Job: über das Wrack, Hubseile an den Ecken) … nach dem Lösen: Traverse zurück auf den Flachwagen,
        /// Hubseile hoch, zurück zum Haken, Haken wieder anschlagen – erst dann fährt der Kran in die Grundstellung.
        /// </summary>
        private void TraverseLogic(float dt)
        {
            _override = null;
            _dropOverride = -1f;
            if (!HasTraverse) return;
            _tvT += dt;
            Vector3 lug = _tv.RestLug;
            Vector3 hookPt = RestCables;
            Vector3? Aim(Tv st) => AtHook(st) ? hookPt : AtTraverse(st) ? lug : (Vector3?)null;
            _override = Aim(_tvState);
            bool anyRope = AnyTvRopeOut();
            foreach (var c in _carry) anyRope |= c.Visible;

            // Neuer Auftrag, der wieder die Traverse braucht (kein Ziehen), während sie gerade zurückgebracht wird:
            // nicht erst ablegen und den Haken holen, sondern direkt weiterverwenden
            bool needTv = UseTraverse && Target.HasValue && RopeFrom >= 2;
            if (needTv)
            {
                switch (_tvState)
                {
                    case Tv.Return: Enter(Tv.Carried); break;                  // hängt noch am Kran
                    case Tv.Set: Enter(Tv.Raise); break;                       // wieder anheben
                    case Tv.Rise: Enter(Tv.Grab); break;                       // Seile wieder befestigen
                    case Tv.ToHook:
                    case Tv.Unpark: _unparkK = 0f; Enter(Tv.ToTv); break;    // Seile hängen frei → zur Traverse
                }
            }

            switch (_tvState)
            {
                case Tv.Stowed:
                    if (UseTraverse && Target.HasValue && RopeFrom >= 2 && !_carry[0].Visible && !_carry[1].Visible &&
                        (_hookT >= 0.999f || _hook == null))
                        Enter(Tv.Fetch);
                    break;
                case Tv.Fetch: // über den Haken-Ablageplatz
                    if (!Target.HasValue) Enter(Tv.Stowed);
                    else if (AlignedNow()) Enter(Tv.Park);
                    break;
                case Tv.Park: // Haken erst bis knapp über den Wagen absenken, dann langsam hinlegen
                    if (!_parkLowered)
                    {
                        if (_tvT > 0.5f && Mathf.Abs(_hookDrop - ParkDrop(hookPt)) < 0.05f) _parkLowered = true;
                        break;
                    }
                    _hookT = Mathf.MoveTowards(_hookT, 0f, HookParkSpeed * dt);
                    if (_hookT <= 0f)
                    {
                        // Hubseile vom Haken lösen – sie hängen jetzt frei an der Spitze
                        _cablesFree = true;
                        _hookDrop = Mathf.Max(HookMinDrop, Tip.y - hookPt.y);
                        Enter(Tv.ToTv);
                    }
                    break;
                case Tv.ToTv: // Seile hoch, über die Traverse schwenken
                    if (AlignedNow()) Enter(Tv.Grab);
                    break;
                case Tv.Grab: // zur Traverse absenken, Seile einzeln an ihre Punkte führen und befestigen
                    Trim(lug, dt);
                    // Seile erst anschlagen, wenn sie wirklich unten an der Lasche sind (nie in halber Höhe „herbeizaubern“)
                    bool down = Mathf.Abs(_hookDrop - Mathf.Max(HookMinDrop, Tip.y - lug.y)) < 0.05f;
                    if (Reached(lug) || (down && _tvT > 20f)) _kidT = Mathf.MoveTowards(_kidT, 1f, dt / KidMoveTime);
                    if (_kidT >= 1f) Enter(Target.HasValue ? Tv.Raise : Tv.Rise);
                    break;
                case Tv.Raise: // erst Seile langsam straff ziehen, dann anheben
                    _ropeSlack = Mathf.Lerp(1.10f, 1.02f, _tvT / TensionTime);
                    if (_tvT > TensionTime + 0.5f && Mathf.Abs(_hookDrop - _effDrop) < 0.05f) Enter(Target.HasValue ? Tv.Carried : Tv.Return);
                    break;
                case Tv.Carried:
                    if (!Target.HasValue && !anyRope) Enter(Tv.Return);
                    break;
                case Tv.Return: // zurück über den Liegeplatz der Traverse
                    if (AlignedNow()) Enter(Tv.Set);
                    break;
                case Tv.Set: // Traverse ablegen: erst genau ausrichten (Lage + Drehung), dann langsam absenken
                    Trim(lug, dt);
                    if (!_setLowering)
                    {
                        Vector3 dd = GrabPoint - lug;
                        if (new Vector2(dd.x, dd.z).magnitude < 0.3f || _tvT > 15f)
                        {
                            _setLowering = true;
                            _setStartH = Mathf.Max(0.05f, _tv.Root.position.y - _tv.RestPos.y);
                        }
                    }
                    else if (Mathf.Abs(_hookDrop - Mathf.Max(HookMinDrop, Tip.y - lug.y)) < 0.03f || _tvT > 60f) Enter(Tv.Rise);
                    break;
                case Tv.Rise: // Seile lockern, einzeln lösen und hochziehen
                    _ropeSlack = Mathf.Lerp(1.02f, 1.10f, _tvT / 0.8f);
                    if (_tvT > 0.8f) _kidT = Mathf.MoveTowards(_kidT, 0f, dt / KidMoveTime);
                    if (_kidT <= 0f && _tvT > 1.2f && Mathf.Abs(_hookDrop - _effDrop) < 0.05f)
                    {
                        _tv.PutDown();
                        Enter(Tv.ToHook);
                    }
                    break;
                case Tv.ToHook: // Ausleger fährt direkt in die Endlage (der Haken liegt darunter)
                    if (Mathf.Abs(Mathf.DeltaAngle(_yaw, _restYaw)) < 0.3f && Mathf.Abs(Mathf.DeltaAngle(_pitch, _restPitch)) < 0.3f &&
                        Mathf.Abs(_dist - _restDist) < 0.05f)
                        Enter(Tv.Unpark);
                    break;
                case Tv.Unpark: // in der Endlage: Seile absenken und wieder am Haken anschlagen
                    if (Mathf.Abs(_hookDrop - Mathf.Max(HookMinDrop, Tip.y - hookPt.y)) < 0.03f || _tvT > 10f)
                        _unparkK = Mathf.MoveTowards(_unparkK, 1f, dt / 1.5f);
                    if (_unparkK >= 1f)
                    {
                        _unparkK = 0f;
                        _cablesFree = false; // Haken liegt (hookT = 0) – beim nächsten Einsatz wird er wieder abgehoben
                        _hookT = 0f;
                        _hookDrop = HookBelowTip;
                        Enter(Tv.Stowed);
                    }
                    break;
            }

            _override = Aim(_tvState);
            switch (_tvState)
            {
                case Tv.Grab:
                    _dropOverride = Tip.y - lug.y;    // Seil-Anschlag bis an die Lasche absenken
                    break;
                case Tv.Set:
                    _dropOverride = _setLowering ? Tip.y - lug.y : _hookDrop; // erst ausrichten, dann absenken
                    break;
                case Tv.Unpark:
                    _dropOverride = Tip.y - hookPt.y; // Seil-Anschlag bis an den liegenden Haken
                    break;
                case Tv.Raise when _tvT < TensionTime:
                    _dropOverride = _hookDrop;        // erst straff ziehen, Traverse liegt noch
                    break;
                case Tv.Rise when _kidT > 0f:
                    _dropOverride = _hookDrop;        // erst lösen, dann hochziehen
                    break;
                case Tv.Park:
                    _dropOverride = _parkLowered ? _hookDrop : ParkDrop(hookPt);
                    break;
                case Tv.Stowed:
                case Tv.Carried:
                    break;
                default:
                    _dropOverride = HookBelowTip;     // beim Schwenken/Anheben hochgezogen
                    break;
            }
        }

        private static bool AtHook(Tv s) => s == Tv.Fetch || s == Tv.Park; // ToHook/Unpark: Ausleger in der Endlage (Release)
        private static bool AtTraverse(Tv s) => s == Tv.ToTv || s == Tv.Grab || s == Tv.Raise || s == Tv.Return || s == Tv.Set || s == Tv.Rise;

        /// <summary>Seil-Anschlagpunkte des abgelegten Hakens (Welt).</summary>
        private Vector3 RestCables => _cables != null && _cables.parent != null ? _cables.parent.TransformPoint(_cablesRestPos) : _tv.RestLug;

        /// <summary>Unteres Ende der Hubseile ohne Haken (Welt).</summary>
        private Vector3 CablesPoint => Tip + Vector3.down * _hookDrop + _hangFwd * HookTowardTip;

        private Vector3 GrabPoint => _cablesFree ? CablesPoint : HookBottom;

        private bool Reached(Vector3 p)
        {
            Vector3 d = GrabPoint - p;
            float h = new Vector2(d.x, d.z).magnitude;
            return Mathf.Abs(_hookDrop - Mathf.Max(HookMinDrop, Tip.y - p.y)) < 0.03f && h < 0.25f;
        }

        private void Enter(Tv s)
        {
            if (s == Tv.Raise || s == Tv.Rise)
            {
                _tvFromPos = _tv.Root.position;
                _tvFromRot = _tv.Root.rotation;
                if (s == Tv.Raise) { _tvYaw = YawOf(_tv.Root.forward); _raiseYaw0 = _tvYaw; }
            }
            if (s == Tv.Fetch || s == Tv.ToTv || s == Tv.Return || s == Tv.ToHook) { _yawTrim = 0f; _pitchTrim = 0f; }
            if (s == Tv.Park) _parkLowered = false;
            if (s == Tv.Set) _setLowering = false;
            if (s == Tv.Stowed || s == Tv.Grab) _ropeSlack = 1.02f;
            ModLog.Info($"Kran {_unit?.Crane?.ID}: Traverse {_tvState} → {s}");
            _tvState = s;
            _tvT = 0f;
        }

        private bool AlignedNow()
        {
            if (_hookT < 0.999f && _hook != null && !_cablesFree) return false;
            Desired(out float ty, out float tp, out _);
            return Mathf.Abs(Mathf.DeltaAngle(_yaw, ty)) < 1.5f && Mathf.Abs(Mathf.DeltaAngle(_pitch, tp)) < 1.5f &&
                   Mathf.Abs(_hookDrop - _effDrop) < 0.3f;
        }

        /// <summary>Hubwerk-Abstand, bei dem die Hakenunterkante 0,4 m über dem Ablageplatz hängt.</summary>
        private float ParkDrop(Vector3 hookPt) => Tip.y - HookLength - (hookPt.y + 0.4f);

        /// <summary>
        /// Traverse am Seil: nie so weit hochziehen, dass sie den Ausleger berührt. Die Unterseite des Auslegers fällt
        /// hinter der Spitze mit tan(Auslegerwinkel) ab – je steiler, desto tiefer muss die Traverse hängen.
        /// </summary>
        private float TraverseMinDrop()
        {
            if (!HasTraverse) return 0f;
            Vector3 bf = _hangFwd;
            Vector3 ax = Vector3.ProjectOnPlane(_tv.Root.forward, Vector3.up).normalized;
            Vector3 ay = Vector3.ProjectOnPlane(_tv.Root.right, Vector3.up).normalized;
            float ext = Mathf.Abs(Vector3.Dot(ax, bf)) * TraverseAsset.Length * 0.5f + Mathf.Abs(Vector3.Dot(ay, bf)) * TraverseAsset.Width * 0.5f;
            if (_geo == null) _geo = CraneGeo.Measure(_unit);
            return _geo.TraverseDrop(_pitch, ext);
        }
        private CraneGeo _geo;
        private bool _setLowering;
        private float _raiseYaw0;

        /// <summary>Traverse hat sich über dem Wrack fertig zum Wrack gedreht (erst dann werden die Seile geführt).</summary>
        private bool TvYawSettled() =>
            !TraverseYaw.HasValue || Mathf.Abs(Mathf.DeltaAngle(_tvYaw, NearestYaw(_tvYaw, YawOf(TraverseYaw.Value)))) < 2f;

        /// <summary>Traverse hängt über dem Wrack (Ausleger steht dort) oder ist schon am Wrack angeschlagen.</summary>
        private bool OverWreck()
        {
            if (AnyTvRopeOut() || TvRopesGuided) return true;
            Vector3? t = _override ?? Target;
            if (!t.HasValue) return false;
            Vector3 d = GrabPoint - t.Value;
            return new Vector2(d.x, d.z).magnitude < 1.0f;
        }
        private float _setStartH = 1f;

        /// <summary>Feinausrichtung: Turm und Ausleger nachführen, bis das Seilende genau über dem Ziel hängt.</summary>
        private void Trim(Vector3 p, float dt)
        {
            Vector3 axis = _unit.Pivot.position;
            Vector3 m = GrabPoint - axis, q = p - axis;
            m.y = 0f;
            q.y = 0f;
            if (m.sqrMagnitude < 0.01f || q.sqrMagnitude < 0.01f) return;
            float dyaw = Vector3.SignedAngle(m, q, Vector3.up);
            _yawTrim = Mathf.Clamp(_yawTrim + Mathf.Clamp(dyaw, -5f, 5f) * 2f * dt, -15f, 15f);
            float dr = m.magnitude - q.magnitude; // > 0: zu weit außen → Ausleger steiler
            _pitchTrim = Mathf.Clamp(_pitchTrim + Mathf.Clamp(dr, -2f, 2f) * 15f * dt, -20f, 20f);
        }

        private static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        /// <summary>Traverse ist symmetrisch: von yaw und yaw+180° den näheren nehmen.</summary>
        private static float NearestYaw(float current, float want) =>
            Mathf.Abs(Mathf.DeltaAngle(current, want)) <= 90f ? want : want + 180f;

        /// <summary>Hubwerk-Abstand Spitze → Gehänge, damit dessen Unterkante auf bottomY liegt (Haken bzw. Traverse).</summary>
        public float DropForBottom(float bottomY) =>
            _cablesFree && HasTraverse ? Tip.y - TraverseAsset.Lug.y - bottomY : Tip.y - HookLength - bottomY;

        private void UpdateTraverse()
        {
            if (!HasTraverse) return;
            bool attached = _tvState == Tv.Raise || _tvState == Tv.Carried || _tvState == Tv.Return || _tvState == Tv.Set;
            if (attached)
            {
                // Traverse hängt quer zum Ausleger (beim Heben, Schwenken, Zurückbringen). Erst über dem Wrack dreht sie sich
                // zum Wrack, beim Ablegen dreht sie sich während des Absenkens zum Flachwagen (siehe unten).
                float cross = NearestYaw(_tvYaw, YawOf(_hangFwd) + 90f);
                float want = cross;
                bool follow = false; // am Wrack angeschlagen: dem Wrack folgen (das dreht sich selbst langsam)
                if (_tvState == Tv.Carried && TraverseYaw.HasValue && OverWreck())
                {
                    want = NearestYaw(_tvYaw, YawOf(TraverseYaw.Value));
                    follow = AnyTvRopeOut() || TvRopesGuided;
                }
                if (_tvState == Tv.Raise)
                {
                    // beim Anheben: Drehung an die Höhe gekoppelt (wie beim Ablegen) – über die ersten 2,5 m gleichmäßig quer
                    float h = CablesPoint.y - _tv.RestLug.y;
                    float k = _tvT < TensionTime ? 0f : Mathf.Clamp01(h / 2.5f);
                    k = k * k * (3f - 2f * k);
                    _tvYaw = Mathf.LerpAngle(_raiseYaw0, NearestYaw(_raiseYaw0, YawOf(_hangFwd) + 90f), k);
                }
                else
                {
                    // sonst weich und langsam (höchstens 20 °/s, bremst kurz vor dem Ziel ab); angeschlagen: dem Wrack folgen
                    float yawErr = Mathf.Abs(Mathf.DeltaAngle(_tvYaw, want));
                    float yawSpeed = follow ? 90f : 20f * Mathf.Lerp(0.2f, 1f, Mathf.Clamp01(yawErr / 20f));
                    _tvYaw = Mathf.MoveTowardsAngle(_tvYaw, want, yawSpeed * Time.deltaTime);
                }
                Quaternion rot = Quaternion.Euler(0f, _tvYaw, 0f);
                Vector3 pos = CablesPoint - rot * TraverseAsset.Lug; // hängt an der Lasche direkt an den Hubseilen
                if (_tvState == Tv.Set && _setLowering)
                {
                    // beim Absenken den letzten Rest Lage/Drehung weich auf den Liegeplatz führen – landet genau, ohne Sprung
                    float k = Mathf.Clamp01(1f - (pos.y - _tv.RestPos.y) / _setStartH);
                    k = k * k * (3f - 2f * k);
                    Vector3 rp = _tv.RestPos;
                    pos = new Vector3(Mathf.Lerp(pos.x, rp.x, k), pos.y, Mathf.Lerp(pos.z, rp.z, k));
                    rot = Quaternion.Slerp(rot, _tv.RestRot, k);
                }
                if (_tvState == Tv.Raise)
                {
                    float k = Mathf.Clamp01(_tvT / 1.2f);
                    k = k * k * (3f - 2f * k);
                    pos = Vector3.Lerp(_tvFromPos, pos, k);
                    rot = Quaternion.Slerp(_tvFromRot, rot, k);
                }
                _tv.SetWorld(pos, rot);
            }
            else if (_tvState == Tv.Rise)
            {
                float k = Mathf.Clamp01(_tvT / 1.2f);
                k = k * k * (3f - 2f * k);
                _tv.SetWorld(Vector3.Lerp(_tvFromPos, _tv.RestPos, k), Quaternion.Slerp(_tvFromRot, _tv.RestRot, k));
            }
        }

        /// <summary>Haken nach CCL (Update) und dem Bewegungsfilter positionieren, damit er nicht hinterherhinkt.</summary>
        /// <summary>Hubwerk bewegt gerade Haken bzw. Traverse auf oder ab (für den Windensound).</summary>
        public bool HoistMoving { get; private set; }
        private float _prevDrop = float.NaN;

        private void LateUpdate()
        {
            if (_restored || _ref == null) return;
            if (!float.IsNaN(_prevDrop)) HoistMoving = Mathf.Abs(_hookDrop - _prevDrop) > 0.02f * Time.deltaTime; // > 2 cm/s
            _prevDrop = _hookDrop;
            UpdateHook();
            UpdateTraverse();
            TightenRopes();
            UpdateRope();
            UpdateTvRopes();
        }

        // ------------------------------------------------------------------ Verlet-Seile

        private static bool TryGetEnds(RopeBehaviour rb, out Transform a, out Transform b, out int segments)
        {
            a = b = null;
            segments = 0;
            if (rb == null || rb.pins == null) return false;
            int min = int.MaxValue, max = int.MinValue;
            foreach (var pin in rb.pins)
            {
                if (!pin.active || pin.pinnedToTransform == null) continue;
                if (pin.pointIndex < min) { min = pin.pointIndex; a = pin.pinnedToTransform; }
                if (pin.pointIndex > max) { max = pin.pointIndex; b = pin.pinnedToTransform; }
            }
            segments = max - min;
            return a != null && b != null && a != b && segments > 0;
        }

        private void CollectRopes()
        {
            _ropes.Clear();
            try
            {
                foreach (var rb in _unit.Crane.GetComponentsInChildren<RopeBehaviour>(true))
                {
                    Rope rope = rb.GetRope();
                    if (rope == null || !rope.sticks.IsCreated || !TryGetEnds(rb, out var a, out var b, out int seg)) continue;
                    rope.Complete();
                    var orig = new float[rope.sticks.Length];
                    for (int i = 0; i < orig.Length; i++) orig[i] = rope.sticks[i].length;
                    _ropes.Add(new RopeInfo { Behaviour = rb, A = a, B = b, Segments = seg, Original = orig });
                }
                ModLog.Info($"Kran {_unit.Crane.ID}: {_ropes.Count} Seile werden gestrafft");
            }
            catch (Exception ex)
            {
                ModLog.Warn("Kranseile konnten nicht übernommen werden: " + ex.Message);
                _ropes.Clear();
            }
        }

        /// <summary>Alle Stab-Längen eines Seils setzen (vorher laufenden Verlet-Job abschließen).</summary>
        private static void SetStickLength(Rope rope, float length)
        {
            rope.Complete();
            var sticks = rope.sticks;
            for (int i = 0; i < sticks.Length; i++)
            {
                Stick st = sticks[i];
                st.length = length;
                sticks[i] = st;
            }
        }

        private void TightenRopes()
        {
            for (int r = _ropes.Count - 1; r >= 0; r--)
            {
                var info = _ropes[r];
                try
                {
                    Rope rope = info.Behaviour != null ? info.Behaviour.GetRope() : null;
                    if (rope == null || !rope.sticks.IsCreated || info.A == null || info.B == null)
                    {
                        _ropes.RemoveAt(r);
                        continue;
                    }
                    float orig = info.Original.Length > 0 ? info.Original[0] : 0.1f;
                    float d = Vector3.Distance(info.A.position, info.B.position);
                    // straff mit 2 % Durchhang; nie länger als 150 % des Originals (sonst reißt nichts, sieht aber falsch aus)
                    float len = Mathf.Clamp(d * _ropeSlack / info.Segments, 0.01f, orig * 1.5f);
                    SetStickLength(rope, len);
                }
                catch
                {
                    _ropes.RemoveAt(r);
                }
            }
        }

        private void RestoreRopes()
        {
            foreach (var info in _ropes)
            {
                try
                {
                    Rope rope = info.Behaviour != null ? info.Behaviour.GetRope() : null;
                    if (rope == null || !rope.sticks.IsCreated) continue;
                    rope.Complete();
                    var sticks = rope.sticks;
                    for (int i = 0; i < sticks.Length && i < info.Original.Length; i++)
                    {
                        Stick st = sticks[i];
                        st.length = info.Original[i];
                        sticks[i] = st;
                    }
                }
                catch { }
            }
            _ropes.Clear();
        }

        private void DestroySlings()
        {
            if (_slings == null) return;
            foreach (var r in _slings) r?.Destroy();
            _slings = null;
        }

        private void UpdateProxy()
        {
            Vector3 dir = _unit.Crane.transform.TransformDirection(Quaternion.Euler(-_pitch, _yaw, 0f) * Vector3.forward);
            _proxy.position = _ref.position + dir * _dist;
        }

        private void UpdateHook()
        {
            if (_hook == null || _hook.parent == null) return;

            Transform parent = _hook.parent;
            Vector3 restPos = parent.TransformPoint(_hookRestPos);
            Quaternion restRot = parent.rotation * _hookRestRot;

            // senkrecht hängend, in Richtung des Auslegers gedreht
            Vector3 fwd = Vector3.ProjectOnPlane(_ref.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.ProjectOnPlane(_unit.Crane.transform.forward, Vector3.up);
            // aufgerichtet: echte Haken-Längsachse (Unterkante → Seil-Anschlag) zeigt genau senkrecht nach oben
            Vector3 axisLocal = _hookTop - _hookBottom;
            if (axisLocal.sqrMagnitude < 0.0001f) axisLocal = Vector3.forward;
            axisLocal.Normalize();
            Vector3 refLocal = Vector3.ProjectOnPlane(Vector3.up, axisLocal);
            if (refLocal.sqrMagnitude < 0.0001f) refLocal = Vector3.ProjectOnPlane(Vector3.right, axisLocal);
            Quaternion localFrame = Quaternion.LookRotation(axisLocal, refLocal.normalized);
            Quaternion hangRot = Quaternion.LookRotation(Vector3.up, -fwd.normalized) * Quaternion.Inverse(localFrame);
            // Hubwerk: Haken wird an den (mitgelängten) Hubseilen auf- und abgelassen
            // ganz hochgezogen hängt der Haken 0,5 m unter der Spitze
            float wantDrop = _dropOverride >= 0f ? Mathf.Max(_dropOverride, HookMinDrop)
                : HookDropTarget > 0f ? Mathf.Max(HookDropTarget, HookMinDrop) : HookBelowTip;
            bool tvOnRope = _tvState == Tv.Raise || _tvState == Tv.Carried || _tvState == Tv.Return || _tvState == Tv.Set;
            if (tvOnRope) wantDrop = Mathf.Max(wantDrop, TraverseMinDrop());
            _effDrop = wantDrop;
            // Hubwerk: Einstellung „Hubgeschwindigkeit (ohne Last)“, kurz vor dem Ziel weich abbremsen
            float hoistEase = Mathf.Lerp(0.15f, 1f, Mathf.Clamp01(Mathf.Abs(wantDrop - _hookDrop) / 1.0f));
            float hoist = HoistSpeed > 0f ? HoistSpeed : Main.S.craneHoistSpeed;
            // leere Traverse = ohne Last: normale Hubgeschwindigkeit, nur weiches Abbremsen kurz vor dem Ziel
            _hookDrop = Mathf.MoveTowards(_hookDrop, wantDrop, hoist * hoistEase * Time.deltaTime);
            Vector3 hangPos = Tip + Vector3.down * _hookDrop - hangRot * _hookTop + fwd.normalized * HookTowardTip;
            _hangFwd = fwd.normalized;
            if (_cablesFree)
            {
                // Haken liegt auf dem Wagen, die Hubseile hängen frei bzw. tragen die Traverse
                _hook.SetPositionAndRotation(restPos, restRot);
                if (_cables != null)
                {
                    float uk = _unparkK * _unparkK * (3f - 2f * _unparkK);
                    Quaternion restCablesRot = _cables.parent != null ? _cables.parent.rotation * _cablesRestRot : _cablesRestRot;
                    _cables.SetPositionAndRotation(Vector3.Lerp(CablesPoint, RestCables, uk),
                        Quaternion.Slerp(hangRot * _cablesInHookRot, restCablesRot, uk));
                }
                PlaceCableKids(true);
                return;
            }
            PlaceCableKids(false);

            float t = _hookT * _hookT * (3f - 2f * _hookT);
            Vector3 pos = Vector3.Lerp(restPos, hangPos, t);
            if (t > 0f && t < 1f) pos += Vector3.up * Mathf.Sin(t * Mathf.PI) * (_tvState == Tv.Park ? 0.1f : 0.6f); // vom Wagen abheben statt durchziehen
            Quaternion rot = Quaternion.Slerp(restRot, hangRot, t);
            _hook.SetPositionAndRotation(pos, rot);

            if (_cables != null)
            {
                // Hubseile greifen beim Hängen genau oben am Haken an (nicht daneben)
                Vector3 cablesPos = Vector3.Lerp(_hook.TransformPoint(_cablesInHookPos), _hook.TransformPoint(_hookTop), t);
                _cables.SetPositionAndRotation(cablesPos, _hook.rotation * _cablesInHookRot);
            }
        }

        /// <summary>Hakenmaul (Welt): hier greifen die Anschlagseile zum Wrack an.</summary>
        public Vector3 HookMouth => HookBottom + Vector3.up * SlingRaise;

        private Vector3 HookBottom => _hook != null ? _hook.TransformPoint(_hookBottom) : Tip + Vector3.down * _hookDrop;

        private readonly int[] _slingCorner = { 0, 1, 0, 1, 2, 3, 0, 1, 2, 3 };

        private bool TraverseOnRope => HasTraverse && UseTraverse &&
            (_tvState == Tv.Raise || _tvState == Tv.Carried || _tvState == Tv.Return || _tvState == Tv.Set);

        // ------------------------------------------------------------------ Traversenseile + Spanngurte

        /// <summary>Job: Wrack, Unterkanten der Spanngurte (Welt, Index wie RopeTargets 2..5) und Oberkante inkl. Ladung.</summary>
        public TrainCar Wreck;
        public Vector3[] WreckEdges;
        public float WreckTopY;
        public float StrapThickness = 0.075f;
        public Color StrapColor = new Color(0.82f, 0.36f, 0.12f);
        // Spanngurt am Drehgestell: läuft unter dem Wagenboden durch und an beiden Seiten 1,5 m hoch. Das Traversenseil
        // wird außen an der Wagenwand bis ganz nach unten zum (noch lose liegenden) Gurtende geführt und dort eingehängt;
        // erst dann hebt die Traverse und zieht Seil + Gurt straff (Gurt steht dann 1,5 m an der Wand hoch).
        public const float StrapLegLen = 1.5f;
        // Traverse beim Einhängen der Seile nur 0,1 m über Wagen + Ladung (Wunsch). Gespannt hängt sie höher: beim Straffen
        // steigt die Verbindung Seil↔Gurt um die 1,5-m-Gurtlänge an der Wand hoch, die Traverse also mit.
        public const float TvClearance = 0.1f;

        private RopeLine[] _tvLines, _tvStraps;
        private readonly float[] _tvLen = new float[MaxRopes];
        private readonly Vector3[] _arc = new Vector3[40];
        private readonly Vector3[] _arcA = new Vector3[40], _arcB = new Vector3[40];
        private static readonly RaycastHit[] TvHits = new RaycastHit[16];

        private void StartTvGuide(int i)
        {
            // Feste Zuordnung Seil → Spanngurt (eineindeutig, auch wenn das Wrack auf der Seite liegt):
            // Seil = Öse an der Traversen-Ecke (vorn/hinten, links/rechts der Traverse). Gurt = Drehgestell vorn/hinten und
            // Wagenseite links/rechts im Wagen-Koordinatensystem. Die Traverse ist längs zum Wagen ausgerichtet.
            Vector3 corner = _tv.Corner(_slingCorner[i]);
            int best = TvAnchorFor(_slingCorner[i]);
            if (best < 0) return;
            _tvAnchor[i] = best;
            Vector3 edge = WreckEdges[best];
            // Seillänge: reicht von der Traverse (beim Einhängen) bis zum lose liegenden Gurtende unten am Drehgestell.
            // Straff wird es erst, wenn die Traverse so weit gehoben ist, dass Seil + 1,5-m-Gurt gespannt sind.
            Vector3 cornerGuide = new Vector3(corner.x, TvGuideBottomY + TraverseAsset.Corners[0].y, corner.z);
            _tvLen[i] = Mathf.Max(1f, Vector3.Distance(cornerGuide, SlackEye(edge)));
            _tvFrom[i] = _lastTvEnd[i].sqrMagnitude > 0f ? _lastTvEnd[i] : HangEnd(corner, TvRopeLen);
            _tvS[i] = 0f;
            _tvr[i] = TvR.Guide;
        }

        /// <summary>Spanngurt-Index (2..5) für die Traversen-Ecke k – jede Ecke bekommt genau einen anderen Gurt.</summary>
        private int TvAnchorFor(int k)
        {
            if (Wreck == null || WreckEdges == null || WreckEdges.Length < 6) return -1;
            Transform car = Wreck.transform;
            Vector3 fwd = Vector3.ProjectOnPlane(car.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.ProjectOnPlane(car.up, Vector3.up);
            fwd.Normalize();
            Vector3 lat = Vector3.Cross(Vector3.up, fwd); // „rechts“ des aufrecht stehenden Wagens
            Vector3 cl = TraverseAsset.Corners[k];
            float tz = Vector3.Dot(_tv.Root.forward, fwd) >= 0f ? 1f : -1f;
            float tx = Vector3.Dot(_tv.Root.right, lat) >= 0f ? 1f : -1f;
            bool wantFront = cl.z * tz >= 0f, wantRight = cl.x * tx >= 0f;
            // Drehgestell: welches der beiden Paare liegt vorn (Wagen-z)?
            float z0 = car.InverseTransformPoint(WreckEdges[2]).z, z1 = car.InverseTransformPoint(WreckEdges[4]).z;
            int bogie = (z0 >= z1) == wantFront ? 2 : 4;
            // Seite: welches Ende des Paars liegt rechts (Wagen-x)?
            float x0 = car.InverseTransformPoint(WreckEdges[bogie]).x, x1 = car.InverseTransformPoint(WreckEdges[bogie + 1]).x;
            return (x0 >= x1) == wantRight ? bogie : bogie + 1;
        }

        private void FreeTvRope(int i)
        {
            _tvFrom[i] = _lastTvEnd[i];
            _tvS[i] = 0f;
            _tvr[i] = TvR.Free;
        }

        private readonly Vector3[] _lastTvEnd = new Vector3[MaxRopes];

        /// <summary>Herabhängendes Seil: liegt es unten auf etwas auf, ist es nur bis dorthin zu sehen (Rest liegt dort).</summary>
        private Vector3 HangEnd(Vector3 corner, float len)
        {
            // hängt gerade nach unten – das Wrack beeinflusst das Seil nicht (nur der Boden bzw. andere Dinge darunter)
            float best = corner.y - len;
            int n = Physics.RaycastNonAlloc(corner + Vector3.down * 0.05f, Vector3.down, TvHits, len, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++)
            {
                Collider c = TvHits[k].collider;
                if (c == null || RerailPlanner.IsNonSolid(c)) continue;
                if (Wreck != null && TrainCar.Resolve(c.transform) == Wreck) continue;
                if (TvHits[k].point.y + 0.03f > best) best = TvHits[k].point.y + 0.03f;
            }
            return new Vector3(corner.x, best, corner.z);
        }

        private bool TvRopesVisible => Main.S.craneShowRope && HasTraverse && UseTraverse &&
            ((_tvState == Tv.Raise && _tvT > TensionTime) || _tvState == Tv.Carried || _tvState == Tv.Return || _tvState == Tv.Set);

        /// <summary>
        /// 4 Traversenseile: hängen lose an den Ösen, sobald die Traverse angehoben ist → werden außen am Wagen zu den
        /// Spanngurten geführt → Seil + Gurt bilden EINEN gleichmäßigen Bogen (läuft um den Wagenkasten herum, nicht hindurch)
        /// → die Traverse zieht ihn straff. Gelöst schwingen die Seile zurück und hängen wieder.
        /// </summary>
        private void UpdateTvRopes()
        {
            bool show = TvRopesVisible || AnyTvRopeOut();
            if (!show)
            {
                if (_tvLines != null) foreach (var r in _tvLines) r?.SetVisible(false);
                if (_tvStraps != null) foreach (var r in _tvStraps) r?.SetVisible(false);
                if (!TraverseOnRope) for (int i = 2; i < MaxRopes; i++) { _tvr[i] = TvR.Hang; _lastTvEnd[i] = Vector3.zero; }
                return;
            }
            if (_tvLines == null)
            {
                RopeBehaviour template = null;
                foreach (var info in _ropes)
                    if (RopeLine.IsCraneHoistRope(info.Behaviour)) { template = info.Behaviour; break; }
                if (template == null && _ropes.Count > 0) template = _ropes[0].Behaviour;
                _tvLines = new RopeLine[6];
                _tvStraps = new RopeLine[6];
                Vector3 p = _tv.Root.position;
                for (int i = 2; i < 6; i++)
                {
                    _tvLines[i] = RopeLine.Create("RRR_TvRope" + (i - 1), _unit.Crane.transform, template, p, p + Vector3.down, 24);
                    _tvStraps[i] = RopeLine.Create("RRR_TvStrap" + (i - 1), _unit.Crane.transform, template, p, p + Vector3.down, 10,
                        StrapThickness, StrapColor, 1f);
                }
            }
            float dt = Time.deltaTime;
            for (int i = 2; i < 6; i++)
            {
                Vector3 corner = _tv.Corner(_slingCorner[i]);
                Vector3 hang = HangEnd(corner, TvRopeLen);
                int ai = _tvAnchor[i];
                bool hasEdge = WreckEdges != null && ai < WreckEdges.Length && Wreck != null;
                Vector3 edge = hasEdge ? WreckEdges[ai] : hang;
                Vector3 eye = hasEdge ? EyePoint(corner, edge) : hang;
                RopeLine rope = _tvLines[i], strap = _tvStraps[i];
                rope.SetVisible(true);
                bool strapOn = false;
                int n;
                switch (_tvr[i])
                {
                    case TvR.Guide when hasEdge:
                    {
                        // vom herabhängenden Ende erst seitlich neben die Wagenwand, dort außen an der Wand bis
                        // ganz nach unten auf Höhe des Gurts am Drehgestell, dann zum Gurt und einhängen
                        Vector3 p0 = _tvFrom[i];
                        Vector3 slack = ArcJunction(corner, edge, _tvLen[i]);
                        Vector3 pOut = OutsideOf(p0, edge);
                        Vector3 p1 = new Vector3(pOut.x, slack.y, pOut.z);
                        float d0 = Vector3.Distance(p0, pOut), d1 = Vector3.Distance(pOut, p1), d2 = Vector3.Distance(p1, slack);
                        _tvS[i] += RopeCarry.CarrySpeed * dt;
                        float sp = _tvS[i];
                        Vector3 end = sp <= d0 ? Vector3.Lerp(p0, pOut, d0 > 0.001f ? sp / d0 : 1f)
                            : sp <= d0 + d1 ? Vector3.Lerp(pOut, p1, d1 > 0.001f ? (sp - d0) / d1 : 1f)
                            : Vector3.Lerp(p1, slack, d2 > 0.001f ? Mathf.Clamp01((sp - d0 - d1) / d2) : 1f);
                        if (sp >= d0 + d1 + d2) _tvr[i] = TvR.Fixed;
                        _lastTvEnd[i] = end;
                        n = BuildArc(corner, end, _tvLen[i], 24, _arc);
                        rope.Taut = false;
                        rope.SetPath(_arc, n);
                        break;
                    }
                    case TvR.Fixed when hasEdge:
                    {
                        // Seil + 1,5-m-Gurt bilden EINEN gleichmäßig durchhängenden Bogen von der Traversen-Ecke bis zur
                        // Bodenkante am Drehgestell. Hebt die Traverse, wird der Bogen flacher, bis beides straff ist.
                        float total = RopesTaut ? 0f : _tvLen[i] + StrapLegLen;
                        n = BuildArc(corner, edge, total, 36, _arc);
                        SplitArc(_arc, n, _tvLen[i], out int na, out int nb);
                        _lastTvEnd[i] = _arcA[na - 1];
                        rope.Taut = false;
                        rope.SetPath(_arcA, na);
                        strap.SetVisible(true);
                        strap.Taut = false;
                        strap.SetPath(_arcB, nb);
                        strapOn = true;
                        break;
                    }
                    case TvR.Free:
                    {
                        _tvS[i] += dt;
                        float k = Mathf.Clamp01(_tvS[i] / 1.5f);
                        k = k * k * (3f - 2f * k);
                        Vector3 end = Vector3.Lerp(_tvFrom[i], hang, k);
                        if (_tvS[i] >= 1.5f) _tvr[i] = TvR.Hang;
                        _lastTvEnd[i] = end;
                        n = BuildArc(corner, end, Mathf.Max(_tvLen[i], Vector3.Distance(corner, end)), 24, _arc);
                        rope.SetPath(_arc, n);
                        break;
                    }
                    default:
                    {
                        if (_tvr[i] != TvR.Hang) FreeTvRope(i);
                        _lastTvEnd[i] = hang;
                        _arc[0] = corner;
                        _arc[1] = hang;
                        rope.SetPath(_arc, 2);
                        break;
                    }
                }
                if (!strapOn) strap.SetVisible(false);
            }
        }

        /// <summary>p (gleiche Höhe) seitlich so weit nach außen, dass ein Seil dort neben der Wagenwand herabhängt.</summary>
        private Vector3 OutsideOf(Vector3 p, Vector3 edge)
        {
            Transform t = Wreck.transform;
            Bounds b = Wreck.Bounds;
            Vector3 lp = t.InverseTransformPoint(p);
            float side = t.InverseTransformPoint(edge).x - b.center.x >= 0f ? 1f : -1f;
            float want = b.extents.x + 0.3f;
            if ((lp.x - b.center.x) * side < want) lp.x = b.center.x + side * want;
            Vector3 w = t.TransformPoint(lp);
            w.y = p.y;
            return w;
        }

        /// <summary>Höhe der Traversen-Unterkante beim Einhängen der Seile (Welt).</summary>
        public float TvGuideBottomY => WreckTopY + TvClearance;

        /// <summary>
        /// Höhe der Traversen-Unterkante (Welt), bei der alle eingehängten Seile samt 1,5-m-Gurt straff sind.
        /// </summary>
        public float TvTautBottomY
        {
            get
            {
                float best = WreckTopY + TvClearance + 0.05f;
                if (!HasTraverse || WreckEdges == null) return best;
                for (int i = 2; i < 6; i++)
                {
                    if (_tvr[i] != TvR.Fixed && _tvr[i] != TvR.Guide) continue;
                    int ai = _tvAnchor[i];
                    if (ai >= WreckEdges.Length) continue;
                    Vector3 corner = _tv.Corner(_slingCorner[i]), edge = WreckEdges[ai];
                    float h = new Vector2(corner.x - edge.x, corner.z - edge.z).magnitude;
                    float total = _tvLen[i] + StrapLegLen;
                    float v = Mathf.Sqrt(Mathf.Max(0f, total * total - h * h));
                    best = Mathf.Max(best, edge.y + v - TraverseAsset.Corners[0].y);
                }
                return best;
            }
        }

        private readonly Vector3[] _jArc = new Vector3[40];

        /// <summary>Verbindung Seil ↔ Gurt auf dem gemeinsamen Durchhang-Bogen (Länge Seil + 1,5 m Gurt).</summary>
        private Vector3 ArcJunction(Vector3 corner, Vector3 edge, float ropeLen)
        {
            int n = BuildArc(corner, edge, ropeLen + StrapLegLen, 36, _jArc);
            float total = 0f;
            for (int k = 1; k < n; k++) total += Vector3.Distance(_jArc[k - 1], _jArc[k]);
            float cut = Mathf.Max(0.1f, total - StrapLegLen), acc = 0f;
            for (int k = 1; k < n; k++)
            {
                float sl = Vector3.Distance(_jArc[k - 1], _jArc[k]);
                if (acc + sl >= cut) return Vector3.Lerp(_jArc[k - 1], _jArc[k], sl > 0.0001f ? (cut - acc) / sl : 0f);
                acc += sl;
            }
            return edge;
        }

        /// <summary>Lose liegendes Gurtende: unten am Drehgestell, knapp außen neben der Bodenkante.</summary>
        private Vector3 SlackEye(Vector3 edge)
        {
            Transform t = Wreck.transform;
            Vector3 el = t.InverseTransformPoint(edge);
            float side = el.x - Wreck.Bounds.center.x >= 0f ? 1f : -1f;
            return t.TransformPoint(el + new Vector3(side * 0.12f, -0.05f, 0f));
        }

        /// <summary>Unterkante des Gehänges (Traverse bzw. Haken, Welt) – das Wrack darf nie darüber hinaus gehoben werden.</summary>
        public float CarrierBottomY => TraverseOnRope ? _tv.Root.position.y : HookBottom.y;

        /// <summary>Gurt-Ende am Seil: kurz über der Bodenkante am Drehgestell, nie in der Wagenwand.</summary>
        private Vector3 EyePoint(Vector3 corner, Vector3 edge)
        {
            Transform t = Wreck.transform;
            Vector3 el = t.InverseTransformPoint(edge);
            Vector3 dl = t.InverseTransformDirection(corner - edge);
            if (dl.sqrMagnitude < 0.01f) dl = Vector3.up;
            Vector3 l = el + dl.normalized * StrapLegLen;
            float cx = Wreck.Bounds.center.x;
            if (Mathf.Abs(l.x - cx) < Mathf.Abs(el.x - cx)) l.x = el.x;
            return t.TransformPoint(l);
        }

        private Vector3 OutwardAt(Vector3 p)
        {
            Transform t = Wreck.transform;
            float side = t.InverseTransformPoint(p).x - Wreck.Bounds.center.x >= 0f ? 1f : -1f;
            Vector3 o = t.right * side;
            o.y = 0f;
            return o.sqrMagnitude > 0.0001f ? o.normalized : Vector3.right;
        }

        /// <summary>
        /// Durchhang-Bogen von a nach b mit Gesamtlänge len (≤ Abstand → gerade), Punkte aus dem Wagenkasten herausgeschoben
        /// (Seil läuft über die Dachkante bzw. außen an der Wand entlang).
        /// </summary>
        private int BuildArc(Vector3 a, Vector3 b, float len, int n, Vector3[] outPts)
        {
            n = Mathf.Clamp(n, 2, outPts.Length);
            float d = Vector3.Distance(a, b);
            float sag = len > d ? Mathf.Sqrt(3f * d * (len - d) / 8f) : 0f;
            for (int k = 0; k < n; k++)
            {
                float t = k / (float)(n - 1);
                outPts[k] = Vector3.Lerp(a, b, t) + Vector3.down * (4f * sag * t * (1f - t));
            }
            // Seile werden NIE vom Wagenkasten verformt
            return n;
        }

        /// <summary>Bogen nach Länge teilen: erst lenA Meter Seil (_arcA), der Rest ist der Gurt (_arcB).</summary>
        private void SplitArc(Vector3[] pts, int n, float lenA, out int na, out int nb)
        {
            float total = 0f;
            for (int k = 1; k < n; k++) total += Vector3.Distance(pts[k - 1], pts[k]);
            // gemeinsamer Bogen ist durch das Herausschieben ggf. länger – Gurt behält seine Länge, das Seil den Rest
            float cut = Mathf.Max(0.1f, total - StrapLegLen);
            float acc = 0f;
            na = 0;
            nb = 0;
            _arcA[na++] = pts[0];
            for (int k = 1; k < n; k++)
            {
                float sl = Vector3.Distance(pts[k - 1], pts[k]);
                if (nb == 0 && acc + sl >= cut)
                {
                    Vector3 c = Vector3.Lerp(pts[k - 1], pts[k], sl > 0.0001f ? (cut - acc) / sl : 0f);
                    _arcA[na++] = c;
                    _arcB[nb++] = c;
                }
                if (nb == 0) _arcA[na++] = pts[k];
                else _arcB[nb++] = pts[k];
                acc += sl;
            }
            if (na < 2) _arcA[na++] = pts[n - 1];
            if (nb < 2) { _arcB[0] = pts[n - 2]; _arcB[1] = pts[n - 1]; nb = 2; }
        }

        private void UpdateRope()
        {
            Vector3[] targets = RopeTargets ?? _lastRopeTargets;
            // Traversenseile sind zu sehen, solange die Traverse frei am Kran hängt (nicht beim Aufnehmen/Ablegen)
            bool tvHang = false; // Traversenseile zeichnet UpdateTvRopes
            bool anyVisible = false;
            foreach (var c in _carry) anyVisible |= c.Visible;
            for (int i = 0; i < _slingWant.Length; i++) anyVisible |= _slingWant[i];
            bool show = (anyVisible || tvHang) && Main.S.craneShowRope && (_hookT >= 0.999f || _hook == null || _cablesFree) &&
                        (targets != null || tvHang);
            if (!show)
            {
                if (_slings != null) foreach (var r in _slings) r?.SetVisible(false);
                // ohne Anzeige trotzdem weiterrechnen, damit der Ablauf nicht hängt
                if (targets != null)
                    for (int i = 0; i < _carry.Length && i < targets.Length; i++)
                        _carry[i].Update(_slingWant[i], RopesTaut, HookBottom, targets[i], Main.S.cranePullSpeed * 4f, Time.deltaTime, out _, out _);
                return;
            }

            Vector3 from = HookBottom;
            int count = Mathf.Min(_carry.Length, Mathf.Max(targets?.Length ?? 0, tvHang ? 6 : 0));
            if (_slings == null || _slings.Length != count)
            {
                DestroySlings();
                RopeBehaviour template = null;
                foreach (var info in _ropes)
                    if (RopeLine.IsCraneHoistRope(info.Behaviour)) { template = info.Behaviour; break; }
                if (template == null && _ropes.Count > 0) template = _ropes[0].Behaviour;
                _slings = new RopeLine[count];
                for (int i = 0; i < count; i++)
                    _slings[i] = RopeLine.Create("RRR_Sling" + (i + 1), _unit.Crane.transform, template, from, from + Vector3.down * 0.3f, 20);
            }
            float speed = Main.S.cranePullSpeed; // Arbeitsgeschwindigkeit
            for (int i = 0; i < _slings.Length; i++)
            {
                RopeCarry c = _carry[i];
                bool hasTarget = targets != null && i < targets.Length;
                bool tvRope = i >= 2 && tvHang;
                if (!hasTarget && !tvRope)
                {
                    _slings[i].SetVisible(false);
                    continue;
                }

                Vector3 start;
                Vector3 target;
                if (tvRope)
                {
                    _slings[i].SetVisible(false); // Traversenseile: UpdateTvRopes
                    continue;
                }
                else
                {
                    // Seil liegt 40 cm höher im Hakenmaul, ±10 cm entlang des Mauls zur Seite des Ziels hin
                    Vector3 mouthAxis = _hook != null ? _hook.up : Vector3.forward; // beim Hängen waagerecht entlang des Auslegers
                    Vector3 mouth = from + Vector3.up * SlingRaise;
                    float side = Vector3.Dot(targets[i] - mouth, mouthAxis) >= 0f ? 1f : -1f;
                    start = mouth + mouthAxis * (SlingSplit * side);
                    target = targets[i];
                    c.HangLength = 0f;
                }

                // Zugseile: so lang wie vorgegeben (5 m), nicht von der Winde gespannt – der Ausleger zieht sie straff
                c.MinLength = i < 2 ? PullRopeLength : 0f;
                c.NoWinchTension = i < 2 && PullRopeLength > 0f;
                if (Retension && !_alignedNow) c.HeldTaut = false; // beim Umgreifen hängen die Seile locker
                if (Retension && _alignedNow && _slingWant[i]) c.Retension(start, target); // erst wenn der Haken über der Mitte steht
                bool taut = c.IsReady && (RopesTaut || c.HeldTaut); // gespannt bleibt gespannt
                c.Update(_slingWant[i] && hasTarget, taut, start, target, speed, Time.deltaTime, out Vector3 end, out float floor);
                if (!c.Visible && !tvRope)
                {
                    _slings[i].SetVisible(false);
                    continue;
                }
                _slings[i].SetVisible(true);
                // straff nur, solange das Seil Last trägt bzw. zieht – sonst hängt es mit seiner Länge durch
                _slings[i].Taut = taut && c.IsTight;
                if (_slings[i].Taut) _slings[i].Set(start, end, Mathf.Max(c.Length, 0.1f), floor);
                else _slings[i].SetSlack(start, end, Mathf.Max(c.Length, 0.1f), floor); // locker: immer sichtbar, liegt am Boden
            }
        }

        private void Restore()
        {
            if (_restored) return;
            _restored = true;
            if (_comps != null && _fTarget != null)
            {
                // abgekuppelt? Dann hat CCL das Ziel selbst gelöscht – nicht wieder setzen
                bool stillCoupled = _unit != null && _unit.Refresh();
                foreach (var c in _comps)
                    if (c != null) _fTarget.SetValue(c, stillCoupled ? _orig : null);
            }
            if (_hook != null)
            {
                _hook.localPosition = _hookRestPos;
                _hook.localRotation = _hookRestRot;
            }
            PlaceCableKids(false);
            if (_cables != null)
            {
                _cables.localPosition = _cablesRestPos;
                _cables.localRotation = _cablesRestRot;
            }
            if (_engine != null) _engine.Stop();
            if (_pneumatic != null) _pneumatic.Stop();
            if (_tv != null) _tv.PutDown();
            _tvState = Tv.Stowed;
            _cablesFree = false;
            _kidT = 0f;
            for (int i = 0; i < MaxRopes; i++) _tvr[i] = TvR.Hang;
            if (_proxy != null) Destroy(_proxy.gameObject);
            RestoreRopes();
            DestroySlings();
            if (_tvLines != null) foreach (var r in _tvLines) r?.Destroy();
            if (_tvStraps != null) foreach (var r in _tvStraps) r?.Destroy();
            _tvLines = _tvStraps = null;
            foreach (var c in _carry) { c.State = RopeCarry.St.Stowed; c.S = 0f; }
            if (_unit?.Crane != null) ModLog.Info($"Kran {_unit.Crane.ID}: Turm in Grundstellung, Haken abgelegt");
            Destroy(this);
        }

        private void OnDestroy() => Restore();
    }

    /// <summary>
    /// Vereinfachte Kran-Geometrie für die Planung: Gelenk des Auslegers liegt H m vor und Hy m über der Turmachse,
    /// Ausleger ArmLen m lang. Für einen Punkt im Radius r um die Turmachse hängt der Haken mittig darüber, wenn
    /// der Ausleger im Winkel acos((r−H)/ArmLen) steht – genau so neigt CraneRig den Ausleger (Ziel = Fahrzeugmitte).
    /// </summary>
    internal sealed class CraneGeo
    {
        public const float MinPitch = 10f;
        public const float MaxPitch = 78f;
        public const float HookDrop = 3.0f;   // Spitze → Unterkante Haken, Haken ganz hochgezogen (0,5 m Seil + Haken)
        public const float HookClear = 0.25f; // Hakenunterkante mindestens so hoch über dem Wagendach

        /// <summary>Flachster Auslegerwinkel, bei dem die Hakenunterkante noch HookClear über absoluter Höhe topY bleibt.</summary>
        public float PitchClearing(float topY) => PitchForTipY(topY + HookClear + HookDrop);

        public Vector3 PivotAbs;
        public float H = 1.5f, Hy = 2.5f, ArmLen = 12.7f;
        public bool Measured;

        public float MaxRadius => H + ArmLen * Mathf.Cos(MinPitch * Mathf.Deg2Rad);
        public float MinRadius => H + ArmLen * Mathf.Cos(MaxPitch * Mathf.Deg2Rad);

        public float PitchForRadius(float r) =>
            Mathf.Acos(Mathf.Clamp((r - H) / ArmLen, Mathf.Cos(MaxPitch * Mathf.Deg2Rad), Mathf.Cos(MinPitch * Mathf.Deg2Rad))) * Mathf.Rad2Deg;

        public float RadiusForPitch(float p) => H + ArmLen * Mathf.Cos(p * Mathf.Deg2Rad);
        public float TipYForPitch(float p) => PivotAbs.y + Hy + ArmLen * Mathf.Sin(p * Mathf.Deg2Rad);

        /// <summary>Auslegerwinkel, bei dem die Spitze auf absoluter Höhe y steht (geklemmt).</summary>
        public float PitchForTipY(float y) =>
            Mathf.Asin(Mathf.Clamp((y - PivotAbs.y - Hy) / ArmLen, Mathf.Sin(MinPitch * Mathf.Deg2Rad), Mathf.Sin(MaxPitch * Mathf.Deg2Rad))) * Mathf.Rad2Deg;

        private static readonly Dictionary<int, KeyValuePair<Transform, Vector3>> _hinges = new Dictionary<int, KeyValuePair<Transform, Vector3>>();

        public static CraneGeo Measure(CraneUnit unit)
        {
            var g = new CraneGeo();
            if (unit?.Crane == null) return g;
            Vector3 move = WorldMover.currentMove;
            Transform pivot = unit.Pivot;
            g.PivotAbs = pivot.position - move;
            try
            {
                // Performance: Gelenk und Spitze (in Gelenk-Koordinaten) einmal je Kran suchen und merken
                int key = unit.Crane.GetInstanceID();
                Transform hinge;
                Vector3 tip;
                if (_hinges.TryGetValue(key, out var hc) && hc.Key != null)
                {
                    hinge = hc.Key;
                    tip = hinge.TransformPoint(hc.Value);
                }
                else
                {
                    hinge = null;
                    var type = CraneRig.CaType;
                    var moved = CraneRig.MovedField;
                    if (type != null)
                        foreach (var c in unit.Crane.GetComponentsInChildren(type, true))
                            if (c != null && c.gameObject.name.StartsWith("pivot_") && c.gameObject.name.Contains("arm"))
                                hinge = (moved?.GetValue(c) as Transform) ?? c.transform;
                    if (hinge == null) hinge = CraneSupport.FindDeep(unit.Crane.transform, "pivot_arm");
                    if (hinge == null) return g;
                    tip = CraneRig.FindTip(unit.Crane.transform, hinge.position + hinge.forward * 12.7f);
                    _hinges[key] = new KeyValuePair<Transform, Vector3>(hinge, hinge.InverseTransformPoint(tip));
                }
                Vector3 hFlat = hinge.position - pivot.position;
                hFlat.y = 0f;
                Vector3 boomFlat = tip - hinge.position;
                boomFlat.y = 0f;
                g.H = hFlat.magnitude * (Vector3.Dot(hFlat, boomFlat) < 0f ? -1f : 1f);
                g.Hy = hinge.position.y - pivot.position.y;
                g.ArmLen = Mathf.Max(3f, Vector3.Distance(tip, hinge.position));
                g.Measured = true;
            }
            catch (Exception ex)
            {
                ModLog.Warn("Kran-Geometrie nicht messbar: " + ex.Message);
            }
            return g;
        }

        /// <summary>
        /// Wie weit die Traverse (Oberkante der Ösen) mindestens unter der Spitze hängt. Die Traverse hängt immer quer zum
        /// Ausleger → bei jedem Auslegerwinkel bis 1 m unter die Spitze (Vorgabe).
        /// </summary>
        public float TraverseDrop(float pitch, float ext) => CraneRig.HookBelowTip;

        /// <summary>Wirksamer Auslegerradius für den Aufgleispunkt: Einstellung, höchstens so weit, wie der Haken reicht.</summary>
        public static float Reach(CraneUnit unit) => Reach(unit, float.NegativeInfinity);

        /// <summary>
        /// Auslegerradius für den Aufgleispunkt (Fahrzeugmitte) = Einstellung. Reicht der Haken nicht bis über die Mitte
        /// (lange Wagen, Wagen hinter den Kran stellen), hängt das Fahrzeug schräg an den Seilen weiter außen.
        /// </summary>
        public static float Reach(CraneUnit unit, float topYAbs) => Main.S.craneReach_m;
    }
}
