using SaveCloud.Core;
using SaveCloud.Core.Update;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;

namespace SaveCloud.Platform
{
    /// <summary>
    /// Keeps SaveCloud up to date from the project's GitHub releases (every push to master publishes one). Checks a
    /// few times a day, downloads the installer, checks its size and SHA-256 against what GitHub reports, and runs it
    /// silently once no game is running. The installer closes this copy and starts the new one in the background.
    /// </summary>
    public static class Updater
    {
        public const string Repository = "hanzulika/CloudGameSaves";
        private static readonly HttpClient Http = CreateClient();

        public static Version Current => typeof(Updater).Assembly.GetName().Version;
        public static string UpdateDir => Path.Combine(AppPaths.CacheDir, "Updates");

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SaveCloud-Updater/" + Current.ToString(3));
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        /// <summary>The latest release when it's newer than this build, else null.</summary>
        public static ReleaseInfo Check(CancellationToken ct)
        {
            using (var resp = Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct).GetAwaiter().GetResult())
            {
                if ((int)resp.StatusCode == 404) return null; // no release published yet
                resp.EnsureSuccessStatusCode();
                var info = ReleaseInfo.Parse(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                return info != null && ReleaseInfo.IsNewer(info.Version, Current) ? info : null;
            }
        }

        /// <summary>Downloads and verifies the installer; returns its path.</summary>
        public static string Download(ReleaseInfo release, CancellationToken ct)
        {
            Directory.CreateDirectory(UpdateDir);
            foreach (var old in Directory.GetFiles(UpdateDir)) { try { File.Delete(old); } catch { } }

            string path = Path.Combine(UpdateDir, $"SaveCloudSetup-{release.Version.ToString(3)}.exe");
            string part = path + ".part";
            using (var resp = Http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
            {
                resp.EnsureSuccessStatusCode();
                using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var dst = File.Create(part))
                    src.CopyToAsync(dst, 81920, ct).GetAwaiter().GetResult();
            }

            var len = new FileInfo(part).Length;
            if (release.InstallerSize > 0 && len != release.InstallerSize)
                throw new InvalidDataException($"Update download is {len} bytes, expected {release.InstallerSize}");
            if (release.InstallerSha256 != null)
            {
                string sha;
                using (var s = File.OpenRead(part))
                using (var h = SHA256.Create())
                    sha = string.Concat(h.ComputeHash(s).Select(b => b.ToString("x2")));
                if (sha != release.InstallerSha256)
                    throw new InvalidDataException("Update download doesn't match the checksum GitHub reports");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }

        /// <summary>Starts the installer silently. The caller exits right after so its files can be replaced.</summary>
        public static void Install(string installer)
        {
            Logger.Info($"Installing update {installer}");
            Process.Start(new ProcessStartInfo
            {
                FileName = installer,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
                UseShellExecute = false,
                WorkingDirectory = UpdateDir,
            });
        }
    }
}
