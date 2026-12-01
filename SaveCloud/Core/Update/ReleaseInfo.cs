using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace SaveCloud.Core.Update
{
    /// <summary>The newest published SaveCloud release, read from GitHub's "latest release" API.</summary>
    public class ReleaseInfo
    {
        public const string InstallerName = "SaveCloudSetup.exe";

        public Version Version { get; set; }
        public string Tag { get; set; }
        public string InstallerUrl { get; set; }
        public long InstallerSize { get; set; }
        /// <summary>SHA-256 of the installer (hex, lowercase) when GitHub reports it, else null.</summary>
        public string InstallerSha256 { get; set; }

        /// <summary>Parses the JSON of GET /repos/{owner}/{repo}/releases/latest. Null when it has no usable installer.</summary>
        public static ReleaseInfo Parse(string json)
        {
            var o = JObject.Parse(json);
            if ((bool?)o["draft"] == true || (bool?)o["prerelease"] == true) return null;
            string tag = (string)o["tag_name"];
            var version = ParseVersion(tag);
            if (version == null) return null;

            var asset = (o["assets"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(a => string.Equals((string)a["name"], InstallerName, StringComparison.OrdinalIgnoreCase));
            if (asset == null) return null;
            string url = (string)asset["browser_download_url"];
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return null;

            string digest = (string)asset["digest"];
            string sha = null;
            if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                sha = digest.Substring(7).ToLowerInvariant();
                if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$")) sha = null;
            }
            return new ReleaseInfo
            {
                Version = version,
                Tag = tag,
                InstallerUrl = url,
                InstallerSize = (long?)asset["size"] ?? 0,
                InstallerSha256 = sha,
            };
        }

        /// <summary>"v2.0.57" -> 2.0.57. Null for anything else.</summary>
        public static Version ParseVersion(string tag)
        {
            var m = Regex.Match(tag ?? "", @"^v?(\d+)\.(\d+)\.(\d+)$");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        }

        /// <summary>True when <paramref name="latest"/> is newer than the running build (compares major.minor.build).</summary>
        public static bool IsNewer(Version latest, Version current)
        {
            if (latest == null || current == null) return false;
            var c = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
            return latest > c;
        }
    }
}
