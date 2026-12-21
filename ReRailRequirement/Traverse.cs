using System;
using System.Collections.Generic;
using System.IO;
using DV;
using UnityEngine;

namespace ReRailRequirement
{
    /// <summary>
    /// Traverse (Spreizbalken) für den BreakdownCrane: Modell aus "Textures/traverse.bin" (aus der FBX umgewandelt:
    /// Meter, Y oben, Längsbalken entlang Z, Unterkante y = 0). Optional Texturen "traverse_albedo", "traverse_normal",
    /// "traverse_roughness", "traverse_ao" (.png/.jpg). UVs aus der SketchUp-FBX (gekachelt, Textur auf Wiederholen).
    /// </summary>
    internal static class TraverseAsset
    {
        /// <summary>Modell ist 13,2 × 7,6 × 2,5 m – auf ~4,1 × 2,4 × 0,8 m verkleinert (liegt zwischen den Bordwänden des Flachwagens).</summary>
        public const float Scale = 0.397f; // 5,2 × 3,0 × 1,0 m
        /// <summary>Oberkante der Querträger über ihrer Unterkante (Modell 1,16 m).</summary>
        public static float ArmHeight => 1.035f * Scale; // von der Ösen-Bohrung bis oben auf den Querträger

        public static Vector3 Lug;                          // Anschlag des Hakens (oben, Lasche)
        public static readonly Vector3[] Corners = new Vector3[4]; // Seil-Anschlagpunkte unten an den Querträger-Enden
        public static float Height, Length, Width;

        private static bool _tried;
        private static Mesh _mesh;
        private static Material _mat;

        public static bool Available => Load();
        public static Mesh Mesh => Load() ? _mesh : null;
        public static Material Material => Load() ? _mat : null;

        private static bool Load()
        {
            if (_tried) return _mesh != null;
            _tried = true;
            try
            {
                string dir = Path.Combine(Main.Mod?.Path ?? "", "Textures");
                string file = Path.Combine(dir, "traverse.bin");
                if (!File.Exists(file))
                {
                    ModLog.Warn("Traverse: Textures/traverse.bin fehlt – der Kran arbeitet ohne Traverse");
                    return false;
                }
                bool atlas;
                using (var br = new BinaryReader(File.OpenRead(file)))
                {
                    if (new string(br.ReadChars(4)) != "RRRM") throw new InvalidDataException("kein RRRM-Modell");
                    br.ReadInt32(); // Version
                    atlas = (br.ReadInt32() & 1) != 0;
                    int n = br.ReadInt32();
                    Lug = ReadV(br) * Scale;
                    for (int i = 0; i < 4; i++) Corners[i] = ReadV(br) * Scale;
                    var pos = new Vector3[n];
                    var nrm = new Vector3[n];
                    var uv = new Vector2[n];
                    for (int i = 0; i < n; i++) pos[i] = ReadV(br) * Scale;
                    for (int i = 0; i < n; i++) nrm[i] = ReadV(br);
                    for (int i = 0; i < n; i++) uv[i] = new Vector2(br.ReadSingle(), br.ReadSingle());
                    int ic = br.ReadInt32();
                    var idx = new int[ic];
                    for (int i = 0; i < ic; i++) idx[i] = br.ReadInt32();

                    _mesh = new Mesh { name = "RRR_Traverse" };
                    if (n > 65000) _mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                    _mesh.vertices = pos;
                    _mesh.normals = nrm;
                    _mesh.uv = uv;
                    _mesh.triangles = idx;
                    _mesh.RecalculateBounds();
                    if (atlas) _mesh.RecalculateTangents();
                }
                Bounds b = _mesh.bounds;
                Height = b.max.y;
                Length = b.size.z;
                Width = b.size.x;
                _mat = MakeMaterial(dir, atlas);
                ModLog.Info($"Traverse geladen: {Length:0.00} × {Width:0.00} × {Height:0.00} m, Texturen {(atlas ? "ja" : "nein (UVs nicht abgewickelt)")}");
            }
            catch (Exception ex)
            {
                ModLog.Error("Traverse konnte nicht geladen werden", ex);
                _mesh = null;
            }
            return _mesh != null;
        }

        private static Vector3 ReadV(BinaryReader br) => new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

        private static Material MakeMaterial(string dir, bool atlas)
        {
            Shader sh = Shader.Find("Standard") ?? Shader.Find("Legacy Shaders/Diffuse");
            var m = new Material(sh) { name = "RRR_Traverse" };
            m.color = new Color(0.43f, 0.36f, 0.20f); // Lackfarbe der Traverse (Mittel der Albedo-Textur)
            ModLog.Info($"Traverse-Material: Shader {sh?.name}, Ordner {dir}: {string.Join(", ", Array.ConvertAll(Directory.GetFiles(dir), Path.GetFileName))}");
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.15f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f); // lackierter Stahl, matt
            if (!atlas) return m;

            Texture2D albedo = LoadTex(dir, "traverse_albedo", false);
            if (albedo != null)
            {
                m.mainTexture = albedo;
                m.color = Color.white;
            }
            Texture2D normal = LoadTex(dir, "traverse_normal", true);
            if (normal != null && m.HasProperty("_BumpMap"))
            {
                // Laufzeit-Texturen sind nicht als Normalmap importiert: ins Format packen, das UnpackNormal erwartet (x in A, y in G)
                var px = normal.GetPixels32();
                for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, px[i].g, px[i].g, px[i].r);
                normal.SetPixels32(px);
                normal.Apply(true, false);
                m.SetTexture("_BumpMap", normal);
                m.EnableKeyword("_NORMALMAP");
            }
            Texture2D rough = LoadTex(dir, "traverse_roughness", true);
            if (rough != null && m.HasProperty("_MetallicGlossMap"))
            {
                // Standard-Shader: R = Metallic, A = Glätte (1 − Rauheit)
                var px = rough.GetPixels32();
                for (int i = 0; i < px.Length; i++) px[i] = new Color32(0, 0, 0, (byte)(255 - px[i].r));
                rough.SetPixels32(px);
                rough.Apply(true, false);
                m.SetTexture("_MetallicGlossMap", rough);
                m.EnableKeyword("_METALLICGLOSSMAP");
                if (m.HasProperty("_GlossMapScale")) m.SetFloat("_GlossMapScale", 0.35f); // matter Lack, kein Glanz
            }
            Texture2D ao = LoadTex(dir, "traverse_ao", true);
            if (ao != null && m.HasProperty("_OcclusionMap"))
            {
                m.SetTexture("_OcclusionMap", ao); // Standard-Shader liest den G-Kanal
                if (m.HasProperty("_OcclusionStrength")) m.SetFloat("_OcclusionStrength", 1f);
            }
            return m;
        }

        private static Texture2D LoadTex(string dir, string name, bool linear)
        {
            foreach (string ext in new[] { ".png", ".jpg", ".jpeg" })
            {
                string f = Path.Combine(dir, name + ext);
                if (!File.Exists(f)) continue;
                try
                {
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = "RRR_" + name, wrapMode = TextureWrapMode.Repeat };
                    if (ImageConversion.LoadImage(t, File.ReadAllBytes(f), false))
                    {
                        // JPG wird als RGB24 geladen – OHNE Alpha. Normalmap (x im Alpha) und Glätte (Alpha) gingen dabei
                        // verloren: die Traverse wurde dunkel. Darum immer nach RGBA32 umkopieren.
                        if (t.format != TextureFormat.RGBA32)
                        {
                            var c = new Texture2D(t.width, t.height, TextureFormat.RGBA32, true, linear) { name = t.name, wrapMode = TextureWrapMode.Repeat };
                            c.SetPixels32(t.GetPixels32());
                            c.Apply(true, false);
                            UnityEngine.Object.Destroy(t);
                            t = c;
                        }
                        ModLog.Info($"Textur geladen: {Path.GetFileName(f)} ({t.width}×{t.height})");
                        return t;
                    }
                    ModLog.Warn($"Textur {Path.GetFileName(f)} konnte nicht dekodiert werden");
                }
                catch (Exception ex)
                {
                    ModLog.Warn($"Textur {name} nicht ladbar: {ex.Message}");
                }
            }
            ModLog.Warn($"Textur {name} (.png/.jpg) nicht gefunden in {dir}");
            return null;
        }
    }

    /// <summary>Die Traverse, die auf einem Kran-Flachwagen liegt (Kind des Flachwagens; beim Tragen steuert sie der CraneRig).</summary>
    internal sealed class TraverseProp : MonoBehaviour
    {
        public TrainCar Flat { get; private set; }
        public Transform Root { get; private set; }
        private Vector3 _restPos;
        private Quaternion _restRot;

        private static readonly List<TraverseProp> All = new List<TraverseProp>();
        private static float _nextScan;

        /// <summary>Alle paar Sekunden: auf jeden BreakdownCrane-Flachwagen eine Traverse legen.</summary>
        public static void Tick()
        {
            if (Time.time < _nextScan || !Main.Ready) return;
            _nextScan = Time.time + 3f;
            // Traverse gibt es nur beim immersiven animierten Aufgleisen (aus: alles weg, nur Bedingungen werden geprüft)
            if (!Main.S.immersive)
            {
                if (All.Count > 0) RemoveAll();
                return;
            }
            if (!CraneSupport.IsInstalled || CarSpawner.Instance == null || !TraverseAsset.Available) return;
            foreach (TrainCar car in CarSpawner.Instance.AllCars)
                if (car != null && car.carLivery != null && car.carLivery.id == CraneSupport.FlatId) Ensure(car);
            // Flachwagen vor dem Kran gespawnt: Kranseite war noch unbekannt → neu hinlegen, sobald gekuppelt
            foreach (var p in All)
                if (p != null && p.Resting && p.CraneSide() != p._side) p.Place();
        }

        public static TraverseProp Ensure(TrainCar flat)
        {
            if (flat == null || !TraverseAsset.Available) return null;
            var p = flat.GetComponent<TraverseProp>();
            if (p != null) return p;
            p = flat.gameObject.AddComponent<TraverseProp>();
            p.Setup(flat);
            All.Add(p);
            return p;
        }

        public static void RemoveAll()
        {
            foreach (var p in All) if (p != null) Destroy(p);
            All.Clear();
        }

        private void Setup(TrainCar flat)
        {
            Flat = flat;
            var go = new GameObject("RRR_Traverse");
            Root = go.transform;
            Root.SetParent(flat.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = TraverseAsset.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = TraverseAsset.Material;

            Place();
        }

        private float _side;   // Kranseite beim letzten Hinlegen (0 = unbekannt)

        /// <summary>Liegt die Traverse gerade auf ihrem Platz (nicht am Haken)?</summary>
        public bool Resting => Root != null && Root.parent == Flat.transform && (Root.localPosition - _restPos).sqrMagnitude < 0.01f;

        /// <summary>Seite (lokal z) des gekuppelten Krans: +1/−1, 0 = kein Kran gekuppelt.</summary>
        public float CraneSide()
        {
            foreach (Coupler c in new[] { Flat.rearCoupler, Flat.frontCoupler })
            {
                TrainCar other = c != null && c.coupledTo != null ? c.coupledTo.train : null;
                if (other != null && other.carLivery != null && other.carLivery.id == CraneSupport.CraneId)
                    return Mathf.Sign(Flat.transform.InverseTransformPoint(other.transform.position).z);
            }
            return 0f;
        }

        /// <summary>
        /// Liegeplatz: ganz auf der Ladefläche (nie über das Wagenende hinaus), nicht auf dem Haken, bevorzugt zum Kran hin
        /// (dort liegt der Ausleger höher). Ohne gekuppelten Kran: die Seite, auf der der Haken NICHT liegt.
        /// </summary>
        private void Place()
        {
            TrainCar flat = Flat;
            Bounds fb = flat.Bounds;
            float half = TraverseAsset.Length * 0.5f;
            float hookZ = fb.center.z, hookHalf = 1.25f;
            Transform hook = CraneSupport.FindDeep(flat.transform, "crane_hook");
            if (hook != null) hookZ = flat.transform.InverseTransformPoint(hook.TransformPoint(new Vector3(0f, 1.69f, 0.93f))).z;
            _side = CraneSide();
            float deckHalf = Mathf.Min(fb.extents.z, 6.3f);
            float zMin = fb.center.z - deckHalf + 0.25f + half, zMax = fb.center.z + deckHalf - 0.25f - half;
            float first = _side != 0f ? _side : (hookZ >= fb.center.z ? -1f : 1f);
            float z = float.NaN;
            foreach (float sd in new[] { first, -first })
            {
                float cand = sd > 0f ? zMax : zMin;
                if (Mathf.Abs(cand - hookZ) >= hookHalf + half) { z = cand; break; }
            }
            if (float.IsNaN(z)) // passt nirgends ganz neben den Haken → so weit wie möglich davon weg, aber auf der Ladefläche
                z = Mathf.Clamp(hookZ + first * (hookHalf + half + 0.1f), zMin, zMax);
            // BreakdownCrane-Flachwagen: Ladefläche (Bretter) liegt auf 1,23 m – der Kollisionsquader reicht bis zur Bordwand
            float deck = flat.carLivery != null && flat.carLivery.id == CraneSupport.FlatId ? 1.23f : DeckY(flat, z, half, hook);
            _restPos = new Vector3(fb.center.x, deck + 0.01f, z);
            _restRot = Quaternion.identity;
            PutDown();
            ModLog.Info($"Traverse auf {flat.ID} gelegt (z {z:0.00}, Deck {deck:0.00}, Kran {(_side == 0f ? "nicht gekuppelt" : "gekuppelt")})");
        }

        /// <summary>Höchste Deck-Oberfläche des Flachwagens unter der Traverse (Haken ausgenommen).</summary>
        private static float DeckY(TrainCar flat, float z, float half, Transform hook)
        {
            float best = float.MinValue;
            Transform t = flat.transform;
            var hits = new RaycastHit[32];
            foreach (float dz in new[] { -half * 0.8f, 0f, half * 0.8f })
            foreach (float dx in new[] { -0.8f, 0f, 0.8f })
            {
                Vector3 from = t.TransformPoint(new Vector3(dx, 6f, z + dz));
                int n = Physics.RaycastNonAlloc(from, -t.up, hits, 6f, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    Collider c = hits[i].collider;
                    if (c == null || TrainCar.Resolve(c.transform) != flat) continue;
                    if (hook != null && c.transform.IsChildOf(hook)) continue;
                    float y = t.InverseTransformPoint(hits[i].point).y;
                    if (y < 3f && y > best) best = y;
                }
            }
            return best > float.MinValue ? best : Mathf.Clamp(flat.Bounds.min.y + 1.2f, 1f, 1.5f);
        }

        public Vector3 RestPos => Flat.transform.TransformPoint(_restPos);
        public Quaternion RestRot => Flat.transform.rotation * _restRot;
        public Vector3 RestLug => RestPos + RestRot * TraverseAsset.Lug;
        public Vector3 Lug => Root.TransformPoint(TraverseAsset.Lug);

        public Vector3 Corner(int i) => Root.TransformPoint(TraverseAsset.Corners[i]);
        /// <summary>Oben auf dem Querträger-Ende: hier greifen 4 der 6 Kran-Hubseile an.</summary>
        public Vector3 TopCorner(int i) => Root.TransformPoint(TraverseAsset.Corners[i] + Vector3.up * TraverseAsset.ArmHeight);

        /// <summary>Anschlagpunkt (Welt) auf der Seite und am Ende der Traverse, wo das Ziel liegt (feste Zuordnung).</summary>
        public Vector3 NearestCorner(Vector3 target)
        {
            Vector3 l = Root.InverseTransformPoint(target);
            for (int i = 0; i < 4; i++)
            {
                Vector3 c = TraverseAsset.Corners[i];
                if ((c.x >= 0f) == (l.x >= 0f) && (c.z >= 0f) == (l.z >= 0f)) return Corner(i);
            }
            return Corner(0);
        }

        public void SetWorld(Vector3 pos, Quaternion rot) => Root.SetPositionAndRotation(pos, rot);

        public void PutDown()
        {
            if (Root == null) return;
            Root.localPosition = _restPos;
            Root.localRotation = _restRot;
        }

        private void OnDestroy()
        {
            if (Root != null) Destroy(Root.gameObject);
            All.Remove(this);
        }
    }
}
