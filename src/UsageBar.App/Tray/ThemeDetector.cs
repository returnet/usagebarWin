using System;
using Microsoft.Win32;

namespace UsageBar.App.Tray
{
    public static class ThemeDetector
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static bool IsAppsDarkTheme()
        {
            return IsRegistryThemeDark("AppsUseLightTheme");
        }

        public static bool IsTaskbarDarkTheme()
        {
            return IsRegistryThemeDark("SystemUsesLightTheme");
        }

        private static bool IsRegistryThemeDark(string valueName)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(valueName);
                    if (val is int)
                    {
                        return ((int)val) == 0;
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
