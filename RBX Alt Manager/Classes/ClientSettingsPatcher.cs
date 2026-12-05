using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace RBX_Alt_Manager.Classes
{
    public static class ClientSettingsPatcher
    {
        private const string PlayerExecutableName = "RobloxPlayerBeta.exe";
        private const string PlayerProcessName = "RobloxPlayerBeta";

        private static readonly object PatchLock = new object();
        private static readonly HashSet<string> LoggedWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private struct RegistryCandidate
        {
            public readonly RegistryHive Hive;
            public readonly string SubKey;
            public readonly string ValueName;

            public RegistryCandidate(RegistryHive hive, string subKey, string valueName)
            {
                Hive = hive;
                SubKey = subKey;
                ValueName = valueName;
            }
        }

        private static readonly RegistryCandidate[] RegistryCandidates =
        {
            new RegistryCandidate(RegistryHive.LocalMachine, @"SOFTWARE\ROBLOX Corporation\Environments\roblox-player", "clientExe"),
            new RegistryCandidate(RegistryHive.CurrentUser, @"Software\Classes\roblox-player\DefaultIcon", ""),
            new RegistryCandidate(RegistryHive.CurrentUser, @"Software\Classes\roblox-player\shell\open\command", ""),
            new RegistryCandidate(RegistryHive.LocalMachine, @"SOFTWARE\Classes\roblox-player\DefaultIcon", ""),
            new RegistryCandidate(RegistryHive.LocalMachine, @"SOFTWARE\Classes\roblox-player\shell\open\command", ""),
            new RegistryCandidate(RegistryHive.ClassesRoot, @"roblox-player\DefaultIcon", ""),
            new RegistryCandidate(RegistryHive.ClassesRoot, @"roblox-player\shell\open\command", ""),
            new RegistryCandidate(RegistryHive.LocalMachine, @"SOFTWARE\Classes\roblox\DefaultIcon", ""),
            new RegistryCandidate(RegistryHive.CurrentUser, @"Software\Classes\roblox\DefaultIcon", ""),
            new RegistryCandidate(RegistryHive.ClassesRoot, @"roblox\DefaultIcon", "")
        };

        public static void PatchSettings(Account Account = null)
        {
            if (AccountManager.General == null)
                return;

            string customFile = AccountManager.General.Exists("CustomClientSettings")
                ? AccountManager.General.Get<string>("CustomClientSettings")
                : string.Empty;
            bool hasCustomSettings = !string.IsNullOrWhiteSpace(customFile) && File.Exists(customFile);
            bool unlockFps = AccountManager.General.Get<bool>("UnlockFPS");

            if (!hasCustomSettings && !unlockFps)
                return;

            lock (PatchLock)
            {
                DirectoryInfo versionFolder = ResolveVersionFolder();
                if (versionFolder == null)
                {
                    LogWarningOnce("missing-folder", "Can't patch ClientAppSettings, no valid Roblox version folder containing RobloxPlayerBeta.exe was found");
                    return;
                }

                string settingsDirPath = Path.Combine(versionFolder.FullName, "ClientSettings");
                string settingsFile = Path.Combine(settingsDirPath, "ClientAppSettings.json");

                try
                {
                    if (!Directory.Exists(settingsDirPath))
                        Directory.CreateDirectory(settingsDirPath);

                    if (hasCustomSettings)
                    {
                        File.Copy(customFile, settingsFile, true);
                    }
                    else if (unlockFps)
                    {
                        int targetFps = AccountManager.General.Exists("MaxFPSValue")
                            ? AccountManager.General.Get<int>("MaxFPSValue")
                            : 120;

                        if (Account?.Fields != null && Account.Fields.TryGetValue("MaxFPS", out string maxFpsField) && int.TryParse(maxFpsField, out int accountFps))
                            targetFps = accountFps;

                        if (targetFps <= 0)
                            targetFps = 240;

                        JObject settings = File.Exists(settingsFile) && File.ReadAllText(settingsFile).TryParseJson(out JObject existingSettings) && existingSettings != null
                            ? existingSettings
                            : new JObject();

                        settings["DFIntTaskSchedulerTargetFps"] = targetFps;
                        File.WriteAllText(settingsFile, settings.ToString(Formatting.None));
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    LogWarningOnce("access:" + versionFolder.FullName,
                        $"Can't write ClientAppSettings in '{settingsDirPath}' (access denied; run as administrator or ensure folder is writable): {ex.Message}");
                }
                catch (IOException ex)
                {
                    LogWarningOnce("io:" + versionFolder.FullName,
                        $"Can't write ClientAppSettings in '{settingsDirPath}': {ex.Message}");
                }
            }
        }

        private static void LogWarningOnce(string key, string message)
        {
            if (LoggedWarnings.Count < 32 && LoggedWarnings.Add(key))
                Program.Logger.Warn(message);
        }

        private static DirectoryInfo ResolveVersionFolder()
        {
            DirectoryInfo runningFolder = FindRunningProcessVersionFolder();
            if (runningFolder != null)
                return runningFolder;

            foreach (RegistryCandidate candidate in RegistryCandidates)
            {
                if (TryFindFromRegistryKey(candidate.Hive, candidate.SubKey, candidate.ValueName, out DirectoryInfo registryFolder))
                    return registryFolder;
            }

            return ScanKnownVersionsDirectories();
        }

        private static DirectoryInfo FindRunningProcessVersionFolder()
        {
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName(PlayerProcessName);
                foreach (Process process in processes)
                {
                    try
                    {
                        string exePath = process.MainModule?.FileName;
                        if (TryValidateVersionFolder(exePath, out DirectoryInfo folder))
                            return folder;
                    }
                    catch
                    {
                        // Process may run elevated or have already exited
                    }
                }
            }
            catch
            {
                // Ignore process enumeration failures
            }
            finally
            {
                if (processes != null)
                {
                    foreach (Process process in processes)
                    {
                        try { process.Dispose(); } catch { }
                    }
                }
            }

            return null;
        }

        private static bool TryFindFromRegistryKey(RegistryHive hive, string subKeyPath, string valueName, out DirectoryInfo versionFolder)
        {
            versionFolder = null;
            RegistryView[] views = Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                : new[] { RegistryView.Default };

            foreach (RegistryView view in views)
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey subKey = baseKey.OpenSubKey(subKeyPath))
                    {
                        object rawValue = subKey?.GetValue(valueName);
                        if (rawValue is string pathValue && TryValidateVersionFolder(pathValue, out versionFolder))
                            return true;
                    }
                }
                catch
                {
                    // Ignore inaccessible or malformed registry keys
                }
            }

            return false;
        }

        private static DirectoryInfo ScanKnownVersionsDirectories()
        {
            DirectoryInfo newestFolder = null;
            DateTime newestWriteTimeUtc = DateTime.MinValue;

            foreach (string versionsRoot in GetCandidateVersionsRoots())
            {
                if (!Directory.Exists(versionsRoot))
                    continue;

                try
                {
                    foreach (string subDir in Directory.EnumerateDirectories(versionsRoot))
                    {
                        if (!TryValidateVersionFolder(subDir, out DirectoryInfo candidate))
                            continue;

                        DateTime writeTimeUtc;
                        try
                        {
                            writeTimeUtc = File.GetLastWriteTimeUtc(Path.Combine(candidate.FullName, PlayerExecutableName));
                        }
                        catch
                        {
                            writeTimeUtc = DateTime.MinValue;
                        }

                        if (newestFolder == null || writeTimeUtc > newestWriteTimeUtc)
                        {
                            newestFolder = candidate;
                            newestWriteTimeUtc = writeTimeUtc;
                        }
                    }
                }
                catch
                {
                    // Ignore inaccessible version root directories
                }
            }

            return newestFolder;
        }

        private static IEnumerable<string> GetCandidateVersionsRoots()
        {
            HashSet<string> roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            AddVersionsRoot(roots, Environment.GetEnvironmentVariable("ProgramW6432"), "Roblox");
            AddVersionsRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox");
            AddVersionsRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox");

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            AddVersionsRoot(roots, localAppData, "Roblox");
            AddVersionsRoot(roots, localAppData, "Bloxstrap");
            AddVersionsRoot(roots, localAppData, "Fishstrap");

            return roots;
        }

        private static void AddVersionsRoot(HashSet<string> roots, string basePath, string productFolder)
        {
            if (string.IsNullOrWhiteSpace(basePath))
                return;

            try
            {
                roots.Add(Path.Combine(basePath, productFolder, "Versions"));
            }
            catch
            {
                // Ignore invalid environment path values
            }
        }

        private static bool TryValidateVersionFolder(string rawPath, out DirectoryInfo versionFolder)
        {
            versionFolder = null;
            string normalized = NormalizeExecutablePath(rawPath);
            if (string.IsNullOrEmpty(normalized))
                return false;

            try
            {
                string dirPath = Directory.Exists(normalized)
                    ? normalized
                    : Path.GetDirectoryName(normalized);

                if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath))
                    return false;

                if (!File.Exists(Path.Combine(dirPath, PlayerExecutableName)))
                    return false;

                versionFolder = new DirectoryInfo(dirPath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeExecutablePath(string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
                return null;

            string value = Environment.ExpandEnvironmentVariables(rawValue.Trim());

            if (value.StartsWith("\"", StringComparison.Ordinal))
            {
                int closingQuote = value.IndexOf('"', 1);
                value = closingQuote > 1
                    ? value.Substring(1, closingQuote - 1)
                    : value.Trim('"');
            }
            else
            {
                int exeIndex = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIndex >= 0)
                {
                    int endOfExe = exeIndex + 4;
                    if (endOfExe < value.Length && char.IsWhiteSpace(value[endOfExe]))
                        value = value.Substring(0, endOfExe);
                }
            }

            value = value.Trim().Trim('"');

            int commaIndex = value.LastIndexOf(',');
            if (commaIndex > 0)
            {
                string suffix = value.Substring(commaIndex + 1).Trim();
                if (int.TryParse(suffix, out _))
                    value = value.Substring(0, commaIndex).Trim();
            }

            value = value.Trim('"', ' ');
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
