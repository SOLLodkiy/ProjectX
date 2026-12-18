namespace ADHDWindows.Setup
{
    /// <summary>Подробности ошибок установки: %TEMP%\ADHDWindows-setup.log.</summary>
    internal static class SetupLog
    {
        public static void Write(Exception error)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "ADHDWindows-setup.log"),
                    DateTime.Now.ToString("s") + " " + error + Environment.NewLine);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Журнал не должен мешать установке.
            }
        }
    }
}
