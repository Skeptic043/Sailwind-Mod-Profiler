using System;
using System.Collections.Generic;

namespace SailwindModProfiler.Runtime
{
    internal readonly struct PersonalMod
    {
        internal PersonalMod(string guid, string name)
        {
            Guid = guid;
            Name = name;
        }

        internal string Guid { get; }
        internal string Name { get; }
    }

    internal static class PersonalModCatalog
    {
        // Deliberately explicit. The target is the publicly released original-mod set,
        // not every assembly maintained under a skeptic043 GUID.
        private static readonly Dictionary<string, PersonalMod> Mods =
            new Dictionary<string, PersonalMod>(StringComparer.OrdinalIgnoreCase)
            {
                ["com.skeptic043.sailwind.alarmclock"] = new PersonalMod("com.skeptic043.sailwind.alarmclock", "Alarm Clock"),
                ["com.skeptic043.sailwind.custompaintings"] = new PersonalMod("com.skeptic043.sailwind.custompaintings", "Custom Paintings"),
                ["com.skeptic043.sailwind.dropsafety"] = new PersonalMod("com.skeptic043.sailwind.dropsafety", "Drop Safety"),
                ["local.sailwind.fastforward"] = new PersonalMod("local.sailwind.fastforward", "Sailwind Fast Forward"),
                ["com.skeptic043.sailwind.newbeginnings"] = new PersonalMod("com.skeptic043.sailwind.newbeginnings", "New Beginnings"),
                ["local.sailwind.radio"] = new PersonalMod("local.sailwind.radio", "Sailwind Radio"),
                ["skeptic043.sailwind.receiptalert"] = new PersonalMod("skeptic043.sailwind.receiptalert", "Sailwind Receipt Alert"),
                ["com.skeptic043.sailwind.shipshuffle"] = new PersonalMod("com.skeptic043.sailwind.shipshuffle", "Ship Shuffle"),
                ["com.skeptic043.sailwind.shipyardrefund"] = new PersonalMod("com.skeptic043.sailwind.shipyardrefund", "Shipyard Refund"),
                ["com.skeptic043.sailwind.shipyardpause"] = new PersonalMod("com.skeptic043.sailwind.shipyardpause", "Shipyard Pause"),
            };

        internal static bool TryGet(string guid, out PersonalMod mod) => Mods.TryGetValue(guid, out mod);
    }
}
