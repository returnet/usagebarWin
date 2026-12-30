using System;
using System.IO;
using Microsoft.Win32;

namespace UsageBar.Core.Config
{
    public static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "UsageBar";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    string value = key.GetValue(ValueName) as string;
                    return !string.IsNullOrWhiteSpace(value);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetEnabled(bool enabled, string exePath)
        {
            try
            {
                // CreateSubKey opens the key when it already exists.
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null) return false;
                    if (enabled) key.SetValue(ValueName, "\"" + Path.GetFullPath(exePath) + "\"");
                    else key.DeleteValue(ValueName, false);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
