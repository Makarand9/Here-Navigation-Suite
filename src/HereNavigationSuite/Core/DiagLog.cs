using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;

namespace HereNavigationSuite.Core
{
    public static class DiagLog
    {
        private static readonly object SyncLock = new object();
        private static readonly List<string> Entries = new List<string>();
        private const int MaxEntries = 400;

        public static event Action<string> LogAdded;

        public static void Info(string tag, string message)
        {
            Append("INFO", tag, message);
        }

        public static void Warn(string tag, string message)
        {
            Append("WARN", tag, message);
        }

        public static void Error(string tag, string message)
        {
            Append("ERR", tag, message);
        }

        private static void Append(string level, string tag, string message)
        {
            string line = string.Format("[{0}] [{1}] [{2}] {3}",
                DateTime.Now.ToString("HH:mm:ss"), level, tag, message);
            lock (SyncLock)
            {
                Entries.Add(line);
                if (Entries.Count > MaxEntries)
                {
                    Entries.RemoveAt(0);
                }
            }
            var handler = LogAdded;
            if (handler != null)
            {
                try { handler(line); } catch { }
            }
        }

        public static string GetAllText()
        {
            lock (SyncLock)
            {
                var sb = new StringBuilder();
                for (int i = Entries.Count - 1; i >= 0; i--)
                {
                    sb.AppendLine(Entries[i]);
                }
                return sb.ToString();
            }
        }

        public static async Task<string> ExportToLocalFolderAsync()
        {
            string content = GetAllText();
            StorageFile file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                "here_diag.log", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, content);
            Info("DIAG", "Exported diagnostic log to " + file.Path);
            return file.Path;
        }
    }
}
