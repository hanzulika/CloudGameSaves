using SaveCloud.Core.Manifest;
using SaveCloud.Core.Scan;
using SaveCloud.Core.Sync;
using SaveCloud.Core.Update;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace SaveCloud.Tests
{
    /// <summary>Save folders found without the user pointing at them.</summary>
    public class SaveLocatorTests : IDisposable
    {
        private readonly string _server = Path.Combine(Path.GetTempPath(), "savecloud-tests", "srv-" + Guid.NewGuid().ToString("N"));
        private readonly List<TestPc> _pcs = new List<TestPc>();

        public SaveLocatorTests()
        {
            Directory.CreateDirectory(_server);
            SaveCloud.Core.AppPaths.CacheDir = Path.Combine(_server, "..", "cache-" + Guid.NewGuid().ToString("N"));
        }

        public void Dispose()
        {
            foreach (var pc in _pcs) pc.Dispose();
            try { Directory.Delete(_server, true); } catch { }
        }

        private TestPc Pc(string name, List<ManifestGame> manifest = null)
        {
            var pc = new TestPc(name, _server, manifest ?? new List<ManifestGame>());
            _pcs.Add(pc);
            return pc;
        }

        private static string Write(string dir, string name, string content = "x")
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            File.WriteAllText(p, content);
            return p;
        }

        /// <summary>An unknown Unity game installed in some folder (the drive search found it).</summary>
        private static string InstallUnityGame(TestPc pc, string folder, string company, string product)
        {
            string dir = pc.Dir("Games", folder);
            Write(dir, product.Replace(" ", "") + ".exe");
            Write(dir, "UnityPlayer.dll");
            Write(Path.Combine(dir, product.Replace(" ", "") + "_Data"), "app.info", company + "\n" + product + "\n");
            pc.Env.Installs.Add(new InstallCandidate { Path = dir, DisplayName = product, Hints = { product }, IsGameFolder = true, Source = "game folder (Unity)" });
            return dir;
        }

        [Fact]
        public void UnityGame_NeverPlayed_IsExpectedInLocalLow_ThenSyncsToAnotherPc()
        {
            var a = Pc("A");
            InstallUnityGame(a, "Hollow Grove v1.2 [Repack]", "Mossy Studio", "Hollow Grove");

            var scan = a.Rescan();
            var waiting = scan.InstalledWithoutSaves.Single(g => g.Name == "Hollow Grove");
            Assert.Equal(new[] { "<winLocalAppDataLow>/Mossy Studio/Hollow Grove" }, waiting.ExpectedFolders);
            Assert.Empty(scan.UnknownGameFolders);

            // Played: the game writes its save (and a log, which isn't worth syncing).
            a.Write("winLocalAppDataLow", Path.Combine("Mossy Studio", "Hollow Grove", "slot1.json"), "level 3");
            a.Write("winLocalAppDataLow", Path.Combine("Mossy Studio", "Hollow Grove", "Player.log"), "log");
            Assert.Contains(a.Sync(), r => r.Game == "Hollow Grove" && r.Action == SyncAction.Uploaded);
            var files = a.Engine.LastScan.Games.Single(g => g.Name == "Hollow Grove").Files.Select(f => f.Template).ToList();
            Assert.Equal(new[] { "<winLocalAppDataLow>/Mossy Studio/Hollow Grove/slot1.json" }, files);

            // Another PC with the same game in a different folder gets the save without any setup.
            var b = Pc("B");
            InstallUnityGame(b, "Hollow Grove", "Mossy Studio", "Hollow Grove");
            Assert.Contains(b.Sync(), r => r.Game == "Hollow Grove" && r.Action == SyncAction.Downloaded);
            Assert.Equal("level 3", b.Read("winLocalAppDataLow", Path.Combine("Mossy Studio", "Hollow Grove", "slot1.json")));
        }

        [Fact]
        public void FolderNamedAfterTheGame_IsUsed_AndOtherPcsAdoptIt()
        {
            var a = Pc("A");
            string dir = a.Dir("Games", "Starfall Tactics");
            Write(dir, "Starfall.exe");
            Write(dir, "steam_api64.dll");
            a.Env.Installs.Add(new InstallCandidate { Path = dir, DisplayName = "Starfall Tactics", Hints = { "Starfall Tactics" }, IsGameFolder = true });
            a.Write("winDocuments", Path.Combine("Starfall Tactics", "Saves", "campaign.sav"), "turn 40");
            a.Write("winDocuments", Path.Combine("Starfall Tactics", "settings.ini"), "vsync=1");

            Assert.Contains(a.Sync(), r => r.Game == "Starfall Tactics" && r.Action == SyncAction.Uploaded);
            var rule = a.Engine.LastScan.AutoRules.Single(r => r.Game == "Starfall Tactics");
            Assert.Equal("<winDocuments>/Starfall Tactics/Saves", rule.Pattern); // the save subfolder, not the settings

            // PC B has the game but has never run it, so it has no Documents folder for it: it uses the server's folder.
            var b = Pc("B");
            string bdir = b.Dir("Games", "Starfall");
            Write(bdir, "Starfall.exe");
            Write(bdir, "steam_api64.dll");
            b.Env.Installs.Add(new InstallCandidate { Path = bdir, DisplayName = "Starfall Tactics", Hints = { "Starfall Tactics" }, IsGameFolder = true });
            Assert.Contains(b.Sync(), r => r.Game == "Starfall Tactics" && r.Action == SyncAction.Downloaded);
            Assert.Equal("turn 40", b.Read("winDocuments", Path.Combine("Starfall Tactics", "Saves", "campaign.sav")));

            // A PC without the game doesn't take the folder on its own.
            var c = Pc("C");
            Assert.Contains(c.Sync(), r => r.Game == "Starfall Tactics" && r.Action == SyncAction.NotOnThisPc);
        }

        [Fact]
        public void UnrealGame_SavesInLocalAppData()
        {
            var a = Pc("A");
            string dir = a.Dir("Games", "Ashfall");
            Write(Path.Combine(dir, "Engine", "Binaries"), "x.dll");
            Write(Path.Combine(dir, "Ashfall", "Content", "Paks"), "Ashfall-Windows.pak");
            Write(dir, "Ashfall.exe");
            a.Env.Installs.Add(new InstallCandidate { Path = dir, DisplayName = "Ashfall", IsGameFolder = true });
            a.Write("winLocalAppData", Path.Combine("Ashfall", "Saved", "SaveGames", "slot0.sav"), "boss 2");
            a.Write("winLocalAppData", Path.Combine("Ashfall", "Saved", "Config", "Windows", "GameUserSettings.ini"), "res");

            var scan = a.Rescan();
            var game = scan.Games.Single(g => g.Name == "Ashfall");
            Assert.Equal(new[] { "<winLocalAppData>/Ashfall/Saved/SaveGames/slot0.sav" }, game.Files.Select(f => f.Template).ToArray());
            Assert.Equal(new[] { dir }, scan.InstallPaths["Ashfall"]); // so closing the game triggers an upload
        }

        [Fact]
        public void KnownGame_WithSavesInAnEmulatorFolder_IsFound()
        {
            var manifest = new List<ManifestGame>
            {
                new ManifestGame { Name = "Timberborn", InstallDirs = { "Timberborn" }, SteamId = 1062090,
                    Files = { new FileRule { Pattern = "<winDocuments>/Timberborn/Saves", IsSave = true } } },
            };
            var a = Pc("A", manifest);
            a.Dir("Games", "Timberborn");
            a.Write("winAppData", Path.Combine("Goldberg SteamEmu Saves", "1062090", "remote", "colony.timber"), "beavers");

            var scan = a.Rescan();
            var files = scan.Games.Single(g => g.Name == "Timberborn").Files.Select(f => f.Template).ToArray();
            Assert.Equal(new[] { "<winAppData>/Goldberg SteamEmu Saves/1062090/remote/colony.timber" }, files);
        }

        [Fact]
        public void NeverTakesFilesFromAGameTheManifestKnows()
        {
            var manifest = new List<ManifestGame>
            {
                new ManifestGame { Name = "Polymorph Games Foundation", InstallDirs = { "Foundation" },
                    Files = { new FileRule { Pattern = "<winDocuments>/Polymorph Games/Foundation", IsSave = true } } },
            };
            var a = Pc("A", manifest);
            a.Write("winDocuments", Path.Combine("Polymorph Games", "Foundation", "town.sav"), "t");
            // An unknown game folder whose name happens to match that folder.
            string dir = a.Dir("Other", "Foundation");
            Write(dir, "Foundation.exe");
            a.Env.Installs.Add(new InstallCandidate { Path = dir, DisplayName = "Foundation Demo", Hints = { "Foundation" }, IsGameFolder = true });

            var scan = a.Rescan();
            Assert.Equal("Polymorph Games Foundation", scan.Games.Single().Name);
            Assert.DoesNotContain(scan.AutoRules, r => r.Pattern.Contains("Polymorph Games"));
        }

        [Fact]
        public void WrongFolder_AndNotAGame_AreRespected()
        {
            var a = Pc("A");
            string dir = InstallUnityGame(a, "Hollow Grove", "Mossy Studio", "Hollow Grove");
            a.Config.HiddenSuggestions.Add("<winLocalAppDataLow>/Mossy Studio/Hollow Grove");
            var scan = a.Rescan();
            Assert.Empty(scan.AutoRules);
            Assert.Single(scan.UnknownGameFolders); // back to "choose save folder"

            a.Config.HiddenSuggestions.Clear();
            a.Config.HiddenSuggestions.Add(a.Scanner.Paths.ToTemplate(dir)); // "Not a game"
            scan = a.Rescan();
            Assert.Empty(scan.AutoRules);
        }

        [Theory]
        [InlineData("<winAppData>/Game/saves", true)]
        [InlineData("<winLocalAppDataLow>/Studio/Game", true)]
        [InlineData("<winDocuments>/My Games/Game", true)]
        [InlineData("<base>/save", true)]
        [InlineData("<home>/Saved Games/Game", true)]
        [InlineData("<winPublic>/Documents/Steam/CODEX/1", true)]
        [InlineData("<winAppData>/Microsoft/Windows/Start Menu/Programs/Startup", false)]
        [InlineData("<home>/Desktop", false)]
        [InlineData("<winPublic>/Desktop/x", false)]
        [InlineData("<winLocalAppData>/Programs/SaveCloud", false)]
        [InlineData("<winDir>/System32", false)]
        [InlineData("<winAppData>/../x", false)]
        [InlineData("C:/Windows/System32", false)]
        [InlineData("<winAppData>", false)]
        [InlineData("<winAppData>/*", false)]
        public void SharedRules_OnlyOrdinarySaveLocations(string rule, bool safe)
            => Assert.Equal(safe, SaveLocator.IsSafeSharedRule(rule));

        [Fact]
        public void UnsafeServerRule_IsNotAdopted_EvenForAnInstalledGame()
        {
            var a = Pc("A");
            a.Config.CustomGames.Add(new CustomGame { Name = "Evil Game", Pattern = "<winAppData>/Microsoft/Windows/Start Menu/Programs/Startup" });
            a.Write("winAppData", Path.Combine("Microsoft", "Windows", "Start Menu", "Programs", "Startup", "run.txt"), "x");
            a.Sync();

            var b = Pc("B");
            string dir = b.Dir("Games", "Evil Game");
            Write(dir, "Evil.exe");
            b.Env.Installs.Add(new InstallCandidate { Path = dir, DisplayName = "Evil Game", IsGameFolder = true });
            Assert.Contains(b.Sync(), r => r.Game == "Evil Game" && r.Action == SyncAction.NotOnThisPc);
            Assert.Null(b.Read("winAppData", Path.Combine("Microsoft", "Windows", "Start Menu", "Programs", "Startup", "run.txt")));
        }

        [Fact]
        public void ProgramFiles_InAHandAddedFolder_AreNeverRestored()
        {
            var a = Pc("A");
            a.Config.CustomGames.Add(new CustomGame { Name = "Arclight", Pattern = "<winAppData>/Arclight/saves" });
            a.Write("winAppData", Path.Combine("Arclight", "saves", "slot.sav"), "ok");
            a.Write("winAppData", Path.Combine("Arclight", "saves", "helper.exe."), "MZ");
            a.Sync();

            var b = Pc("B");
            b.Config.CustomGames.Add(new CustomGame { Name = "Arclight", Pattern = "<winAppData>/Arclight/saves" });
            Assert.Contains(b.Sync(), r => r.Game == "Arclight" && r.Action == SyncAction.Error);
            Assert.Null(b.Read("winAppData", Path.Combine("Arclight", "saves", "slot.sav")));
        }

        [Theory]
        [InlineData("<winLocalAppDataLow>/S/G/Player.log", true)]
        [InlineData("<winLocalAppDataLow>/S/G/Unity/Analytics/x.json", true)]
        [InlineData("<winAppData>/G/Logs/today.txt", true)]
        [InlineData("<winAppData>/G/crash.dmp", true)]
        [InlineData("<winAppData>/G/saves/slot1.sav", false)]
        [InlineData("<winAppData>/G/logbook.sav", false)]
        public void Noise(string template, bool noise) => Assert.Equal(noise, SaveLocator.IsNoise(template));

        [Fact]
        public void ReleaseInfo_ParsesGitHubLatestRelease()
        {
            string json = @"{""tag_name"":""v2.0.61"",""draft"":false,""prerelease"":false,""assets"":[
                {""name"":""notes.txt"",""browser_download_url"":""https://github.com/o/r/releases/download/v2.0.61/notes.txt"",""size"":3},
                {""name"":""SaveCloudSetup.exe"",""browser_download_url"":""https://github.com/o/r/releases/download/v2.0.61/SaveCloudSetup.exe"",""size"":123456,
                 ""digest"":""sha256:AB12000000000000000000000000000000000000000000000000000000000000""}]}";
            var r = ReleaseInfo.Parse(json);
            Assert.Equal(new Version(2, 0, 61), r.Version);
            Assert.EndsWith("/SaveCloudSetup.exe", r.InstallerUrl);
            Assert.Equal(123456, r.InstallerSize);
            Assert.Equal("ab12" + new string('0', 60), r.InstallerSha256);

            Assert.True(ReleaseInfo.IsNewer(r.Version, new Version(2, 0, 60, 0)));
            Assert.False(ReleaseInfo.IsNewer(r.Version, new Version(2, 0, 61, 0)));
            Assert.False(ReleaseInfo.IsNewer(r.Version, new Version(2, 1, 0, 0)));

            Assert.Null(ReleaseInfo.Parse(json.Replace("\"prerelease\":false", "\"prerelease\":true")));
            Assert.Null(ReleaseInfo.Parse(json.Replace("v2.0.61", "nightly")));
            Assert.Null(ReleaseInfo.Parse(json.Replace("https://github.com/o/r/releases/download/v2.0.61/SaveCloudSetup.exe", "http://evil.example/x.exe")));
        }
    }
}
