using System;
using System.Collections.Generic;
using DV;
using ReRailRequirement.Multiplayer;
using UnityEngine;
using VerletRope;

namespace ReRailRequirement
{
    /// <summary>
    /// Ein laufender Aufgleisvorgang: Fahrzeug wird kinematisch geschaltet, angehoben, ausgerichtet und gleichmäßig
    /// zum Aufgleispunkt gezogen. Stehen beide Drehgestelle über dem Gleis, ruft der Job das echte TrainCar.Rerail auf.
    /// Es läuft immer nur EIN Job (Sperre). Im Multiplayer rechnet der Host; Clients spielen eine reine Anzeige ab.
    /// </summary>
    internal sealed class RerailJob : MonoBehaviour
    {
        /// <summary>Alle laufenden Jobs – je Helfer (DM1U / Kran) und je Fahrzeug höchstens einer.</summary>
        public static readonly List<RerailJob> All = new List<RerailJob>();

        public static RerailJob ForCar(TrainCar car)
        {
            if (car == null) return null;
            foreach (var j in All) if (j != null && j._car == car) return j;
            return null;
        }

        public static bool IsCarBusy(TrainCar car) => ForCar(car) != null;

        /// <summary>Spieler bricht per Funkgerät ab: Wrack wird an Ort und Stelle losgelassen.</summary>
        public void CancelByPlayer()
        {
            if (_ended) return;
            ModLog.Info($"Aufgleisen abgebrochen per Funkgerät: {CarId} – Wrack wird losgelassen");
            MpCompat.BroadcastJob(ToWire(false));
            Abort();
        }

        /// <summary>Arbeitet dieses DM1U bzw. dieser Kran gerade an einem Fahrzeug?</summary>
        public static bool IsHelperBusy(TrainCar helper)
        {
            if (helper == null) return false;
            foreach (var j in All)
                if (j != null && (j._dm1u == helper || (j._crane != null && j._crane.Crane == helper))) return true;
            return false;
        }

        private TrainCar Helper => _source == RerailSource.Crane ? _crane?.Crane : _dm1u;

        /// <summary>true, während der Job selbst TrainCar.Rerail aufruft (der Prefix lässt es dann durch).</summary>
        public static bool Bypass;

        private enum Phase { CraneIn, Move, DragAttach, DragTurn1, Drag, DragTurn2, DragRise, DragSlide, DragLower, Settle, WaitForHost }

        private TrainCar _car, _dm1u;
        private RailTrack _track;
        private Vector3 _pointAbs, _fwd;
        private RerailPlan _plan;
        private RerailSource _source;
        private CraneUnit _crane;
        private CraneRig _rig;
        private LoopSound _winch, _engine, _pneumatic;
        private GameObject _soundHost;
        private bool _visual, _finished;
        private Phase _phase;
        private float _s, _t, _elapsed;
        private DragPath _drag;
        private RopeLine _winchRope;
        private Vector3 _dragPos;      // aktuelle Lage beim Schleifen (absolut)
        private Quaternion _dragRot;
        private readonly RopeCarry _winchCarry = new RopeCarry();
        // Kran: Ablauf am Haken (aufrichten, heben, schwenken, ausrichten, absenken)
        private CraneLiftPath _lift;
        private int _liftStep;
        private float _simT, _simWait; // Zieh-Simulation läuft nur, solange der Ausleger mitkommt
        private float _liftDone;
        private readonly List<KeyValuePair<Rigidbody, bool>> _rbs = new List<KeyValuePair<Rigidbody, bool>>();
        // ohne Animation: nur warten, dann aufgleisen
        private float _liftWait;
        private const float SetDownGap = 0.02f; // Ablegen: so knapp über dem Boden wird losgelassen (2 cm)
        // Ziehen: das Wrack bleibt liegen, bis die Zugseile wirklich straff sind; danach geglättet auf den Boden
        private bool _dragMoving;
        private Vector3 _dragPosS;

        private bool _delayOnly;
        private bool _ground;      // Kran: Wrack nur ablegen (Zwischenlager auf dem Boden), nicht aufgleisen
        private float _delay;
        /// <summary>Preis – wird erst abgebucht, wenn das Fahrzeug auf dem Gleis steht.</summary>
        public float Price;
        /// <summary>Zuletzt gestarteter Job (für den Preis direkt nach Start/StartDelayed).</summary>
        public static RerailJob LastStarted;

        public float Remaining => _delayOnly ? Mathf.Max(0f, _delay - _t)
            : _plan == null ? 0f
            : _drag != null ? Mathf.Max(0f, _drag.EstimateSeconds(_plan.Speed) - _elapsed)
            : _lift != null ? Mathf.Max(0f, _lift.Total - _liftDone - (_liftStep < CraneLiftPath.Steps ? Mathf.Min(_t, _lift.T[_liftStep]) : 0f))
            : Mathf.Max(0f, (_plan.Length - _s) / Mathf.Max(0.05f, _plan.Speed));
        public string CarId => _car != null ? _car.ID : "";

        // ------------------------------------------------------------------ Start

        /// <summary>Host / Einzelspieler. false = konnte nicht starten → Vanilla-Aufgleisen läuft weiter.</summary>
        public static bool Start(TrainCar car, RailTrack track, Vector3 worldPos, Vector3 forward, RerailSource source, CraneUnit crane, TrainCar dm1u,
            bool ground = false)
        {
            if (car == null || track == null || IsCarBusy(car)) return false;
            if (source == RerailSource.Crane ? IsHelperBusy(crane?.Crane) : IsHelperBusy(dm1u)) return false;
            RerailJob job = null;
            try
            {
                var plan = RerailPlanner.Build(car, worldPos, forward, source);
                if (Main.S.immersive) plan = AlignForDrag(car, plan, worldPos, ref forward, source, crane);
                job = Create();
                job._track = track;
                job._pointAbs = worldPos - WorldMover.currentMove;
                job._fwd = forward;
                job._ground = ground;
                job.Setup(car, plan, source, crane, source == RerailSource.Crane ? null : dm1u, visual: false);

                car.UncoupleSelf(true); // angekuppelte Wagen nicht mitschleifen
                LastStarted = job;
                MpCompat.BroadcastJob(job.ToWire(true));
                ModLog.Info($"Aufgleisen gestartet: {car.ID} via {source}, Weg {plan.Length:0.0} m, ~{plan.Duration:0} s");
                if (job._lift != null) ModLog.Info("Kran-Plan " + car.ID + ": " + job._lift.Describe(WorldMover.currentMove));
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error("Aufgleisen konnte nicht gestartet werden – Vanilla-Teleport", ex);
                if (job != null) job.End();
                return false;
            }
        }

        /// <summary>
        /// Ohne Animation (Option „Immersives animiertes Aufgleisen“ aus): Bedingungen sind geprüft, das Fahrzeug bleibt
        /// liegen und wird nach der eingestellten Dauer aufgegleist. Helfer und Fahrzeug sind solange belegt.
        /// </summary>
        public static bool StartDelayed(TrainCar car, RailTrack track, Vector3 worldPos, Vector3 forward, RerailSource source,
            CraneUnit crane, TrainCar dm1u, float delay)
        {
            if (car == null || track == null || IsCarBusy(car)) return false;
            if (source == RerailSource.Crane ? IsHelperBusy(crane?.Crane) : IsHelperBusy(dm1u)) return false;
            var job = Create();
            job._delayOnly = true;
            job._delay = delay;
            job._car = car;
            job._track = track;
            job._pointAbs = worldPos - WorldMover.currentMove;
            job._fwd = forward;
            job._source = source;
            job._crane = source == RerailSource.Crane ? crane : null;
            job._dm1u = source == RerailSource.Crane ? null : dm1u;
            LastStarted = job;
            ModLog.Info($"Aufgleisen gestartet (ohne Animation): {car.ID} via {source}, in {delay:0} s");
            return true;
        }

        /// <summary>Multiplayer-Client: Anzeige des Host-Jobs (bewegt nur lokal, das echte Aufgleisen kommt vom Host).</summary>
        public static void StartVisual(RrrJobWire w)
        {
            if (w == null) return;
            TrainCar car = MpCompat.FindCar(w.Car);
            if (car == null || !car.derailed) return;
            ForCar(car)?.Abort();

            var plan = new RerailPlan
            {
                StartAbs = V(w.StartAbs), P1Abs = V(w.P1Abs), P2Abs = V(w.P2Abs), EndAbs = V(w.EndAbs),
                StartRot = Q(w.StartRot), EndRot = Q(w.EndRot), Speed = w.Speed,
            };
            CraneUnit crane = CraneSupport.FindByCar(MpCompat.FindCar(w.Crane));
            var job = Create();
            job.Setup(car, plan, (RerailSource)w.Source, crane, MpCompat.FindCar(w.Dm1u), visual: true);
        }

        public static void EndVisual(string carKey)
        {
            var job = ForCar(MpCompat.FindCar(carKey));
            if (job != null && job._visual) job._phase = Phase.WaitForHost;
        }

        /// <summary>
        /// DM1U: Gleisrichtung so wählen, dass das Fahrzeug am Ende möglichst wenig drehen muss
        /// (aufgleisen geht in beide Richtungen).
        /// </summary>
        internal static RerailPlan AlignForDrag(TrainCar car, RerailPlan plan, Vector3 worldPoint, ref Vector3 forward, RerailSource source,
            CraneUnit crane)
        {
            Vector3 endYaw = DragPath.Flat(plan.EndRot * Vector3.forward, Vector3.forward);
            Vector3 yaw = source == RerailSource.Crane
                ? CraneLiftPath.Build(car, plan, crane, yawOnly: true).SwingYaw
                : DragPath.Build(car, plan).Yaw1;
            if (Vector3.Dot(yaw, endYaw) >= 0f) return plan;
            forward = -forward;
            return RerailPlanner.Build(car, worldPoint, forward, source);
        }

        private static RerailJob Create()
        {
            var go = new GameObject("RRR_RerailJob");
            DontDestroyOnLoad(go);
            var job = go.AddComponent<RerailJob>();
            All.Add(job);
            return job;
        }

        private void Setup(TrainCar car, RerailPlan plan, RerailSource source, CraneUnit crane, TrainCar dm1u, bool visual)
        {
            _car = car;
            _plan = plan;
            _source = source;
            _crane = crane;
            _dm1u = dm1u;
            _visual = visual;

            foreach (var rb in car.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rb == null) continue;
                _rbs.Add(new KeyValuePair<Rigidbody, bool>(rb, rb.isKinematic));
                rb.isKinematic = true;
            }

            _phase = Phase.Move;
            // Wrack und Kranzug stoßen während der Arbeit NIE zusammen (nur diese beiden – alles andere kollidiert normal)
            if (source == RerailSource.Crane && crane != null && !visual)
                _noCollide = CraneCollision.Ignore(car, crane);
            if (source == RerailSource.Crane)
                _lift = CraneLiftPath.Build(car, plan, crane);
            if (source == RerailSource.Crane && crane != null && Main.S.craneAnimateTurret)
            {
                _rig = CraneRig.Acquire(crane);
                if (_rig != null)
                {
                    _phase = Phase.CraneIn;
                    UpdateRigControl();
                }
            }
            else if (source != RerailSource.Crane)
            {
                // DM1U: kein Schweben – Seil anschlagen und über den Boden ziehen
                _drag = DragPath.Build(car, plan);
                _phase = Phase.DragAttach;
                _dragPos = plan.StartAbs;
                _dragRot = plan.StartRot;
            }

            _soundHost = source == RerailSource.Crane && crane?.Crane != null ? crane.Pivot.gameObject
                : dm1u != null ? dm1u.gameObject : car.gameObject;
            // Kran ohne Turm-Animation: Motor + Pneumatik laufen beim Job (sonst gehören sie zum CraneRig)
            if (source == RerailSource.Crane && _rig == null)
            {
                _engine = RrrAudio.Play(_soundHost, "crane_engine");
                _pneumatic = RrrAudio.Play(_soundHost, "crane_pneumatic", 0.8f);
            }
            if (_phase == Phase.Move && _rig == null) StartWinch();
        }

        // ------------------------------------------------------------------ Ablauf

        private float _winchHold;

        /// <summary>
        /// Kranwinde (mit Turm-Animation): läuft nur, solange ein Seil straff gezogen wird oder das Hubwerk Haken/Traverse
        /// hebt oder senkt – mit kurzer Nachlaufzeit, damit sie nicht flackert.
        /// </summary>
        private void UpdateCraneWinch(float dt)
        {
            bool busy = _rig.Tensioning || _rig.HoistMoving;
            _winchHold = busy ? 0.4f : _winchHold - dt;
            if (_winchHold > 0f) StartWinch();
            else StopWinch();
        }

        private void Update()
        {
            if (_car == null)
            {
                Abort();
                return;
            }

            float dt = Time.deltaTime;
            _t += dt;
            _elapsed += dt;
            if (_delayOnly)
            {
                if (_t >= _delay) Finish();
                return;
            }
            // Kranzug wird bewegt (> 3 km/h): Kran lässt das Wrack los, Aufgleisen bricht ab
            if (_source == RerailSource.Crane && !_visual && _crane != null)
            {
                float kmh = Mathf.Max(_crane.Crane != null ? Mathf.Abs(_crane.Crane.GetForwardSpeed()) : 0f,
                                      _crane.Flat != null ? Mathf.Abs(_crane.Flat.GetForwardSpeed()) : 0f) * 3.6f;
                if (kmh > 3f)
                {
                    ModLog.Info($"Aufgleisen abgebrochen: Kranzug bewegt sich ({kmh:0.0} km/h) – Wrack wird losgelassen");
                    MpCompat.BroadcastJob(ToWire(false));
                    Abort();
                    return;
                }
            }
            KeepKinematic();

            switch (_phase)
            {
                case Phase.CraneIn:
                    // Ausleger heben, Haken aufrichten, zum Wrack drehen, Seil anschlagen – erst dann heben
                    UpdateCraneWinch(dt);
                    if (_rig.ReadyToLift || _t > 300f)
                    {
                        _phase = Phase.Move;
                        _t = 0f;
                    }
                    break;

                case Phase.Move when _lift != null:
                {
                    // Kran: Schritt für Schritt – aufrichten, ausrichten, ziehen, heben, schwenken, ausrichten, absenken
                    // Schritt 0 („auf den Boden legen“) entfällt: das Wrack bewegt sich erst, wenn die Seile straff ziehen
                    while (_liftStep < CraneLiftPath.Steps &&
                           (_lift.T[_liftStep] <= 0f || _liftStep == CraneLiftPath.TurnStep)) _liftStep++;
                    if (_reversing)
                    {
                        // Abbruch in der Luft: denselben Weg zurück bis auf den Boden (dort war Platz) – nie fallen lassen
                        if (_rig != null) UpdateCraneWinch(dt);
                        _t -= dt;
                        while (_t <= 0f)
                        {
                            _liftStep--;
                            if (_liftStep <= CraneLiftPath.RegripStep)
                            {
                                MpCompat.BroadcastJob(ToWire(false));
                                Abort();
                                return;
                            }
                            _t += _lift.T[_liftStep];
                        }
                        _lift.Evaluate(_liftStep, Mathf.Clamp01(_t / Mathf.Max(0.001f, _lift.T[_liftStep])), out Vector3 bp, out Quaternion br);
                        ApplyPose(bp, br);
                        break;
                    }
                    if (_liftStep >= CraneLiftPath.Steps)
                    {
                        StopWinch();
                        NextPhase(Phase.Settle);
                        break;
                    }
                    // Winde nur, solange sie arbeitet (Seile spannen, Haken/Traverse heben oder senken)
                    if (_rig != null) UpdateCraneWinch(dt);
                    else if (_liftStep > CraneLiftPath.RegripStep) StartWinch();
                    float dur = _lift.T[_liftStep];
                    bool stepDone;
                    if (_liftStep == CraneLiftPath.DragStep)
                    {
                        // Ausleger schwenkt 15 m vor dem Wrack um den Kran, das Wrack folgt wie ein Anhänger;
                        // Neigung und Höhe folgen dem Gelände, Seitenlage bleibt
                        Vector3 move = WorldMover.currentMove;
                        // Das Wrack bewegt sich nur, wenn der Haken dort ist, wo die Simulation ihn erwartet –
                        // bleibt der Ausleger zurück, wartet das Wrack (sonst rutscht es ohne Zug weiter)
                        float adv = 1f;
                        if (_rig != null)
                        {
                            SimAt(_simT, out Vector3 fNow, out _, out Vector3 hs);
                            bool tensioned = _simT >= TensionTime();
                            bool attached = _rig.IsRopeAttached(0) && _rig.IsRopeAttached(1);
                            if (_rig.Busy || (Main.S.craneShowRope && !attached))
                            {
                                adv = 0f; // Kran noch beschäftigt bzw. Zugseile noch nicht angeschlagen – nichts bewegt sich
                                _simWait = -dt;
                            }
                            else if (tensioned && Main.S.craneShowRope && !_rig.PullRopesTight)
                            {
                                adv = 0f; // Seile werden erst langsam straff gezogen
                                _simWait = -dt;  // Notlösung gilt nur, wenn der Ausleger nicht hinkommt – nie ohne straffe Seile
                            }
                            else if (!_rig.Aligned)
                            {
                                // Ausleger ist noch unterwegs: Simulation wartet, bis der Haken dort ist
                                float off = DragPath.Flat(_rig.HookMouth - move - hs, Vector3.zero, false).magnitude;
                                adv = Mathf.Clamp01((1.5f - off) / 0.7f);
                                if (tensioned)
                                {
                                    // das Wrack bewegt sich nur, solange das Seil wirklich zieht
                                    float rope = DragPath.Flat(_rig.HookMouth - move - fNow, Vector3.zero, false).magnitude;
                                    adv = Mathf.Min(adv, Mathf.Clamp01((rope - (CraneLiftPath.MinRope - 0.6f)) / 0.4f));
                                }
                            }
                            if (adv <= 0f) _simWait += dt; else _simWait = 0f;
                            if (_simWait > 20f) adv = 0.3f; // Notlösung, falls der Ausleger nicht hinkommt
                        }
                        _simT += dt * adv;
                        SimAt(_simT, out Vector3 fA, out Vector3 rA, out _);
                        stepDone = _simT >= dur;
                        // Das Wrack rührt sich erst, wenn die Simulation es bewegt UND die Zugseile wirklich straff sind
                        if (!_dragMoving)
                        {
                            bool tight = _simT > TensionTime() && (_rig == null || !Main.S.craneShowRope || _rig.PullRopesTight);
                            if (!tight && !stepDone) break;
                            _dragMoving = true;
                            _dragPosS = _car.transform.position - move;   // von der echten Lage aus weich übergehen
                            _dragRot = _car.transform.rotation;
                        }
                        Vector3 c = (fA + rA) * 0.5f + move;
                        Vector3 yaw = DragPath.Flat((fA - rA) * _lift.LeadSign, Vector3.forward);
                        // Bodenhöhe: Strahlen starten knapp über der aktuellen Wagenunterkante – nichts über dem Wagen zählt
                        CraneLiftPath.GroundedPose(_car, c, yaw, _lift.Lroll, DragPath.LowestY(_car), out Vector3 go, out Quaternion gr);
                        float k = 1f - Mathf.Exp(-6f * dt);              // Bodenwellen und Übergang geglättet
                        _dragRot = Quaternion.Slerp(_dragRot, gr, k);
                        _dragPosS = Vector3.Lerp(_dragPosS, go - move, k);
                        ApplyPose(_dragPosS, _dragRot);
                        if (stepDone) _lift.AdoptDragEnd(_dragPosS, _dragRot); // kein Sprung auf die geplante Endlage
                    }
                    else if (_liftStep == CraneLiftPath.RegripStep)
                    {
                        // Ausleger über die Wagenmitte, 2 weitere Seile anschlagen (wartet auf den Kran)
                        ApplyPose(_lift.DragEndAbs, _lift.RT);
                        stepDone = _rig == null || _rig.ReadyToLift || _t > 300f; // inkl. Traverse holen
                        if (stepDone) dur = Mathf.Min(dur, _t);
                    }
                    else
                    {
                        float f = Mathf.Clamp01(_t / dur);
                        _lift.Evaluate(_liftStep, f, out Vector3 lp, out Quaternion lr);
                        // Heben/Schwenken: das Wrack wartet, solange Traverse bzw. Haken nicht sicher darüber hängen
                        // (sonst fährt das Gehänge unter das gehobene Wrack)
                        if (_rig != null && _liftStep > CraneLiftPath.RegripStep && !CarrierAbove(lp, lr, f))
                        {
                            if (_ended) return;
                            if (_reversing) break;
                            _t = Mathf.Max(0f, _t - dt);
                            f = Mathf.Clamp01(_t / dur);
                            _lift.Evaluate(_liftStep, f, out lp, out lr);
                        }
                        // Sicherheitsnetz: nie in den Kranzug schwenken – lieber anhalten und notfalls zurück absetzen
                        if (_liftStep > CraneLiftPath.RegripStep && _hasLastPose && _lift.ClashAt(lp, lr) && !_lift.ClashAt(_lastLp, _lastLr))
                        {
                            _clashWait += dt;
                            if (_clashWait > 6f && !_reversing)
                            {
                                ModLog.Warn($"{_car.ID}: Wrack würde den Kranzug streifen – wird zurück abgesetzt, Aufgleisen abgebrochen");
                                _reversing = true;
                            }
                            _t = Mathf.Max(0f, _t - dt);
                            lp = _lastLp; lr = _lastLr;
                            f = Mathf.Clamp01(_t / dur);
                        }
                        else _clashWait = 0f;
                        _lastLp = lp; _lastLr = lr; _hasLastPose = true;
                        ApplyPose(lp, lr);
                        stepDone = f >= 1f;
                        // Ablegen: setzt das Wrack auf, loslassen – nicht ins Gelände drücken
                        if (_ground && _liftStep == CraneLiftPath.Steps - 1 && GroundGap() <= SetDownGap)
                        {
                            Finish();
                            return;
                        }
                    }
                    if (stepDone)
                    {
                        _liftDone += dur;
                        _liftStep++;
                        _t = 0f;
                    }
                    break;
                }

                case Phase.Move:
                    float ramp = Mathf.Clamp01(_t / 0.8f); // sanft anfahren, dann gleichmäßig
                    _s = Mathf.Min(_plan.Length, _s + _plan.Speed * dt * ramp);
                    ApplyPose(_plan.Evaluate(_s, out var rot), rot);
                    if (_s >= _plan.Length - 0.0001f)
                    {
                        StopWinch();
                        _phase = Phase.Settle;
                        _t = 0f;
                    }
                    break;

                case Phase.DragAttach:
                case Phase.DragTurn1:
                case Phase.Drag:
                case Phase.DragTurn2:
                case Phase.DragRise:
                case Phase.DragSlide:
                case Phase.DragLower:
                    UpdateDrag(dt);
                    break;

                case Phase.Settle:
                    if (_ground && !_visual)
                    {
                        // sanft absetzen: weiter langsam absenken, bis das Wrack aufsitzt (höchstens 3 m), dann loslassen
                        if (_rig != null) UpdateCraneWinch(dt);
                        float gap = GroundGap();
                        if (gap <= SetDownGap || _t > 30f)
                        {
                            Finish(); // abgelegt wird da, wo das Wrack gerade hängt
                            return;
                        }
                        float step = Mathf.Min(gap - SetDownGap * 0.5f, Mathf.Lerp(0.05f, 0.35f, Mathf.Clamp01(gap / 0.5f)) * dt);
                        _car.transform.position += Vector3.down * Mathf.Max(0f, step);
                        break;
                    }
                    ApplyPose(_plan.EndAbs, _plan.EndRot);
                    if (_visual)
                    {
                        if (_t > 0.2f) _phase = Phase.WaitForHost;
                    }
                    else if (BogiesOverTrack() || _t > 1f)
                    {
                        Finish();
                        return;
                    }
                    break;

                case Phase.WaitForHost:
                    // Client: liegt am Ziel und wartet, bis das Aufgleisen vom Host ankommt
                    if (!_car.derailed || _t > 8f)
                    {
                        End();
                        return;
                    }
                    ApplyPose(_plan.EndAbs, _plan.EndRot);
                    break;
            }

            UpdateRigControl();
            UpdateWinchRope();
            // Kran: beim Heben, Schwenken und Absenken ächzt der Wagenkasten
            UpdateStressSound(_phase == Phase.Move && _lift != null && _liftStep > CraneLiftPath.RegripStep && _liftStep < CraneLiftPath.Steps);
        }

        private AudioSource _stressSrc;
        private int _lastStress = -1;

        /// <summary>Solange das Wrack am Kran hängt: body_stress_1..3 nacheinander in zufälliger Reihenfolge am Wrack.</summary>
        private void UpdateStressSound(bool active)
        {
            if (!active || _car == null) return; // ein laufender Sound klingt aus
            if (_stressSrc == null)
            {
                _stressSrc = RrrAudio.NewSource(_car.gameObject);
                if (_stressSrc != null)
                {
                    // nur in der Nähe hörbar: voll bis 2 m, nach 10 m still
                    _stressSrc.rolloffMode = AudioRolloffMode.Linear;
                    _stressSrc.minDistance = 2f;
                    _stressSrc.maxDistance = 10f;
                }
            }
            if (_stressSrc == null || _stressSrc.isPlaying) return;
            int idx = UnityEngine.Random.Range(0, 3);
            if (idx == _lastStress) idx = (idx + 1 + UnityEngine.Random.Range(0, 2)) % 3;
            AudioClip clip = RrrAudio.Clip("body_stress_" + (idx + 1));
            if (clip == null) return;
            _lastStress = idx;
            _stressSrc.clip = clip;
            _stressSrc.pitch = UnityEngine.Random.Range(0.92f, 1.08f);
            _stressSrc.volume = Mathf.Clamp01(0.9f * Main.Local.soundVolume); // Ächzen: 100 % = bisherige Lautstärke
            _stressSrc.Play();
        }

        private float _tensionTime = -1f;

        /// <summary>Zeit in der Zieh-Simulation, ab der sich das Wrack bewegt (davor fährt nur der Haken weg).</summary>
        private float TensionTime()
        {
            if (_tensionTime >= 0f) return _tensionTime;
            var sf = _lift?.SimF;
            int i = 0;
            if (sf != null)
                while (i + 1 < sf.Count && (sf[i + 1] - sf[0]).sqrMagnitude < 1e-6f) i++;
            return _tensionTime = i * CraneLiftPath.SimDt;
        }

        /// <summary>Zustand der Zieh-Simulation zur Zeit t (absolut): Stirnseite, hinteres Ende, Haken.</summary>
        private void SimAt(float t, out Vector3 f, out Vector3 r, out Vector3 h)
        {
            var sf = _lift.SimF;
            if (sf == null || sf.Count == 0)
            {
                f = r = h = _lift.HookPullAbs;
                return;
            }
            float x = Mathf.Clamp(t / CraneLiftPath.SimDt, 0f, sf.Count - 1);
            int i = Mathf.Min((int)x, sf.Count - 1);
            int j = Mathf.Min(i + 1, sf.Count - 1);
            float k = x - i;
            f = Vector3.Lerp(sf[i], sf[j], k);
            r = Vector3.Lerp(_lift.SimR[i], _lift.SimR[j], k);
            h = Vector3.Lerp(_lift.SimH[i], _lift.SimH[j], k);
        }

        /// <summary>
        /// Kran steuern: beim Heranziehen zeigt der Ausleger etwas vor die Stirnseite (2 Seile straff),
        /// danach über die Wagenmitte (4 Seile, straff ab dem Anheben). Haken immer ≥ 1 m über dem Fahrzeug.
        /// </summary>
        private void UpdateRigControl()
        {
            if (_rig == null || _car == null) return;
            Vector3 move = WorldMover.currentMove;
            Bounds b = _car.Bounds;
            _rig.RopeTargets = CornerPoints(_car);
            _rig.UseTraverse = _rig.HasTraverse;
            _rig.TraverseYaw = DragPath.Flat(_car.transform.forward, Vector3.forward);
            _rig.PullRopeLength = CraneLiftPath.MinRope; // Haken direkt am Wrack anschlagen, Ausleger zieht das Seil straff
            _rig.Wreck = _car;
            if (_bogieEdges != null)
            {
                int ne = 2 + _bogieEdges.Count * 2;
                if (_edgesW == null || _edgesW.Length != ne) _edgesW = new Vector3[ne];
                for (int k = 0; k < _bogieEdges.Count; k++)
                {
                    _edgesW[2 + k * 2] = _car.transform.TransformPoint(_bogieEdges[k].Key);
                    _edgesW[3 + k * 2] = _car.transform.TransformPoint(_bogieEdges[k].Value);
                }
                _rig.WreckEdges = _edgesW;
            }
            _rig.StrapThickness = StrapThickness;
            _rig.StrapColor = StrapColor;

            bool pulling = _lift != null && _lift.NeedDrag &&
                           (_phase == Phase.CraneIn || (_phase == Phase.Move && _liftStep <= CraneLiftPath.DragStep));
            if (pulling)
            {
                // erst aufs Wrack ausrichten, beim Ziehen 15 m vor dem Wrack um den Kran schwenken
                float simT = _phase == Phase.Move && _liftStep == CraneLiftPath.DragStep ? _simT : 0f;
                SimAt(simT, out Vector3 fA, out _, out Vector3 hA);
                _rig.Target = hA + move;
                _rig.RopeFrom = 0; // 2 Zugseile an den Pufferstößeln der Stirnseite
                _rig.RopeTo = 2;
                // straff, sobald das Seil Last hat (Haken 15 m vor dem Wrack bzw. Winde zieht heran)
                // straff, sobald der Ausleger das 5-m-Seil gespannt hat – und ab dann die ganze Zeit, in der das Wrack sich
                // bewegt (steht der Haken am Ende still, holt die Winde das Seil ein)
                _rig.RopesTaut = _phase == Phase.Move && _liftStep == CraneLiftPath.DragStep &&
                                 (_simT >= TensionTime() ||
                                  DragPath.Flat(_rig.HookMouth - move - fA, Vector3.zero, false).magnitude >= CraneLiftPath.MinRope - 0.3f);
            }
            else
            {
                _rig.Target = _car.transform.TransformPoint(b.center); // Haken mittig über dem Fahrzeug
                _rig.RopeFrom = 2; // 4 Hubseile an den Schlaufen der beiden Drehgestelle; die Zugseile werden eingeholt
                _rig.RopeTo = 2 + 4;
                _rig.RopesTaut = _phase == Phase.Move && (_lift == null || _liftStep > CraneLiftPath.RegripStep);
            }

            // beim Umgreifen auch die beiden schon angebrachten (locker gewordenen) Seile wieder spannen
            _rig.Retension = _phase == Phase.Move && _lift != null && _liftStep == CraneLiftPath.RegripStep;
            float topAbs = _car.transform.position.y - move.y + CraneLiftPath.TopOffset(RerailPlanner.TopBounds(_car), _car.transform.rotation); // inkl. Ladung
            bool overCenter = !pulling && (_phase == Phase.Move || _lift == null || !_lift.NeedDrag);
            _rig.HoldLift = false;
            _rig.HoistSpeed = 0f;
            // Haken bzw. Traverse genau über das Ziel führen (beim Ziehen und mittig über dem Wrack)
            _rig.PreciseTarget = pulling || (overCenter && _rig.TraverseCarried);
            if (overCenter && _rig.TraverseCarried && _rig.TraverseMode)
            {
                TraverseHeight(move, topAbs, out float bottomY, out float tipNeedAbs);
                _rig.HookDropTarget = _rig.DropForBottom(bottomY);
                // Ausleger folgt dem Radius – Traverse mittig und gerade über dem Wagen. Nur wenn der Plan es ausdrücklich
                // braucht (mittig ging gar nichts): leichter Schrägzug, Ausleger höchstens so steil, dass die Traverse
                // ≤ 1 m neben der Mitte hängt.
                _rig.MinPitchLimit = TiltPitchLimit(move, tipNeedAbs);
            }
            else if (overCenter)
            {
                // Haken über der Mitte: Höhe macht das Hubwerk, der Ausleger folgt nur dem Radius (Haken bleibt mittig)
                _rig.MinPitchLimit = TiltPitchLimit(move, topAbs + CraneGeo.HookClear + CraneGeo.HookDrop + 1f);
                // Haken-Unterkante möglichst 1 m über dem Dach (mind. 0,25 m – dafür sorgt der Auslegerwinkel);
                // mit Traverse: deren Unterkante 0,6 m über dem höchsten Punkt (inkl. Ladung)
                float hookBottomY = topAbs + move.y + (_rig.TraverseMode ? 0.6f : 1f);
                _rig.HookDropTarget = _rig.DropForBottom(hookBottomY);
            }
            else
            {
                _rig.MinPitchLimit = _lift != null ? _lift.Geo.PitchClearing(topAbs) : 0f;
                _rig.HookDropTarget = 0f;
                if (pulling && (_phase == Phase.Move || _rig.Aligned)) // erst absenken, wenn der Ausleger steht
                {
                    // Haken so nah wie möglich an die Stirnseite: knapp über die Oberkante absenken
                    _rig.HookDropTarget = _rig.DropForBottom(topAbs + move.y + 0.5f);
                }
            }
            _rig.Working = _phase == Phase.Move;
            UpdateStraps();
        }

        private float _tvFixedT;
        private bool _tvTight;
        private Vector3[] _edgesW;

        /// <summary>
        /// Höhe der Traverse über dem Wrack (Traversenseile 5 m):
        /// 1. hoch genug, dass die herabhängenden Seile das Dach nicht berühren, während sie nach außen geführt werden,
        /// 2. langsam absenken, bis die Seile die Spanngurte erreichen (leicht durchhängend) und befestigt sind,
        /// 3. langsam anheben, bis Seile und Gurte straff sind – erst dann wird gehoben.
        /// </summary>
        /// <summary>Schrägzug-Grenze für den Ausleger: 0 (= nur Radius), außer der Plan braucht leichten Schrägzug.</summary>
        private float TiltPitchLimit(Vector3 move, float tipNeedAbs)
        {
            if (_lift == null || !_lift.Tilt) return 0f;
            CraneGeo g = _lift.Geo;
            Vector3 c = _car.transform.TransformPoint(_car.Bounds.center) - move;
            float carR = DragPath.Flat(c - g.PivotAbs, Vector3.zero, false).magnitude;
            float steepest = g.PitchForRadius(Mathf.Max(g.MinRadius, carR - CraneLiftPath.TiltMax));
            return Mathf.Min(g.PitchForTipY(tipNeedAbs), steepest);
        }

        private void TraverseHeight(Vector3 move, float topAbs, out float bottomY, out float tipNeedAbs)
        {
            float top = topAbs + move.y;
            _rig.WreckTopY = top;
            bool lifting = _phase == Phase.Move && _lift != null && _liftStep > CraneLiftPath.RegripStep;
            if (lifting)
            {
                bottomY = Mathf.Max(top + CraneRig.TvClearance, _rig.TvTautBottomY);
                _tvTight = true;
            }
            else if (!_rig.TvRopesFixed)
            {
                bottomY = top + CraneRig.TvClearance; // Seile lose, werden außen am Wagen zu den Gurten geführt
                _rig.HoldLift = true;
                _tvFixedT = 0f;
                _tvTight = false;
            }
            else
            {
                // kurz warten, dann langsam anheben, bis Seile und Gurte straff sind
                // Seile hängen unten am Drehgestell im Gurt – jetzt hebt die Traverse, bis Seil UND 1,5-m-Gurt straff sind
                _tvFixedT += Time.deltaTime;
                float taut = Mathf.Max(top + CraneRig.TvClearance, _rig.TvTautBottomY);
                bottomY = _tvFixedT < 1f ? top + CraneRig.TvClearance : taut;
                _rig.HoistSpeed = 0.15f;
                float now = _rig.CarrierBottomY;
                // straff, wenn die Höhe erreicht ist (Notlösung nach 15 s, falls der Ausleger nicht höher kommt)
                _tvTight = _tvFixedT >= 1f && (now >= taut - 0.02f || _tvFixedT > 15f);
                _rig.HoldLift = !_tvTight;
            }
            tipNeedAbs = bottomY - move.y + TraverseAsset.Lug.y + CraneRig.HookBelowTip;
        }

        // ------------------------------------------------------------------ Tragschlaufen an den Drehgestellen

        private const float StrapThickness = 0.075f; // 3× so dick wie das Windenseil
        private static readonly Color StrapColor = new Color(0.82f, 0.36f, 0.12f); // Schlauchgewebe
        private RopeLine[] _strapRopes;              // je Drehgestell: unter dem Boden, Bein links, Bein rechts

        /// <summary>Schlaufe je Drehgestell – sichtbar, sobald eines ihrer Hubseile angebracht ist; immer straff.</summary>
        private void UpdateStraps()
        {
            if (_rig == null || _car == null || _bogieEdges == null || _corners == null) return;
            if (_strapRopes == null)
            {
                // Gurte in ihrer echten Richtung anlegen (das Seil-Mesh richtet seinen Querschnitt danach aus → rund)
                RopeBehaviour template = RopeLine.FindTemplate(_crane?.Crane);
                _strapRopes = new RopeLine[_bogieEdges.Count * 3];
                for (int k = 0; k < _bogieEdges.Count; k++)
                {
                    Vector3 l0 = _car.transform.TransformPoint(_bogieEdges[k].Key);
                    Vector3 r0 = _car.transform.TransformPoint(_bogieEdges[k].Value);
                    Vector3[] to = { r0, l0 + Vector3.up, r0 + Vector3.up };
                    Vector3[] from = { l0, l0, r0 };
                    for (int j = 0; j < 3; j++)
                    {
                        var rl = RopeLine.Create("RRR_Strap" + (k * 3 + j + 1), _car.transform, template, from[j], to[j], 8,
                            StrapThickness, StrapColor, 1f);
                        rl.Taut = true;
                        rl.SetVisible(false);
                        _strapRopes[k * 3 + j] = rl;
                    }
                }
            }
            for (int k = 0; k < _bogieEdges.Count; k++)
            {
                int eL = 2 + k * 2, eR = eL + 1;
                bool show = _rig.IsRopeAttached(eL) || _rig.IsRopeAttached(eR);
                Vector3 l = _car.transform.TransformPoint(_bogieEdges[k].Key);
                Vector3 r = _car.transform.TransformPoint(_bogieEdges[k].Value);
                RopeLine under = _strapRopes[k * 3], legL = _strapRopes[k * 3 + 1], legR = _strapRopes[k * 3 + 2];
                bool legs = show && !_rig.TraverseMode; // mit Traverse zeichnet der Kran Gurt + Seil als einen Bogen
                under.SetVisible(show); legL.SetVisible(legs); legR.SetVisible(legs);
                if (!show) continue;
                if (!legs)
                {
                    Vector3 ov2 = (r - l).normalized * (StrapThickness * 0.6f);
                    under.Set(l - ov2, r + ov2);
                    continue;
                }
                // Stücke an den Ecken etwas überlappen lassen – keine offenen Kanten
                Vector3 ov = (r - l).normalized * (StrapThickness * 0.6f);
                Vector3 upL = (_corners[eL] - l).normalized * (StrapThickness * 0.6f);
                Vector3 upR = (_corners[eR] - r).normalized * (StrapThickness * 0.6f);
                under.Set(l - ov, r + ov);
                // Gurte hängen leicht durch, bis die Traverse sie straff zieht
                bool taut = _rig.RopesTaut || (_rig.TvRopesFixed && !_rig.HoldLift && _tvTight);
                legL.Taut = legR.Taut = taut;
                float sag = taut ? -1f : 1.05f;
                legL.Set(l - upL, _corners[eL] + upL, sag > 0f ? Vector3.Distance(l, _corners[eL]) * sag : -1f, float.NegativeInfinity);
                legR.Set(r - upR, _corners[eR] + upR, sag > 0f ? Vector3.Distance(r, _corners[eR]) * sag : -1f, float.NegativeInfinity);
            }
        }

        private void DestroyStraps()
        {
            if (_strapRopes != null) foreach (var r in _strapRopes) r?.Destroy();
            _strapRopes = null;
        }

        /// <summary>
        /// 4 Anschlagpunkte unten am Rahmen: die Pufferstößel (TrainBufferController, je Wagenende links/rechts).
        /// Fehlen Puffer (z.B. Mod-Fahrzeuge), die unteren Rahmenecken in Pufferhöhe.
        /// </summary>
        private Vector3[] _corners, _cornersLocal;
        private List<KeyValuePair<Vector3, Vector3>> _bogieEdges; // je Drehgestell: Bodenkante links/rechts (lokal)
        private List<KeyValuePair<Vector3, Vector3>> _bogieEyes;  // je Drehgestell: Dachkante links/rechts (lokal) = Schlaufen-Augen

        /// <summary>
        /// Seil-Anschlagpunkte (Welt): [0,1] Pufferstößel der Stirnseite zum Kran (Zugseile),
        /// [2..] je Drehgestell zwei Schlaufen-Augen (links/rechts). Die Schlaufe läuft mittig am Drehgestell quer unter
        /// dem Wagenboden durch und an beiden Seiten ~1,3 m in Richtung Haken hoch (nicht durch die Wagenwand).
        /// </summary>
        private Vector3[] CornerPoints(TrainCar car)
        {
            if (_cornersLocal == null)
            {
                Vector3[] buffers = FindBufferStems(car);
                float lead = _lift != null ? _lift.LeadSign : 1f;
                System.Array.Sort(buffers, (x, y) => (y.z * lead).CompareTo(x.z * lead));
                _cornersLocal = new[] { buffers[0], buffers[1] };
                BuildBogieEdges(car);
            }
            int n = 2 + _bogieEdges.Count * 2;
            if (_corners == null || _corners.Length != n) _corners = new Vector3[n];
            _corners[0] = car.transform.TransformPoint(_cornersLocal[0]);
            _corners[1] = car.transform.TransformPoint(_cornersLocal[1]);
            for (int k = 0; k < _bogieEdges.Count; k++)
            {
                // Schlaufe (weiches Material) läuft unter dem Boden durch und von der Bodenkante in Linie mit dem
                // Hubseil zum Haken – Auge nach StrapLeg Metern, dort hängt das Hubseil ein
                _corners[2 + k * 2] = StrapEye(car, _bogieEdges[k].Key, _bogieEyes[k].Key.y);
                _corners[3 + k * 2] = StrapEye(car, _bogieEdges[k].Value, _bogieEyes[k].Value.y);
            }
            return _corners;
        }

        private const float StrapLeg = 1.5f; // Länge eines Schlaufen-Schenkels von der Bodenkante bis zum Auge

        /// <summary>
        /// Schlaufen-Auge: der Gurt läuft 1,5 m von der Bodenkante in Richtung des Hubseils (gleicher Winkel) – nie in die
        /// Wagenwand hinein.
        /// </summary>
        private Vector3 StrapEye(TrainCar car, Vector3 edgeLocal, float topLocalY)
        {
            Transform t = car.transform;
            Vector3 edge = t.TransformPoint(edgeLocal);
            Vector3 anchor = _rig != null ? _rig.SlingAnchor(edge) : edge + Vector3.up * 5f; // Traversen-Ecke bzw. Hakenmaul
            Vector3 dl = t.InverseTransformDirection(anchor - edge);
            if (dl.sqrMagnitude < 0.01f) dl = Vector3.up;
            float dist = dl.magnitude;
            dl /= dist;
            float len = StrapLeg;
            len = Mathf.Min(len, dist - 0.3f);
            Vector3 l = edgeLocal + dl * Mathf.Max(0.3f, len);
            float cx = car.Bounds.center.x;
            if (Mathf.Abs(l.x - cx) < Mathf.Abs(edgeLocal.x - cx)) l.x = edgeLocal.x; // nicht durch die Wand
            return t.TransformPoint(l);
        }

        private void BuildBogieEdges(TrainCar car)
        {
            Bounds b = car.Bounds;
            // Wagenboden: Unterkante der Bounds, wenn plausibel – sonst typische Bodenhöhe
            float floorY = b.min.y > 0.6f ? Mathf.Clamp(b.min.y, 0.9f, 1.3f) : 1.1f;
            float side = b.extents.x + 0.04f;
            var bogieZ = new List<float>();
            foreach (Bogie bogie in new[] { car.FrontBogie, car.RearBogie })
                if (bogie != null) bogieZ.Add(car.transform.InverseTransformPoint(bogie.transform.position).z);
            if (bogieZ.Count < 2)
            {
                bogieZ.Clear();
                bogieZ.Add(b.center.z + b.extents.z * 0.7f);
                bogieZ.Add(b.center.z - b.extents.z * 0.7f);
            }
            _bogieEdges = new List<KeyValuePair<Vector3, Vector3>>();
            _bogieEyes = new List<KeyValuePair<Vector3, Vector3>>();
            foreach (float z in bogieZ)
            {
                // Unterkante des Wagenkastens an der Seite (von unten hochgetastet, Drehgestelle zählen nicht)
                float yl = UnderBodyY(car, b.center.x - (b.extents.x - 0.15f), z, floorY);
                float yr = UnderBodyY(car, b.center.x + (b.extents.x - 0.15f), z, floorY);
                // Dachkante bzw. Oberkante der Seitenwand (von oben heruntergetastet)
                float tl = TopEdgeY(car, b.center.x - (b.extents.x - 0.12f), z, b.max.y);
                float tr = TopEdgeY(car, b.center.x + (b.extents.x - 0.12f), z, b.max.y);
                _bogieEdges.Add(new KeyValuePair<Vector3, Vector3>(
                    new Vector3(b.center.x - side, yl - 0.04f, z), new Vector3(b.center.x + side, yr - 0.04f, z)));
                _bogieEyes.Add(new KeyValuePair<Vector3, Vector3>(
                    new Vector3(b.center.x - side, Mathf.Max(tl, yl + 0.3f) + 0.04f, z), new Vector3(b.center.x + side, Mathf.Max(tr, yr + 0.3f) + 0.04f, z)));
            }
        }

        /// <summary>Lokale Höhe der Oberkante (Dach/Seitenwand) an (x, z): Strahl von oben nach unten.</summary>
        private static float TopEdgeY(TrainCar car, float x, float z, float fallback)
        {
            try
            {
                Transform t = car.transform;
                Vector3 from = t.TransformPoint(new Vector3(x, car.Bounds.max.y + 2f, z));
                int n = Physics.RaycastNonAlloc(from, -t.up, UnderHits, car.Bounds.max.y + 2f, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MinValue;
                for (int i = 0; i < n; i++)
                {
                    Collider c = UnderHits[i].collider;
                    if (c == null || TrainCar.Resolve(c.transform) != car) continue;
                    float y = t.InverseTransformPoint(UnderHits[i].point).y;
                    if (y > best) best = y;
                }
                return best > float.MinValue ? best : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static readonly RaycastHit[] UnderHits = new RaycastHit[32];

        /// <summary>Lokale Höhe der Wagenkasten-Unterseite an (x, z): Strahl von knapp über der Schiene nach oben.</summary>
        private static float UnderBodyY(TrainCar car, float x, float z, float fallback)
        {
            try
            {
                Transform t = car.transform;
                Vector3 from = t.TransformPoint(new Vector3(x, 0.25f, z));
                int n = Physics.RaycastNonAlloc(from, t.up, UnderHits, 6f, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    Collider c = UnderHits[i].collider;
                    if (c == null || TrainCar.Resolve(c.transform) != car) continue;
                    bool bogiePart = false;
                    foreach (Bogie bg in new[] { car.FrontBogie, car.RearBogie })
                        if (bg != null && c.transform.IsChildOf(bg.transform)) bogiePart = true;
                    if (bogiePart) continue;
                    float y = t.InverseTransformPoint(UnderHits[i].point).y;
                    if (y > 0.85f && y < best) best = y; // Drehgestell-Rahmen/Federn liegen tiefer
                }
                return best < float.MaxValue ? best : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static Vector3[] FindBufferStems(TrainCar car)
        {
            var list = new List<Vector3>(4);
            try
            {
                foreach (var bc in car.GetComponentsInChildren<TrainBufferController>(true))
                {
                    if (bc == null) continue;
                    Transform l = bc.bufferAnchorLeft != null ? bc.bufferAnchorLeft : bc.bufferModelLeft;
                    Transform r = bc.bufferAnchorRight != null ? bc.bufferAnchorRight : bc.bufferModelRight;
                    if (l != null) list.Add(car.transform.InverseTransformPoint(l.position));
                    if (r != null) list.Add(car.transform.InverseTransformPoint(r.position));
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn("Puffer nicht gefunden: " + ex.Message);
                list.Clear();
            }
            if (list.Count == 4)
            {
                ModLog.Info($"{car.ID}: Seile an den 4 Pufferstößeln");
                return list.ToArray();
            }

            Bounds b = car.Bounds;
            float x = b.extents.x * 0.6f, y = Mathf.Min(b.min.y + 1.05f, b.max.y), zf = b.max.z, zr = b.min.z;
            ModLog.Info($"{car.ID}: {list.Count} Puffer gefunden – Seile an den unteren Rahmenecken");
            return new[]
            {
                new Vector3(b.center.x - x, y, zf), new Vector3(b.center.x + x, y, zf),
                new Vector3(b.center.x + x, y, zr), new Vector3(b.center.x - x, y, zr),
            };
        }

        // ------------------------------------------------------------------ DM1U: am Boden ziehen

        // ------------------------------------------------------------------ Hilfen

        /// <summary>Kleinster Abstand Fahrzeug-Unterkante (inkl. Räder) ↔ Boden darunter (m).</summary>
        private float GroundGap()
        {
            if (_car == null) return 1f;
            Bounds b = _car.Bounds;
            Transform t = _car.transform;
            float low = Mathf.Min(b.min.y, 0f);
            float gap = float.MaxValue;
            for (int ix = 0; ix < 3; ix++)
            for (int iz = 0; iz < 3; iz++)
            {
                float x = Mathf.Lerp(b.min.x, b.max.x, ix * 0.5f), z = Mathf.Lerp(b.min.z, b.max.z, iz * 0.5f);
                for (int k = 0; k < 2; k++)
                {
                    Vector3 w = t.TransformPoint(new Vector3(x, k == 0 ? low : b.max.y, z)); // auch auf dem Kopf liegend
                    float g = RerailPlanner.TerrainHeight(w, w.y + 1.5f, true);         // nur was UNTER dem Wagen liegt
                    if (!float.IsNaN(g)) gap = Mathf.Min(gap, w.y - g);
                }
            }
            return gap == float.MaxValue ? 1f : gap;
        }

        private float _carrierBest, _carrierStall;
        private bool _ended; // Job beendet/abgebrochen – im selben Frame nichts mehr bewegen
        private bool _reversing; // Abbruch in der Luft: Weg rückwärts bis auf den Boden

        /// <summary>
        /// Heben: hängt das Gehänge (Traverse/Haken) mit genug Abstand über dem Wrack in Lage (lp, lr)? Wenn nicht, wartet
        /// das Wrack. Kommt das Gehänge nicht höher (Ausleger am Radius zu kurz), wird die Hubhöhe auf das Erreichbare
        /// gesenkt – das Wrack wird NIE über die Traverse gehoben und der Kran schwenkt nie ohne das Wrack.
        /// </summary>
        private Vector3 _lastLp;
        private Quaternion _lastLr = Quaternion.identity;
        private bool _hasLastPose;
        private float _clashWait;

        private bool CarrierAbove(Vector3 lpAbs, Quaternion lr, float f)
        {
            if (_rig == null) return true;
            Bounds tb = RerailPlanner.TopBounds(_car);
            float moveY = WorldMover.currentMove.y;
            float top = lpAbs.y + moveY + CraneLiftPath.TopOffset(tb, lr);
            float carrier = _rig.CarrierBottomY;
            if (carrier >= top + 0.3f)
            {
                _liftWait = 0f;
                return true;
            }
            if (_liftWait <= 0f) { _carrierBest = carrier; _carrierStall = 0f; }
            _liftWait += Time.deltaTime;
            if (carrier > _carrierBest + 0.03f) { _carrierBest = carrier; _carrierStall = 0f; }
            else _carrierStall += Time.deltaTime;

            if (_carrierStall > 3f)
            {
                // Gehänge kommt nicht höher: Hubhöhe um genau das Fehlende (+0,2 m) senken, Bogen beim Anheben weg.
                // So geht es immer weiter – kein Einfrieren mehr.
                float deficit = top + 0.3f - carrier;
                float minYs = _lift.EndAbs.y + 0.3f;
                if (_lift.Ys > minYs + 0.01f)
                {
                    float before = _lift.Ys, arc = _lift.LiftArc;
                    _lift.Ys = Mathf.Max(minYs, _lift.Ys - deficit - 0.2f);
                    _lift.LiftArc = 0f;
                    if (_lift.ClashOnPath(_liftStep, f, out string where))
                    {
                        // tiefer würde es den Kranzug streifen → nicht senken, sondern zurück absetzen
                        _lift.Ys = before;
                        _lift.LiftArc = arc;
                        ModLog.Warn($"{_car.ID}: Hubhöhe kann nicht gesenkt werden (Wrack würde den Kranzug streifen {where}) – wird zurück abgesetzt, Aufgleisen abgebrochen");
                        _reversing = true;
                        return false;
                    }
                    ModLog.Warn($"{_car.ID}: Ausleger reicht am Radius nicht so hoch – Hubhöhe {before:0.0} → {_lift.Ys:0.0} gesenkt");
                    _carrierStall = 0f;
                }
                else if (_carrierStall > 8f)
                {
                    // nicht in der Luft loslassen (das Wrack fiel z. B. auf den Kran-Flachwagen): denselben Weg zurück
                    ModLog.Warn($"{_car.ID}: Gehänge kommt nicht über das Wrack, auch nicht bei niedrigster Hubhöhe – Wrack wird zurück abgesetzt, Aufgleisen abgebrochen (nichts bezahlt)");
                    _reversing = true;
                }
            }
            return false;
        }

        private void NextPhase(Phase p)
        {
            _phase = p;
            _t = 0f;
        }

        private void UpdateDrag(float dt)
        {
            DragPath d = _drag;
            Vector3 move = WorldMover.currentMove;
            float speed = Mathf.Max(0.05f, _plan.Speed);

            switch (_phase)
            {
                case Phase.DragAttach:
                    // Seil zu Boden lassen, zum Wrack tragen, anbringen, dann auf Spannung ziehen – das Wrack liegt still
                    ApplyPose(_dragPos, _dragRot);
                    if (_winchCarry.Tensioning) StartWinch();
                    if (_winchCarry.IsReady || _dm1u == null || _t > 120f)
                    {
                        StartWinch();
                        NextPhase(Phase.DragTurn1);
                    }
                    break;

                case Phase.DragTurn1:
                {
                    // am Boden in Zugrichtung drehen (dabei aufrichten) – gleichmäßig, so schnell wie das Ziehen
                    float f = Mathf.Clamp01(_t / d.Turn1Time);
                    _dragPos = Vector3.Lerp(d.StartAbs, d.GroundStartAbs, f);
                    _dragRot = Quaternion.Slerp(d.StartRot, d.Rot1, f);
                    ApplyPose(_dragPos, _dragRot);
                    if (_t >= d.Turn1Time)
                    {
                        _s = 0f;
                        NextPhase(d.SkipDrag ? Phase.DragTurn2 : Phase.Drag);
                    }
                    break;
                }

                case Phase.Drag:
                {
                    // über den Boden heranziehen; auf den letzten Metern zum Gleis eindrehen
                    float remaining = d.DragLen - _s;
                    float ramp = Mathf.Clamp01(_t / 1.0f) * Mathf.Clamp(remaining / 0.6f, 0.15f, 1f);
                    _s = Mathf.Min(d.DragLen, _s + speed * dt * ramp);
                    Vector3 xz = Vector3.Lerp(d.GroundStartAbs, d.PreAbs, d.DragLen > 0.001f ? _s / d.DragLen : 1f);

                    float blend = d.BlendDist > 0.01f ? Smooth(1f - (d.DragLen - _s) / d.BlendDist) : 0f;
                    Vector3 yaw = Vector3.Slerp(d.Yaw1, d.EndYaw, blend);
                    DragPath.GroundPose(_car, xz + move, yaw, DragPath.LowestY(_car), out Vector3 gp, out Quaternion gr);
                    _dragPos = gp - move;
                    _dragRot = Quaternion.Slerp(_dragRot, gr, 1f - Mathf.Exp(-8f * dt)); // Bodenwellen geglättet
                    ApplyPose(_dragPos, _dragRot);
                    if (_s >= d.DragLen - 0.0001f) NextPhase(Phase.DragTurn2);
                    break;
                }

                case Phase.DragTurn2:
                {
                    // Rest der Drehung parallel zum Gleis
                    DragPath.GroundPose(_car, _dragPos + move, d.EndYaw, DragPath.LowestY(_car), out Vector3 gp, out Quaternion gr);
                    float angle = Quaternion.Angle(_dragRot, gr);
                    _dragRot = Quaternion.RotateTowards(_dragRot, gr, d.TurnRate * dt);
                    _dragPos = Vector3.MoveTowards(_dragPos, gp - move, 0.5f * dt);
                    ApplyPose(_dragPos, _dragRot);
                    if (angle < 0.3f && _t > 0.3f) NextPhase(Phase.DragRise);
                    break;
                }

                case Phase.DragRise:
                {
                    // knapp über Schienenhöhe anheben und waagerecht ausrichten
                    _dragPos.y = Mathf.MoveTowards(_dragPos.y, d.LiftY, DragPath.RiseSpeed * dt);
                    _dragRot = Quaternion.RotateTowards(_dragRot, d.EndRot, 10f * dt);
                    ApplyPose(_dragPos, _dragRot);
                    if (Mathf.Abs(_dragPos.y - d.LiftY) < 0.001f && Quaternion.Angle(_dragRot, d.EndRot) < 0.2f)
                        NextPhase(Phase.DragSlide);
                    break;
                }

                case Phase.DragSlide:
                {
                    // seitlich über das Gleis
                    Vector3 target = new Vector3(d.EndAbs.x, d.LiftY, d.EndAbs.z);
                    float rest = Vector3.Distance(_dragPos, target);
                    float ramp = Mathf.Clamp01(_t / 0.8f) * Mathf.Clamp(rest / 0.4f, 0.2f, 1f);
                    _dragPos = Vector3.MoveTowards(_dragPos, target, speed * dt * ramp);
                    _dragRot = d.EndRot;
                    ApplyPose(_dragPos, _dragRot);
                    if (rest < 0.002f) NextPhase(Phase.DragLower);
                    break;
                }

                case Phase.DragLower:
                    // auf die Schienen absenken
                    // langsam an den Aufgleispunkt herantasten
                    float restLower = Vector3.Distance(_dragPos, d.EndAbs);
                    _dragPos = Vector3.MoveTowards(_dragPos, d.EndAbs, DragPath.RiseSpeed * 0.6f * Mathf.Clamp(restLower / 0.25f, 0.15f, 1f) * dt);
                    ApplyPose(_dragPos, d.EndRot);
                    if ((_dragPos - d.EndAbs).sqrMagnitude < 0.000001f)
                    {
                        StopWinch();
                        NextPhase(Phase.Settle);
                    }
                    break;
            }
        }

        private static float Smooth(float f)
        {
            f = Mathf.Clamp01(f);
            return f * f * (3f - 2f * f);
        }

        /// <summary>Windenseil DM1U ↔ Wrack (von der nächstgelegenen Kupplung des DM1U zur vorausfahrenden Stirnseite).</summary>
        private void UpdateWinchRope()
        {
            if (_drag == null || _dm1u == null || _car == null || _finished) return;
            Coupler wreckCoupler = _drag.LeadSign > 0f ? _car.frontCoupler : _car.rearCoupler;
            Vector3 attach = wreckCoupler != null
                ? HookPoint(_car, wreckCoupler, ref _wreckHook, ref _nextWreckSearch)
                : _car.transform.TransformPoint(_drag.AttachLocal(_car));
            Vector3 anchor = HookPoint(_dm1u, NearestCoupler(_dm1u, attach), ref _dm1uHook, ref _nextDm1uSearch);
            // straff nur unter Last: beim Drehen und Ziehen über den Boden. Beim Heben/Absenken aufs Gleis
            // arbeitet anderes Werkzeug – das Seil ist dann nur Sicherung und hängt etwas durch.
            bool load = _phase == Phase.DragTurn1 || _phase == Phase.Drag || _phase == Phase.DragTurn2;
            bool taut = load && _winchCarry.IsReady;
            _lastAnchor = anchor;
            _lastAttach = attach;
            _winchCarry.Update(true, taut, anchor, attach, Mathf.Max(0.05f, _plan.Speed), Time.deltaTime, out Vector3 to, out float floor);
            if (_winchRope == null)
            {
                RopeBehaviour template = RopeLine.FindTemplate(_dm1u);
                bool steel = template != null && RopeLine.IsCraneHoistRope(template);
                _winchRope = RopeLine.Create("RRR_WinchRope", _dm1u.transform, template, anchor, to, 24,
                    steel ? 0f : 0.025f, steel ? (Color?)null : new Color(0.16f, 0.16f, 0.16f), 1.0f);
            }
            if (!taut && _winchCarry.IsReady && _phase > Phase.DragTurn2) _winchCarry.Length = Vector3.Distance(anchor, attach) * 1.05f; // Sicherung
            _winchRope.Taut = taut;
            _winchRope.Set(anchor, to, _winchCarry.Length, floor);
        }

        private Transform _wreckHook, _dm1uHook;
        private float _nextWreckSearch, _nextDm1uSearch;

        private static Coupler NearestCoupler(TrainCar car, Vector3 near)
        {
            Coupler best = null;
            float bestD = float.MaxValue;
            foreach (Coupler c in new[] { car.frontCoupler, car.rearCoupler })
            {
                if (c == null) continue;
                float dd = (c.transform.position - near).sqrMagnitude;
                if (dd < bestD) { bestD = dd; best = c; }
            }
            return best;
        }

        /// <summary>
        /// Zughaken einer Kupplung: Anhängepunkt der Schraubenkupplung (ChainCouplerInteraction.ownAttachPoint).
        /// Ist die Kupplungs-Interaktion (noch) nicht geladen: Kupplungspunkt ca. 40 cm zum Wagen hin versetzt.
        /// </summary>
        private static Vector3 HookPoint(TrainCar car, Coupler c, ref Transform cached, ref float nextSearch)
        {
            if (c == null) return car.transform.TransformPoint(new Vector3(0f, 1.0f, 0f));
            if (cached == null && Time.time >= nextSearch)
            {
                nextSearch = Time.time + 1f;
                float bestD = 1.5f * 1.5f;
                foreach (var chain in car.GetComponentsInChildren<ChainCouplerInteraction>(true))
                {
                    if (chain == null || chain.ownAttachPoint == null) continue;
                    float dd = (chain.ownAttachPoint.transform.position - c.transform.position).sqrMagnitude;
                    if (dd < bestD) { bestD = dd; cached = chain.ownAttachPoint.transform; }
                }
            }
            if (cached != null) return cached.position;
            Vector3 inward = car.transform.forward * (c.isFrontCoupler ? -1f : 1f);
            return c.transform.position + inward * 0.4f;
        }

        private void DestroyWinchRope()
        {
            _winchRope?.Destroy();
            _winchRope = null;
        }

        private Vector3 _lastAnchor, _lastAttach;

        /// <summary>Ende: Seil lösen und einziehen (wird kürzer, bis es verschwindet) – läuft nach dem Job weiter.</summary>
        private void ReleaseWinchRope()
        {
            if (_winchRope == null) return;
            TrainCar dm = _dm1u;
            if (dm == null)
            {
                DestroyWinchRope();
                return;
            }
            Vector3 local = dm.transform.InverseTransformPoint(_lastAnchor);
            RopeRetractor.Run(_winchRope, _winchCarry, () => dm != null ? dm.transform.TransformPoint(local) : Vector3.zero, _lastAttach);
            _winchRope = null;
        }

        /// <summary>Winde (DM1U bzw. Kran): Start → Schleife, nur solange das Fahrzeug bewegt wird.</summary>
        private void StartWinch()
        {
            if (_winch != null) return;
            if (_source == RerailSource.Crane)
            {
                // Kranwinde: halb so laut, nur in der Nähe (15 m) zu hören
                _winch = RrrAudio.Play(_soundHost, "crane_winch", 0.5f);
                _winch?.SetRange(15f);
            }
            else _winch = RrrAudio.Play(_soundHost, "dm1u");
        }

        private void StopWinch()
        {
            if (_winch != null) _winch.Stop();
            _winch = null;
        }

        private void StopSounds()
        {
            StopWinch();
            if (_engine != null) _engine.Stop();
            _engine = null;
            if (_pneumatic != null) _pneumatic.Stop();
            _pneumatic = null;
        }

        private void ApplyPose(Vector3 abs, Quaternion rot)
        {
            _car.transform.SetPositionAndRotation(abs + WorldMover.currentMove, rot);
        }

        /// <summary>Entgleiste Wagen schaltet das Spiel je nach geladenen Zellen selbst kinematisch – hier immer festhalten.</summary>
        private void KeepKinematic()
        {
            foreach (var kv in _rbs)
                if (kv.Key != null && !kv.Key.isKinematic) kv.Key.isKinematic = true;
        }

        /// <summary>Beide Drehgestelle über ihrer Zielposition (Endlage wie TrainCar.SetTrack sie berechnet)?</summary>
        private bool BogiesOverTrack()
        {
            Vector3 endWorld = _plan.EndAbs + WorldMover.currentMove;
            foreach (Bogie bogie in new[] { _car.FrontBogie, _car.RearBogie })
            {
                if (bogie == null) continue;
                Vector3 local = _car.transform.InverseTransformPoint(bogie.transform.position);
                Vector3 target = endWorld + _plan.EndRot * local;
                if ((bogie.transform.position - target).sqrMagnitude > 0.15f * 0.15f) return false;
            }
            return true;
        }

        /// <summary>Host / Einzelspieler: am Ziel – jetzt wirklich aufgleisen.</summary>
        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            if (!_delayOnly)
            {
                if (_ground)
                {
                    // Ablegen: genau da loslassen, wo das Wrack hängt – höchstens so weit anheben, dass nichts im Boden
                    // steckt (ein ins Gelände gedrücktes Wrack schleudert PhysX sonst weg)
                    float gap = GroundGap();
                    if (gap < 0f) _car.transform.position += Vector3.up * -gap;
                }
                else ApplyPose(_plan.EndAbs, _plan.EndRot);
                RestoreRigidbodies();
            }

            if (_ground)
            {
                // nur abgelegt: bleibt entgleist liegen, die Spielphysik setzt es auf dem Boden ab
                Charge();
                MpCompat.BroadcastJob(ToWire(false));
                ModLog.Info($"Abgelegt (Zwischenlager): {_car.ID}");
                End();
                return;
            }
            Bypass = true;
            try
            {
                _car.Rerail(_track, _pointAbs + WorldMover.currentMove, _fwd);
            }
            catch (Exception ex)
            {
                ModLog.Error("TrainCar.Rerail fehlgeschlagen", ex);
            }
            finally
            {
                Bypass = false;
            }

            if (RrrAudio.RerailClip != null)
                CommsRadioController.PlayAudioFromCar(RrrAudio.RerailClip, _car, false);
            Charge();
            if (!_delayOnly) MpCompat.BroadcastJob(ToWire(false));
            ModLog.Info($"Aufgleisen fertig: {_car.ID}");
            End();
        }

        /// <summary>Erst jetzt, wo das Fahrzeug auf dem Gleis steht, wird bezahlt.</summary>
        private void Charge()
        {
            if (Price <= 0f || _visual) return;
            try
            {
                var inv = DV.InventorySystem.Inventory.Instance;
                if (inv == null) return;
                if (!inv.RemoveMoney(Price))
                {
                    ModLog.Warn($"Aufgleisen {_car?.ID}: nicht mehr genug Geld für {Price:0} $ – Rest wird abgebucht");
                    inv.RemoveMoney(inv.PlayerMoney);
                }
                ModLog.Info($"Aufgleisen {_car?.ID}: {Price:0} $ abgebucht");
            }
            catch (Exception ex)
            {
                ModLog.Error("Abbuchen fehlgeschlagen", ex);
            }
            Price = 0f;
        }

        private void RestoreRigidbodies()
        {
            if (_rbs.Count == 0) return;
            var soft = !_visual && _car != null ? _car.gameObject.AddComponent<SoftRelease>() : null;
            foreach (var kv in _rbs)
            {
                if (kv.Key == null) continue;
                kv.Key.isKinematic = kv.Value;
                if (!kv.Value)
                {
                    kv.Key.velocity = Vector3.zero;
                    kv.Key.angularVelocity = Vector3.zero;
                    soft?.Add(kv.Key);
                }
            }
            _rbs.Clear();
        }

        /// <summary>
        /// Speichern (auch Autosave): laufende Aufgleisvorgänge NICHT abschließen – das Wrack wird nur für den Speichervorgang
        /// an seine Ausgangslage zurückgesetzt (so steht es im Spielstand); im nächsten Frame läuft die Animation weiter.
        /// </summary>
        /// <summary>
        /// Speichern: das Fahrzeug wird mit seiner aktuellen Lage gespeichert (entgleist). Hängt es gerade in der Luft,
        /// fällt es nach dem Laden mit der normalen Spielphysik zu Boden. Bezahlt wird erst beim Aufgleisen – ein
        /// unterbrochener Vorgang kostet also nichts.
        /// </summary>
        public static void PrepareForSave()
        {
            foreach (var job in All)
                if (job != null && !job._visual && job._car != null && !job._finished)
                    ModLog.Info($"Speichern: {job._car.ID} wird in der aktuellen Lage gespeichert, Aufgleisen läuft weiter");
        }

        /// <summary>Mod entladen: sofort ans Ziel und aufgleisen (Client: Anzeige beenden).</summary>
        public static void CompleteActiveNow()
        {
            foreach (var job in All.ToArray())
            {
                if (job == null) continue;
                if (job._visual || job._car == null)
                {
                    job.Abort();
                    continue;
                }
                ModLog.Info($"Sofort aufgleisen (Mod wird entladen): {job._car.ID}");
                if (job._plan != null) job._s = job._plan.Length;
                job.Finish();
            }
            All.RemoveAll(j => j == null);
        }

        private void Abort()
        {
            RestoreRigidbodies();
            End();
        }

        private CraneCollision _noCollide;

        private void End()
        {
            _noCollide?.ReleaseWhenApart(); _noCollide = null;
            RestoreRigidbodies();
            DestroyStraps();
            ReleaseWinchRope();
            StopSounds();
            if (_rig != null) _rig.Release();
            _rig = null;
            _ended = true;
            All.Remove(this);
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            _noCollide?.ReleaseWhenApart(); _noCollide = null;
            RestoreRigidbodies();
            DestroyStraps();
            DestroyWinchRope();
            StopSounds();
            if (_stressSrc != null) Destroy(_stressSrc, 3.5f); // laufenden Sound ausklingen lassen
            if (_rig != null) _rig.Release();
            All.Remove(this);
        }

        // ------------------------------------------------------------------ Multiplayer

        private RrrJobWire ToWire(bool start) => new RrrJobWire
        {
            Start = start,
            Car = MpCompat.CarKey(_car),
            Crane = _crane?.Crane != null ? MpCompat.CarKey(_crane.Crane) : "",
            Dm1u = _dm1u != null ? MpCompat.CarKey(_dm1u) : "",
            Source = (byte)_source,
            StartAbs = A(_plan.StartAbs), P1Abs = A(_plan.P1Abs), P2Abs = A(_plan.P2Abs), EndAbs = A(_plan.EndAbs),
            StartRot = A(_plan.StartRot), EndRot = A(_plan.EndRot),
            Speed = _plan.Speed,
        };

        private static float[] A(Vector3 v) => new[] { v.x, v.y, v.z };
        private static float[] A(Quaternion q) => new[] { q.x, q.y, q.z, q.w };
        private static Vector3 V(float[] a) => a != null && a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : Vector3.zero;
        private static Quaternion Q(float[] a) => a != null && a.Length >= 4 ? new Quaternion(a[0], a[1], a[2], a[3]) : Quaternion.identity;
    }

    /// <summary>
    /// Nach dem Loslassen ein paar Sekunden nur sanft entdurchdringen: Steckt ein Teil des Wracks minimal im Boden oder in
    /// einer Schiene, schiebt PhysX es langsam heraus statt es wegzuschleudern (Unity-Standard: praktisch unbegrenzt).
    /// </summary>
    internal sealed class SoftRelease : MonoBehaviour
    {
        private readonly System.Collections.Generic.List<KeyValuePair<Rigidbody, float>> _rbs =
            new System.Collections.Generic.List<KeyValuePair<Rigidbody, float>>();
        private float _t;

        public void Add(Rigidbody rb)
        {
            if (rb == null) return;
            _rbs.Add(new KeyValuePair<Rigidbody, float>(rb, rb.maxDepenetrationVelocity));
            rb.maxDepenetrationVelocity = 0.5f;
        }

        private void FixedUpdate()
        {
            _t += Time.fixedDeltaTime;
            foreach (var kv in _rbs)
            {
                if (kv.Key == null || kv.Key.isKinematic) continue;
                // kein Hochschießen: senkrechte Geschwindigkeit nach oben begrenzen
                Vector3 v = kv.Key.velocity;
                if (v.y > 1f) kv.Key.velocity = new Vector3(v.x, 1f, v.z);
            }
            if (_t > 3f) Destroy(this);
        }

        private void OnDestroy()
        {
            foreach (var kv in _rbs)
                if (kv.Key != null) kv.Key.maxDepenetrationVelocity = kv.Value;
        }
    }

    /// <summary>
    /// Schaltet die Kollision zwischen Wrack und Kranzug (Kranwagen + Flachwagen) während des Aufgleisens ab. Danach wird sie
    /// erst wieder eingeschaltet, wenn sich beide nicht mehr überlappen (sonst würden sie auseinandergeschleudert).
    /// </summary>
    internal sealed class CraneCollision : MonoBehaviour
    {
        private readonly System.Collections.Generic.List<Collider> _a = new System.Collections.Generic.List<Collider>();
        private readonly System.Collections.Generic.List<Collider> _b = new System.Collections.Generic.List<Collider>();
        private bool _waiting;
        private float _next;
        private static readonly System.Collections.Generic.List<CraneCollision> Active = new System.Collections.Generic.List<CraneCollision>();

        public static CraneCollision Ignore(TrainCar wreck, CraneUnit crane)
        {
            var go = new GameObject("RRR_CraneNoCollide");
            DontDestroyOnLoad(go);
            var cc = go.AddComponent<CraneCollision>();
            Collect(wreck, cc._a);
            Collect(crane.Crane, cc._b);
            Collect(crane.Flat, cc._b);
            // noch wartende Freigabe eines früheren Auftrags mit denselben Collidern: verwerfen (nicht wieder einschalten!)
            foreach (var old in Active.ToArray())
                if (old != null && old._waiting && old.SharesWith(cc)) { Active.Remove(old); Destroy(old.gameObject); }
            Active.Add(cc);
            cc.Set(true);
            ModLog.Info($"Kollision {wreck.ID} ↔ Kranzug aus ({cc._a.Count} × {cc._b.Count} Collider)");
            return cc;
        }

        private bool SharesWith(CraneCollision o)
        {
            foreach (var a in _a) if (a != null && o._a.Contains(a)) return true;
            return false;
        }

        private void OnDestroy() => Active.Remove(this);

        private static void Collect(TrainCar car, System.Collections.Generic.List<Collider> list)
        {
            if (car == null) return;
            foreach (var c in car.GetComponentsInChildren<Collider>(true))
                if (c != null && !c.isTrigger) list.Add(c);
        }

        private void Set(bool ignore)
        {
            foreach (var a in _a)
            {
                if (a == null) continue;
                foreach (var b in _b)
                    if (b != null) Physics.IgnoreCollision(a, b, ignore);
            }
        }

        public void ReleaseWhenApart()
        {
            if (this == null) return;
            _waiting = true;
            _next = 0f;
        }

        private void Update()
        {
            if (!_waiting || Time.time < _next) return;
            _next = Time.time + 0.5f;
            foreach (var a in _a)
            {
                if (a == null || !a.enabled) continue;
                Bounds ab = a.bounds;
                ab.Expand(0.1f);
                foreach (var b in _b)
                    if (b != null && b.enabled && ab.Intersects(b.bounds)) return; // überlappen noch → weiter warten
            }
            Set(false);
            ModLog.Info("Kollision Wrack ↔ Kranzug wieder an");
            Destroy(gameObject);
        }
    }
}
