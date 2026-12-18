using System.Text;

namespace ADHDWindows.Setup.Engine
{
    /// <summary>
    /// Список файлов, которые положил установщик. Удаление трогает только их: в папке программы могут лежать
    /// модули и другие файлы пользователя.
    /// </summary>
    public static class FileList
    {
        public const string Name = "installed-files.txt";

        public static bool Exists(string dir) => File.Exists(Path.Combine(dir, Name));

        public static List<string> Read(string dir)
        {
            var path = Path.Combine(dir, Name);
            return File.Exists(path)
                ? File.ReadAllLines(path, Encoding.UTF8).Where(line => line.Length > 0 && IsInside(dir, line)).ToList()
                : new List<string>();
        }

        public static void Write(string dir, IEnumerable<string> files) =>
            File.WriteAllLines(Path.Combine(dir, Name), files.OrderBy(file => file, StringComparer.OrdinalIgnoreCase), Encoding.UTF8);

        /// <summary>Относительный путь не выходит из папки программы.</summary>
        public static bool IsInside(string dir, string relative)
        {
            try
            {
                return !Path.IsPathRooted(relative)
                    && Path.GetFullPath(Path.Combine(dir, relative)).StartsWith(WithSlash(dir), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException || exception is PathTooLongException)
            {
                return false;
            }
        }

        public static string WithSlash(string dir) =>
            Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        public static bool SameDir(string first, string second) =>
            string.Equals(WithSlash(first), WithSlash(second), StringComparison.OrdinalIgnoreCase);
    }
}
