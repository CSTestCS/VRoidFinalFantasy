using System.Collections.Generic;
using System.Linq;

namespace VRoidFF.Core
{
    /// <summary>Works out the class of each battle position, because battle pictures don't say.</summary>
    public static class Party
    {
        /// <summary>Which of the starting heights a character is nearest to. They step forward in battle, not up or down.</summary>
        public static int Slot(IList<float> homes, float y) { int b = 0; for (int i = 1; i < homes.Count; i++) if (System.Math.Abs(homes[i] - y) < System.Math.Abs(homes[b] - y)) b = i; return b; }

        /// <param name="data">Classes in party order from the game's own data; may be null or nonsense.</param>
        /// <param name="map">Classes of the party objects on the map, in object order.</param>
        /// <param name="leader">Class walking on the map, 0 if unknown.</param>
        public static List<int> Order(IList<int> data, IList<int> map, int leader)
        {
            bool Ok(IList<int> l) => l != null && l.Count > 0 && l.All(j => j >= 1 && j <= 12);
            // The game's data is only believed if it describes the same party that was seen on the map.
            var options = new List<List<int>>();
            if (Ok(data) && (!Ok(map) || data.OrderBy(x => x).SequenceEqual(map.OrderBy(x => x)))) options.Add(data.ToList());
            if (Ok(map)) { options.Add(map.ToList()); options.Add(map.Reverse().ToList()); }
            // The character walking on the map stands first in battle.
            return options.FirstOrDefault(o => o[0] == leader) ?? options.FirstOrDefault() ?? new List<int>();
        }
    }
}
