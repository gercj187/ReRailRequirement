using System.Collections.Generic;
using System.Reflection.Emit;
using DV;
using HarmonyLib;
using ReRailRequirement.Multiplayer;
using TMPro;
using UnityEngine;

namespace ReRailRequirement
{
    /// <summary>
    /// Ablauf im Funkgerät (RerailController, Zustände DerailedCarScan → PickDestination → ConfirmRerail/CancelRerail):
    /// - PointToCar: nur Fahrzeuge zulassen, die ein DM1U/Kran schafft – sonst Grund im Display ("Zu schwer" …)
    /// - PickDestination: Hindernis-/Kranreichweiten-Prüfung + Anzeige CarID, Gewicht, Entfernung, Dauer, Kosten
    /// - ConfirmRerail: TrainCar.Rerail wird abgefangen und als langsamer Job ausgeführt (siehe TrainCarRerailPatch)
    /// Der Rerail-Modus bleibt immer sichtbar (kein Ein-/Ausschalten beim Greifen mehr) und zeigt, warum es nicht geht.
    /// </summary>
    [HarmonyPatch(typeof(RerailController))]
    internal static class RerailControllerPatches
    {
        /// <summary>true während OnUse im Zustand ConfirmRerail (lokales Aufgleisen im Einzelspieler / Host allein).</summary>
        public static bool Armed;
        private static AudioClip _swappedClip;
        private static TrainCar _invalidHover;

        // ------------------------------------------------------------------ Update

        [HarmonyPatch("OnUpdate"), HarmonyPrefix]
        private static void OnUpdatePrefix(RerailController __instance)
        {
            if (!Main.Ready) return;
            if (RrrAudio.RerailClip == null && __instance.rerailingSound != null && __instance.rerailingSound != RrrAudio.Silent)
                RrrAudio.RerailClip = __instance.rerailingSound;
            RerailContext.Refresh();
            if (__instance.trackMask.value != 0) RerailPlanner.TrackLayers = __instance.trackMask.value;
        }

        /// <summary>
        /// Funk-Reichweite der drei Raycasts in OnUpdate (Fahrzeug, Gleis, Zielmarkierung): Vanilla 100 m.
        /// Mit Kran bis Spieler↔Kran + Kran↔Wrack (max. 300 m). Anweisungen werden an Ort und Stelle geändert –
        /// Sprungmarken (Labels) bleiben erhalten.
        /// </summary>
        [HarmonyPatch("OnUpdate"), HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> OnUpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var range = typeof(RerailControllerPatches).GetMethod(nameof(RayRange));
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldc_R4 && ins.operand is float f && Mathf.Approximately(f, 100f))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = range;
                }
                yield return ins;
            }
        }

        public static float RayRange()
        {
            if (!Main.Ready || !CraneSupport.IsInstalled) return 100f;
            return Mathf.Clamp(Main.S.craneWreckRange_m + Main.S.craneDetectRange_m, 100f, 300f);
        }

        [HarmonyPatch("OnUpdate"), HarmonyPostfix]
        private static void OnUpdatePostfix(RerailController __instance)
        {
            if (!Main.Ready) return;
            switch (__instance.CurrentState)
            {
                case RerailController.State.DerailedCarScan:
                    if (!Armed) { Selection.Clear(); GroundDrop.Clear(); } // Abbruch/neue Suche: alte Auswahl verwerfen
                    if (__instance.pointedDerailedCar == null && _invalidHover == null) ShowIdle(__instance);
                    break;
                case RerailController.State.PickDestination:
                    DestinationCheck.Run(__instance);
                    break;
            }
        }

        // ------------------------------------------------------------------ Fahrzeug anzielen

        [HarmonyPatch("PointToCar"), HarmonyPrefix]
        private static void PointToCarPrefix(RerailController __instance, ref TrainCar car)
        {
            if (!Main.Ready) return;
            TrainCar target = car;
            if (target == null)
            {
                _invalidHover = null;
                return;
            }

            var job = RerailJob.ForCar(target);
            if (job != null)
            {
                car = null;
                _invalidHover = target;
                // Klick bricht ab (Wrack wird losgelassen) – nicht als Client, dort rechnet der Host
                SetContentAndAction(__instance, UiText.RadioBusy + "\n" + job.CarId + " | " + Mathf.CeilToInt(job.Remaining) + " s",
                    MpCompat.IsClientOnly ? CommsRadioLocalization.CANCEL : UiText.RadioAbort);
                return;
            }

            CarCheck chk = RerailContext.Check(target, __instance.signalOrigin.position);
            string head = target.ID + " | " + chk.WeightT.ToString("0.0") + " t";
            if (chk.Ok) head += " | " + chk.HelperDistance.ToString("0") + " m";
            if (!chk.Ok)
            {
                car = null;
                _invalidHover = target;
                SetContent(__instance, head + "\n" + chk.Reason);
                return;
            }

            _invalidHover = null;
            SetContent(__instance, head + "\n" + RerailContext.HelperLabel(chk));
        }

        // Ruhe-Anzeige: Text nur neu bauen, wenn sich etwas Sichtbares ändert (Helfer in der Nähe, Restzeiten, Sprache)
        private static string _idleText;
        private static int _idleSig = int.MinValue;

        private static void ShowIdle(RerailController rc)
        {
            int sig = (RerailContext.AnyHelperNear ? 1 : 0) + UiText.Version * 2;
            foreach (var job in RerailJob.All)
                if (job != null) sig = sig * 31 + job.CarId.GetHashCode() + Mathf.CeilToInt(job.Remaining);
            if (_idleText == null || sig != _idleSig)
            {
                _idleSig = sig;
                string text = CommsRadioLocalization.RERAIL_INSTRUCTION;
                if (!RerailContext.AnyHelperNear) text += "\n" + UiText.RadioNoHelper;
                foreach (var job in RerailJob.All)
                    if (job != null) text += "\n" + job.CarId + " | " + Mathf.CeilToInt(job.Remaining) + " s";
                _idleText = text;
            }
            SetContent(rc, _idleText);
        }

        /// <summary>Nur schreiben, wenn sich der Text ändert (TextMeshPro baut sonst jedes Frame neu).</summary>
        internal static void SetContent(RerailController rc, string text)
        {
            if (rc.display == null || rc.display.content == null) return;
            if (rc.display.content.text != text) rc.display.SetContent(text, FontStyles.UpperCase);
        }

        internal static void SetContentAndAction(RerailController rc, string text, string action)
        {
            if (rc.display == null || rc.display.content == null) return;
            if (rc.display.content.text != text || rc.display.action == null || rc.display.action.text != action)
                rc.display.SetContentAndAction(text, action, FontStyles.UpperCase);
        }

        // ------------------------------------------------------------------ Benutzen

        [HarmonyPatch("OnUse"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static void OnUsePrefix(RerailController __instance)
        {
            if (!Main.Ready) return;
            switch (__instance.CurrentState)
            {
                case RerailController.State.DerailedCarScan:
                    TrainCar car = __instance.pointedDerailedCar;
                    if (car != null)
                    {
                        CarCheck chk = RerailContext.Check(car, __instance.signalOrigin.position);
                        if (chk.Ok) Selection.Set(car, chk);
                    }
                    else if (_invalidHover != null && !MpCompat.IsClientOnly && RerailJob.ForCar(_invalidHover) is RerailJob running)
                    {
                        running.CancelByPlayer();
                        _invalidHover = null;
                        if (__instance.warningSound != null) CommsRadioController.PlayAudioFromRadio(__instance.warningSound, __instance.transform);
                    }
                    else if (_invalidHover != null && __instance.warningSound != null)
                    {
                        CommsRadioController.PlayAudioFromRadio(__instance.warningSound, __instance.transform);
                    }
                    break;

                case RerailController.State.ConfirmRerail:
                    Armed = true;
                    Controller = __instance;
                    // Vanilla spielt den Aufgleis-Sound sofort – bei uns erst, wenn das Fahrzeug wirklich auf dem Gleis steht
                    if ((Main.S.immersive || Main.S.rerailDelay_s > 0f) && !MpCompat.IsClientOnly && !RerailJob.IsCarBusy(__instance.carToRerail) && __instance.rerailingSound != null)
                    {
                        if (__instance.rerailingSound != RrrAudio.Silent) RrrAudio.RerailClip = __instance.rerailingSound;
                        _swappedClip = __instance.rerailingSound;
                        __instance.rerailingSound = RrrAudio.Silent;
                    }
                    break;
            }
        }

        /// <summary>Funkgerät, das gerade bestätigt (für den Preis).</summary>
        internal static RerailController Controller;

        [HarmonyPatch("OnUse"), HarmonyFinalizer]
        private static void OnUseFinalizer(RerailController __instance)
        {
            Controller = null;
            // Bestätigt: TrainCar.Rerail (bzw. die MP-Anfrage) ist durch – Auswahl und Ablageziel werden nicht mehr
            // gebraucht. WICHTIG: nur nach dem Bestätigen! Der Klick „Ziel wählen“ läuft auch durch OnUse – wurde das
            // Ablageziel dort gelöscht, gleiste das Wrack beim Bestätigen auf das Platzhalter-Gleis auf (= Teleport).
            if (Armed)
            {
                Selection.Clear();
                GroundDrop.Clear();
            }
            Armed = false;
            if (_swappedClip != null)
            {
                __instance.rerailingSound = _swappedClip;
                _swappedClip = null;
            }
        }

        [HarmonyPatch("ClearFlags"), HarmonyPostfix]
        private static void ClearFlagsPostfix()
        {
            DestinationCheck.Reset();
            // NICHT hier Auswahl/Ablageziel verwerfen: ClearFlags läuft auch beim Wechsel Ziel wählen → Bestätigen.
            // Dann war das Ablageziel weg, und das Wrack wurde auf den Platzhalter-Gleis (tracksForRerail[0]) „aufgegleist“
            // – immer an dieselbe Stelle weit weg teleportiert. Verworfen wird jetzt erst, wenn das Funkgerät wieder
            // Fahrzeuge sucht (OnUpdatePostfix) bzw. nach dem Bestätigen (OnUse-Finalizer).
        }

        // ------------------------------------------------------------------ Preis (nur Kran teurer)

        [HarmonyPatch("CalculatePrice"), HarmonyPostfix]
        private static void CalculatePricePostfix(float rerailDistance, float priceCap, ref float __result)
        {
            if (!Main.Ready || __result <= 0f) return; // 0 = Neuling/Tutorial/Crew-Fahrzeug
            RerailSource src = MpHooks.PendingCar != null ? MpHooks.PendingSource : Selection.Source;
            if (src != RerailSource.Crane) return;

            Settings s = Main.S;
            float total = 500f * s.bcx_basePriceMul + 150f * s.bcx_pricePerMeterMul * rerailDistance;
            float cap = priceCap * Mathf.Max(s.bcx_basePriceMul, s.bcx_pricePerMeterMul);
            __result = Mathf.RoundToInt(Mathf.Clamp(total, 0f, cap));
        }
    }

    /// <summary>
    /// TrainCar.Rerail abfangen (Host / Einzelspieler): statt Teleport startet der langsame Aufgleis-Job.
    /// Greift nur für Aufgleisen per Funkgerät – lokal (OnUse) oder als Multiplayer-Anfrage eines Clients beim Host.
    /// </summary>
    [HarmonyPatch(typeof(TrainCar), nameof(TrainCar.Rerail))]
    internal static class TrainCarRerailPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(TrainCar __instance, RailTrack rerailTrack, Vector3 worldPos, Vector3 forward)
        {
            if (!Main.Ready || RerailJob.Bypass || MpCompat.IsClientOnly) return true;
            bool animated = Main.S.immersive;
            if (!animated && Main.S.rerailDelay_s <= 0f) return true; // ohne Animation und ohne Dauer: sofort (Vanilla)
            if (!__instance.derailed || RerailJob.IsCarBusy(__instance)) return true;

            RerailSource source;
            CraneUnit crane;
            TrainCar dm1u;
            if (RerailControllerPatches.Armed)
            {
                if (Selection.Car == __instance)
                {
                    source = Selection.Source;
                    crane = Selection.Crane;
                    dm1u = Selection.Dm1u;
                }
                else RerailContext.GuessSource(__instance, out source, out crane, out dm1u);
            }
            else if (MpHooks.PendingCar == __instance)
            {
                source = MpHooks.PendingSource;
                crane = MpHooks.PendingCrane;
                dm1u = MpHooks.PendingDm1u;
            }
            else return true; // andere Aufrufer (Spiel, andere Mods): Vanilla

            RerailJob.LastStarted = null;
            // Kran: Ziel im Dreck statt auf einem Gleis → nur ablegen (Zwischenlager)
            // Ablegen erkennen: gleiches Wrack und das bestätigte Ziel ist genau der angezielte Bodenpunkt
            // (nicht nur das Active-Flag – das ist beim Bestätigen evtl. schon zurückgesetzt)
            bool ground = GroundDrop.Car == __instance && RerailControllerPatches.Armed && animated &&
                          (GroundDrop.Active || GroundDrop.Matches(worldPos));

            if (ground)
            {
                worldPos = GroundDrop.PointAbs + WorldMover.currentMove;
                forward = GroundDrop.Fwd;
            }
            bool started = animated
                ? RerailJob.Start(__instance, rerailTrack, worldPos, forward, source, crane, dm1u, ground)
                : RerailJob.StartDelayed(__instance, rerailTrack, worldPos, forward, source, crane, dm1u, Main.S.rerailDelay_s);
            if (ground && !started)
            {
                // nie auf irgendein Gleis teleportieren – abbrechen und Geld zurück
                float back = RerailControllerPatches.Controller != null ? RerailControllerPatches.Controller.rerailPrice : 0f;
                try { if (back > 0f) DV.InventorySystem.Inventory.Instance?.AddMoney(back); } catch { }
                ModLog.Warn($"Ablegen von {__instance.ID} konnte nicht gestartet werden");
                return false;
            }
            // Vanilla hat beim Bestätigen schon abgebucht: zurückgeben, bezahlt wird erst, wenn das Fahrzeug auf dem Gleis steht
            if (started && RerailJob.LastStarted != null && RerailControllerPatches.Armed && RerailControllerPatches.Controller != null)
            {
                float price = RerailControllerPatches.Controller.rerailPrice;
                if (price > 0f)
                {
                    try
                    {
                        DV.InventorySystem.Inventory.Instance?.AddMoney(price);
                        RerailJob.LastStarted.Price = price;
                    }
                    catch (System.Exception ex) { ModLog.Error("Rückbuchung fehlgeschlagen", ex); }
                }
            }
            return !started;
        }
    }

    /// <summary>Zielwahl (PickDestination): Hindernisse, Kranreichweite und Infozeile im Display.</summary>
    internal static class DestinationCheck
    {
        private static Vector3 _lastPoint;
        private static float _lastSign;
        private static float _nextCheck, _minNext, _nextSlowLog;
        private static string _prof = "";
        private static bool _ok;
        private static string _text;
        private static string _lastBlockLog;

        public static void Reset()
        {
            _nextCheck = 0f;
            _text = null;
            PlanCache.Clear();
        }

        public static void Run(RerailController rc)
        {
            TrainCar car = rc.carToRerail;
            if (car == null) return;
            if (!rc.canRerailToPoint)
            {
                // kein Gleis angezielt: beim Kran darf das Wrack auch im Dreck abgelegt werden
                if (!GroundDrop.Try(rc)) return;
            }
            else GroundDrop.Active = false;

            Vector3 world = rc.rerailPointWorldAbsPosition + WorldMover.currentMove;
            Vector3 fwd = rc.rerailPointWorldForward;
            float sign = Mathf.Sign(Vector3.Dot(fwd, car.transform.forward));

            // nur neu rechnen, wenn sich der Punkt/die Richtung ändert (Box-Casts kosten etwas)
            // Performance: auch beim Bewegen höchstens ~6× pro Sekunde (die Kranplanung macht Box-Casts)
            bool changed = (world - (_lastPoint + WorldMover.currentMove)).sqrMagnitude > 0.04f || sign != _lastSign;
            // Performance: unverändertes Ziel nur alle 2 s neu prüfen, beim Bewegen höchstens 4× pro Sekunde
            if (Time.time >= _nextCheck || (changed && Time.time >= _minNext))
            {
                _nextCheck = Time.time + 2f;
                _minNext = Time.time + 0.25f;
                _lastPoint = rc.rerailPointWorldAbsPosition;
                _lastSign = sign;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                PlanCache.Begin(car);
                try { Evaluate(rc, car, world, fwd); }
                finally { PlanCache.End(); }
                sw.Stop();
                if (sw.ElapsedMilliseconds > 15 && Time.time >= _nextSlowLog)
                {
                    _nextSlowLog = Time.time + 5f; // höchstens alle 5 s – kein Log-Spam
                    ModLog.Info($"Zielprüfung dauerte {sw.ElapsedMilliseconds} ms ({_prof})");
                }
            }

            if (!_ok)
            {
                rc.canRerailToPoint = false;
                rc.rerailHighlighter.Highlight(world, fwd, car.Bounds, rc.invalidMaterial);
                if (rc.lcdArrow != null) rc.lcdArrow.TurnOff();
                RerailControllerPatches.SetContentAndAction(rc, _text, CommsRadioLocalization.CANCEL);
            }
            else
            {
                if (GroundDrop.Active)
                {
                    rc.rerailHighlighter.Highlight(world, fwd, car.Bounds, rc.validMaterial);
                    if (rc.lcdArrow != null) rc.lcdArrow.TurnOff();
                }
                RerailControllerPatches.SetContentAndAction(rc, _text, CommsRadioLocalization.CONFIRM);
            }
        }

        private static void Evaluate(RerailController rc, TrainCar car, Vector3 world, Vector3 fwd)
        {
            Settings s = Main.S;
            RerailSource src = Selection.Car == car ? Selection.Source : RerailSource.DM1U;
            CraneUnit crane = Selection.Car == car ? Selection.Crane : null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long tPlan = 0, tAlign = 0, tLift = 0, tObst = 0;
            _prof = "";
            RerailPlan plan = RerailPlanner.Build(car, world, fwd, src);
            tPlan = sw.ElapsedMilliseconds;
            string head = car.ID + " | " + RerailContext.WeightTons(car).ToString("0.0") + " t";

            _ok = true;
            if (src == RerailSource.Crane && crane != null)
            {
                // Fahrzeugmitte am Ziel muss im Auslegerradius liegen (Haken mittig darüber)
                float reach = crane.HorizontalDistance(plan.EndAbs + WorldMover.currentMove + plan.EndRot * car.Bounds.center);
                float max = CraneGeo.Reach(crane, plan.EndAbs.y + car.Bounds.max.y); // Haken ≥ 1 m über dem Fahrzeug
                if (reach > max)
                {
                    _ok = false;
                    _text = head + "\n" + UiText.F(UiText.FmtTrackFarCrane, reach.ToString("0"), max.ToString("0"));
                    return;
                }
            }

            DragPath drag = null;
            CraneLiftPath lift = null;
            if (s.immersive)
            {
                plan = RerailJob.AlignForDrag(car, plan, world, ref fwd, src, crane);
                tAlign = sw.ElapsedMilliseconds;
                if (src != RerailSource.Crane) drag = DragPath.Build(car, plan);
                else lift = CraneLiftPath.Build(car, plan, crane);
                tLift = sw.ElapsedMilliseconds;
                _prof = $"Plan {tPlan} ms, Ausrichten {tAlign - tPlan} ms, Weg {tLift - tAlign} ms";
            }

            if (lift != null && lift.NoRoom)
            {
                _ok = false;
                _text = head + "\n" + UiText.RadioNoRoom;
                return;
            }

            if (s.obstacleCheck)
            {
                long t0 = sw.ElapsedMilliseconds;
                Collider blocker = drag != null
                    ? RerailPlanner.FindObstacleDrag(drag, car, rc.trackMask.value)
                    : lift != null ? RerailPlanner.FindObstacleCrane(lift, car, crane, rc.trackMask.value)
                    : RerailPlanner.FindObstacle(plan, car, crane, rc.trackMask.value);
                tObst = sw.ElapsedMilliseconds - t0;
                _prof += $", Hindernisse {tObst} ms";
                if (blocker != null)
                {
                    _ok = false;
                    _text = head + "\n" + UiText.RadioBlocked;
                    string msg = $"Weg blockiert für {car.ID}: {blocker.name} (Layer {LayerMask.LayerToName(blocker.gameObject.layer)})";
                    if (msg != _lastBlockLog) { _lastBlockLog = msg; ModLog.Info(msg); } // nur bei Wechsel, kein Log-Spam
                    return;
                }
            }

            float seconds = s.immersive ? plan.Duration : 0f;
            if (drag != null) seconds = drag.EstimateSeconds(s.dm1uPullSpeed);
            if (lift != null) seconds = lift.Total;
            if (s.immersive && src == RerailSource.Crane && crane != null && s.craneAnimateTurret)
                seconds += CraneRig.EstimateSlewSeconds(crane, car.transform.position);

            _text = (GroundDrop.Active ? UiText.RadioDrop + " | " + UiText.F(UiText.FmtDropRot, GroundDrop.YawOffset.ToString("0")) + "\n" : "") +
                UiText.F(UiText.FmtInfo,
                car.ID,
                RerailContext.WeightTons(car).ToString("0.0"),
                Vector3.Distance(car.transform.position, plan.EndAbs + WorldMover.currentMove).ToString("0.0"),
                Mathf.CeilToInt(seconds).ToString(),
                Mathf.RoundToInt(rc.rerailPrice).ToString("N0"));
        }
    }

    /// <summary>
    /// Kran, immersives animiertes Aufgleisen: zielt das Funkgerät nicht auf ein Gleis, sondern auf den Boden im
    /// Auslegerradius, wird das Wrack dort nur abgelegt (Zwischenlager) – z. B. um ein anderes Wrack frei zu bekommen.
    /// Es bleibt entgleist liegen und kann später normal aufgegleist werden. Kostet die Hälfte.
    /// </summary>
    internal static class GroundDrop
    {
        public static bool Active;
        public static TrainCar Car;
        public static Vector3 PointAbs, Fwd;

        /// <summary>Drehung der Ablage-Ausrichtung (°) – mit dem Mausrad bzw. den Funkgerät-Tasten ▲/▼, in 15°-Schritten.</summary>
        public static float YawOffset;
        private static TrainCar _yawCar;
        public const float YawStep = 15f;

        /// <summary>Funkgerät-Taste/Mausrad beim Zielen auf den Boden: Ausrichtung drehen. true = verbraucht.</summary>
        public static bool Rotate(RerailController rc, float dir)
        {
            if (!Active || rc == null || rc.CurrentState != RerailController.State.PickDestination) return false;
            YawOffset = Mathf.Repeat(YawOffset + dir * YawStep + 180f, 360f) - 180f;
            DestinationCheck.Reset(); // sofort neu prüfen (Platz, Hindernisse, Anzeige)
            return true;
        }

        /// <summary>Ist worldPos (Welt oder absolut) der bestätigte Ablagepunkt?</summary>
        public static bool Matches(Vector3 worldPos)
        {
            if (Car == null) return false;
            Vector3 w = PointAbs + WorldMover.currentMove;
            return (worldPos - w).sqrMagnitude < 0.5f * 0.5f || (worldPos - PointAbs).sqrMagnitude < 0.5f * 0.5f;
        }

        public static void Clear()
        {
            Active = false;
            Car = null;
        }

        public static bool Try(RerailController rc)
        {
            Active = false;
            TrainCar car = rc.carToRerail;
            if (car == null || !Main.S.immersive || MpCompat.IsClientOnly) return false;
            if (Selection.Car != car || Selection.Source != RerailSource.Crane || Selection.Crane == null) return false;
            if (rc.tracksForRerail == null || rc.tracksForRerail.Count == 0 || rc.signalOrigin == null) return false;
            Transform o = rc.signalOrigin;
            if (!Physics.Raycast(o.position, o.forward, out RaycastHit hit, RerailControllerPatches.RayRange(), rc.trackMask.value,
                    QueryTriggerInteraction.Ignore)) return false;
            if (hit.collider == null || TrainCar.Resolve(hit.collider.transform) != null) return false;

            if (_yawCar != car) { _yawCar = car; YawOffset = 0f; }              // neues Wrack: wieder seine eigene Richtung
            Car = car;
            PointAbs = hit.point + Vector3.up * 0.05f - WorldMover.currentMove; // Räder auf dem Boden
            // Wrack behält seine Richtung – mit dem Mausrad bzw. ▲/▼ in 15°-Schritten drehbar
            Fwd = Quaternion.AngleAxis(YawOffset, Vector3.up) * DragPath.Flat(car.transform.forward, Vector3.forward);
            Active = true;
            rc.rerailTrack = rc.tracksForRerail[0]; // nur Platzhalter, aufgegleist wird nicht
            rc.rerailPointWorldAbsPosition = PointAbs;
            rc.rerailPointWorldForward = Fwd;
            rc.canRerailToPoint = true;
            rc.rerailPrice = Price(rc, car, hit.point);
            return true;
        }

        private static float Price(RerailController rc, TrainCar car, Vector3 point)
        {
            if (rc.isPlayerNewbie) return 0f;
            Settings s = Main.S;
            float dist = Vector3.Distance(car.transform.position, point);
            float cap = 10000f;
            try { cap = Globals.G.GameParams.RerailMaxPrice; } catch { }
            cap *= Mathf.Max(s.bcx_basePriceMul, s.bcx_pricePerMeterMul);
            float total = 500f * s.bcx_basePriceMul + 150f * s.bcx_pricePerMeterMul * dist;
            return Mathf.RoundToInt(0.5f * Mathf.Clamp(total, 0f, cap));
        }
    }

    /// <summary>
    /// Ablage-Ausrichtung drehen: Mausrad (Desktop) bzw. Funkgerät-Tasten ▲/▼ rufen am Rerail-Modus ButtonA/BCustomAction auf.
    /// Nur beim Zielen auf den Boden (Ablegen mit dem Kran) – sonst Vanilla. Fehlt die Methode in einer Spielversion,
    /// wird der Patch übersprungen (Prepare), die Mod lädt trotzdem.
    /// </summary>
    [HarmonyPatch]
    internal static class GroundDropRotateA
    {
        private static System.Reflection.MethodBase Target() => AccessTools.DeclaredMethod(typeof(RerailController), "ButtonACustomAction");
        private static bool Prepare() => Target() != null;
        private static System.Reflection.MethodBase TargetMethod() => Target();
        private static bool Prefix(RerailController __instance, ref bool __result)
        {
            if (!Main.Ready || !GroundDrop.Rotate(__instance, 1f)) return true;
            __result = true;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class GroundDropRotateB
    {
        private static System.Reflection.MethodBase Target() => AccessTools.DeclaredMethod(typeof(RerailController), "ButtonBCustomAction");
        private static bool Prepare() => Target() != null;
        private static System.Reflection.MethodBase TargetMethod() => Target();
        private static bool Prefix(RerailController __instance, ref bool __result)
        {
            if (!Main.Ready || !GroundDrop.Rotate(__instance, -1f)) return true;
            __result = true;
            return false;
        }
    }
}
