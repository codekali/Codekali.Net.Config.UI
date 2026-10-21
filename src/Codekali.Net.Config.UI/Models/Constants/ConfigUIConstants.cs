namespace Codekali.Net.Config.UI.Models.Constants
{
    internal class ConfigUIConstants
    {
        internal static class AppsettingsFileName
        {
            public const string Prefix = "appsettings.";
            public const string Extension = ".json";
        }

        internal static class BackupFileName
        {
            public const string Extension = ".bak";
            public const string TimestampFormat = "yyyyMMddTHHmmss";
        }

        /// <summary>
        /// Suffix appended to a target path while an atomic write is in flight.
        /// The temporary file is moved over the target once the write completes.
        /// </summary>
        public const string TempFileSuffix = ".tmp";

        /// <summary>
        /// How long a writer waits for exclusive access to a file before giving up.
        /// </summary>
        public static readonly TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(5);
    }
}
