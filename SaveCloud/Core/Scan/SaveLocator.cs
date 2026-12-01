using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SaveCloud.Core.Scan
{
    /// <summary>A save folder SaveCloud worked out by itself for a game.</summary>
    public class AutoRule
    {
        public string Game { get; set; }
        /// <summary>Portable folder template, e.g. "&lt;winLocalAppDataLow&gt;/Studio/Game".</summary>
        public string Pattern { get; set; }
        /// <summary>Why this folder: "Unity save folder", "folder named after the game in Documents", ...</summary>
        public string Reason { get; set; }
        /// <summary>The game's install folder on this PC, when known.</summary>
        public string InstallPath { get; set; }
        /// <summary>The folder on this PC, when it exists.</summary>
        public string Folder { get; set; }
        /// <summary>False for engine save folders the game creates the first time it saves.</summary>
        public bool Exists { get; set; }
    }

    /// <summary>
    /// Works out where an installed game keeps its saves without asking the user, from what the game is built with
    /// and what it's called:
    /// <list type="bullet">
    /// <item>Unity: %UserProfile%\AppData\LocalLow\&lt;company&gt;\&lt;product&gt; (both read from the game's app.info)</item>
    /// <item>Unreal: %LocalAppData%\&lt;project&gt;\Saved\SaveGames (project = the folder holding Content\Paks)</item>
    /// <item>RPG Maker, Ren'Py: the save folder inside the game folder</item>
    /// <item>Godot, GameMaker and everything else: a folder named after the game (or its exe) in Documents,
    ///       My Games, Saved Games or AppData, directly or under a publisher folder</item>
    /// <item>a save-named folder inside the install folder ("saves", "SaveGames", ...)</item>
    /// <item>Steam emulator save folders, by the Steam app id the game ships with</item>
    /// </list>
    /// </summary>
    public class SaveLocator
    {
        private readonly PathEnvironment _env;
        private readonly PathTemplate _paths;
        private Dictionary<string, List<(string folder, string where)>> _byName;

        /// <summary>Files never worth syncing in a whole-folder rule: logs, caches, crash dumps.</summary>
        private static readonly Regex NoiseFile = new Regex(@"\.(log|tmp|dmp|mdmp|bak~|lock)$|^(player(-prev)?\.log|output_log\.txt|desktop\.ini|thumbs\.db)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HashSet<string> NoiseDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Logs", "Log", "Crashes", "CrashDumps", "CrashReports", "Cache", "Caches", "ShaderCache", "ShaderCaches",
            "GPUCache", "Code Cache", "webcache", "Analytics", "Unity", "Temp", "tmp", "Screenshots", "Movies",
        };

        public SaveLocator(PathEnvironment env, PathTemplate paths)
        {
            _env = env;
            _paths = paths;
        }

        /// <summary>True for a template ("&lt;winAppData&gt;/Game/Logs/x.log") that is a log, cache or dump.</summary>
        public static bool IsNoise(string template)
        {
            var segs = template.Split('/');
            if (segs.Length == 0) return false;
            if (NoiseFile.IsMatch(segs[segs.Length - 1])) return true;
            for (int i = 1; i < segs.Length - 1; i++)
                if (NoiseDirs.Contains(segs[i])) return true;
            return false;
        }

        /// <summary>
        /// Whether a folder rule from the server (another PC's automatic or hand-picked folder) is safe to adopt on
        /// this PC without asking: an ordinary per-user save location, never somewhere Windows runs things from.
        /// </summary>
        public static bool IsSafeSharedRule(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return false;
            var segs = pattern.Split('/');
            if (segs.Length < 2 || segs.Any(s => s.Length == 0 || s == "." || s == ".." || s.IndexOf(':') >= 0 || s.IndexOf('\\') >= 0))
                return false;
            string second = segs[1];
            if (second.StartsWith("<") || second == "*" || second == "**") return false;
            var blocked = new[] { "Microsoft", "Packages", "Programs", "Temp", "Desktop", "Start Menu", "Startup" };
            if (segs.Skip(1).Any(s => blocked.Contains(s, StringComparer.OrdinalIgnoreCase))) return false;
            switch (segs[0].ToLowerInvariant())
            {
                case "<winappdata>":
                case "<winlocalappdata>":
                case "<winlocalappdatalow>":
                case "<windocuments>":
                case "<base>":
                    return true;
                case "<home>":
                    return second.Equals("Saved Games", StringComparison.OrdinalIgnoreCase) || second.Equals("Documents", StringComparison.OrdinalIgnoreCase);
                case "<winpublic>":
                    return second.Equals("Documents", StringComparison.OrdinalIgnoreCase);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Save folders for one installed game. With <paramref name="includeExpected"/>, engine save folders that don't
        /// exist yet are included too (they appear the first time the game saves).
        /// </summary>
        public List<AutoRule> Locate(string game, string installPath, IEnumerable<string> names, long? steamId, bool includeExpected)
        {
            var rules = new List<AutoRule>();
            var nameList = (names ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

            void Add(string pattern, string folder, string reason)
            {
                if (pattern == null || rules.Any(r => r.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase))) return;
                bool exists = folder != null && Directory.Exists(folder);
                if (!exists && !includeExpected) return;
                rules.Add(new AutoRule { Game = game, Pattern = pattern, Reason = reason, InstallPath = installPath, Folder = exists ? folder : null, Exists = exists });
            }

            string[] subdirs = new string[0], files = new string[0];
            if (!string.IsNullOrEmpty(installPath))
            {
                try
                {
                    subdirs = Directory.GetDirectories(installPath);
                    files = Directory.GetFiles(installPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { }
            }
            var dirNames = new HashSet<string>(subdirs.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var fileNames = new HashSet<string>(files.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);

            // Unity: Application.persistentDataPath = LocalLow\<company>\<product>.
            foreach (var data in subdirs.Where(d => d.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    string info = Path.Combine(data, "app.info");
                    if (!File.Exists(info)) continue;
                    var lines = File.ReadAllLines(info);
                    if (lines.Length < 2) continue;
                    string company = lines[0].Trim(), product = lines[1].Trim();
                    if (!IsSegment(company) || !IsSegment(product)) continue;
                    nameList.Add(product);
                    Add(Token("winLocalAppDataLow", company, product), Under("winLocalAppDataLow", company, product), "Unity save folder");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }

            // Unreal: <project>\Content\Paks next to Engine\. Saves in %LocalAppData%\<project>\Saved\SaveGames.
            if (dirNames.Contains("Engine"))
                foreach (var sub in subdirs)
                {
                    string project = Path.GetFileName(sub);
                    if (project.Equals("Engine", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(Path.Combine(sub, "Content", "Paks"))) continue;
                    if (!IsSegment(project)) continue;
                    nameList.Add(project);
                    Add(Token("winLocalAppData", project, "Saved", "SaveGames"), Under("winLocalAppData", project, "Saved", "SaveGames"), "Unreal Engine save folder");
                    Add($"<base>/{project}/Saved/SaveGames", Path.Combine(sub, "Saved", "SaveGames"), "Unreal Engine save folder (portable)");
                    string myGames = Under("winDocuments", "My Games", project, "Saved", "SaveGames");
                    if (myGames != null && Directory.Exists(myGames))
                        Add(Token("winDocuments", "My Games", project, "Saved", "SaveGames"), myGames, "Unreal Engine save folder");
                }

            // RPG Maker MV (www\save), MZ (save\), VX Ace / VX / XP (SaveNN.rvdata2 / .rvdata / .rxdata in the game folder).
            if (installPath != null)
            {
                if (dirNames.Contains("www") && Directory.Exists(Path.Combine(installPath, "www", "data")))
                    Add("<base>/www/save", Path.Combine(installPath, "www", "save"), "RPG Maker MV save folder");
                else if (dirNames.Contains("js") && dirNames.Contains("data") && File.Exists(Path.Combine(installPath, "js", "rmmz_core.js")))
                    Add("<base>/save", Path.Combine(installPath, "save"), "RPG Maker MZ save folder");
                else if (fileNames.Contains("Game.rgss3a") || fileNames.Contains("Game.rgss2a") || fileNames.Contains("Game.rgssad"))
                {
                    string ext = fileNames.Contains("Game.rgss3a") ? "rvdata2" : fileNames.Contains("Game.rgss2a") ? "rvdata" : "rxdata";
                    AddGlob($"<base>/Save*.{ext}", installPath, "RPG Maker save files");
                }

                // Ren'Py: game\saves (also mirrored to %AppData%\RenPy\<name>, found by name below).
                if (dirNames.Contains("renpy") && dirNames.Contains("game"))
                    Add("<base>/game/saves", Path.Combine(installPath, "game", "saves"), "Ren'Py save folder");

                // Godot and GameMaker name their data folder after the project, which is usually the exe or .pck name.
                foreach (var f in fileNames.Where(f => f.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                {
                    string stem = Path.GetFileNameWithoutExtension(f);
                    if (!IsHelperExe(stem)) nameList.Add(stem);
                }
            }

            void AddGlob(string pattern, string dir, string reason)
            {
                bool exists = Directory.Exists(dir) && Directory.EnumerateFiles(dir, pattern.Substring(pattern.LastIndexOf('/') + 1)).Any();
                if (!exists && !includeExpected) return;
                if (rules.Any(r => r.Pattern == pattern)) return;
                rules.Add(new AutoRule { Game = game, Pattern = pattern, Reason = reason, InstallPath = installPath, Folder = null, Exists = exists });
            }

            // Steam emulators keep Steam Cloud files under the app id.
            if (steamId.HasValue)
                foreach (var (token, parts) in EmulatorRoots)
                {
                    var segs = parts.Concat(new[] { steamId.Value.ToString() }).ToArray();
                    string dir = Under(token, segs);
                    if (dir == null || !Directory.Exists(dir)) continue;
                    var remote = Path.Combine(dir, "remote");
                    if (Directory.Exists(remote)) Add(Token(token, segs.Concat(new[] { "remote" }).ToArray()), remote, "Steam emulator save folder");
                    else Add(Token(token, segs), dir, "Steam emulator save folder");
                }

            // A folder named after the game in the usual save places.
            foreach (var (folder, where) in FindByName(nameList))
            {
                string target = folder;
                var unreal = Path.Combine(folder, "Saved", "SaveGames");
                if (Directory.Exists(unreal)) target = unreal;
                else
                {
                    var saveSub = SaveSuggester.SaveSubfolder(folder);
                    if (saveSub != null) target = saveSub;
                    else if (!HasFiles(folder) || LooksLikeProgram(folder)) continue;
                    // AppData folders hold all kinds of app data; there, require something save-like.
                    else if (where.StartsWith("AppData", StringComparison.Ordinal) && !where.EndsWith("LocalLow", StringComparison.Ordinal)
                             && !SaveSuggester.LooksLikeSaves(folder, 3)) continue;
                }
                string template = _paths.ToTemplate(target);
                if (!template.StartsWith("<", StringComparison.Ordinal)) continue;
                Add(template, target, "folder named after the game in " + where);
            }

            // A save-named folder inside the game folder ("saves", "SaveGames", "UserData\Saves", ...).
            if (installPath != null)
            {
                var inside = SaveSuggester.FindSaveDir(installPath, 3);
                if (inside != null && HasFiles(inside))
                {
                    string rel = inside.Substring(installPath.TrimEnd('\\', '/').Length).Trim('\\', '/').Replace('\\', '/');
                    if (rel.Length > 0) Add("<base>/" + rel, inside, "save folder inside the game folder");
                }
            }
            return rules;
        }

        private static readonly (string token, string[] parts)[] EmulatorRoots =
        {
            ("winAppData", new[] { "Goldberg SteamEmu Saves" }),
            ("winAppData", new[] { "GSE Saves" }),
            ("winAppData", new[] { "Steam", "CODEX" }),
            ("winAppData", new[] { "EMPRESS" }),
            ("winPublic", new[] { "Documents", "Steam", "CODEX" }),
            ("winPublic", new[] { "Documents", "Steam", "RUNE" }),
            ("winPublic", new[] { "Documents", "EMPRESS" }),
            ("winPublic", new[] { "Documents", "OnlineFix" }),
            ("winLocalAppData", new[] { "SKIDROW" }),
        };

        /// <summary>Folders whose name matches one of the game's names, directly in a save place or one level down (publisher\game).</summary>
        private IEnumerable<(string folder, string where)> FindByName(List<string> names)
        {
            BuildIndex();
            var seen = new HashSet<string>(_env.Comparer);
            foreach (var n in names.Concat(names.Select(GameFolderFinder.Clean)))
            {
                string key = GameScanner.NormalizeName(n);
                if (key.Length < 4 || GenericNames.Contains(key) || SaveSuggester.NotGames.Contains(n)) continue;
                if (!_byName.TryGetValue(key, out var hits)) continue;
                foreach (var h in hits)
                    if (seen.Add(h.folder)) yield return h;
            }
        }

        /// <summary>Exe and folder names too generic to identify a game's folder.</summary>
        private static readonly HashSet<string> GenericNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "game", "games", "play", "start", "launcher", "launch", "data", "save", "saves", "config", "settings", "user",
            "users", "client", "main", "app", "application", "program", "bin", "win64", "win32", "x64", "release", "shipping",
        };

        private void BuildIndex()
        {
            if (_byName != null) return;
            _byName = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
            var roots = new List<(string dir, string where, bool publishers)>
            {
                (Under("winDocuments"), "Documents", true),
                (Under("winDocuments", "My Games"), "My Games", true),
                (Under("home", "Saved Games"), "Saved Games", true),
                (Under("winAppData"), "AppData\\Roaming", true),
                (Under("winLocalAppData"), "AppData\\Local", true),
                (Under("winLocalAppDataLow"), "AppData\\LocalLow", true),
                (Under("winAppData", "RenPy"), "AppData\\Roaming\\RenPy", false),
                (Under("winAppData", "Godot", "app_userdata"), "AppData\\Roaming\\Godot", false),
            };
            foreach (var (dir, where, publishers) in roots)
            {
                if (dir == null) continue;
                foreach (var d in SaveSuggester.Dirs(dir))
                {
                    string name = Path.GetFileName(d);
                    if (SaveSuggester.NotGames.Contains(name) || name.Equals("My Games", StringComparison.OrdinalIgnoreCase)) continue;
                    Index(name, d, where);
                    if (!publishers) continue;
                    int n = 0;
                    foreach (var g in SaveSuggester.Dirs(d))
                    {
                        if (++n > 60) break;
                        Index(Path.GetFileName(g), g, where);
                    }
                }
            }
        }

        private void Index(string name, string folder, string where)
        {
            string key = GameScanner.NormalizeName(name);
            if (key.Length < 4) return;
            if (!_byName.TryGetValue(key, out var list)) _byName[key] = list = new List<(string, string)>();
            list.Add((folder, where));
        }

        private string Under(string token, params string[] parts)
        {
            if (!_env.Folders.TryGetValue(token, out var root) || string.IsNullOrEmpty(root)) return null;
            return parts.Length == 0 ? root : Path.Combine(new[] { root }.Concat(parts).ToArray());
        }

        private static string Token(string token, params string[] parts) => "<" + token + ">/" + string.Join("/", parts);

        private static bool IsSegment(string s)
            => !string.IsNullOrWhiteSpace(s) && s != "." && s != ".." && s.Length <= 120
               && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && s.IndexOfAny(new[] { '<', '>', ':', '/', '\\', '*', '?' }) < 0;

        private static bool IsHelperExe(string stem)
            => Regex.IsMatch(stem, @"^(unins\d*|setup|launcher|crashpad_handler|UnityCrashHandler(32|64)?|CrashReport.*|.*redist.*|vc_?redist.*|dxsetup|ue4prereqsetup.*|notification_helper)$",
                             RegexOptions.IgnoreCase);

        private static bool HasFiles(string dir)
        {
            try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>A program's install folder rather than data (exe or dll directly inside).</summary>
        private static bool LooksLikeProgram(string dir)
        {
            try
            {
                return Directory.EnumerateFiles(dir).Any(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
