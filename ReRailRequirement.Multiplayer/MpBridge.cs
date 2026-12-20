using System;
using System.Reflection;
using HarmonyLib;
using MPAPI;
using MPAPI.Interfaces;
using MPAPI.Types;

namespace ReRailRequirement.Multiplayer
{
    /// <summary>
    /// Multiplayer-Anbindung (eigene DLL, nur geladen wenn dv-multiplayer aktiv ist – siehe MpCompat).
    /// Kennt von ReRailRequirement nur IRrrMpBridge, die Wire-Klassen und MpHooks.
    /// </summary>
    public class MpBridge : IRrrMpBridge
    {
        private bool _hooked;

        public void Init(string modId)
        {
            if (_hooked || !MultiplayerAPI.IsMultiplayerLoaded) return;
            _hooked = true;

            // Muss auf Host und Clients installiert sein (Host-Einstellungen, Job-Anzeige)
            MultiplayerAPI.Instance.SetModCompatibility(modId, MultiplayerCompatibility.All);

            MultiplayerAPI.ServerStarted += OnServerStarted;
            MultiplayerAPI.ServerStopped += OnServerStopped;
            MultiplayerAPI.ClientStarted += OnClientStarted;
            MultiplayerAPI.ClientStopped += OnClientStopped;

            // Falls Server/Client schon laufen (Ladereihenfolge nicht garantiert)
            if (MultiplayerAPI.Server != null) OnServerStarted(MultiplayerAPI.Server);
            if (MultiplayerAPI.Client != null) OnClientStarted(MultiplayerAPI.Client);

            PatchServerRerailHandler(modId);
        }

        public bool IsClientOnly() =>
            MultiplayerAPI.IsMultiplayerLoaded && MultiplayerAPI.Instance.IsConnected && !MultiplayerAPI.Instance.IsHost;

        public bool IsHost() =>
            MultiplayerAPI.IsMultiplayerLoaded && MultiplayerAPI.Instance.IsHost && MultiplayerAPI.Server != null;

        // ------------------------------------------------------------------ Fahrzeuge

        public string CarKey(TrainCar car)
        {
            if (car == null || !MultiplayerAPI.IsMultiplayerLoaded) return null;
            return MultiplayerAPI.Instance.TryGetNetId(car, out ushort id) ? "n:" + id : null;
        }

        public TrainCar FindCar(string key)
        {
            if (string.IsNullOrEmpty(key) || !key.StartsWith("n:") || !MultiplayerAPI.IsMultiplayerLoaded) return null;
            if (!ushort.TryParse(key.Substring(2), out ushort id)) return null;
            return MultiplayerAPI.Instance.TryGetObjectFromNetId(id, out TrainCar car) ? car : null;
        }

        // ------------------------------------------------------------------ Host

        private static void OnServerStopped() => ModLog.Info("MP: Server gestoppt");

        private static void OnClientStopped()
        {
            ModLog.Info("MP: Client gestoppt");
            MpHooks.OnDisconnected();
        }

        private static void OnServerStarted(IServer server)
        {
            ModLog.Info("MP: Server gestartet – Host gibt die Einstellungen vor");
            // Spieler, die (später) dazukommen, bekommen die Einstellungen des Hosts
            server.OnPlayerReady += player => server.SendPacketToPlayer(ToPacket(MpHooks.CurrentSettings()), player, true);
            server.RegisterPacket<RrrSettingsRequestPacket>((p, sender) =>
            {
                if (sender != null) server.SendPacketToPlayer(ToPacket(MpHooks.CurrentSettings()), sender, true);
            });
        }

        public void SendSettings(RrrSettingsWire s)
        {
            if (!IsHost() || s == null) return;
            MultiplayerAPI.Server.SendPacketToAll(ToPacket(s), true, true, null);
        }

        public void SendJob(RrrJobWire j)
        {
            if (!IsHost() || j == null) return;
            MultiplayerAPI.Server.SendPacketToAll(new RrrJobPacket
            {
                Start = j.Start,
                Car = j.Car ?? "",
                Crane = j.Crane ?? "",
                Dm1u = j.Dm1u ?? "",
                Source = j.Source,
                StartAbs = j.StartAbs ?? new float[3],
                P1Abs = j.P1Abs ?? new float[3],
                P2Abs = j.P2Abs ?? new float[3],
                EndAbs = j.EndAbs ?? new float[3],
                StartRot = j.StartRot ?? new float[4],
                EndRot = j.EndRot ?? new float[4],
                Speed = j.Speed,
            }, true, true, null);
        }

        private static RrrSettingsPacket ToPacket(RrrSettingsWire s) => new RrrSettingsPacket
        {
            MaxDistance = s.MaxDistance,
            Dm1uDistance = s.Dm1uDistance,
            Dm1uRange = s.Dm1uRange,
            Dm1uMaxWeight = s.Dm1uMaxWeight,
            AllowDm1uCrane = s.AllowDm1uCrane,
            CraneDetect = s.CraneDetect,
            CraneWreck = s.CraneWreck,
            CraneReach = s.CraneReach,
            CraneMaxWeight = s.CraneMaxWeight,
            BaseMul = s.BaseMul,
            PpmMul = s.PpmMul,
            SlewSpeed = s.SlewSpeed,
            AnimateTurret = s.AnimateTurret,
            ShowRope = s.ShowRope,
            Immersive = s.Immersive,
            ObstacleCheck = s.ObstacleCheck,
            Dm1uSpeed = s.Dm1uSpeed,
            CraneSpeed = s.CraneSpeed,
            RerailDelay = s.RerailDelay,
            CraneMaxDamage = s.CraneMaxDamage,
            HoistSpeed = s.HoistSpeed,
            LoadHoistSpeed = s.LoadHoistSpeed,
            LoadSlewSpeed = s.LoadSlewSpeed,
        };

        // ------------------------------------------------------------------ Client

        private static void OnClientStarted(IClient client)
        {
            ModLog.Info("MP: Client gestartet");
            MpHooks.OnDisconnected(); // frische Runde: erst einmal eigene Werte, bis der Host schickt

            client.RegisterPacket<RrrSettingsPacket>(p =>
            {
                if (MultiplayerAPI.Instance.IsHost) return;
                MpHooks.OnHostSettings(new RrrSettingsWire
                {
                    MaxDistance = p.MaxDistance,
                    Dm1uDistance = p.Dm1uDistance,
                    Dm1uRange = p.Dm1uRange,
                    Dm1uMaxWeight = p.Dm1uMaxWeight,
                    AllowDm1uCrane = p.AllowDm1uCrane,
                    CraneDetect = p.CraneDetect,
                    CraneWreck = p.CraneWreck,
                    CraneReach = p.CraneReach,
                    CraneMaxWeight = p.CraneMaxWeight,
                    BaseMul = p.BaseMul,
                    PpmMul = p.PpmMul,
                    SlewSpeed = p.SlewSpeed,
                    AnimateTurret = p.AnimateTurret,
                    ShowRope = p.ShowRope,
                    Immersive = p.Immersive,
                    ObstacleCheck = p.ObstacleCheck,
                    Dm1uSpeed = p.Dm1uSpeed,
                    CraneSpeed = p.CraneSpeed,
                    RerailDelay = p.RerailDelay,
                    CraneMaxDamage = p.CraneMaxDamage,
                    HoistSpeed = p.HoistSpeed,
                    LoadHoistSpeed = p.LoadHoistSpeed,
                    LoadSlewSpeed = p.LoadSlewSpeed,
                });
            });

            client.RegisterPacket<RrrJobPacket>(p =>
            {
                if (MultiplayerAPI.Instance.IsHost) return;
                MpHooks.OnRemoteJob(new RrrJobWire
                {
                    Start = p.Start,
                    Car = p.Car,
                    Crane = p.Crane,
                    Dm1u = p.Dm1u,
                    Source = p.Source,
                    StartAbs = p.StartAbs,
                    P1Abs = p.P1Abs,
                    P2Abs = p.P2Abs,
                    EndAbs = p.EndAbs,
                    StartRot = p.StartRot,
                    EndRot = p.EndRot,
                    Speed = p.Speed,
                });
            });

            // Absicherung, falls OnPlayerReady beim Host vor der Paket-Registrierung kam
            if (!MultiplayerAPI.Instance.IsHost)
                client.SendPacketToServer(new RrrSettingsRequestPacket { Ready = true }, true);
        }

        // ------------------------------------------------------------------ Aufgleis-Anfragen beim Host

        /// <summary>
        /// Die Multiplayer-Mod bearbeitet Aufgleis-Anfragen der Clients in NetworkServer.OnServerboundTrainRerailRequestPacket
        /// (Preis → Geld abziehen → TrainCar.Rerail). Wir merken uns währenddessen das Fahrzeug, damit Kranpreis und
        /// langsames Aufgleisen auch für Clients gelten.
        /// </summary>
        private static void PatchServerRerailHandler(string modId)
        {
            try
            {
                Type server = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "Multiplayer") continue;
                    server = asm.GetType("Multiplayer.Networking.Managers.Server.NetworkServer", false);
                    break;
                }
                MethodInfo handler = server?.GetMethod("OnServerboundTrainRerailRequestPacket",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (handler == null)
                {
                    ModLog.Warn("MP: Aufgleis-Handler der Multiplayer-Mod nicht gefunden – Clients gleisen per Teleport auf");
                    return;
                }
                new Harmony(modId + ".Multiplayer").Patch(handler,
                    prefix: new HarmonyMethod(typeof(MpBridge), nameof(HandlerPrefix)),
                    finalizer: new HarmonyMethod(typeof(MpBridge), nameof(HandlerFinalizer)));
            }
            catch (Exception ex)
            {
                ModLog.Warn("MP: Aufgleis-Handler konnte nicht gepatcht werden: " + ex.Message);
            }
        }

        private static PropertyInfo _netIdProp;

        private static void HandlerPrefix(object __0)
        {
            try
            {
                if (__0 == null) return;
                if (_netIdProp == null) _netIdProp = __0.GetType().GetProperty("NetId");
                if (_netIdProp?.GetValue(__0) is ushort id && MultiplayerAPI.Instance.TryGetObjectFromNetId(id, out TrainCar car))
                    MpHooks.BeginRemoteRerail(car);
            }
            catch { }
        }

        private static void HandlerFinalizer() => MpHooks.EndRemoteRerail();
    }
}
