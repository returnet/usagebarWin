using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace UsageBar.Core.SystemUtil
{
    public sealed class ResolvedCommand
    {
        public string ExecutablePath;
        public bool IsBundledApp;
    }

    public interface IToolDiscovery
    {
        string FindCli(string name);
        string FindAppBinary(string name);
        string FindClaudeHistoryPath();
        bool HasClaudeDesktopApp();
        ResolvedCommand ResolveCommand(string name);
    }

    public sealed class WindowsToolDiscovery : IToolDiscovery
    {
        private readonly string _localAppData;
        private readonly string _appData;
        private readonly string _userProfile;
        private readonly string _programFiles;
        private readonly string[] _extraSearchDirs;
        private readonly bool _readRegistryPath;

        private static readonly HashSet<string> CodexHelperNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "codex-command-runner.exe",
            "codex-windows-sandbox-setup.exe",
            "codex-code-mode-host.exe",
            "codex-exec-server.exe"
        };

        public WindowsToolDiscovery()
            : this(
                FirstNonEmpty(Environment.GetEnvironmentVariable("LOCALAPPDATA"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                FirstNonEmpty(Environment.GetEnvironmentVariable("APPDATA"), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
                FirstNonEmpty(Environment.GetEnvironmentVariable("USERPROFILE"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                FirstNonEmpty(Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                null,
                true)
        {
        }

        private static string FirstNonEmpty(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(a) ? a : (b ?? "");
        }

        public WindowsToolDiscovery(
            string localAppData,
            string appData,
            string userProfile,
            string programFiles,
            string[] extraSearchDirs,
            bool readRegistryPath)
        {
            _localAppData = localAppData ?? "";
            _appData = appData ?? "";
            _userProfile = userProfile ?? "";
            _programFiles = programFiles ?? "";
            _extraSearchDirs = extraSearchDirs;
            _readRegistryPath = readRegistryPath;
        }

        public string FindCli(string name)
        {
            string low = (name ?? "").ToLowerInvariant();
            List<string> dirs = BuildSearchDirs();

            // 1. Standard PATH / WinGet Links / .local/bin / npm global
            for (int i = 0; i < dirs.Count; i++)
            {
                string found = FindExecutableInDir(dirs[i], low);
                if (found != null) return found;
            }

            // 2. Direct WinGet package folders (important when Links alias is absent, e.g. OpenAI.Codex)
            if (low == "claude")
            {
                return FindInWinGetPackages("Anthropic.ClaudeCode*", d => ExistingFile(d, "claude.exe"))
                    ?? ExistingFile(_userProfile, ".local", "bin", "claude.exe") ?? "";
            }
            if (low == "codex")
            {
                return FindInWinGetPackages("OpenAI.Codex*", FindCodexTargetExe) ?? "";
            }
            if (low == "agy")
            {
                return FindInWinGetPackages("Google.AntigravityCLI*", d => ExistingFile(d, "agy.exe"))
                    ?? ExistingFile(_userProfile, ".gemini", "antigravity-cli", "bin", "agy.exe") ?? "";
            }
            return "";
        }

        public string FindAppBinary(string name)
        {
            string low = (name ?? "").ToLowerInvariant();
            if (low == "claude")
            {
                return FindNewestClaudeBundledCli();
            }
            if (low == "codex")
            {
                return FindBundledCodexCli();
            }
            if (low == "agy")
            {
                string[] candidates = new[]
                {
                    Path.Combine(_localAppData, "Programs", "Antigravity", "resources", "bin", "language_server.exe"),
                    Path.Combine(_programFiles, "Antigravity", "resources", "bin", "language_server.exe"),
                    Path.Combine(_localAppData, "Antigravity", "resources", "bin", "language_server.exe")
                };
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (SafeFileExists(candidates[i])) return candidates[i];
                }
            }
            return "";
        }

        public string FindClaudeHistoryPath()
        {
            List<string> candidates = new List<string>();
            foreach (string root in GetClaudeDataRoots())
            {
                candidates.Add(Path.Combine(root, "plan-usage-history.json"));
            }
            return NewestFile(candidates);
        }

        public bool HasClaudeDesktopApp()
        {
            string[] candidates = new[]
            {
                Path.Combine(_localAppData, "AnthropicClaude", "claude.exe"),
                Path.Combine(_localAppData, "Programs", "Claude", "Claude.exe"),
                Path.Combine(_localAppData, "Microsoft", "WindowsApps", "claude-desktop.exe")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (SafeFileExists(candidates[i])) return true;
            }
            return SafeGetDirectories(Path.Combine(_localAppData, "Packages"), "Claude_*").Length > 0;
        }

        public ResolvedCommand ResolveCommand(string name)
        {
            string cli = FindCli(name);
            if (!string.IsNullOrEmpty(cli))
            {
                ResolvedCommand r = new ResolvedCommand();
                r.ExecutablePath = cli;
                r.IsBundledApp = false;
                return r;
            }
            string appBin = FindAppBinary(name);
            if (!string.IsNullOrEmpty(appBin))
            {
                ResolvedCommand r = new ResolvedCommand();
                r.ExecutablePath = appBin;
                r.IsBundledApp = true;
                return r;
            }
            return null;
        }

        private List<string> BuildSearchDirs()
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addDir = d =>
            {
                if (string.IsNullOrWhiteSpace(d)) return;
                string trimmed = d.Trim().Trim('"');
                if (trimmed.Length == 0) return;
                if (seen.Add(trimmed)) result.Add(trimmed);
            };

            if (_extraSearchDirs != null)
            {
                for (int i = 0; i < _extraSearchDirs.Length; i++) addDir(_extraSearchDirs[i]);
            }

            if (_readRegistryPath)
            {
                addDir(Path.Combine(_localAppData, "Microsoft", "WinGet", "Links"));
                addDir(Path.Combine(_userProfile, ".local", "bin"));
                addDir(Path.Combine(_appData, "npm"));

                string procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                AddPathEntries(procPath, addDir);

                try
                {
                    using (RegistryKey userKey = Registry.CurrentUser.OpenSubKey("Environment", false))
                    {
                        if (userKey != null)
                        {
                            AddPathEntries(userKey.GetValue("Path") as string, addDir);
                        }
                    }
                }
                catch { }

                try
                {
                    using (RegistryKey sysKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false))
                    {
                        if (sysKey != null)
                        {
                            AddPathEntries(sysKey.GetValue("Path") as string, addDir);
                        }
                    }
                }
                catch { }
            }

            return result;
        }

        private static void AddPathEntries(string pathValue, Action<string> addDir)
        {
            if (string.IsNullOrEmpty(pathValue)) return;
            string[] parts = pathValue.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                addDir(parts[i]);
            }
        }

        private static string FindExecutableInDir(string dir, string lowName)
        {
            if (!SafeDirExists(dir)) return null;

            string exe = Path.Combine(dir, lowName + ".exe");
            if (SafeFileExists(exe)) return exe;

            if (lowName == "codex")
            {
                string codexMatch = FindCodexTargetExe(dir);
                if (codexMatch != null) return codexMatch;
            }

            string cmd = Path.Combine(dir, lowName + ".cmd");
            if (SafeFileExists(cmd)) return cmd;

            return null;
        }

        // Looks in each matching package folder, then in its direct subfolders.
        private string FindInWinGetPackages(string dirPattern, Func<string, string> findIn)
        {
            string packagesRoot = Path.Combine(_localAppData, "Microsoft", "WinGet", "Packages");
            foreach (string pkgDir in SafeGetDirectories(packagesRoot, dirPattern))
            {
                string found = findIn(pkgDir);
                if (found != null) return found;
                foreach (string subDir in SafeGetDirectories(pkgDir, "*"))
                {
                    found = findIn(subDir);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static string ExistingFile(params string[] parts)
        {
            string path = Path.Combine(parts);
            return SafeFileExists(path) ? path : null;
        }

        private static string NewestFile(IEnumerable<string> candidates)
        {
            string bestPath = "";
            DateTime bestTime = DateTime.MinValue;
            foreach (string path in candidates)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        DateTime mtime = File.GetLastWriteTimeUtc(path);
                        if (mtime > bestTime)
                        {
                            bestTime = mtime;
                            bestPath = path;
                        }
                    }
                }
                catch { }
            }
            return bestPath;
        }

        public static string FindCodexTargetExe(string dir)
        {
            string direct = Path.Combine(dir, "codex.exe");
            if (SafeFileExists(direct)) return direct;

            string[] files = SafeGetFiles(dir, "codex-*.exe");
            for (int i = 0; i < files.Length; i++)
            {
                string fileName = Path.GetFileName(files[i]);
                if (CodexHelperNames.Contains(fileName)) continue;
                if (fileName.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return files[i];
                }
            }
            return null;
        }

        private List<string> GetClaudeDataRoots()
        {
            List<string> roots = new List<string>();
            roots.Add(Path.Combine(_appData, "Claude"));
            string[] storePkgs = SafeGetDirectories(Path.Combine(_localAppData, "Packages"), "Claude_*");
            for (int i = 0; i < storePkgs.Length; i++)
            {
                roots.Add(Path.Combine(storePkgs[i], "LocalCache", "Roaming", "Claude"));
            }
            return roots;
        }

        private string FindNewestClaudeBundledCli()
        {
            List<string> candidates = new List<string>();
            foreach (string root in GetClaudeDataRoots())
            {
                foreach (string version in SafeGetDirectories(Path.Combine(root, "claude-code"), "*"))
                {
                    candidates.Add(Path.Combine(version, "claude.exe"));
                    foreach (string subDir in SafeGetDirectories(version, "*"))
                    {
                        candidates.Add(Path.Combine(subDir, "claude.exe"));
                    }
                }
            }
            return NewestFile(candidates);
        }

        private string FindBundledCodexCli()
        {
            string[] directDirs = new[]
            {
                Path.Combine(_localAppData, "Programs", "ChatGPT", "resources", "codex-cli", "bin"),
                Path.Combine(_localAppData, "Programs", "Codex", "resources")
            };
            for (int i = 0; i < directDirs.Length; i++)
            {
                string found = FindCodexTargetExe(directDirs[i]);
                if (found != null) return found;
            }

            string pkgsRoot = Path.Combine(_localAppData, "Packages");
            string[] patterns = new[] { "OpenAI.Codex_*", "OpenAI.ChatGPT_*" };
            for (int p = 0; p < patterns.Length; p++)
            {
                string[] dirs = SafeGetDirectories(pkgsRoot, patterns[p]);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string[] subCandidates = new[]
                    {
                        Path.Combine(dirs[i], "LocalCache", "Local"),
                        Path.Combine(dirs[i], "LocalCache", "Roaming"),
                        Path.Combine(dirs[i], "LocalCache")
                    };
                    for (int s = 0; s < subCandidates.Length; s++)
                    {
                        string f = SearchCodexShallow(subCandidates[s], 0, 3);
                        if (f != null) return f;
                    }
                }
            }
            return "";
        }

        private static string SearchCodexShallow(string dir, int depth, int maxDepth)
        {
            if (depth > maxDepth || !SafeDirExists(dir)) return null;
            string hit = FindCodexTargetExe(dir);
            if (hit != null) return hit;
            if (depth == maxDepth) return null;
            string[] subDirs = SafeGetDirectories(dir, "*");
            for (int i = 0; i < subDirs.Length; i++)
            {
                string subHit = SearchCodexShallow(subDirs[i], depth + 1, maxDepth);
                if (subHit != null) return subHit;
            }
            return null;
        }

        private static bool SafeFileExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
            catch { return false; }
        }

        private static bool SafeDirExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && Directory.Exists(path); }
            catch { return false; }
        }

        private static string[] SafeGetDirectories(string path, string pattern)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return new string[0];
                return Directory.GetDirectories(path, pattern);
            }
            catch
            {
                return new string[0];
            }
        }

        private static string[] SafeGetFiles(string path, string pattern)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return new string[0];
                return Directory.GetFiles(path, pattern);
            }
            catch
            {
                return new string[0];
            }
        }
    }
}
