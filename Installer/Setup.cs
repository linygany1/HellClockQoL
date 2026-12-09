using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HellClockQoLSetup
{
    /// <summary>Install/uninstall logic, independent of the UI.</summary>
    internal static class Setup
    {
        public const string GameExe = "Hell Clock.exe";
        public const string PluginPath = @"BepInEx\plugins\HellClockQoL.dll";
        // Written when this installer put BepInEx into the game folder, so uninstall knows it may remove it.
        public const string Marker = @"BepInEx\HellClockQoL.installed-bepinex";
        public const string CorlibsLine = @"dll_search_path_override = BepInEx\corlibs";

        static readonly string[] BepInExRootFiles = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt" };

        public static bool Ru => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        public static string T(string ru, string en) => Ru ? ru : en;

        public static bool IsGameDir(string dir) =>
            !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, GameExe));

        public static bool IsInstalled(string dir) => IsGameDir(dir) && File.Exists(Path.Combine(dir, PluginPath));

        public static bool GameRunning() =>
            Process.GetProcessesByName("Hell Clock").Length > 0;

        /// <summary>Finds the game through Steam's registry entry and library list.</summary>
        public static string FindGame()
        {
            var roots = new List<string>();
            void AddRoot(string p) { if (!string.IsNullOrEmpty(p)) roots.Add(p.Replace('/', '\\')); }
            try { AddRoot(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string); } catch { }
            try { AddRoot(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string); } catch { }
            try { AddRoot(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string); } catch { }

            var libraries = new List<string>();
            foreach (string root in roots)
            {
                libraries.Add(root);
                try
                {
                    string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch { }
            }
            foreach (string lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string dir = Path.Combine(lib, "steamapps", "common", "Hell Clock");
                if (IsGameDir(dir)) return dir;
            }
            return null;
        }

        static ZipArchive OpenPackage()
        {
            Stream s = typeof(Setup).Assembly.GetManifestResourceStream("package.zip")
                ?? throw new InvalidOperationException("package.zip resource missing");
            return new ZipArchive(s, ZipArchiveMode.Read);
        }

        public static void Install(string dir, Action<string> log)
        {
            bool hadBepInEx = File.Exists(Path.Combine(dir, @"BepInEx\core\BepInEx.dll"))
                              && File.Exists(Path.Combine(dir, "winhttp.dll"));
            bool ownsBepInEx = !hadBepInEx || File.Exists(Path.Combine(dir, Marker));
            log(hadBepInEx
                ? T("BepInEx уже установлен — добавляю только мод и corlibs.", "BepInEx is already installed: adding only the mod and corlibs.")
                : T("Устанавливаю BepInEx 5.4.23.6.", "Installing BepInEx 5.4.23.6."));

            int written = 0;
            using (ZipArchive zip = OpenPackage())
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/")) continue;
                    string rel = e.FullName.Replace('/', '\\');
                    bool bepinexFile = rel.StartsWith(@"BepInEx\core\", StringComparison.OrdinalIgnoreCase)
                                       || BepInExRootFiles.Contains(rel, StringComparer.OrdinalIgnoreCase);
                    if (hadBepInEx && bepinexFile) continue;   // never replace someone else's BepInEx
                    string target = Path.Combine(dir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                    written++;
                }
            }
            log(T($"Записано файлов: {written}.", $"Files written: {written}."));

            PatchDoorstop(Path.Combine(dir, "doorstop_config.ini"), log);
            Directory.CreateDirectory(Path.Combine(dir, @"BepInEx\plugins"));
            if (ownsBepInEx) File.WriteAllText(Path.Combine(dir, Marker), "BepInEx was installed by HellClockQoL-Setup.exe\r\n");
        }

        /// <summary>Points doorstop at BepInEx\corlibs: the game's own mscorlib is stripped and BepInEx cannot run on it.</summary>
        static void PatchDoorstop(string ini, Action<string> log)
        {
            var lines = File.Exists(ini) ? File.ReadAllLines(ini).ToList() : new List<string>();
            int idx = lines.FindIndex(l => l.TrimStart().StartsWith("dll_search_path_override", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                if (lines[idx].Trim() == CorlibsLine) return;
                lines[idx] = CorlibsLine;
            }
            else
            {
                int section = lines.FindIndex(l => l.Trim().Equals("[UnityMono]", StringComparison.OrdinalIgnoreCase));
                if (section < 0) { lines.Add("[UnityMono]"); section = lines.Count - 1; }
                lines.Insert(section + 1, CorlibsLine);
            }
            File.WriteAllLines(ini, lines, new UTF8Encoding(false));
            log(T("doorstop_config.ini: включены corlibs.", "doorstop_config.ini: corlibs enabled."));
        }

        public static void Uninstall(string dir, Action<string> log)
        {
            string plugin = Path.Combine(dir, PluginPath);
            if (File.Exists(plugin)) File.Delete(plugin);
            log(T("Мод удалён.", "Mod removed."));

            string plugins = Path.Combine(dir, @"BepInEx\plugins");
            bool otherMods = Directory.Exists(plugins) && Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories).Any();
            bool ownsBepInEx = File.Exists(Path.Combine(dir, Marker));
            if (!ownsBepInEx || otherMods)
            {
                log(ownsBepInEx
                    ? T("BepInEx оставлен: в plugins есть другие моды.", "BepInEx kept: there are other mods in plugins.")
                    : T("BepInEx оставлен: он был установлен не этим установщиком.", "BepInEx kept: it was not installed by this setup."));
                return;
            }
            foreach (string f in BepInExRootFiles)
            {
                string p = Path.Combine(dir, f);
                if (File.Exists(p)) File.Delete(p);
            }
            Directory.Delete(Path.Combine(dir, "BepInEx"), true);
            log(T("BepInEx удалён, игра в исходном состоянии.", "BepInEx removed, the game is back to its original state."));
        }
    }
}
