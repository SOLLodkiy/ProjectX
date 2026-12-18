namespace ADHDWindows.Modules.Locks.Sites
{
    /// <summary>
    /// Разделы реестра пользователя, где браузеры ищут мост. Файл подключён и к установщику: при удалении он стирает эти записи.
    /// </summary>
    public static class NativeHostKeys
    {
        public const string Name = "com.adhdwindows.bridge";

        public const string Firefox = @"Software\Mozilla\NativeMessagingHosts";

        public static readonly string[] Chromium =
        {
            @"Software\Google\Chrome\NativeMessagingHosts",
            @"Software\Chromium\NativeMessagingHosts",
            @"Software\Microsoft\Edge\NativeMessagingHosts",
            @"Software\Yandex\YandexBrowser\NativeMessagingHosts",
        };
    }
}
