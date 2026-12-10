using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class ModPaths
    {
        private static string s_DataDirectory;

        public static string DataDirectory()
        {
            if (s_DataDirectory != null) return s_DataDirectory;

            string baseDirectory = System.IO.Path.GetDirectoryName(
                System.Reflection.Assembly.GetExecutingAssembly().Location);
            string direction = System.IO.Path.Combine(baseDirectory, "SeamlessInteriorsData");

            if (!System.IO.Directory.Exists(direction))
                System.IO.Directory.CreateDirectory(direction);

            s_DataDirectory = direction;
            return direction;
        }
    }
}
