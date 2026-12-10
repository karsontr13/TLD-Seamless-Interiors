using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One log line per event (a building's load, a hydration, a door): which step
    // took how long. Only the synchronous blocks between yields are timed.
    internal sealed class PerfTrace
    {
        private readonly StringBuilder m_Line = new StringBuilder();
        private long m_Start;
        private double m_Busy, m_Worst;

        internal static PerfTrace Start() { return PerfProbe.On ? new PerfTrace() : null; }

        internal void Begin() { m_Start = Stopwatch.GetTimestamp(); }

        internal void End(string step)
        {
            double milliseconds = (Stopwatch.GetTimestamp() - m_Start) * 1000.0 / Stopwatch.Frequency;
            Add(step, milliseconds);
        }

        internal void Add(string step, double milliseconds)
        {
            m_Busy += milliseconds;
            if (milliseconds > m_Worst) m_Worst = milliseconds;
            if (step == null) return;   // counted, not listed
            m_Line.Append(' ').Append(step).Append('=').Append(milliseconds.ToString("F1", CultureInfo.InvariantCulture));
        }

        internal void Log(string tag, string instanceId, string extra = null)
        {
            ModLogger.Info(string.Format(CultureInfo.InvariantCulture,
                "[{0}] {1}: busy {2:F1} ms, longest block {3:F1} ms{4}{5}",
                tag, instanceId, m_Busy, m_Worst, m_Line.Length == 0 ? "" : " |" + m_Line,
                extra == null ? "" : " | " + extra));
        }
    }
}
