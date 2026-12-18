namespace ADHDWindows.Setup.Engine
{
    /// <summary>Ошибка с текстом для пользователя.</summary>
    public sealed class SetupException : Exception
    {
        public SetupException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }
    }
}
