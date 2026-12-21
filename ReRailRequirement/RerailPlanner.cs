using System.Collections.Generic;
using UnityEngine;

namespace ReRailRequirement
{
    /// <summary>
    /// Weg eines Aufgleisvorgangs: anheben (Start → P1), verfahren (P1 → P2), absenken (P2 → Ende).
    /// Alle Positionen ABSOLUT (Welt minus WorldMover.currentMove), damit Origin-Shifts nichts verschieben –
    /// im Multiplayer sind absolute Koordinaten bei allen Spielern gleich.
    /// </summary>
    public sealed class RerailPlan
    {
        public Vector3 StartAbs, P1Abs, P2Abs, EndAbs;
        public Quaternion StartRot, EndRot;
        public float Speed;

        public float Len0 => Vector3.Distance(StartAbs, P1Abs);
        public float Len1 => Vector3.Distance(P1Abs, P2Abs);
        public float Len2 => Vector3.Distance(P2Abs, EndAbs);
        public float Length => Len0 + Len1 + Len2;
        public float Duration => Length / Mathf.Max(0.05f, Speed);
        public float StraightDistance => Vector3.Distance(StartAbs, EndAbs);

        /// <summary>Position bei Weglänge s; Drehung (Aufrichten, Drehen, Rollen) ist fertig, bevor abgesenkt wird.</summary>
        public Vector3 Evaluate(float s, out Quaternion rot)
        {
            float l0 = Len0, l1 = Len1, l2 = Len2;
            float rotEnd = Mathf.Max(0.01f, l0 + l1);
            float f = Mathf.Clamp01(s / rotEnd);
            f = f * f * (3f - 2f * f); // weich ein- und auslaufen
            rot = Quaternion.Slerp(StartRot, EndRot, f);

            if (s <= l0) return l0 > 0.0001f ? Vector3.Lerp(StartAbs, P1Abs, s / l0) : P1Abs;
            s -= l0;
            if (s <= l1) return l1 > 0.0001f ? Vector3.Lerp(P1Abs, P2Abs, s / l1) : P2Abs;
            s -= l1;
            return l2 > 0.0001f ? Vector3.Lerp(P2Abs, EndAbs, Mathf.Clamp01(s / l2)) : EndAbs;
        }
    }

    internal static class RerailPlanner
    {
        private static readonly Dictionary<int, KeyValuePair<float, float>> TopCache = new Dictionary<int, KeyValuePair<float, float>>();

        /// <summary>
        /// Lokale Oberkante eines Fahrzeugs INKL. Ladung und Aufbauten (alle sichtbaren Meshes) – TrainCar.Bounds enthält
        /// die Ladung nicht. 5 s zwischengespeichert.
        /// </summary>
        public static float LocalTop(TrainCar car)
        {
            if (car == null) return 0f;
            int id = car.GetInstanceID();
            if (TopCache.TryGetValue(id, out var e) && Time.time - e.Value < 5f) return e.Key;
            Bounds b = car.Bounds;
            float top = b.max.y;
            Transform t = car.transform;
            try
            {
                foreach (var mf in car.GetComponentsInChildren<MeshFilter>(false))
                    top = MeshTop(mf, t, top, b.max.y + 8f);
            }
            catch { }
            try
            {
                // Ladung: das Ladungsmodell hängt nicht unbedingt unter dem Wagen → direkt beim CargoModelController holen
                var cmc = car.GetComponentInChildren<CargoModelController>(true);
                GameObject cargo = cmc != null ? cmc.GetCurrentCargoModel() : null;
                if (cargo != null)
                    foreach (var mf in cargo.GetComponentsInChildren<MeshFilter>(true))
                        top = MeshTop(mf, t, top, b.max.y + 8f);
            }
            catch { }
            TopCache[id] = new KeyValuePair<float, float>(top, Time.time);
            return top;
        }

        private static float MeshTop(MeshFilter mf, Transform car, float top, float limit)
        {
            if (mf == null || mf.sharedMesh == null || IsOwnProp(mf.transform, car)) return top;
            var mr = mf.GetComponent<MeshRenderer>();
            if (mr == null) return top;
            Bounds mb = mf.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = new Vector3((i & 1) == 0 ? mb.min.x : mb.max.x, (i & 2) == 0 ? mb.min.y : mb.max.y, (i & 4) == 0 ? mb.min.z : mb.max.z);
                float y = car.InverseTransformPoint(mf.transform.TransformPoint(c)).y;
                if (y > top && y < limit) top = y;
            }
            return top;
        }

        /// <summary>Seile, Schlaufen und Traverse von RRR zählen nicht zum Fahrzeug.</summary>
        private static bool IsOwnProp(Transform x, Transform car)
        {
            for (; x != null && x != car; x = x.parent)
                if (x.name.StartsWith("RRR_")) return true;
            return false;
        }

        /// <summary>TrainCar.Bounds, nach oben bis zur echten Oberkante (Ladung) erweitert.</summary>
        public static Bounds TopBounds(TrainCar car)
        {
            Bounds b = car.Bounds;
            float top = LocalTop(car);
            if (top > b.max.y)
            {
                Vector3 max = b.max;
                max.y = top;
                b.SetMinMax(b.min, max);
            }
            return b;
        }

        private static readonly RaycastHit[] Hits = new RaycastHit[64];

        /// <summary>Endlage des Fahrzeugs – genau wie TrainCar.SetTrack() sie berechnet.</summary>
        public static Vector3 EndPositionWorld(TrainCar car, Vector3 rerailPointWorld, Vector3 forward) =>
            rerailPointWorld - forward.normalized * car.Bounds.center.z;

        public static RerailPlan Build(TrainCar car, Vector3 rerailPointWorld, Vector3 forward, RerailSource source)
        {
            Vector3 move = WorldMover.currentMove;
            Vector3 start = car.transform.position;
            Vector3 end = EndPositionWorld(car, rerailPointWorld, forward);
            bool crane = source == RerailSource.Crane;

            float lift = 0.4f;                     // knapp über Schienenoberkante (Kran-Ablauf: CraneLiftPath)
            float clearance = crane ? 0.5f : 0.3f; // Mindestabstand Räder ↔ Gelände beim Verfahren
            float travelY = Mathf.Max(start.y, end.y) + lift;

            // Weg über das Gelände zwischen Start und Ziel anheben
            Vector3 a = new Vector3(start.x, 0f, start.z);
            Vector3 b = new Vector3(end.x, 0f, end.z);
            int samples = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(a, b) / 2f), 2, 40);
            for (int i = 0; i <= samples; i++)
            {
                Vector3 xz = Vector3.Lerp(a, b, i / (float)samples);
                float ty = TerrainHeight(xz, travelY + 60f);
                if (!float.IsNaN(ty)) travelY = Mathf.Max(travelY, ty + clearance);
            }

            return new RerailPlan
            {
                StartAbs = start - move,
                P1Abs = new Vector3(start.x, travelY, start.z) - move,
                P2Abs = new Vector3(end.x, travelY, end.z) - move,
                EndAbs = end - move,
                StartRot = car.transform.rotation,
                EndRot = Quaternion.LookRotation(forward.normalized, Vector3.up),
                Speed = crane ? Main.S.cranePullSpeed : Main.S.dm1uPullSpeed,
            };
        }

        /// <summary>Kran: Hindernis auf dem echten Weg (heranziehen, heben, schwenken, absenken), null wenn frei.</summary>
        public static Collider FindObstacleCrane(CraneLiftPath p, TrainCar car, CraneUnit crane, int trackLayers)
        {
            Vector3 move = WorldMover.currentMove;
            Bounds b = car.Bounds;
            Vector3 half = Vector3.Scale(b.extents, new Vector3(0.85f, 0.7f, 0.92f));
            // Heranziehen wurde schon in der Zieh-Simulation geprüft (NoRoom)
            // anheben, schwenken (Bogen in Stücken), ausrichten, absenken
            var pts = new List<KeyValuePair<Vector3, Quaternion>>();
            void Add(int step, float f)
            {
                p.Evaluate(step, f, out Vector3 o, out Quaternion r);
                pts.Add(new KeyValuePair<Vector3, Quaternion>(o + move, r));
            }
            Add(3, 1f);
            for (int i = 1; i <= 6; i++) Add(4, i / 6f);
            Add(5, 1f); Add(6, 1f);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                Collider c = CastSegment(pts[i].Key, pts[i + 1].Key, pts[i].Value, b.center, half, car, crane, trackLayers);
                if (c != null) return c;
            }
            return null;
        }

        /// <summary>Gleis-/Schotter-Layer (vom RerailController übernommen) – zählen beim Schleifen als Boden.</summary>
        public static int TrackLayers;

        /// <summary>Höchster TerrainCollider-Treffer unter fromY an xz, NaN wenn keiner.</summary>
        internal static float TerrainHeight(Vector3 xz, float fromY, bool includeTrack = false)
        {
            if (PlanCache.Active)
            {
                var key = (Mathf.RoundToInt(xz.x * 4f), Mathf.RoundToInt(xz.z * 4f), Mathf.RoundToInt(fromY), includeTrack);
                if (PlanCache.Terrain.TryGetValue(key, out float cached)) return cached;
                float v = TerrainHeightRaw(xz, fromY, includeTrack);
                PlanCache.Terrain[key] = v;
                return v;
            }
            return TerrainHeightRaw(xz, fromY, includeTrack);
        }

        private static float TerrainHeightRaw(Vector3 xz, float fromY, bool includeTrack)
        {
            int n = Physics.RaycastNonAlloc(new Vector3(xz.x, fromY, xz.z), Vector3.down, Hits, fromY + 500f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.NaN;
            for (int i = 0; i < n; i++)
            {
                Collider col = Hits[i].collider;
                bool ground = col is TerrainCollider ||
                              (includeTrack && TrackLayers != 0 && ((1 << col.gameObject.layer) & TrackLayers) != 0);
                if (!ground) continue;
                float y = Hits[i].point.y;
                if (float.IsNaN(best) || y > best) best = y;
            }
            return best;
        }

        /// <summary>Erstes Hindernis auf dem Weg, null wenn frei.</summary>
        public static Collider FindObstacle(RerailPlan plan, TrainCar car, CraneUnit crane, int trackLayers)
        {
            Vector3 move = WorldMover.currentMove;
            Bounds b = car.Bounds;
            Vector3 half = Vector3.Scale(b.extents, new Vector3(0.85f, 0.8f, 0.92f));
            Quaternion midRot = Quaternion.Slerp(plan.StartRot, plan.EndRot, 0.5f);

            return CastSegment(plan.StartAbs + move, plan.P1Abs + move, plan.StartRot, b.center, half, car, crane, trackLayers)
                ?? CastSegment(plan.P1Abs + move, plan.P2Abs + move, midRot, b.center, half, car, crane, trackLayers)
                ?? CastSegment(plan.P2Abs + move, plan.EndAbs + move, plan.EndRot, b.center, half, car, crane, trackLayers);
        }

        /// <summary>DM1U: Hindernis auf dem Schleifweg (Start → Halteplatz → über das Gleis), null wenn frei.</summary>
        public static Collider FindObstacleDrag(DragPath d, TrainCar car, int trackLayers)
        {
            Vector3 move = WorldMover.currentMove;
            Bounds b = car.Bounds;
            Vector3 half = Vector3.Scale(b.extents, new Vector3(0.85f, 0.7f, 0.92f));
            Vector3 up = Vector3.up * 0.5f; // Bodenwellen nicht als Hindernis werten
            Quaternion dragRot = Quaternion.LookRotation(d.Yaw1, Vector3.up);
            return CastSegment(d.GroundStartAbs + move + up, d.PreAbs + move + up, dragRot, b.center, half, car, null, trackLayers)
                ?? CastSegment(d.PreAbs + move + up, d.EndAbs + move + up, d.EndRot, b.center, half, car, null, trackLayers);
        }

        private static int _nonSolidMask = -1;

        /// <summary>Collider ohne echte Masse: Laserpointer-/Interaktions-Ziele, Teleport-Flächen, Spieler.</summary>
        internal static bool IsNonSolid(Collider col)
        {
            if (_nonSolidMask < 0)
            {
                _nonSolidMask = 0;
                foreach (string n in new[] { "Laser_Pointer_Target", "Interactable", "Teleport_Destination", "No_Teleport_Interaction",
                             "Player", "Render_Elements", "Hand", "Inventory", "Grabbable" })
                {
                    int l = LayerMask.NameToLayer(n);
                    if (l >= 0) _nonSolidMask |= 1 << l;
                }
            }
            return ((1 << col.gameObject.layer) & _nonSolidMask) != 0;
        }

        internal static Collider CastSegment(Vector3 from, Vector3 to, Quaternion rot, Vector3 localCenter, Vector3 half,
            TrainCar car, CraneUnit crane, int trackLayers)
        {
            Vector3 dir = to - from;
            float dist = dir.magnitude;
            if (dist < 0.01f) return null;
            dir /= dist;

            int n = Physics.BoxCastNonAlloc(from + rot * localCenter, half, dir, Hits, rot, dist, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                RaycastHit h = Hits[i];
                Collider col = h.collider;
                if (col == null || col is TerrainCollider || col is CharacterController) continue;
                if (h.distance <= 0f && h.point == Vector3.zero) continue;      // steckt schon am Start fest (verkeilter Wagen)
                if (((1 << col.gameObject.layer) & trackLayers) != 0) continue; // Schienen, Schotter
                if (IsNonSolid(col)) continue;                                   // Schilder-Anker, Laserpointer-Ziele …
                TrainCar other = TrainCar.Resolve(col.transform);
                if (other != null)
                {
                    if (other == car) continue;
                    if (crane != null && (other == crane.Crane || other == crane.Flat)) continue;
                }
                return col;
            }
            return null;
        }
    }

    /// <summary>
    /// DM1U-Aufgleisen am Boden: Seil anschlagen → zur Zugrichtung drehen → über den Boden heranziehen
    /// (kurz vorher zum Gleis eindrehen) → knapp über die Schiene heben → seitlich darüber → absenken.
    /// Wird nur aus Start-/Ziellage berechnet – Host und Clients kommen zum selben Ergebnis.
    /// </summary>
    internal sealed class DragPath
    {
        public const float AttachTime = 1.5f;
        public const float RiseSpeed = 0.4f;   // m/s Anheben/Absenken
        public const float RailClearance = 0.25f;

        public Vector3 StartAbs, GroundStartAbs, PreAbs, EndAbs;
        public Quaternion StartRot, Rot1, EndRot;
        public Vector3 DragDir;   // waagerechte Zugrichtung
        public Vector3 Yaw1;      // waagerechte Fahrzeug-Längsachse beim Ziehen
        public Vector3 EndYaw;    // waagerechte Gleisrichtung (Fahrzeug-Längsachse am Ende)
        public float LeadSign;    // +1: Fahrzeug-Vorderende voraus (Seil vorne), −1: Hinterende
        public float DragLen, BlendDist, Turn1Time, LiftY;
        public float TurnRate;    // °/s beim Drehen am Boden: Wagenenden bewegen sich so schnell wie beim Ziehen
        public bool SkipDrag;

        public static DragPath Build(TrainCar car, RerailPlan plan)
        {
            Vector3 move = WorldMover.currentMove;
            Bounds b = car.Bounds;
            var d = new DragPath
            {
                StartAbs = plan.StartAbs,
                EndAbs = plan.EndAbs,
                StartRot = plan.StartRot,
                EndRot = plan.EndRot,
            };
            Vector3 start = plan.StartAbs + move, end = plan.EndAbs + move;
            d.EndYaw = Flat(plan.EndRot * Vector3.forward, Vector3.forward);

            // Halteplatz neben dem Gleis (Fahrzeug parallel, mit Abstand), auf der Seite des Wracks
            Vector3 v = Flat(start - end, Vector3.zero, false);
            Vector3 perp = v - d.EndYaw * Vector3.Dot(v, d.EndYaw);
            if (perp.sqrMagnitude < 0.25f)
            {
                perp = Vector3.Cross(Vector3.up, d.EndYaw);
                if (Vector3.Dot(perp, v) < 0f) perp = -perp;
            }
            float side = b.extents.x + 2.5f;
            Vector3 pre = end + perp.normalized * side;
            pre.y = end.y;

            Vector3 carFwd = Flat(plan.StartRot * Vector3.forward, d.EndYaw);
            Vector3 toPre = Flat(pre - start, Vector3.zero, false);
            d.SkipDrag = toPre.magnitude < 1.0f || v.magnitude < side + 0.5f;
            if (d.SkipDrag) pre = start;

            d.DragDir = d.SkipDrag ? carFwd : toPre.normalized;
            d.LeadSign = Vector3.Dot(carFwd, d.DragDir) >= 0f ? 1f : -1f;
            d.Yaw1 = d.SkipDrag ? carFwd : d.DragDir * d.LeadSign;
            d.DragLen = d.SkipDrag ? 0f : toPre.magnitude;
            d.BlendDist = Mathf.Min(b.extents.z * 1.2f, d.DragLen);

            GroundPose(car, start, d.Yaw1, LowestY(car), out Vector3 gs, out d.Rot1);
            d.GroundStartAbs = gs - move;
            d.TurnRate = Mathf.Rad2Deg * Mathf.Max(0.05f, plan.Speed) / Mathf.Max(1f, b.extents.z);
            d.Turn1Time = Mathf.Max(0.3f, Quaternion.Angle(d.StartRot, d.Rot1) / d.TurnRate);

            // Halteplatz auf den Boden setzen
            float py = RerailPlanner.TerrainHeight(pre, Mathf.Max(pre.y, end.y) + 30f, true);
            if (!float.IsNaN(py)) pre.y = py;
            d.PreAbs = pre - move;

            // Hubhöhe: knapp über Schiene und Gelände zwischen Halteplatz und Gleis
            float lift = Mathf.Max(end.y, pre.y);
            for (int i = 0; i <= 8; i++)
            {
                Vector3 p = Vector3.Lerp(pre, end, i / 8f);
                float y = RerailPlanner.TerrainHeight(p, lift + 30f, true);
                if (!float.IsNaN(y)) lift = Mathf.Max(lift, y);
            }
            d.LiftY = lift + RailClearance - move.y;
            return d;
        }

        /// <summary>Geschätzte Gesamtdauer in Sekunden.</summary>
        public float EstimateSeconds(float speed)
        {
            speed = Mathf.Max(0.05f, speed);
            float turn2 = d2(Yaw1, EndYaw) / TurnRate;
            float rise = Mathf.Abs(LiftY - PreAbs.y) / RiseSpeed;
            float slide = Vector3.Distance(new Vector3(PreAbs.x, 0f, PreAbs.z), new Vector3(EndAbs.x, 0f, EndAbs.z)) / speed;
            float lower = Mathf.Abs(LiftY - EndAbs.y) / RiseSpeed;
            return AttachTime + Turn1Time + (SkipDrag ? 0f : DragLen / speed + 1.5f) + Mathf.Max(0.5f, turn2 * 0.3f) +
                   Mathf.Max(0.8f, rise) + slide + 0.8f + Mathf.Max(0.8f, lower) + 0.5f;
        }

        private static float d2(Vector3 a, Vector3 b) => Vector3.Angle(a, b);

        /// <summary>Seil-Anschlagpunkt am Wrack (lokal): Kupplung der vorausfahrenden Stirnseite.</summary>
        public Vector3 AttachLocal(TrainCar car)
        {
            Coupler c = LeadSign > 0f ? car.frontCoupler : car.rearCoupler;
            if (c != null) return car.transform.InverseTransformPoint(c.transform.position);
            Bounds b = car.Bounds;
            return new Vector3(b.center.x, Mathf.Clamp(b.min.y + 1.0f, b.min.y, b.max.y), LeadSign > 0f ? b.max.z : b.min.z);
        }

        public static Vector3 Flat(Vector3 v, Vector3 fallback, bool normalize = true)
        {
            v.y = 0f;
            if (v.sqrMagnitude < 0.0001f) return fallback;
            return normalize ? v.normalized : v;
        }

        /// <summary>
        /// Lage auf dem Boden: Ursprung (= Radunterkante) auf Geländehöhe, Neigung aus 4 Messpunkten.
        /// refY = aktuelle Höhe der Wagen-Unterkante (Ursprung). Die Strahlen starten nur 1,5 m darüber und gehen nach
        /// unten – Brücken, Kräne, Dächer usw. ÜBER dem Wagen können ihn nicht mehr „daraufstellen“.
        /// </summary>
        public static void GroundPose(TrainCar car, Vector3 origin, Vector3 yaw, float refY, out Vector3 pos, out Quaternion rot)
        {
            Bounds b = car.Bounds;
            yaw = Flat(yaw, Vector3.forward);
            Vector3 right = Vector3.Cross(Vector3.up, yaw);
            Vector3 c = new Vector3(origin.x, 0f, origin.z) + yaw * b.center.z;
            float lx = b.extents.x * 0.8f, lz = b.extents.z * 0.8f;
            float from = refY + RayStartAbove;

            Vector3 pf = Sample(c + yaw * lz, from, refY);
            Vector3 pb = Sample(c - yaw * lz, from, refY);
            Vector3 pr = Sample(c + right * lx, from, refY);
            Vector3 pl = Sample(c - right * lx, from, refY);

            Vector3 up = Vector3.Cross(pf - pb, pr - pl).normalized;
            if (up.y < 0.6f) up = Vector3.up; // unplausibel steil → waagerecht
            Vector3 fwd = Vector3.ProjectOnPlane(yaw, up).normalized;
            rot = Quaternion.LookRotation(fwd, up);

            float y = Mathf.Max((pf.y + pb.y) * 0.5f, (pr.y + pl.y) * 0.5f);
            pos = new Vector3(origin.x, y, origin.z);
        }

        /// <summary>Tiefster Punkt des Fahrzeugs (Welt), inkl. Radaufstandsfläche – auch wenn es auf der Seite/dem Kopf liegt.</summary>
        public static float LowestY(TrainCar car)
        {
            Bounds b = car.Bounds;
            Transform t = car.transform;
            float low = Mathf.Min(b.min.y, 0f), best = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? low : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                best = Mathf.Min(best, t.TransformPoint(c).y);
            }
            return best;
        }

        /// <summary>Bodenstrahl startet so weit über der Wagen-Unterkante.</summary>
        public const float RayStartAbove = 1.5f;

        private static Vector3 Sample(Vector3 xz, float from, float fallbackY)
        {
            float y = RerailPlanner.TerrainHeight(xz, from, true);
            if (float.IsNaN(y)) y = RerailPlanner.TerrainHeight(xz, from + 4f, true); // Hang: Boden liegt höher als der Strahlstart
            return new Vector3(xz.x, float.IsNaN(y) ? fallbackY : y, xz.z);
        }
    }

    /// <summary>
    /// Kran-Ablauf:
    /// 0 zum Kran drehen · 1 mit 2 Seilen an der Stirnseite zum Kran heranziehen (Ausleger schwenkt vorneweg mit),
    ///   bis der Haken über der Wagenmitte hängen kann · 2 Ausleger über die Mitte, 4 Seile an die Pufferstößel
    ///   (wartet auf den Kran) · 3 auf Schienenhöhe + 1 m anheben und dabei aufrichten · 4 über das Gleis schwenken ·
    /// 5 auf das Gleis ausrichten · 6 absenken nur mit dem Ausleger (Seillänge bleibt).
    /// Der Haken bleibt immer ≥ 1 m über dem Fahrzeug. Gedreht wird um die Fahrzeugmitte.
    /// Nur aus Plan, Fahrzeugmaßen und Kran berechnet – Host und Clients kommen zum selben Ergebnis.
    /// </summary>
    internal sealed class CraneLiftPath
    {
        public const int Steps = 7;
        public const int TurnStep = 0, DragStep = 1, RegripStep = 2;

        public CraneGeo Geo;
        public Vector3 LocalCenter;
        public Bounds LocalBounds;
        public Quaternion R0, RT0, RT, RLevel, REnd; // RT0: zum Kran gedreht am Start, RT: am Ende des Ziehens (beide am Boden)
        /// <summary>Aufgerichtet und QUER zum Ausleger (Längsachse tangential) – so wird geschwenkt.</summary>
        public Quaternion RTan;

        /// <summary>Ab diesem Anteil des Schwenks wird zum Gleis ausgerichtet (vorher dreht das Wrack starr mit dem Kran).</summary>
        public const float AlignFrom = 0.75f;

        /// <summary>Lage beim Schwenken, Anteil e (0…1): starr mit dem Turm, erst kurz vor dem Ziel zum Gleis ausrichten.</summary>
        public Quaternion SlewRot(float slewDeg, float e)
        {
            Quaternion rigid = Quaternion.AngleAxis(slewDeg * e, Vector3.up) * RTan;
            float a = Mathf.Clamp01((e - AlignFrom) / (1f - AlignFrom));
            a = a * a * (3f - 2f * a);
            return Quaternion.Slerp(rigid, REnd, a);
        }

        /// <summary>RTan aus RLevel und der Ausleger-Richtung Ud: Längsachse quer zum Ausleger, nächste der zwei Richtungen.</summary>
        public void ComputeTan()
        {
            Vector3 lf = DragPath.Flat(RLevel * Vector3.forward, Vector3.forward);
            Vector3 t = Vector3.Cross(Vector3.up, Ud);
            if (t.sqrMagnitude < 0.0001f) { RTan = RLevel; return; }
            t.Normalize();
            if (Vector3.Dot(lf, t) < 0f) t = -t;
            RTan = Quaternion.FromToRotation(lf, t) * RLevel;
        }
        public Quaternion Lroll;                     // Seitenlage des Wracks (Rollen um die Längsachse) – bleibt beim Ziehen
        public Vector3 StartCenterAbs, DragEndCenterAbs, EndAbs;
        public Vector3 TurnEndAbs, DragEndAbs;       // Ursprung am Boden: nach dem Drehen / am Ende des Ziehens
        public Vector3 DragDir;             // waagerecht zum Kran
        public float DragLen, LeadSign;     // LeadSign: +1 = Vorderende zum Kran, −1 = Hinterende
        public bool NeedDrag;
        public bool NoRoom;                 // kein freier Platz neben dem Kran zum Heranziehen
        public string DragMode = "kein Ziehen nötig";
        public Vector3 StageAbs;

        public string Describe(Vector3 move) =>
            $"Ziehen: {DragMode}; Länge {DragLen:0.0} m, Abstellplatz {(StageAbs + move)}, Radius Hub {Rd:0.0} m → Ziel {Re:0.0} m, " +
            $"Schwenk {SlewAngle:0}°, Hubhöhe {Ys:0.0} (Ziel {EndAbs.y:0.0}), Zeiten {string.Join("/", System.Array.ConvertAll(T, x => x.ToString("0.0")))}";
        public Vector3 HookPullAbs;         // Hakenposition beim Ziehen (≥ MinRope vor der Stirnseite)
        public const float MinRope = 5f;
        /// <summary>Traversen-Unterkante über der Wagenoberkante bei straffen Seilen + 1,5-m-Gurten (Schätzung).</summary>
        public const float TvRopeRise = 1.7f; // 0,1 m beim Einhängen + ~1,5 m, um die das Straffen die Traverse hebt

        /// <summary>Wie hoch die Auslegerspitze mindestens über der Wagenoberkante stehen muss (Gehänge mittig).</summary>
        public static float TipClearance() => TraverseAsset.Available
            ? Mathf.Max(CraneRig.TvClearance, TvRopeRise) + TraverseAsset.Lug.y + CraneRig.HookBelowTip   // Seile/Gurte + Traverse + 1 m bis zur Spitze
            : CraneGeo.HookDrop + 1.0f;                                                   // Haken 1 m über dem Dach    // Zugseil: Haken direkt an der Stirnseite anschlagen, Ausleger zieht 5 m weg
        public const float LiftFactor = 0.35f; // Heben, Schwenken und Absenken: deutlich langsamer als die Arbeitsgeschwindigkeit
        public const float SimDt = 0.1f;    // Zeitschritt der Zieh-Simulation
        public List<Vector3> SimF, SimR, SimH; // je Zeitschritt: Stirnseite, hinteres Ende, Haken (absolut, Höhe egal)

        private static List<Vector3> ToAbs(List<Vector3> w, Vector3 move)
        {
            var l = new List<Vector3>(w.Count);
            foreach (var v in w) l.Add(v - move);
            return l;
        }

        /// <summary>
        /// Zieh-Simulation: Haken startet über der Stirnseite (bzw. so weit der Ausleger reicht), schwenkt um den Kran und
        /// läuft dabei bis zu 15 m vor dem Wrack her. Das Wrack folgt wie ein Anhänger (Stirnseite zum Haken, hinteres Ende
        /// hinterher), bis seine Mitte im Auslegerradius liegt. false = Hindernis (auch Kran/Flachwagen) oder kein Ende.
        /// </summary>
        private static bool SimulatePull(TrainCar car, Vector3 pivotW, float hookR, Vector3 f0, Vector3 r0, float dirSign,
            float speed, float slew, out List<Vector3> fs, out List<Vector3> rs, out List<Vector3> hs)
        {
            var lf = new List<Vector3>(); var lr = new List<Vector3>(); var lh = new List<Vector3>();
            fs = lf; rs = lr; hs = lh; // out-Parameter dürfen in lokalen Funktionen nicht benutzt werden
            Bounds b = car.Bounds;
            float carLen = Mathf.Max(1f, (Flat(f0 - r0)).magnitude);
            Vector3 pv = new Vector3(pivotW.x, 0f, pivotW.z);
            Vector3 F = new Vector3(f0.x, 0f, f0.z), R = new Vector3(r0.x, 0f, r0.z);
            Vector3 fromPivot = F - pv;
            float ang = Mathf.Atan2(fromPivot.x, fromPivot.z) * Mathf.Rad2Deg;
            float rH = Mathf.Min(fromPivot.magnitude, hookR);
            float omega = Mathf.Min(speed / hookR * Mathf.Rad2Deg, slew * 0.9f) * dirSign;
            float swung = 0f;
            float refY = f0.y;
            Vector3 half = Vector3.Scale(b.extents, new Vector3(0.9f, 0.7f, 0.95f));
            Vector3 lastCheckC = (F + R) * 0.5f;
            Vector3 lastCheckYaw = Flat(F - R);

            Vector3 H = pv + Dir(ang) * rH;
            Add();
            for (int step = 0; step < 3000; step++)
            {
                float d = (H - F).magnitude;
                if (d > MinRope + 0.01f)
                {
                    // zu weit weg: Winde zieht die Stirnseite gerade heran, Ausleger steht
                    F += (H - F) / d * Mathf.Min(speed * SimDt, d - MinRope);
                }
                else
                {
                    // Ausleger schwenkt vor dem Wrack her um den Kran
                    ang += omega * SimDt;
                    swung += Mathf.Abs(omega * SimDt);
                    rH = Mathf.MoveTowards(rH, hookR, speed * SimDt);
                    H = pv + Dir(ang) * rH;
                    d = (H - F).magnitude;
                    if (d > MinRope) F += (H - F) / d * (d - MinRope);
                }
                R = F + Flat(R - F).normalized * carLen; // Anhänger
                Add();

                Vector3 C = (F + R) * 0.5f;
                bool check = (C - lastCheckC).magnitude > 1f;
                float rC = (C - pv).magnitude;
                bool done = rC <= hookR && swung > 0f;
                if (check || done)
                {
                    if (Blocked(lastCheckC, lastCheckYaw, C, Flat(F - R))) return false;
                    lastCheckC = C;
                    lastCheckYaw = Flat(F - R);
                }
                if (done) return true;
                if (swung > 330f || rC < b.extents.x + 2f) return false;
            }
            return false;

            void Add()
            {
                lf.Add(new Vector3(F.x, refY, F.z));
                lr.Add(new Vector3(R.x, refY, R.z));
                lh.Add(new Vector3(H.x, refY, H.z));
            }

            bool Blocked(Vector3 c1, Vector3 y1, Vector3 c2, Vector3 y2)
            {
                Quaternion rot = Quaternion.LookRotation(y2.sqrMagnitude > 0.0001f ? y2 : Vector3.forward, Vector3.up);
                Vector3 a = new Vector3(c1.x, GroundY(c1, refY) + 0.5f, c1.z) - Flat(rot * b.center);
                Vector3 e = new Vector3(c2.x, GroundY(c2, refY) + 0.5f, c2.z) - Flat(rot * b.center);
                return RerailPlanner.CastSegment(a, e, rot, b.center, half, car, null, RerailPlanner.TrackLayers) != null;
            }
        }

        private static readonly RaycastHit[] TopHits = new RaycastHit[64];

        /// <summary>
        /// Höchster Punkt von Hindernissen (Fahrzeuge, Gebäude …) unter der Grundfläche des Fahrzeugs an q (Drehung rot).
        /// Eigenes Fahrzeug, Gelände, Schienen und Trigger zählen nicht; vom Kran nur der Unterbau (nicht Ausleger/Haken).
        /// </summary>
        /// <summary>Wrack-Unterkante mindestens so hoch über der Schiene, wenn es über den Kranzug geschwenkt wird.</summary>
        public const float CraneTrainClear = 2.5f;

        private static float ObstacleTop(TrainCar car, CraneUnit crane, Vector3 pivotW, Vector3 q, Quaternion rot, float fromY, out string what)
        {
            if (!PlanCache.Active) return ObstacleTopRaw(car, crane, pivotW, q, rot, fromY, out what);
            Vector3 m = WorldMover.currentMove;
            var key = (Mathf.RoundToInt((q.x - m.x) * 4f), Mathf.RoundToInt((q.z - m.z) * 4f),
                       Mathf.RoundToInt(rot.eulerAngles.y / 2f), Mathf.RoundToInt((fromY - m.y) / 2f));
            if (PlanCache.Tops.TryGetValue(key, out var c)) { what = c.Value; return c.Key; }
            float top = ObstacleTopRaw(car, crane, pivotW, q, rot, fromY, out what);
            PlanCache.Tops[key] = new KeyValuePair<float, string>(top, what);
            return top;
        }

        private static float ObstacleTopRaw(TrainCar car, CraneUnit crane, Vector3 pivotW, Vector3 q, Quaternion rot, float fromY, out string what)
        {
            what = null;
            Bounds b = car.Bounds;
            Vector3 half = new Vector3(b.extents.x * 1.05f, 0.05f, b.extents.z * 1.05f);
            Vector3 center = new Vector3(q.x, fromY, q.z);
            int n = Physics.BoxCastNonAlloc(center, half, Vector3.down, TopHits, rot, 80f, ~0, QueryTriggerInteraction.Ignore);
            float top = float.NaN;
            int track = RerailPlanner.TrackLayers;
            for (int i = 0; i < n; i++)
            {
                var h = TopHits[i];
                Collider col = h.collider;
                if (col == null || col is TerrainCollider || col is CharacterController) continue;
                if (track != 0 && ((1 << col.gameObject.layer) & track) != 0) continue;
                if (RerailPlanner.IsNonSolid(col)) continue;
                TrainCar owner = TrainCar.Resolve(col.transform);
                if (owner == car) continue;
                // Über den Kranzug (Fahrgestell, Flachwagen) immer mit mindestens 2,5 m Abstand Wrack-Unterkante ↔ Schiene
                // Kranzug: Turm/Führerhaus, Ausleger, abgelegter Haken und Traverse drehen bzw. fahren mit und zählen nicht –
                // für Fahrgestell und Flachwagen gilt fest: Wrack-Unterkante mindestens 2,5 m über der Schiene
                if (crane != null && (owner == crane.Crane || owner == crane.Flat))
                {
                    if (h.point.y > owner.transform.position.y + 3f) continue; // nur Fahrgestell/Deck – nicht Ausleger in Ruhelage
                    float y25 = owner.transform.position.y + CraneTrainClear - 0.3f; // +0,3 m Abstand kommt beim Aufrufer dazu
                    if (float.IsNaN(top) || y25 > top) { top = y25; what = owner.ID + " (Kranzug)"; }
                    continue;
                }
                if (h.distance <= 0f && h.point == Vector3.zero) continue; // Start im Collider
                float y = h.point.y;
                // andere Fahrzeuge: Ladung hat oft keinen Collider → Oberkante aus den Meshes
                if (owner != null && (crane == null || (owner != crane.Crane && owner != crane.Flat)))
                    y = Mathf.Max(y, owner.transform.TransformPoint(new Vector3(0f, RerailPlanner.LocalTop(owner), 0f)).y);
                if (float.IsNaN(top) || y > top)
                {
                    top = y;
                    what = owner != null ? owner.ID + (crane != null && (owner == crane.Crane || owner == crane.Flat) ? " (Kranzug)" : "") : col.name;
                }
            }
            return top;
        }

        /// <summary>
        /// Gerader Zug: Die Stirnseite wird auf einer Linie zum Abstellplatz gezogen, das Wrack folgt wie ein Anhänger und
        /// richtet sich dabei aus. Der Haken steht bis zu 5 m vor der Stirnseite auf dieser Linie (soweit der Ausleger
        /// reicht). false = Hindernis auf dem Weg.
        /// </summary>
        private static bool SimulateStraight(TrainCar car, Vector3 pivotW, float hookR, Vector3 f0, Vector3 r0, Vector3 stage,
            float speed, out List<Vector3> fs, out List<Vector3> rs, out List<Vector3> hs, out string why)
        {
            var lf = new List<Vector3>(); var lr = new List<Vector3>(); var lh = new List<Vector3>();
            fs = lf; rs = lr; hs = lh;
            why = "ok";
            string blockWhy = null;
            Bounds b = car.Bounds;
            float carLen = Mathf.Max(1f, Flat(f0 - r0).magnitude);
            Vector3 pv = new Vector3(pivotW.x, 0f, pivotW.z);
            Vector3 F = new Vector3(f0.x, 0f, f0.z), R = new Vector3(r0.x, 0f, r0.z);
            Vector3 S = new Vector3(stage.x, 0f, stage.z);
            Vector3 C0 = (F + R) * 0.5f;
            Vector3 u = S - C0;
            float total = u.magnitude;
            if (total < 0.5f) { why = "Abstellplatz zu nah"; return false; }
            u /= total;
            float refY = f0.y;
            Vector3 half = Vector3.Scale(b.extents, new Vector3(0.9f, 0.7f, 0.95f));
            Vector3 lastC = C0, lastYaw = Flat(F - R);

            // Seil straffen: Haken hängt zuerst so nah wie möglich an der Stirnseite (dort wird angeschlagen) und fährt
            // dann 5 m vom Wrack weg – erst danach bewegt sich das Wrack
            {
                Vector3 Hs = F + u * 0.8f;
                if ((Hs - pv).magnitude > hookR) Hs = pv + Flat(Hs - pv).normalized * hookR;
                Vector3 He = HookAhead(F, u, pv, hookR);
                float dist = (He - Hs).magnitude;
                int nT = Mathf.Max(1, Mathf.CeilToInt(dist / Mathf.Max(0.05f, speed * SimDt)));
                for (int k = 0; k < nT; k++)
                {
                    Vector3 H = Vector3.Lerp(Hs, He, k / (float)nT);
                    lf.Add(new Vector3(F.x, refY, F.z)); lr.Add(new Vector3(R.x, refY, R.z)); lh.Add(new Vector3(H.x, refY, H.z));
                }
            }

            for (int step = 0; step < 4000; step++)
            {
                Vector3 C = (F + R) * 0.5f;
                // Haken: möglichst 15 m vor der Stirnseite auf der Zuglinie, sonst so weit vorn wie der Ausleger reicht
                Vector3 H = HookAhead(F, u, pv, hookR);
                // kann der Haken nicht mehr 5 m vor dem Wrack bleiben (Ausleger am Ende), endet das Ziehen hier –
                // ohne Zug bewegt sich das Wrack nicht weiter
                if ((H - F).magnitude < MinRope - 0.05f)
                {
                    if (step == 0) { why = "Haken kann nicht 5 m vorausfahren"; return false; }
                    return true;
                }
                lf.Add(new Vector3(F.x, refY, F.z)); lr.Add(new Vector3(R.x, refY, R.z)); lh.Add(new Vector3(H.x, refY, H.z));

                float rest = Vector3.Dot(S - C, u);
                if (rest <= 0.02f)
                {
                    if ((C - lastC).magnitude > 0.05f && Blocked(lastC, C, Flat(F - R))) { why = blockWhy; return false; }
                    return true;
                }
                float stepLen = Mathf.Min(speed * SimDt, rest);
                F += u * stepLen;
                R = F + Flat(R - F).normalized * carLen; // Anhänger
                C = (F + R) * 0.5f;
                if ((C - lastC).magnitude > 1f)
                {
                    if (Blocked(lastC, C, Flat(F - R))) { why = blockWhy; return false; }
                    lastC = C;
                }
            }
            why = "kein Ende";
            return false;

            bool Blocked(Vector3 c1, Vector3 c2, Vector3 yaw)
            {
                Quaternion rot = Quaternion.LookRotation(yaw.sqrMagnitude > 0.0001f ? yaw : u, Vector3.up);
                Vector3 a = new Vector3(c1.x, GroundY(c1, refY) + 0.5f, c1.z) - Flat(rot * b.center);
                Vector3 e = new Vector3(c2.x, GroundY(c2, refY) + 0.5f, c2.z) - Flat(rot * b.center);
                Collider hit = RerailPlanner.CastSegment(a, e, rot, b.center, half, car, null, RerailPlanner.TrackLayers);
                if (hit != null)
                {
                    TrainCar other = TrainCar.Resolve(hit.transform);
                    blockWhy = "blockiert durch " + (other != null ? other.ID + "/" : "") + hit.name + " (Layer " + LayerMask.LayerToName(hit.gameObject.layer) + ")";
                }
                return hit != null;
            }
        }

        private static Vector3 HookAhead(Vector3 F, Vector3 u, Vector3 pv, float hookR)
        {
            Vector3 want = F + u * MinRope;
            if ((want - pv).magnitude <= hookR) return want;
            // größtes t in [0.5, 15] mit |F + u t − pv| ≤ R
            Vector3 d = F - pv;
            float bq = Vector3.Dot(d, u);
            float disc = bq * bq - (d.sqrMagnitude - hookR * hookR);
            if (disc >= 0f)
            {
                float t = -bq + Mathf.Sqrt(disc);
                if (t >= 0.5f) return F + u * Mathf.Min(t, MinRope);
            }
            return pv + Flat(want - pv).normalized * hookR;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }

        private static Vector3 Dir(float deg) => new Vector3(Mathf.Sin(deg * Mathf.Deg2Rad), 0f, Mathf.Cos(deg * Mathf.Deg2Rad));

        private static float GroundY(Vector3 xz, float refY)
        {
            float y = RerailPlanner.TerrainHeight(new Vector3(xz.x, refY, xz.z), refY + 30f, true);
            return float.IsNaN(y) ? refY : y;
        }
        public Vector3 LiftAxis;
        public float LiftAngle, LiftArc;

        // Heben/Schwenken/Absenken: Richtung und Radius (Turm → Wagenmitte) am Hubbeginn und am Ziel, Hubhöhe
        public Vector3 Ud, Ue;
        public float Ys, SlewAngle, Rd, Re;
        /// <summary>Hubradius liegt so viel weiter außen als die Lage nach dem Ziehen (Ausleger flacher, Gehänge höher).</summary>
        public float LiftShift;
        /// <summary>Nur mit leichtem Schrägzug machbar: Ausleger darf so steil, dass die Traverse ≤ TiltMax neben der Mitte hängt.</summary>
        public bool Tilt;
        public const float TiltMax = 1f;
        public readonly float[] T = new float[Steps];

        public float Total
        {
            get
            {
                float s = 0f;
                foreach (float t in T) s += t;
                return s;
            }
        }

        /// <summary>
        /// Lage am Boden: Neigung folgt dem Gelände, Seitenlage (Lroll) bleibt, tiefster Punkt liegt auf dem Boden.
        /// </summary>
        public static void GroundedPose(TrainCar car, Vector3 centerWorld, Vector3 yaw, Quaternion lroll, float refY,
            out Vector3 originW, out Quaternion rot)
        {
            Bounds b = car.Bounds;
            Quaternion yawRot = Quaternion.LookRotation(DragPath.Flat(yaw, Vector3.forward), Vector3.up);
            Vector3 originGuess = centerWorld - yawRot * (lroll * b.center);
            DragPath.GroundPose(car, originGuess, yaw, refY, out Vector3 gp, out Quaternion gr);
            rot = gr * lroll;
            float bottom = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                // Unterkante = Radaufstandsfläche (Ursprung, y = 0) – die Bounds enthalten die Drehgestelle nicht immer
                float yLow = Mathf.Min(b.min.y, 0f);
                Vector3 c = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? yLow : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                bottom = Mathf.Min(bottom, (lroll * c).y); // im Gelände-Rahmen
            }
            originW = centerWorld - rot * b.center;
            originW.y = gp.y - bottom;
        }

        /// <summary>Längsachse nach dem Schwenken (dreht mit dem Turm) – für die Wahl der Aufgleisrichtung.</summary>
        public Vector3 SwingYaw => DragPath.Flat(RLevel * Vector3.forward, Vector3.forward); // beim Schwenken wird von hier zum Gleis gedreht

        /// <summary>Höchster Punkt des Fahrzeugs über dem Ursprung bei Drehung rot.</summary>
        public static float TopOffset(Bounds b, Quaternion rot)
        {
            float top = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                top = Mathf.Max(top, (rot * c).y);
            }
            return top;
        }

        private static float GroundAt(Vector3 world, float fallback)
        {
            float y = RerailPlanner.TerrainHeight(world, world.y + 30f, true);
            return float.IsNaN(y) ? fallback : y;
        }

        /// <param name="yawOnly">nur bis zur Ausrichtung nach dem Anheben rechnen (für die Wahl der Gleisrichtung) – spart
        /// die teure Hubhöhen-Planung.</param>
        public static CraneLiftPath Build(TrainCar car, RerailPlan plan, CraneUnit crane, bool yawOnly = false)
        {
            Vector3 move = WorldMover.currentMove;
            Bounds b = car.Bounds;
            Settings st = Main.S;
            float speed = Mathf.Max(0.05f, plan.Speed);
            float slew = Mathf.Max(1f, st.craneSlewSpeed);
            // mit Last: eigene Hub- und Drehgeschwindigkeit aus den Einstellungen. Jeder Schritt läuft weich an und aus
            // (smoothstep) – die Spitzengeschwindigkeit ist 1,5 × der Durchschnitt, daher Dauer × 1,5 (= Einstellung wird nie überschritten)
            float liftSpeed = Mathf.Max(0.02f, st.craneLoadHoistSpeed);
            float loadSlew = Mathf.Max(0.5f, st.craneLoadSlewSpeed);
            float pitchSpeed = loadSlew * 0.6f;
            const float Ease = 1.5f;
            var p = new CraneLiftPath { LocalCenter = b.center, LocalBounds = b, R0 = plan.StartRot, REnd = plan.EndRot, EndAbs = plan.EndAbs };

            Vector3 startW = plan.StartAbs + move;
            Vector3 endW = plan.EndAbs + move;
            Vector3 endCenterW = endW + plan.EndRot * b.center;

            CraneGeo geo = crane != null ? CraneGeo.Measure(crane) : null;
            if (geo == null || crane == null)
            {
                geo = new CraneGeo(); // ohne Kran (sollte nicht vorkommen): gedachter Kran 10 m neben dem Ziel
                Vector3 away = DragPath.Flat(startW - endW, Vector3.forward);
                geo.PivotAbs = endCenterW - away * 10f - move;
            }
            p.Geo = geo;
            Vector3 pivotW = geo.PivotAbs + move;

            // ---- Stirnseite zum Kran, zum Kran drehen, heranziehen ----
            Vector3 c0W = startW + plan.StartRot * b.center;
            p.StartCenterAbs = c0W - move;
            Vector3 toCrane = DragPath.Flat(pivotW - c0W, Vector3.forward, false);
            p.DragDir = toCrane.normalized;
            Vector3 carFwd = DragPath.Flat(plan.StartRot * Vector3.forward, DragPath.Flat(plan.StartRot * Vector3.up, Vector3.forward));
            p.LeadSign = Vector3.Dot(carFwd, p.DragDir) >= 0f ? 1f : -1f;

            float topLying = c0W.y - (plan.StartRot * b.center).y + TopOffset(RerailPlanner.TopBounds(car), plan.StartRot); // inkl. Ladung
            float reachCenter = Mathf.Min(geo.MaxRadius, geo.RadiusForPitch(Mathf.Max(CraneGeo.MinPitch, geo.PitchClearing(topLying)))) - 0.5f;
            // Heben mit mittig hängendem Gehänge: weiter als bis zu diesem Radius schafft der Ausleger die Hubhöhe nicht
            // (flacher Ausleger = niedrige Spitze). Darum wird das Wrack nötigenfalls näher heran gezogen.
            float carH = RerailPlanner.TopBounds(car).max.y;            // Ursprung (Rad) → Oberkante inkl. Ladung
            bool far = toCrane.magnitude > reachCenter + 0.3f;
            // Gezogen wird, wenn das Wrack außer Reichweite liegt – oder wenn es sich gerade neben das Zielgleis ziehen lässt
            p.NeedDrag = crane != null || far;
            p.RT0 = p.RT = plan.StartRot;
            p.TurnEndAbs = p.DragEndAbs = plan.StartAbs;
            Vector3 ceW = c0W;
            // Seitenlage: Rollwinkel um die Längsachse (Nicken wird vom Gelände bestimmt)
            Quaternion lie = Quaternion.Inverse(Quaternion.LookRotation(carFwd, Vector3.up)) * plan.StartRot;
            Vector3 lu = lie * Vector3.up;
            p.Lroll = Quaternion.AngleAxis(Mathf.Atan2(-lu.x, lu.y) * Mathf.Rad2Deg, Vector3.forward);
            if (p.NeedDrag)
            {
                Vector3 endA = startW + plan.StartRot * new Vector3(b.center.x, b.center.y, b.max.z);
                Vector3 endB = startW + plan.StartRot * new Vector3(b.center.x, b.center.y, b.min.z);
                List<Vector3> bf = null, br = null, bh = null;

                // 1) Bevorzugt: gerade zum Aufgleispunkt hin ziehen – auf einen Abstellplatz neben dem Zielgleis
                //    (parallel, auf der Seite des Wracks), im Auslegerradius. Haken läuft bis zu 15 m vor dem Wrack her.
                Vector3 endYaw = DragPath.Flat(plan.EndRot * Vector3.forward, Vector3.forward);
                Vector3 perp = Vector3.Cross(Vector3.up, endYaw);
                float wreckSide = Mathf.Sign(Vector3.Dot(DragPath.Flat(c0W - endCenterW, Vector3.zero, false), perp));
                if (wreckSide == 0f) wreckSide = 1f;
                Vector3 stage = endCenterW + perp * wreckSide * (b.extents.x * 2f + 1.2f);
                Vector3 sFromPivot = DragPath.Flat(stage - pivotW, Vector3.zero, false);
                if (sFromPivot.magnitude > reachCenter - 0.3f) stage = pivotW + sFromPivot.normalized * (reachCenter - 0.3f);
                stage.y = c0W.y;
                bool aToStage = DragPath.Flat(endA - stage, Vector3.zero, false).sqrMagnitude <= DragPath.Flat(endB - stage, Vector3.zero, false).sqrMagnitude;
                p.StageAbs = stage - move;
                if (SimulateStraight(car, pivotW, reachCenter, aToStage ? endA : endB, aToStage ? endB : endA, stage, speed,
                        out var lf, out var lr, out var lh, out string why))
                {
                    bf = lf; br = lr; bh = lh;
                    p.LeadSign = aToStage ? 1f : -1f;
                    p.DragMode = "gerade zum Abstellplatz neben dem Zielgleis";
                }
                else p.DragMode = "um den Kran (gerader Zug: " + why + ")";

                // 2) Sonst: Ausleger schwenkt vor dem Wrack um den Kran (Stirnseite = Ende näher am Kran)
                bool aNear = DragPath.Flat(endA - pivotW, Vector3.zero, false).sqrMagnitude <= DragPath.Flat(endB - pivotW, Vector3.zero, false).sqrMagnitude;
                Vector3 f0 = aNear ? endA : endB, r0 = aNear ? endB : endA;
                if (bf == null) p.LeadSign = aNear ? 1f : -1f;
                else
                {
                    f0 = aToStage ? endA : endB; // Stirnseite/Hinterende des geraden Zugs
                    r0 = aToStage ? endB : endA;
                }
                if (bf == null && !far)
                {
                    // in Reichweite und kein gerader Zug möglich: nicht ziehen, direkt anheben
                    p.NeedDrag = false;
                    p.DragMode = "kein Ziehen (in Reichweite; gerader Zug: " + why + ")";
                }

                // Ausleger erst aufs Wrack, dann 15 m vor dem Wrack um den Kran schwenken – beide Richtungen probieren
                // Das Wrack muss auf DER Seite des Krans landen, auf der auch aufgegleist wird – sonst schlägt es beim
                // Umschwenken gegen den Kran. Liegt der Aufgleispunkt auf der Kranachse (gleiches Gleis), gilt die kürzere.
                Vector3 craneAxis = DragPath.Flat(crane != null ? crane.Crane.transform.forward : Vector3.forward, Vector3.forward);
                float endSide = Vector3.Cross(craneAxis, DragPath.Flat(endCenterW - pivotW, Vector3.zero, false)).y;
                bool endOnAxis = Mathf.Abs(endSide) < 1.5f;
                bool bestSideOk = false;
                foreach (float dirSign in new[] { 1f, -1f })
                {
                    if (bf != null || !p.NeedDrag) break; // gerader Zug hat geklappt bzw. kein Ziehen nötig
                    if (!SimulatePull(car, pivotW, reachCenter, f0, r0, dirSign, speed, slew, out var sf, out var sr, out var sh)) continue;
                    int n = sf.Count - 1;
                    Vector3 cEndSim = (sf[n] + sr[n]) * 0.5f;
                    float side = Vector3.Cross(craneAxis, DragPath.Flat(cEndSim - pivotW, Vector3.zero, false)).y;
                    bool sideOk = endOnAxis || Mathf.Sign(side) == Mathf.Sign(endSide);
                    bool better = bf == null || (sideOk && !bestSideOk) || (sideOk == bestSideOk && sf.Count < bf.Count);
                    if (better)
                    {
                        bf = sf; br = sr; bh = sh;
                        bestSideOk = sideOk;
                    }
                }
                // Bevorzugt die Seite des Aufgleispunkts; sonst wird das Wrack beim Schwenken über den Kran gehoben
                // (die Hubhöhe berücksichtigt den Kran-Unterbau)
                if (bf == null && p.NeedDrag)
                {
                    Reject(p, "Zugweg blockiert (gerade und beide Schwenkrichtungen)");
                    bf = new List<Vector3> { f0 }; br = new List<Vector3> { r0 };
                    bh = new List<Vector3> { pivotW + DragPath.Flat(f0 - pivotW, Vector3.forward) * reachCenter };
                }
                if (!p.NeedDrag)
                {
                    bf = new List<Vector3> { f0 }; br = new List<Vector3> { r0 };
                    bh = new List<Vector3> { f0 };
                }
                p.SimF = ToAbs(bf, move); p.SimR = ToAbs(br, move); p.SimH = ToAbs(bh, move);
                p.HookPullAbs = p.SimH[0];

                Vector3 yaw0 = DragPath.Flat((f0 - r0) * p.LeadSign, carFwd);
                GroundedPose(car, c0W, yaw0, p.Lroll, DragPath.LowestY(car), out Vector3 t0, out p.RT0);
                p.TurnEndAbs = t0 - move;
                int last = bf.Count - 1;
                Vector3 cEnd = (bf[last] + br[last]) * 0.5f;
                Vector3 yawEnd = DragPath.Flat((bf[last] - br[last]) * p.LeadSign, yaw0);
                GroundedPose(car, cEnd, yawEnd, p.Lroll, DragPath.LowestY(car), out Vector3 t1, out p.RT);
                p.DragEndAbs = t1 - move;
                ceW = t1 + p.RT * b.center;
                if (!p.NeedDrag)
                {
                    // keine Bewegung am Boden: Lage bleibt wie sie ist
                    p.RT0 = p.RT = plan.StartRot;
                    p.TurnEndAbs = p.DragEndAbs = plan.StartAbs;
                    ceW = c0W;
                }
                p.DragDir = DragPath.Flat(bf[last] - bf[0], p.DragDir);
                p.DragLen = 0f;
                for (int i = 1; i < bf.Count; i++) p.DragLen += Vector3.Distance(bf[i - 1], bf[i]);
            }
            p.DragEndCenterAbs = ceW - move;
            Vector3 levelFwd = DragPath.Flat(p.RT * Vector3.forward, DragPath.Flat(p.RT * Vector3.up, Vector3.forward));
            p.RLevel = Quaternion.LookRotation(levelFwd, Vector3.up);
            if (yawOnly) return p;

            // ---- Heben, Schwenken, Absenken: die Höhe macht das Hubwerk (Hakenseil), der Ausleger folgt nur dem Radius ----
            Vector3 vd = DragPath.Flat(ceW - pivotW, Vector3.forward, false);
            Vector3 ve = DragPath.Flat(endCenterW - pivotW, Vector3.forward, false);
            p.Ud = vd.normalized;
            p.Ue = ve.normalized;
            p.Rd = vd.magnitude;
            p.Re = ve.magnitude;
            p.SlewAngle = Vector3.SignedAngle(p.Ud, p.Ue, Vector3.up);
            p.ComputeTan(); // geschwenkt wird quer zum Ausleger

            // Hubhöhe: mindestens Schienenhöhe + 1 m und so hoch, dass auf dem ganzen Schwenkweg KEIN Fahrzeug
            // (auch nicht der Kran selbst) und kein Gelände berührt wird – Unterkante 0,5 m darüber.
            // ABER nie höher, als der Ausleger es bei seinem Radius schafft: die Traverse bzw. der Haken muss immer mittig
            // über dem Wagen hängen bleiben (Ausleger stellt sich dafür NICHT steiler). Geht es in die kurze Schwenk-
            // richtung nicht, wird die andere probiert; geht beides nicht, wird abgelehnt.
            Bounds tb = RerailPlanner.TopBounds(car);
            bool tvMode = TraverseAsset.Available;
            float tvOff = Mathf.Max(CraneRig.TvClearance, TvRopeRise); // Traversen-Unterkante über der Wagenoberkante

            // Höchste Unterkante des Gehänges (Welt) bei Radius r, Wagenlage rot, Ausleger-Richtung dir. Steiler Ausleger =
            // hohe Spitze, aber die Traverse muss weiter darunter hängen, sonst stößt sie unten an den Ausleger (wie im Rig).
            bool tilt = false; // nur wenn mittig gar nichts geht: leichter Schrägzug (Traverse höchstens 1 m neben der Mitte)
            float CarrierMax(float r, Quaternion rot, Vector3 dir)
            {
                float best = CarrierMaxAt(r, rot, dir);
                if (tilt) best = Mathf.Max(best, CarrierMaxAt(Mathf.Max(geo.MinRadius, r - TiltMax), rot, dir));
                return best;
            }
            float CarrierMaxAt(float r, Quaternion rot, Vector3 dir)
            {
                float pitch = geo.PitchForRadius(r);
                float tip = geo.TipYForPitch(pitch) + move.y;
                if (!tvMode) return tip - CraneGeo.HookDrop;
                Vector3 fw = DragPath.Flat(rot * Vector3.forward, Vector3.forward), rt = Vector3.Cross(Vector3.up, fw);
                float ext = Mathf.Abs(Vector3.Dot(fw, dir)) * TraverseAsset.Length * 0.5f + Mathf.Abs(Vector3.Dot(rt, dir)) * TraverseAsset.Width * 0.5f;
                float minDrop = geo.TraverseDrop(pitch, ext); // echte (gebogene) Ausleger-Unterseite
                return tip - TraverseAsset.Lug.y - minDrop;
            }
            float Clear() => tvMode ? tvOff : 1f; // Gehänge-Unterkante über der Wagenoberkante

            // Ziel zu weit draußen? Am Zielgleis muss das Gehänge mittig über dem aufgesetzten Wagen hängen können.
            {
                float need = endW.y + carH + Clear();
                if (CarrierMax(p.Re, p.REnd, p.Ue) < need - 0.05f)
                {
                    tilt = true; // mittig geht es nicht – mit leichtem Schrägzug?
                }
                if (CarrierMax(p.Re, p.REnd, p.Ue) < need - 0.05f)
                {
                    float rMin = float.NaN, rMax = float.NaN;
                    for (float r = geo.MinRadius; r <= geo.MaxRadius; r += 0.5f)
                        if (CarrierMax(r, p.REnd, p.Ue) >= need) { if (float.IsNaN(rMin)) rMin = r; rMax = r; }
                    if (float.IsNaN(rMin))
                        Reject(p, "Wrack zu hoch für diesen Kran – Traverse passt in keinem Abstand über den Wagen");
                    else if (p.Re < rMin)
                        Reject(p, $"Zielgleis zu nah am Kran für diese Wagenhöhe (Ziel {p.Re:0.0} m, mindestens {rMin:0.0} m)");
                    else
                        Reject(p, $"Zielgleis zu weit vom Kran für diese Wagenhöhe (Ziel {p.Re:0.0} m, höchstens {rMax:0.0} m)");
                }
            }
            // Wrack zu nah am Kran? Beim Anheben steht es noch an seinem jetzigen Radius – dort muss das Gehänge schon
            // über den Wagen passen (bei steilem Ausleger hängt die Traverse weit unter der Spitze). Sonst hängt der Ablauf.
            {
                float startOriginY = ceW.y - (p.RT * b.center).y;
                bool StartFits() => CarrierMax(p.Rd, p.RT, p.Ud) - Clear() - TopOffset(tb, p.RT) >= startOriginY + 0.05f;
                bool wasTilt = tilt;
                if (!StartFits()) tilt = true;
                if (!StartFits())
                {
                    float rMin = float.NaN;
                    for (float r = geo.MinRadius; r <= geo.MaxRadius; r += 0.5f)
                        if (CarrierMax(r, p.RT, p.Ud) - Clear() - TopOffset(tb, p.RT) >= startOriginY + 0.05f) { rMin = r; break; }
                    Reject(p, float.IsNaN(rMin)
                        ? "Wrack zu hoch für diesen Kran"
                        : $"Wrack liegt zu nah am Kran – Traverse passt dort nicht über den Wagen (Abstand {p.Rd:0.0} m, mindestens {rMin:0.0} m)");
                }
                else if (!wasTilt && tilt) ModLog.Info("Kran: Anheben nur mit leichtem Schrägzug");
            }
            float minTravel = endW.y + 0.3f; // Wrack-Unterkante mindestens 0,3 m über den Schienen
            // Fahrhöhe (Ursprung) auf dem Weg: Heben bei Radius liftR, dann Schwenk zum Ziel. cap = höchste machbare Fahrhöhe.
            // obstacles = false: nur rechnen (keine Raycasts) – für die schnelle Suche nach einem passenden Hubradius
            string lastWhat = null, bestWhat = null;
            float TravelFor(float slewDeg, float liftR, out float cap, bool obstacles = true)
            {
                if (obstacles) lastWhat = null;
                float tr = minTravel;
                cap = float.MaxValue;
                for (int i = 0; i <= 16; i++)
                {
                    if (!obstacles)
                    {
                        float k0 = i / 16f, ke0 = k0 * k0 * (3f - 2f * k0);
                        Quaternion rk0 = p.SlewRot(slewDeg, ke0);
                        Vector3 dir0 = Quaternion.AngleAxis(slewDeg * ke0, Vector3.up) * p.Ud;
                        cap = Mathf.Min(cap, CarrierMax(Mathf.Lerp(liftR, p.Re, ke0), rk0, dir0) - Clear() - TopOffset(tb, rk0));
                        continue;
                    }
                    float k = i / 16f;
                    float ke = k * k * (3f - 2f * k);
                    Quaternion rk = p.SlewRot(slewDeg, ke);
                    Vector3 dirK = Quaternion.AngleAxis(slewDeg * ke, Vector3.up) * p.Ud;
                    float rad = Mathf.Lerp(liftR, p.Re, ke);
                    Vector3 q = pivotW + dirK * rad;
                    cap = Mathf.Min(cap, CarrierMax(rad, rk, dirK) - Clear() - TopOffset(tb, rk));
                    if (tr > cap + 0.01f) break; // Performance: geht schon nicht mehr – keine weiteren Raycasts
                    float y = RerailPlanner.TerrainHeight(q, Mathf.Max(tr, q.y) + 30f, true);
                    if (!float.IsNaN(y)) tr = Mathf.Max(tr, y + 0.3f);
                    float top = ObstacleTop(car, crane, pivotW, q, rk, Mathf.Max(tr, q.y) + 40f, out string what);
                    if (!float.IsNaN(top) && top + 0.3f - Mathf.Min(b.min.y, 0f) > tr)
                    {
                        tr = top + 0.3f - Mathf.Min(b.min.y, 0f); // 0,3 m über Hindernissen
                        lastWhat = $"{what} bei {slewDeg * ke:0}° Schwenk, Radius {rad:0.0} m";
                    }
                    if (tr > cap + 0.01f) break;
                }
                return tr;
            }
            float slewA = p.SlewAngle;
            float slewB = slewA - Mathf.Sign(slewA == 0f ? 1f : slewA) * 360f;
            float travel = TravelFor(slewA, p.Rd, out float capA);
            bestWhat = lastWhat;
            if (travel > capA + 0.01f)
            {
                // Geht es nicht: Ausleger flacher (= Hubradius weiter außen, Gehänge kommt höher) und/oder andersherum schwenken.
                // Der erste machbare Radius ab dem jetzigen wird genommen; das Wrack wandert beim Anheben dorthin.
                // Performance: Hindernisse (Raycasts) nur einmal je Schwenkrichtung, die Radius-Suche rechnet nur Geometrie;
                // nur der gefundene Kandidat wird noch einmal voll geprüft (höchstens 4 volle Prüfungen je Durchgang).
                // 1. Durchgang: Traverse mittig. 2. Durchgang (nur wenn nichts geht): leichter Schrägzug.
                bool found = false;
                float bestNeed = travel, bestCap = capA;
                float rd0 = p.Rd;
                var radii = new List<float>();
                for (float d = 1f; d < 40f; d += 1f) // 1-m-Schritte um den jetzigen Radius, abwechselnd außen/innen
                {
                    if (rd0 + d <= geo.MaxRadius + 0.01f) radii.Add(rd0 + d);
                    if (rd0 - d >= geo.MinRadius - 0.01f) radii.Add(rd0 - d);
                }
                if (radii.Count == 0 || radii[radii.Count - 1] > geo.MinRadius + 0.5f) radii.Add(geo.MinRadius);
                radii.Insert(0, rd0); // auch andersherum schwenken beim jetzigen Radius
                // Kandidaten: Hubradius (in 1-m-Schritten, nächster zuerst) × Schwenkrichtung. Die reine Geometrie (wie hoch
                // kommt das Gehänge) ist billig; Hindernisse (Raycasts) werden für JEDEN Radius neu geprüft – ein weiter
                // Schwenk geht oft außen um den Kranwagen/Nachbarwagen herum, wo es eng ist, gilt das für den engen Radius nicht.
                const int MaxFullChecks = 8;
                for (int pass = tilt ? 1 : 0; pass < 2 && !found; pass++)
                {
                    tilt = pass == 1;
                    int fullChecks = 0;
                    foreach (float r in radii)
                    {
                        if (found || fullChecks >= MaxFullChecks) break;
                        foreach (float sl in new[] { slewA, slewB })
                        {
                            if (r == rd0 && sl == slewA && !tilt) continue; // schon oben geprüft
                            TravelFor(sl, r, out float capQuick, false);
                            if (capQuick < minTravel + 0.01f) continue; // kommt nicht einmal über die Schienen
                            fullChecks++;
                            float tr = TravelFor(sl, r, out float cp);
                            if (cp - tr > bestCap - bestNeed) { bestNeed = tr; bestCap = cp; bestWhat = lastWhat; }
                            if (tr > cp + 0.01f) continue;
                            ModLog.Info($"Kran: Hubradius {rd0:0.0} → {r:0.0} m{(sl != slewA ? $", Schwenk andersherum ({sl:0}°)" : "")}{(tilt ? $", leichter Schrägzug (≤ {TiltMax:0.0} m)" : "")} – nötig {tr - endW.y:0.0} m über Schiene, möglich {cp - endW.y:0.0} m");
                            p.LiftShift = r - p.Rd;
                            p.Rd = r;
                            p.SlewAngle = sl;
                            travel = tr;
                            found = true;
                            break;
                        }
                        if (found || fullChecks >= MaxFullChecks) break;
                    }
                }
                if (!found)
                {
                    if (!p.NoRoom)
                        Reject(p, $"Kran kann das Wrack nicht hoch genug heben (nötig {bestNeed - endW.y:0.0} m über Schiene, möglich {bestCap - endW.y:0.0} m{(bestWhat != null ? ", Hindernis: " + bestWhat : "")})");
                    travel = Mathf.Max(minTravel, Mathf.Min(travel, capA));
                }
            }
            p.Ys = travel - move.y;
            p.Tilt = tilt;

            // Aufrichten beim Anheben: Drehung um die Längsachse erzwingen (bei 180° sonst mehrdeutig)
            Quaternion delta = p.RLevel * Quaternion.Inverse(p.RT);
            delta.ToAngleAxis(out float ang, out Vector3 axis);
            if (ang > 180f) { ang = 360f - ang; axis = -axis; }
            if (ang > 170f || axis.sqrMagnitude < 0.0001f) axis = levelFwd * (Vector3.Dot(axis, levelFwd) < 0f ? -1f : 1f);
            p.LiftAngle = ang;
            p.LiftAxis = axis.normalized;
            float rr = Mathf.Sqrt(b.extents.x * b.extents.x + b.extents.y * b.extents.y);
            float ceEndY = p.Ys + (p.RLevel * b.center).y;
            p.LiftArc = Mathf.Max(0f, GroundAt(ceW, ceW.y) + rr + 0.2f - Mathf.Lerp(ceW.y - move.y, ceEndY, 0.5f) - move.y);

            // ---- Zeiten (alles in derselben Geschwindigkeit; Turm/Ausleger mit ihrer eigenen) ----
            float lenHalf = Mathf.Max(1f, b.extents.z);
            p.T[0] = p.NeedDrag ? 1f : 0f; // auf den Boden legen
            p.T[1] = p.NeedDrag && p.SimF != null ? (p.SimF.Count - 1) * SimDt : 0f;
            // Richtwert: vom Zugpunkt über die Wagenmitte schwenken + 2 Seile anschlagen
            p.T[2] = p.NeedDrag && p.SimH != null
                ? Vector3.Angle(DragPath.Flat(p.SimH[p.SimH.Count - 1] + move - pivotW, Vector3.forward), DragPath.Flat(ceW - pivotW, Vector3.forward)) / slew + 6f
                : 0f;
            if (TraverseAsset.Available) p.T[2] += 2f * 120f / slew + 25f; // Richtwert: Traverse vom Flachwagen holen
            float tanAng = Quaternion.Angle(p.RLevel, p.RTan); // beim Anheben quer zum Ausleger drehen
            p.T[3] = Ease * Mathf.Max(2f, Mathf.Abs(ceEndY - p.DragEndCenterAbs.y) / liftSpeed, ang * Mathf.Deg2Rad * rr / liftSpeed,
                Mathf.Abs(p.LiftShift) / liftSpeed, tanAng / loadSlew);
            // Schwenken und dabei schon zum Gleis ausrichten
            // Ausrichten zum Gleis passiert nur im letzten Viertel des Schwenks → dafür genug Zeit lassen
            float yawAng = Quaternion.Angle(Quaternion.AngleAxis(p.SlewAngle, Vector3.up) * p.RTan, p.REnd) / (1f - AlignFrom);
            float pitchChange = Mathf.Abs(geo.PitchForRadius(p.Rd) - geo.PitchForRadius(p.Re));
            p.T[4] = Mathf.Abs(p.SlewAngle) < 0.5f && yawAng < 0.5f && Mathf.Abs(p.Re - p.Rd) < 0.1f ? 0f
                : Ease * Mathf.Max(2f, Mathf.Abs(p.SlewAngle) / loadSlew, yawAng / loadSlew,
                    Mathf.Abs(p.Re - p.Rd) / liftSpeed, pitchChange / pitchSpeed);
            p.T[5] = 0f;
            p.T[6] = 1.8f * Mathf.Max(2f, Mathf.Abs(p.Ys - p.EndAbs.y) / liftSpeed); // weiches Annähern beim Absetzen

            // Wrack darf NIE den Kranzug streifen: ganzen Hub-/Schwenk-/Absenkweg fein gegen Kranwagen und Flachwagen prüfen
            p.Crane = crane;
            p.CarB = b;
            if (!p.NoRoom && crane != null && p.ClashOnPath(CraneLiftPath.RegripStep + 1, 0f, out string where))
                Reject(p, $"Wrack würde den Kranzug streifen ({where})");
            return p;
        }

        // ---------------- Kollision Wrack ↔ Kranzug (nur diese beiden) ----------------
        public CraneUnit Crane;
        public Bounds CarB;

        /// <summary>Wrack in dieser Lage (Ursprung absolut) über/in Kranwagen oder Flachwagen, ohne 2,5 m Abstand zur Schiene?</summary>
        public bool ClashAt(Vector3 originAbs, Quaternion r)
        {
            if (Crane == null) return false;
            Vector3 m = WorldMover.currentMove;
            Vector3 c = originAbs + m + r * CarB.center;
            float bottom = float.MaxValue;
            for (int k = 0; k < 8; k++)
            {
                Vector3 corner = CarB.center + Vector3.Scale(CarB.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                bottom = Mathf.Min(bottom, (r * corner).y);
            }
            bottom += originAbs.y + m.y;
            foreach (TrainCar t in new[] { Crane.Crane, Crane.Flat })
            {
                if (t == null) continue;
                if (bottom >= t.transform.position.y + CraneTrainClear - 0.05f) continue;
                if (Overlap2D(c, r, CarB.extents, t)) return true;
            }
            return false;
        }

        /// <summary>Weg ab Schritt step (Anteil f) bis zum Absetzen fein prüfen. where = Stelle der ersten Berührung.</summary>
        public bool ClashOnPath(int step, float f0, out string where)
        {
            where = null;
            // liegt das Wrack beim Anheben schon am Kranzug an (verkeilt), zählt das Herausheben nicht
            Evaluate(3, 0f, out Vector3 o0, out Quaternion r0);
            bool startTouch = ClashAt(o0, r0);
            for (int st = Mathf.Max(step, RegripStep + 1); st < Steps; st++)
            {
                if (T[st] <= 0f || (st == 3 && startTouch)) continue;
                int n = st == 4 ? 36 : 12;
                for (int i = 0; i <= n; i++)
                {
                    float f = i / (float)n;
                    if (st == step && f < f0) continue;
                    Evaluate(st, f, out Vector3 o, out Quaternion r);
                    if (!ClashAt(o, r)) continue;
                    where = st == 3 ? "beim Anheben" : st == 4 ? $"beim Schwenken, {SlewAngle * f:0}°" : st == 5 ? "beim Ausrichten" : "beim Absenken";
                    return true;
                }
            }
            return false;
        }

        private static bool Overlap2D(Vector3 c, Quaternion r, Vector3 ext, TrainCar t)
        {
            Vector3 ax = DragPath.Flat(r * Vector3.right, Vector3.right), az = DragPath.Flat(r * Vector3.forward, Vector3.forward);
            Bounds tb = t.Bounds;
            Vector3 tc = t.transform.TransformPoint(tb.center);
            Vector3 bx = DragPath.Flat(t.transform.right, Vector3.right), bz = DragPath.Flat(t.transform.forward, Vector3.forward);
            float ex = ext.x, ez = ext.z, fx = tb.extents.x + 0.2f, fz = tb.extents.z + 0.2f;
            Vector3 d = tc - c;
            d.y = 0f;
            foreach (Vector3 axis in new[] { ax, az, bx, bz })
            {
                float ra = ex * Mathf.Abs(Vector3.Dot(ax, axis)) + ez * Mathf.Abs(Vector3.Dot(az, axis));
                float rb = fx * Mathf.Abs(Vector3.Dot(bx, axis)) + fz * Mathf.Abs(Vector3.Dot(bz, axis));
                if (Mathf.Abs(Vector3.Dot(d, axis)) > ra + rb) return false;
            }
            return true;
        }

        /// <summary>Gründe für „Kein Platz“ ins Debug-Log (nur bei Änderung).</summary>
        private static string _lastReject;
        private static void Reject(CraneLiftPath p, string why)
        {
            p.NoRoom = true;
            // nur bei neuem GRUND loggen (Zahlen ändern sich beim Zielen ständig) – kein Log-Spam
            int cut = why.IndexOf('(');
            string key = cut > 0 ? why.Substring(0, cut) : why;
            if (key == _lastReject) return;
            _lastReject = key;
            ModLog.Info("Kran: kein Platz – " + why);
        }

        private Vector3 FromCenter(Vector3 u, float r, float y, Quaternion rot)
        {
            Vector3 o = Geo.PivotAbs + u * r - rot * LocalCenter;
            o.y = y;
            return o;
        }

        /// <summary>Lage im Schritt step (außer Ziehen/Umgreifen) bei Fortschritt f (0..1), absolut.</summary>
        /// <summary>
        /// Ende des Ziehens: die ECHTE Lage des Wracks übernehmen (statt auf die geplante Endlage zu springen) und
        /// Anheben/Schwenken daran anpassen.
        /// </summary>
        public void AdoptDragEnd(Vector3 originAbs, Quaternion rot)
        {
            DragEndAbs = originAbs;
            RT = rot;
            DragEndCenterAbs = originAbs + rot * LocalCenter;
            Vector3 vd = DragPath.Flat(DragEndCenterAbs - Geo.PivotAbs, Ud, false);
            if (vd.sqrMagnitude > 0.01f)
            {
                Ud = vd.normalized;
                Rd = vd.magnitude + LiftShift;
                float na = Vector3.SignedAngle(Ud, Ue, Vector3.up);
                // geplante Schwenkrichtung beibehalten (auch den langen Weg, wenn der kurze zu hoch war)
                if (Mathf.Abs(SlewAngle) > 180f && na != 0f && Mathf.Sign(na) != Mathf.Sign(SlewAngle)) na -= Mathf.Sign(na) * 360f;
                SlewAngle = na;
            }
            Vector3 levelFwd = DragPath.Flat(RT * Vector3.forward, DragPath.Flat(RT * Vector3.up, Vector3.forward));
            RLevel = Quaternion.LookRotation(levelFwd, Vector3.up);
            Quaternion delta = RLevel * Quaternion.Inverse(RT);
            delta.ToAngleAxis(out float ang, out Vector3 axis);
            if (ang > 180f) { ang = 360f - ang; axis = -axis; }
            if (ang > 170f || axis.sqrMagnitude < 0.0001f) axis = levelFwd * (Vector3.Dot(axis, levelFwd) < 0f ? -1f : 1f);
            LiftAngle = ang;
            LiftAxis = axis.normalized;
            ComputeTan();
        }

        public void Evaluate(int step, float f, out Vector3 originAbs, out Quaternion rot)
        {
            float e = f * f * (3f - 2f * f);
            switch (step)
            {
                case 0:
                {
                    // zum Kran drehen und dabei auf den Boden legen (Neigung nach Gelände, Seitenlage bleibt)
                    rot = Quaternion.Slerp(R0, RT0, f);
                    Vector3 aboutCenter = StartCenterAbs - rot * LocalCenter;
                    originAbs = Vector3.Lerp(aboutCenter, TurnEndAbs, e);
                    return;
                }
                case 1:
                case 2:
                    rot = RT;
                    originAbs = DragEndAbs;
                    return;
                case 3:
                {
                    // senkrecht anheben (Hubwerk) und dabei aufrichten
                    Quaternion righted = f >= 1f ? RLevel : Quaternion.AngleAxis(LiftAngle * e, LiftAxis) * RT;
                    // beim Anheben zusätzlich quer zum Ausleger drehen (reine Drehung um die Hochachse)
                    rot = Quaternion.Slerp(Quaternion.identity, RTan * Quaternion.Inverse(RLevel), e) * righted;
                    Vector3 cs = DragEndCenterAbs;
                    Vector3 hr = Geo.PivotAbs + Ud * Rd;                 // Hubradius (ggf. weiter außen als nach dem Ziehen)
                    Vector3 ce = new Vector3(hr.x, Ys + (RLevel * LocalCenter).y, hr.z);
                    Vector3 c = Vector3.Lerp(cs, ce, e) + Vector3.up * (LiftArc * Mathf.Sin(e * Mathf.PI));
                    originAbs = c - rot * LocalCenter;
                    return;
                }
                case 4:
                {
                    // über das Gleis schwenken und dabei schon zum Gleis ausrichten (Ausleger folgt dem Radius)
                    // quer zum Ausleger starr mit dem Turm schwenken, erst kurz vor dem Ziel zum Gleis ausrichten
                    rot = SlewRot(SlewAngle, e);
                    originAbs = FromCenter(Quaternion.AngleAxis(SlewAngle * e, Vector3.up) * Ud, Mathf.Lerp(Rd, Re, e), Ys, rot);
                    return;
                }
                case 5:
                    rot = REnd;
                    originAbs = FromCenter(Ue, Re, Ys, rot);
                    return;
                default:
                {
                    // langsam auf den Aufgleispunkt absenken
                    rot = REnd;
                    float fo = 1f - (1f - f) * (1f - f) * (1f - f);
                    originAbs = Vector3.Lerp(FromCenter(Ue, Re, Ys, REnd), EndAbs, fo);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Performance beim Zielen: Ergebnisse von Bodenhöhe und Hindernis-Oberkante (Raycasts/Box-Casts) werden während der
    /// Zielsuche gemerkt – beim Verschieben des Ziels werden dieselben Stellen immer wieder abgefragt. Nur während
    /// DestinationCheck.Evaluate aktiv; verworfen bei neuem Fahrzeug, Funkgerät-Reset oder nach 5 s.
    /// </summary>
    internal static class PlanCache
    {
        public static bool Active;
        public static readonly Dictionary<(int, int, int, bool), float> Terrain = new Dictionary<(int, int, int, bool), float>();
        public static readonly Dictionary<(int, int, int, int), KeyValuePair<float, string>> Tops = new Dictionary<(int, int, int, int), KeyValuePair<float, string>>();
        private static TrainCar _car;
        private static float _since;

        public static void Begin(TrainCar car)
        {
            if (car != _car || Time.time - _since > 5f || Terrain.Count + Tops.Count > 20000) Clear();
            _car = car;
            Active = true;
        }

        public static void End() => Active = false;

        public static void Clear()
        {
            Terrain.Clear();
            Tops.Clear();
            _since = Time.time;
        }
    }
}
