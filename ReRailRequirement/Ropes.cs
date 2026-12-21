using System.Collections.Generic;
using System;
using System.Reflection;
using UnityEngine;
using VerletRope;

namespace ReRailRequirement
{
    /// <summary>
    /// Ein physikalisches Seil zwischen zwei frei positionierbaren Punkten.
    /// Basis ist die Kopie eines vorhandenen Verlet-Seils aus dem Spiel (bevorzugt ein Hubseil des BreakdownCrane,
    /// sonst z.B. ein Bremsschlauch). Die Seil-Länge wird laufend an den Abstand der Enden angepasst.
    /// Gibt es kein Vorbild oder schlägt das Kopieren fehl, wird eine einfache Linie gezeichnet.
    /// </summary>
    internal sealed class RopeLine
    {
        private static readonly Color SteelColor = new Color(0.16f, 0.16f, 0.16f);
        private static readonly MethodInfo CloneMethod =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static Material _lineMat;

        private GameObject _root;
        private Transform _a, _b;
        private RopeBehaviour _rb;
        private int _segments;
        private LineRenderer _line;
        private float _slack = 1.01f;

        /// <summary>Länge = Abstand × Slack (wirkt, wenn das Seil nicht straff gezogen wird).</summary>
        public float Slack { get => _slack; set => _slack = Mathf.Max(0.9f, value); }

        public bool IsVerlet => _rb != null;
        public GameObject Root => _root;

        /// <summary>true = Seil wird jedes Frame schnurgerade gespannt (kein Durchhang durch Schwerkraft).</summary>
        public bool Taut;

        // ------------------------------------------------------------------ Vorbild suchen

        /// <summary>Hubseil eines BreakdownCrane (hängt unter "armholder")?</summary>
        public static bool IsCraneHoistRope(RopeBehaviour rb)
        {
            Transform p = rb != null ? rb.transform.parent : null;
            return p != null && p.parent != null && p.parent.name == "armholder";
        }

        /// <summary>Bevorzugt ein Kran-Hubseil (Stahlseil-Optik), sonst irgendein Verlet-Seil der genannten Fahrzeuge bzw. der Szene.</summary>
        public static RopeBehaviour FindTemplate(params TrainCar[] preferCars)
        {
            try
            {
                RopeBehaviour any = null;
                foreach (var rb in UnityEngine.Object.FindObjectsOfType<RopeBehaviour>())
                {
                    if (!Usable(rb)) continue;
                    if (IsCraneHoistRope(rb)) return rb;
                    if (any == null) any = rb;
                }
                if (preferCars != null)
                    foreach (var car in preferCars)
                    {
                        if (car == null) continue;
                        foreach (var rb in car.GetComponentsInChildren<RopeBehaviour>(true))
                            if (Usable(rb)) return rb;
                    }
                return any;
            }
            catch (Exception ex)
            {
                ModLog.Warn("Kein Seil-Vorbild gefunden: " + ex.Message);
                return null;
            }
        }

        private static bool Usable(RopeBehaviour rb) =>
            rb != null && rb.ropeParams != null && rb.GetComponent<RopeMeshGenerator>() != null && rb.GetComponent<MeshRenderer>() != null;

        // ------------------------------------------------------------------ Erzeugen

        /// <param name="parent">Mitbewegtes Objekt (Kran / DM1U), damit Origin-Shifts das Seil mitnehmen.</param>
        /// <param name="tint">Farbe setzen (z.B. wenn ein Bremsschlauch als Vorbild dient), null = Original.</param>
        public static RopeLine Create(string name, Transform parent, RopeBehaviour template, Vector3 from, Vector3 to,
            int numPoints = 16, float thickness = 0f, Color? tint = null, float slack = 1.01f)
        {
            var line = new RopeLine { _slack = slack };
            line._root = new GameObject(name);
            if (parent != null) line._root.transform.SetParent(parent, true);
            line._a = new GameObject("A").transform;
            line._b = new GameObject("B").transform;
            line._a.SetParent(line._root.transform, false);
            line._b.SetParent(line._root.transform, false);
            line._a.position = from;
            line._b.position = to;

            if (template != null)
            {
                try
                {
                    line.BuildVerlet(template, Mathf.Clamp(numPoints, 4, 40), thickness, tint);
                }
                catch (Exception ex)
                {
                    ModLog.Warn("Verlet-Seil konnte nicht erzeugt werden – einfache Linie: " + ex.Message);
                    if (line._rb != null) UnityEngine.Object.Destroy(line._rb.gameObject);
                    line._rb = null;
                }
            }
            line.Set(from, to);
            return line;
        }

        private void BuildVerlet(RopeBehaviour template, int numPoints, float thickness, Color? tint)
        {
            // In einem inaktiven Halter kopieren: so läuft Awake erst, wenn alles umgebaut ist
            var holder = new GameObject("RRR_RopeHolder");
            holder.SetActive(false);
            holder.transform.SetParent(_root.transform, false);

            GameObject go = UnityEngine.Object.Instantiate(template.gameObject, holder.transform);
            go.name = "Rope";
            go.SetActive(true); // Vorbild kann inaktiv sein; der Halter verhindert Awake bis zum Umbau
            go.transform.localScale = Vector3.one;

            // nur Seil + Mesh behalten (keine Kinder, keine Kupplungs-/CCL-Skripte des Vorbilds)
            for (int i = go.transform.childCount - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(go.transform.GetChild(i).gameObject);
            for (int pass = 0; pass < 2; pass++)
                foreach (var c in go.GetComponents<Component>())
                {
                    if (c == null || c is Transform || c is RopeBehaviour || c is RopeMeshGenerator || c is MeshFilter || c is MeshRenderer) continue;
                    UnityEngine.Object.DestroyImmediate(c);
                }

            RopeBehaviour rb = go.GetComponent<RopeBehaviour>();
            RopeMeshGenerator mg = go.GetComponent<RopeMeshGenerator>();
            if (rb == null) throw new InvalidOperationException("RopeBehaviour fehlt in der Kopie");

            var p = (RopeParams)CloneMethod.Invoke(template.ropeParams, null);
            p.numPoints = numPoints;
            p.ropeLength = Mathf.Max(0.2f, Vector3.Distance(_a.position, _b.position));
            p.receiveForcesFrom = null;
            p.floorLevel = float.NegativeInfinity;
            rb.ropeParams = p;
            rb.pins = new System.Collections.Generic.List<Pin>
            {
                new Pin { pointIndex = 0, pinLocalPos = Vector3.zero, active = true, pinnedToTransform = _a },
                new Pin { pointIndex = numPoints - 1, pinLocalPos = Vector3.zero, active = true, pinnedToTransform = _b },
            };
            if (rb.solver == null) rb.solver = UnityEngine.Object.FindObjectOfType<VerletSolver>();
            if (rb.solver == null) throw new InvalidOperationException("kein VerletSolver in der Szene");
            rb.meshGenerator = mg;
            rb.initializeOnAwake = false;
            if (mg != null && thickness > 0f) mg.thickness = thickness;
            if (tint.HasValue)
            {
                var mr = go.GetComponent<MeshRenderer>();
                if (mr != null && mr.material != null) mr.material.color = tint.Value;
            }

            // Seil liegt anfangs gerade vom Start zum Ende (MakeRope baut entlang transform.forward)
            go.transform.SetParent(_root.transform, false);
            UnityEngine.Object.Destroy(holder);
            go.transform.position = _a.position;
            Vector3 dir = _b.position - _a.position;
            // nur um die Hochachse drehen: dann ist "lokal oben" = "Welt oben" und der Seil-Boden (floorLevel) liegt waagerecht
            Vector3 flatDir = new Vector3(dir.x, 0f, dir.z);
            go.transform.rotation = flatDir.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(flatDir, Vector3.up) : Quaternion.identity;
            rb.InitializeRope();
            if (rb.GetRope() == null) throw new InvalidOperationException("Seil nicht initialisiert");

            _rb = rb;
            _segments = numPoints - 1;
        }

        // ------------------------------------------------------------------ Benutzen

        /// <summary>Enden setzen; Länge = Abstand × Durchhang.</summary>
        public void Set(Vector3 from, Vector3 to) => Set(from, to, -1f, float.NegativeInfinity);

        /// <param name="length">feste Seillänge (m); &lt; 0 = Abstand × Slack.</param>
        /// <param name="floorWorldY">Boden für die Seilphysik (Seil bleibt darauf liegen), −∞ = keiner.</param>
        public void Set(Vector3 from, Vector3 to, float length, float floorWorldY)
        {
            if (_root == null) return;
            _a.position = from;
            _b.position = to;
            float dist = Vector3.Distance(from, to);
            float total = length > 0f ? Mathf.Max(length, dist) : dist * _slack;

            if (_rb != null)
            {
                try
                {
                    Rope rope = _rb.GetRope();
                    if (rope != null && rope.sticks.IsCreated)
                    {
                        rope.Complete();
                        float len = Mathf.Max(0.01f, total / _segments);
                        if (_rb.ropeParams != null)
                            _rb.ropeParams.floorLevel = float.IsNegativeInfinity(floorWorldY)
                                ? float.NegativeInfinity
                                : _rb.transform.InverseTransformPoint(new Vector3(from.x, floorWorldY, from.z)).y; // Seilpunkte liegen lokal
                        var sticks = rope.sticks;
                        for (int i = 0; i < sticks.Length; i++)
                        {
                            Stick st = sticks[i];
                            st.length = len;
                            sticks[i] = st;
                        }
                        // gerade erst sichtbar geworden: Seil liegt sofort zwischen den Enden (fällt nicht von irgendwo herab)
                        if (Taut || _snap) Straighten(rope, from, to);
                        _snap = false;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Warn("Verlet-Seil defekt – einfache Linie: " + ex.Message);
                    UnityEngine.Object.Destroy(_rb.gameObject);
                    _rb = null;
                }
            }

            if (_line == null)
            {
                if (_lineMat == null)
                {
                    var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                    if (shader == null) return;
                    _lineMat = new Material(shader) { color = SteelColor };
                }
                _line = _root.AddComponent<LineRenderer>();
                _line.positionCount = 2;
                _line.startWidth = _line.endWidth = 0.04f;
                _line.material = _lineMat;
                _line.startColor = _line.endColor = SteelColor;
                _line.useWorldSpace = true;
            }
            _line.SetPosition(0, from);
            _line.SetPosition(1, to);
        }

        /// <summary>
        /// Seil genau entlang eines Linienzugs legen (z. B. ein Durchhang-Bogen, der um den Wagenkasten herumläuft).
        /// Länge = Länge des Linienzugs; die Punkte werden jedes Mal neu gesetzt (kinematisch, ohne Restschwung).
        /// </summary>
        private readonly Vector3[] _sag = new Vector3[24];

        /// <summary>
        /// Lockeres Seil kinematisch zeichnen: Durchhang-Bogen der Länge length zwischen den Enden, auf dem Boden liegend
        /// (nicht unter floorWorldY). Hängt nicht von der Verlet-Simulation ab – das Seil ist immer sofort zu sehen.
        /// </summary>
        public void SetSlack(Vector3 from, Vector3 to, float length, float floorWorldY)
        {
            int n = _sag.Length;
            float d = Vector3.Distance(from, to);
            float sag = length > d ? Mathf.Sqrt(3f * d * (length - d) / 8f) : 0f;
            for (int k = 0; k < n; k++)
            {
                float t = k / (float)(n - 1);
                Vector3 p = Vector3.Lerp(from, to, t) + Vector3.down * (4f * sag * t * (1f - t));
                if (!float.IsNegativeInfinity(floorWorldY) && p.y < floorWorldY + 0.03f) p.y = floorWorldY + 0.03f;
                _sag[k] = p;
            }
            SetPath(_sag, n);
        }

        public void SetPath(Vector3[] pts, int count)
        {
            if (_root == null || pts == null || count < 2) return;
            _a.position = pts[0];
            _b.position = pts[count - 1];
            float total = 0f;
            for (int i = 1; i < count; i++) total += Vector3.Distance(pts[i - 1], pts[i]);
            if (_rb != null)
            {
                try
                {
                    Rope rope = _rb.GetRope();
                    if (rope != null && rope.sticks.IsCreated && rope.points.IsCreated)
                    {
                        rope.Complete();
                        if (_rb.ropeParams != null) _rb.ropeParams.floorLevel = float.NegativeInfinity;
                        float len = Mathf.Max(0.005f, total / _segments);
                        var sticks = rope.sticks;
                        for (int i = 0; i < sticks.Length; i++)
                        {
                            Stick st = sticks[i];
                            st.length = len;
                            sticks[i] = st;
                        }
                        var points = rope.points;
                        Transform t = _rb.transform;
                        int last = points.Length - 1;
                        int seg = 1;
                        float acc = 0f;
                        for (int i = 0; i <= last; i++)
                        {
                            float want = total * i / Mathf.Max(1, last);
                            while (seg < count - 1 && acc + Vector3.Distance(pts[seg - 1], pts[seg]) < want)
                            {
                                acc += Vector3.Distance(pts[seg - 1], pts[seg]);
                                seg++;
                            }
                            float sl = Vector3.Distance(pts[seg - 1], pts[seg]);
                            Vector3 w = sl > 0.0001f ? Vector3.Lerp(pts[seg - 1], pts[seg], Mathf.Clamp01((want - acc) / sl)) : pts[seg];
                            Point pt = points[i];
                            Vector3 lp = t.InverseTransformPoint(w);
                            pt.curPos = lp;
                            pt.oldPos = lp;
                            points[i] = pt;
                        }
                        _snap = false;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Warn("Verlet-Seil defekt – einfache Linie: " + ex.Message);
                    UnityEngine.Object.Destroy(_rb.gameObject);
                    _rb = null;
                }
            }
            Set(pts[0], pts[count - 1]);
            if (_line != null)
            {
                _line.positionCount = count;
                for (int i = 0; i < count; i++) _line.SetPosition(i, pts[i]);
            }
        }

        /// <summary>Alle Seilpunkte auf die Gerade legen (Punkte liegen im lokalen Raum des Seil-Objekts), ohne Restschwung.</summary>
        private void Straighten(Rope rope, Vector3 from, Vector3 to)
        {
            var points = rope.points;
            if (!points.IsCreated || points.Length < 2) return;
            Transform t = _rb.transform;
            Vector3 a = t.InverseTransformPoint(from), b = t.InverseTransformPoint(to);
            int last = points.Length - 1;
            for (int i = 0; i <= last; i++)
            {
                Point p = points[i];
                Vector3 pos = Vector3.Lerp(a, b, i / (float)last);
                p.curPos = pos;
                p.oldPos = pos;
                points[i] = p;
            }
        }

        private bool _snap = true;

        public void SetVisible(bool visible)
        {
            if (_root != null && _root.activeSelf != visible)
            {
                _root.SetActive(visible);
                if (visible) _snap = true;
            }
        }

        public void Destroy()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _rb = null;
            _line = null;
        }
    }

    /// <summary>
    /// Anschlagen eines Seils wie von Hand: Die Länge wird beim Start einmal aus dem Abstand bestimmt. Das freie Ende wird
    /// zu Boden gelassen, über den Boden zum Ziel getragen, dort angebracht – erst dann zieht die Winde es auf Spannung.
    /// Lösen läuft rückwärts. Geschwindigkeit = Arbeitsgeschwindigkeit.
    /// </summary>
    internal sealed class RopeCarry
    {
        public enum St { Stowed, Carrying, Tensioning, Ready, Returning }

        public St State = St.Stowed;
        public float S;       // Weg des freien Endes auf dem Trageweg (m)
        public float Length;  // Seillänge (m)
        public float Slack = 1.05f;
        /// <summary>Mindestlänge des Seils (Kran-Zugseil: 5 m – der Ausleger zieht es danach selbst straff).</summary>
        public float MinLength;
        /// <summary>Nicht von der Winde spannen: angebracht = fertig, das Seil hängt locker, bis die Last zieht.</summary>
        public bool NoWinchTension;
        /// <summary>
        /// &gt; 0: Seil hängt schon vom Start herab (Traverse) – das freie Ende wird von dort waagerecht über das Ziel und dann
        /// hinunter zum Anschlagpunkt geführt; beim Lösen wird es wieder bis auf diese Länge eingeholt und hängt weiter.
        /// </summary>
        public float HangLength;
        public const float CarrySpeed = 0.8f;
        private Vector3 _lastEnd, _detach;
        private float _retT;

        private void BeginReturn(float length)
        {
            State = St.Returning;
            _detach = _lastEnd;
            _retT = 0f;
            Length = length;
            HeldTaut = false;
        }
        /// <summary>Nach dem Spannen bleibt das Seil straff, bis es bewusst locker gelassen wird (z. B. beim Umgreifen).</summary>
        public bool HeldTaut;
        public const float TightenSpeed = 0.3f;
        public float LastDist { get; private set; }
        /// <summary>Seil ist angebracht und wirklich gespannt (nicht mehr durchhängend).</summary>
        public bool IsTight => State == St.Ready && Length <= LastDist * 1.01f + 0.02f;

        public bool Visible => State != St.Stowed;
        public bool IsReady => State == St.Ready;
        public bool Tensioning => State == St.Tensioning;

        /// <param name="want">Seil soll am Ziel sein (false = lösen und zurückholen).</param>
        /// <param name="taut">Seil trägt/zieht gerade Last (nur im Zustand Ready).</param>
        public void Update(bool want, bool taut, Vector3 start, Vector3 target, float speed, float dt,
            out Vector3 end, out float floorY)
        {
            speed = CarrySpeed; // Seil anbringen/spannen immer mit 0,8 m/s – unabhängig von der Arbeitsgeschwindigkeit
            bool hang = HangLength > 0f;
            Vector3 g0 = hang ? start + Vector3.down * HangLength : Ground(start);
            Vector3 g1 = hang ? new Vector3(target.x, Mathf.Max(g0.y, target.y), target.z) : Ground(target);
            float d01 = hang ? 0f : Mathf.Max(0f, start.y - g0.y);
            float d12 = Vector3.Distance(g0, g1);
            float d23 = hang ? Vector3.Distance(g1, target) : Mathf.Max(0f, target.y - g1.y);
            float total = d01 + d12 + d23;
            float dist = Vector3.Distance(start, target);
            LastDist = dist;
            floorY = hang ? float.NegativeInfinity : Mathf.Min(g0.y, g1.y);

            switch (State)
            {
                case St.Stowed:
                    if (!want && hang)
                    {
                        Length = HangLength; // hängt einfach vom Start herab
                        _retT = 1f;
                    }
                    if (want)
                    {
                        State = St.Carrying;
                        S = 0f;
                        Length = Mathf.Max(dist * Slack, MinLength); // einmal beim Start: so lang wie der Abstand
                        if (hang) Length = Mathf.Max(Length, HangLength + Vector3.Distance(g0, target)) * 1.02f;
                    }
                    break;
                case St.Carrying:
                    if (!want) { BeginReturn(Length); break; }
                    S += (S < d01 ? speed * 4f : speed) * dt; // zu Boden fallen lassen geht schnell
                    if (S >= total)
                    {
                        S = total;
                        State = NoWinchTension ? St.Ready : St.Tensioning; // angebracht → jetzt zieht die Winde
                        HeldTaut = false;
                    }
                    break;
                case St.Tensioning:
                    if (!want) { BeginReturn(Length); break; }
                    Length = Mathf.MoveTowards(Length, dist, speed * dt);
                    if (Length <= dist * 1.002f)
                    {
                        State = St.Ready;
                        HeldTaut = true; // auf Spannung gezogen → bleibt straff
                    }
                    break;
                case St.Ready:
                    if (!want) { BeginReturn(Mathf.Max(Length, dist)); break; }
                    // straff: langsam einholen, bis das Seil gespannt ist; locker: Länge bleibt, Seil hängt durch
                    Length = taut ? Mathf.Max(dist, Length - TightenSpeed * dt) : Mathf.Max(Length, dist);
                    break;
                case St.Returning:
                    // gelöst: das Seil hängt vom Haken/von der Kupplung herab und wird eingezogen, bis es verschwindet
                    if (want) { State = St.Stowed; break; }
                    _retT = Mathf.Min(1f, _retT + dt / 1.2f);
                    Length -= speed * 1.5f * dt;
                    if (hang && Length <= HangLength)
                    {
                        Length = HangLength; // hängt wieder an der Traverse
                        S = 0f;
                        State = St.Stowed;
                    }
                    else if (Length <= 0.05f)
                    {
                        Length = 0f;
                        S = 0f;
                        State = St.Stowed;
                    }
                    break;
            }

            if (State == St.Tensioning || State == St.Ready) end = target;
            else if (State == St.Returning || State == St.Stowed)
            {
                Vector3 hangEnd = start + Vector3.down * Mathf.Max(0.05f, Length);
                float k = _retT * _retT * (3f - 2f * _retT);
                end = Vector3.Lerp(_detach, hangEnd, k); // erst frei herunterschwingen, dann einziehen
                if (end.y < floorY) end.y = floorY;
            }
            else end = PathPoint(S, start, g0, g1, target, d01, d12);
            _lastEnd = end;
        }

        /// <summary>Angebrachtes, aber lockeres Seil wieder von der Winde auf Spannung ziehen lassen.</summary>
        public void Retension(Vector3 start, Vector3 target)
        {
            if (State == St.Ready && Length > Vector3.Distance(start, target) * 1.01f) State = St.Tensioning;
        }

        private static Vector3 PathPoint(float s, Vector3 p0, Vector3 g0, Vector3 g1, Vector3 p3, float d01, float d12)
        {
            if (s <= d01) return d01 > 0.001f ? Vector3.Lerp(p0, g0, s / d01) : g0;
            s -= d01;
            if (s <= d12) return d12 > 0.001f ? Vector3.Lerp(g0, g1, s / d12) : g1;
            s -= d12;
            float d23 = Vector3.Distance(g1, p3);
            return d23 > 0.001f ? Vector3.Lerp(g1, p3, Mathf.Clamp01(s / d23)) : p3;
        }

        private static Vector3 Ground(Vector3 p)
        {
            float y = RerailPlanner.TerrainHeight(p, p.y + 5f, true);
            if (float.IsNaN(y)) y = p.y - 1f;
            return new Vector3(p.x, Mathf.Min(p.y, y + 0.05f), p.z);
        }
    }

    /// <summary>Holt ein gelöstes Seil nach Ende des Aufgleisens noch ein (Seil wird kürzer, bis es verschwindet).</summary>
    internal sealed class RopeRetractor : MonoBehaviour
    {
        private RopeLine _rope;
        private RopeCarry _carry;
        private Func<Vector3> _anchor;
        private Vector3 _target;

        public static void Run(RopeLine rope, RopeCarry carry, Func<Vector3> anchor, Vector3 lastTarget)
        {
            if (rope?.Root == null || carry == null || anchor == null || !carry.Visible)
            {
                rope?.Destroy();
                return;
            }
            var r = rope.Root.AddComponent<RopeRetractor>();
            r._rope = rope;
            r._carry = carry;
            r._anchor = anchor;
            r._target = lastTarget;
        }

        private void Update()
        {
            Vector3 a;
            try { a = _anchor(); }
            catch { a = transform.position; }
            _rope.Taut = false;
            _carry.Update(false, false, a, _target, RopeCarry.CarrySpeed, Time.deltaTime, out Vector3 end, out float floor);
            if (!_carry.Visible)
            {
                _rope.Destroy();
                return;
            }
            _rope.Set(a, end, _carry.Length, floor);
        }
    }
}
