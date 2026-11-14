using System;
using System.Runtime.CompilerServices;
using ComplexLogger;

namespace SeamlessInteriors
{
    // The mod's log, written through ComplexLogger. Info lines use the Always level so bug reports keep them.
    internal static class ModLogger
    {
        private static readonly ComplexLogger<SeamlessInteriorsMod> Logger = new ComplexLogger<SeamlessInteriorsMod>();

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
    }
}
