using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Sets the door frame's ambient light for the side the player is going to, in Camera.onPreCull, from values remembered at the door.
        private struct DoorLighting
        {
            public Color Ambient;
            public SphericalHarmonicsL2 Probe;
            public bool HasProbe;
        }

        private static DoorLighting s_OutdoorLighting;
        private static bool s_HaveOutdoorLighting;
        private static readonly Dictionary<string, DoorLighting> s_RoomLighting = new Dictionary<string, DoorLighting>();

        private static DoorLighting s_DoorLightingWanted;
        private static int s_DoorLightingFrame = -1;
        private static Camera.CameraCallback s_DoorLightingPreCull;

        // Before the door does anything: the lighting in force belongs to the side being left.
        internal static void RememberLightingBeforeDoor()
        {
            var here = new DoorLighting { Ambient = RenderSettings.ambientLight, Probe = RenderSettings.ambientProbe, HasProbe = true };
            string room = PlayerInteriorId;
            if (room == null) { s_OutdoorLighting = here; s_HaveOutdoorLighting = true; }
            else s_RoomLighting[room] = here;
        }

        // After the door: this frame is drawn with the destination's lighting.
        internal static void LightDoorFrameForArrival(SeamlessInteriorInstance instance, bool entering)
        {
            if (instance == null || instance.Config == null || !instance.Config.IsParked) return;

            DoorLighting wanted;
            if (!entering)
            {
                if (!s_HaveOutdoorLighting) return;
                wanted = s_OutdoorLighting;
            }
            else if (!s_RoomLighting.TryGetValue(instance.Config.ResolvedInstanceId ?? "", out wanted))
            {
                var ambientLight = FindRoomAmbient(instance);
                var time = GameManager.GetTimeOfDayComponent();
                if (ambientLight == null || time == null) return;
                wanted = new DoorLighting { Ambient = time.IsDay() ? ambientLight.m_AmbientIndoorsDay : ambientLight.m_AmbientIndoorsNight, HasProbe = false };
            }

            s_DoorLightingWanted = wanted;
            s_DoorLightingFrame = Time.frameCount;
            if (s_DoorLightingPreCull == null)
            {
                s_DoorLightingPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnDoorLightingPreCull));
                Camera.onPreCull += s_DoorLightingPreCull;
            }
        }

        private static void OnDoorLightingPreCull(Camera camera)
        {
            if (s_DoorLightingFrame != Time.frameCount) return;
            RenderSettings.ambientLight = s_DoorLightingWanted.Ambient;
            if (s_DoorLightingWanted.HasProbe) RenderSettings.ambientProbe = s_DoorLightingWanted.Probe;
        }
    }
}
