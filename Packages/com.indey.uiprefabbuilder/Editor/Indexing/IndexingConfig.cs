using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Indey.UIPrefabBuilder.Config;

namespace Indey.UIPrefabBuilder.Indexing
{
    [Serializable]
    public class IndexingConfig
    {
        public List<string> ignorePatterns = new List<string> { };
        public int topKDefault = 5;
        public float minConfidenceThreshold = 0.65f;

        public bool IsIgnored(string assetPath)
        {
            if (ignorePatterns == null || ignorePatterns.Count == 0)
                return false;

            var fileName = Path.GetFileName(assetPath);
            foreach (var pattern in ignorePatterns)
            {
                if (string.IsNullOrWhiteSpace(pattern)) continue;
                if (GlobMatch(pattern, fileName) || GlobMatch(pattern, assetPath))
                    return true;
            }
            return false;
        }

        public bool IsInIndexDirectory(string assetPath)
        {
            return IsInIndexDirectory(assetPath, null);
        }

        public bool IsInIndexDirectory(string assetPath, List<string> directories)
        {
            var dirs = directories ?? ProjectConfig.Current?.GetAssetDirectoryPaths();
            if (dirs == null || dirs.Count == 0)
                return true;

            return dirs.Any(d =>
                !string.IsNullOrEmpty(d)
                && assetPath.StartsWith(d.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
        }

        private static bool GlobMatch(string pattern, string input)
        {
            var escaped = Regex.Escape(pattern)
                .Replace("\\*", ".*")
                .Replace("\\?", ".");
            return Regex.IsMatch(input, "^" + escaped + "$", RegexOptions.IgnoreCase);
        }
    }
}
