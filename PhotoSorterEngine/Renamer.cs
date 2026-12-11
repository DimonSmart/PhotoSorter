using PhotoSorterEngine.Interfaces;
using System.Globalization;

namespace PhotoSorterEngine
{
    public class Renamer : IRenamer
    {
        public Renamer()
        {
        }

        public string Rename(string sourceFileName, DateTime dateTime, string destinationFolder, string pattern, CultureInfo? culture = null)
        {
            CultureInfo enUs = new CultureInfo("en-US");
            var substDict = new Dictionary<string, string>()
            {
                { "%YYYY%", dateTime.ToString("yyyy", CultureInfo.InvariantCulture)},
                { "%MM%", dateTime.ToString("MM", CultureInfo.InvariantCulture) },
                { "%MMM%", dateTime.ToString("MMM", culture ?? CultureInfo.CurrentCulture) },
                { "%MMM_ENG%", dateTime.ToString("MMM", enUs) },
                { "%MMMM_ENG%", dateTime.ToString("MMMM", enUs) },
                { "%MMMM_ENG_LOWER%", dateTime.ToString("MMMM", enUs).ToLowerInvariant() },
                { "%MMMM%", dateTime.ToString("MMMM", culture ?? CultureInfo.CurrentCulture) },
                { "%d%", dateTime.ToString("%d", CultureInfo.InvariantCulture) },
                { "%dd%", dateTime.ToString("dd", CultureInfo.InvariantCulture) },
            };

            foreach (var pair in substDict)
            {
                pattern = pattern.Replace(pair.Key, pair.Value, StringComparison.InvariantCultureIgnoreCase);
            }

            pattern = pattern.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var fileName = Path.GetFileName(sourceFileName);
            var fullResultPath = Path.Combine(destinationFolder, pattern, fileName);
            return fullResultPath;
        }
    }
}