using MPAPI.Interfaces.Packets;

namespace ReRailRequirement.Multiplayer
{
    // LiteNetLib serialisiert öffentliche Properties automatisch (Primitive, string, Arrays von Primitiven).
    // Parameterloser Konstruktor nötig. Strings nie null senden → "".

    /// <summary>Host → Clients: spielrelevante Einstellungen (Clients halten sie nur im Speicher).</summary>
    public class RrrSettingsPacket : IPacket
    {
        public float MaxDistance { get; set; }
        public float Dm1uDistance { get; set; }
        public float Dm1uRange { get; set; }
        public float Dm1uMaxWeight { get; set; }
        public bool AllowDm1uCrane { get; set; }
        public float CraneDetect { get; set; }
        public float CraneWreck { get; set; }
        public float CraneReach { get; set; }
        public float CraneMaxWeight { get; set; }
        public float BaseMul { get; set; }
        public float PpmMul { get; set; }
        public float SlewSpeed { get; set; }
        public bool AnimateTurret { get; set; }
        public bool ShowRope { get; set; }
        public bool Immersive { get; set; }
        public bool ObstacleCheck { get; set; }
        public float Dm1uSpeed { get; set; }
        public float CraneSpeed { get; set; }
        public float RerailDelay { get; set; }
        public float CraneMaxDamage { get; set; } = 50f;
        public float HoistSpeed { get; set; } = 0.8f;
        public float LoadHoistSpeed { get; set; } = 0.2f;
        public float LoadSlewSpeed { get; set; } = 4f;
    }

    /// <summary>Client → Host: Welt geladen, bitte Einstellungen schicken.</summary>
    public class RrrSettingsRequestPacket : IPacket
    {
        public bool Ready { get; set; } = true;
    }

    /// <summary>Host → Clients: Aufgleis-Job gestartet (mit Weg) oder beendet.</summary>
    public class RrrJobPacket : IPacket
    {
        public bool Start { get; set; }
        public string Car { get; set; } = "";
        public string Crane { get; set; } = "";
        public string Dm1u { get; set; } = "";
        public byte Source { get; set; }
        public float[] StartAbs { get; set; } = new float[3];
        public float[] P1Abs { get; set; } = new float[3];
        public float[] P2Abs { get; set; } = new float[3];
        public float[] EndAbs { get; set; } = new float[3];
        public float[] StartRot { get; set; } = new float[4];
        public float[] EndRot { get; set; } = new float[4];
        public float Speed { get; set; }
    }
}
