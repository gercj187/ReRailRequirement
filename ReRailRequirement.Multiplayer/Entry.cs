namespace ReRailRequirement.Multiplayer
{
    /// <summary>
    /// Einstieg der Multiplayer-DLL. ReRailRequirement.dll lädt diese DLL nur, wenn die Multiplayer-Mod aktiv ist,
    /// und ruft dann per Reflection Entry.Init() auf – die Brücke meldet sich bei der Haupt-DLL an.
    /// </summary>
    public static class Entry
    {
        public static void Init() => MpCompat.Register(new MpBridge());
    }
}
