using System;
using System.IO;

namespace UsageBar.Core.Config
{
    public sealed class AppPaths
    {
        public string RootDir { get; private set; }
        public string CacheDir { get; private set; }
        public string HomeDir { get; private set; }

        public AppPaths(string rootDir = null, string cacheDir = null, string homeDir = null)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDir = Path.GetFullPath(rootDir ?? Path.Combine(localAppData, "UsageBar"));
            CacheDir = Path.GetFullPath(cacheDir ?? Path.Combine(RootDir, "cache"));
            HomeDir = Path.GetFullPath(homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        public string SettingsPath { get { return Path.Combine(RootDir, "settings.json"); } }
        public string UsageCachePath { get { return Path.Combine(CacheDir, "usage.json"); } }
        public string AgyPlanCachePath { get { return Path.Combine(CacheDir, "agy-plan"); } }
        public string ClaudeAppSignedOutMarker { get { return Path.Combine(CacheDir, "claude-app-signed-out"); } }
        public string AntigravityTempDir { get { return Path.Combine(CacheDir, "antigravity"); } }
        public string ClaudeSnapshotPath { get { return Path.Combine(HomeDir, ".cache", "claude-usage", "rate_limits.json"); } }

        public string TokenStatePath(string agent)
        {
            string fileName = string.Equals(agent, "Codex", StringComparison.OrdinalIgnoreCase)
                ? "Codex-tokens-v2"
                : agent + "-tokens-v1";
            return Path.Combine(CacheDir, fileName);
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(RootDir);
            Directory.CreateDirectory(CacheDir);
        }
    }
}
