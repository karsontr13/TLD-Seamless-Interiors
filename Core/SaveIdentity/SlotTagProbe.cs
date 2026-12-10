using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;

namespace SeamlessInteriors
{
    // What the game's save slot can tell us about our stamp: "no stamp" is evidence, "cannot read the storage" is not.
    internal enum SlotTagProbe
    {
        Unreadable,  // the slot's storage cannot be read from here - prove nothing
        Unstamped,   // storage readable, our key is genuinely absent
        Stamped,     // our key is there, its value could not be decoded
        Tagged       // our key is there and the tag was read
    }
}
