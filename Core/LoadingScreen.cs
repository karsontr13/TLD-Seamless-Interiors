using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The black screen, loading dots and on-screen notices.
    internal static class LoadingScreen
    {
        // LOADING OVERLAY: draws a "Loading..." label on top of the black screen (OnGUI).
        private static string s_LoadingDots = "Loading...";

        private static float s_LoadingDotsTimer = 0f;

        private static int s_LoadingDotsIndex = 0;

        // LIGHTING MODE NOTIFICATION (shown on screen when toggled with F8).
        private static string s_LightingModeMessage = "";

        private static float s_LightingModeMessageTimer = 0f;

        // Shows a short notice at the top of the screen.
        internal static void ShowScreenNotice(string message, float seconds)
        {
            s_LightingModeMessage = message;
            s_LightingModeMessageTimer = seconds;
        }

        // ─── LOADING OVERLAY (OnGUI based) ───

        // OnGUI runs twice per frame, so GUIStyle objects are built once and refreshed when the screen size changes.
        private static GUIStyle s_NotifyStyle;

        private static GUIStyle s_LoadingStyle;

        private static int s_GuiStyleScreenHeight = -1;

        private static void EnsureGuiStyles()
        {
            if (s_NotifyStyle != null && s_GuiStyleScreenHeight == Screen.height) return;
            s_GuiStyleScreenHeight = Screen.height;

            s_NotifyStyle = new GUIStyle(GUI.skin.label);
            s_NotifyStyle.fontSize = Mathf.RoundToInt(Screen.height * 0.022f);
            s_NotifyStyle.alignment = TextAnchor.UpperCenter;
            s_NotifyStyle.fontStyle = FontStyle.Bold;

            s_LoadingStyle = new GUIStyle(GUI.skin.label);
            s_LoadingStyle.fontSize = Mathf.RoundToInt(Screen.height * 0.026f); // ~28px @ 1080p
            s_LoadingStyle.normal.textColor = new Color(0.75f, 0.75f, 0.75f, 0.85f);
            s_LoadingStyle.alignment = TextAnchor.LowerRight;
            s_LoadingStyle.padding = new RectOffset(0, 30, 0, 20);
        }

        // Counts the notice down once a frame.
        internal static void TickNotice()
        {
            if (s_LightingModeMessageTimer > 0f)
                s_LightingModeMessageTimer -= Time.deltaTime;
        }

        // Draws the notice and the loading screen; does nothing when neither is up.
        internal static void Draw()
        {
            // Nothing to draw: bail out in a single line - the common case.
            bool showNotify = s_LightingModeMessageTimer > 0f && !string.IsNullOrEmpty(s_LightingModeMessage);
            bool showLoading = SeamlessInteriorsMod.s_ScreenHeldBlack || OnDemandBuild.s_DoorBuildHeldBlack;
            if (!showNotify && !showLoading) return;

            EnsureGuiStyles();

            // ─── LIGHTING MODE NOTIFICATION ───
            if (showNotify)
            {
                float alpha = Mathf.Clamp01(s_LightingModeMessageTimer); // fades out over the last second
                GUIStyle notifyStyle = s_NotifyStyle;
                notifyStyle.normal.textColor = new Color(1f, 0.85f, 0.4f, alpha);

                float boxWidth = Screen.width * 0.4f;
                float boxHeight = Screen.height * 0.08f;
                float boxX = (Screen.width - boxWidth) / 2f;
                float boxY = Screen.height * 0.15f;

                // Semi-transparent background.
                GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
                GUI.DrawTexture(new Rect(boxX, boxY, boxWidth, boxHeight), Texture2D.whiteTexture);
                GUI.color = Color.white;

                GUI.Label(new Rect(boxX, boxY + 5, boxWidth, boxHeight), s_LightingModeMessage, notifyStyle);
            }

            // ─── LOADING OVERLAY ───
            if (!showLoading) return;

            // Advance the dot animation (every 0.5 seconds).
            s_LoadingDotsTimer += Time.deltaTime;
            if (s_LoadingDotsTimer >= 0.5f)
            {
                s_LoadingDotsTimer = 0f;
                s_LoadingDotsIndex = (s_LoadingDotsIndex + 1) % 3;
                switch (s_LoadingDotsIndex)
                {
                    case 0: s_LoadingDots = "Loading."; break;
                    case 1: s_LoadingDots = "Loading.."; break;
                    case 2: s_LoadingDots = "Loading..."; break;
                }
            }

            // Full-screen black background.
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);

            // Text area - the whole screen, aligned to the bottom right corner.
            GUI.color = Color.white;
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), s_LoadingDots, s_LoadingStyle);
        }

        internal static void ShowLoadingOverlay()
        {
            s_LoadingDots = "Loading...";
            s_LoadingDotsTimer = 0f;
            s_LoadingDotsIndex = 0;
        }

        // Ends the black screen held during loading; the caller fades back in.
        internal static void ReleaseHeldScreen()
        {
            SeamlessInteriorsMod.s_ScreenHeldBlack = false;
            HideLoadingOverlay();
        }

        internal static void HideLoadingOverlay()
        {
            s_LoadingDotsTimer = 0f;
            s_LoadingDotsIndex = 0;
        }
    }
}
