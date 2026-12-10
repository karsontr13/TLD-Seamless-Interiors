using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ComplexLogger;

namespace SeamlessInteriors
{
    // The mod's log, written through ComplexLogger. Info lines use the Always level so bug reports keep them.
    internal static class ModLogger
    {
        private static readonly ComplexLogger<SeamlessInteriorsMod> Logger = new ComplexLogger<SeamlessInteriorsMod>();

        // Extra diagnostic lines are written only while verbose logging is on (setting or F7).
        internal static bool IsVerbose;

        internal static void Info(string message, [CallerMemberName] string callerName = "")
        {
            Logger.Log(message, FlaggedLoggingLevel.Always, memberName: callerName);
        }

        internal static void Warning(string message, [CallerMemberName] string callerName = "")
        {
            Logger.Log(message, FlaggedLoggingLevel.Warning, memberName: callerName);
        }

        internal static void Error(string message, [CallerMemberName] string callerName = "")
        {
            Logger.Log(message, FlaggedLoggingLevel.Error, memberName: callerName);
        }

        internal static void Error(string message, Exception exception, [CallerMemberName] string callerName = "")
        {
            Logger.Log(message + ": " + exception, FlaggedLoggingLevel.Error, memberName: callerName);
        }

        // The most distinct failure texts remembered, so a failure in a per-frame path cannot grow the set without end.
        private const int ERROR_ONCE_MAXIMUM_REMEMBERED = 512;
        private static readonly HashSet<string> s_ReportedErrors = new HashSet<string>();

        // Logs a failure at Error level the first time it happens at that place, so a failing per-frame path cannot flood the log.
        internal static void ErrorOnce(string area, Exception exception, [CallerMemberName] string callerName = "")
        {
            string key = area + "|" + callerName + "|" + exception.GetType().Name + "|" + exception.Message;
            if (s_ReportedErrors.Count >= ERROR_ONCE_MAXIMUM_REMEMBERED || !s_ReportedErrors.Add(key)) return;
            Logger.Log($"{area}: {exception}", FlaggedLoggingLevel.Error, memberName: callerName);
        }
    }
}
