using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TaskStack
{
    /// <summary>Looks on GitHub for a newer version and, when the user says so, installs it.</summary>
    internal static class Updates
    {
        private const string Latest = "https://api.github.com/repos/lighting8282/TaskStack/releases/latest";
        private const string Downloads = "https://github.com/lighting8282/TaskStack/releases/download/";

        [DataContract] private sealed class Release { [DataMember(Name = "tag_name")] public string Tag { get; set; } [DataMember(Name = "draft")] public bool Draft { get; set; } [DataMember(Name = "prerelease")] public bool Early { get; set; } [DataMember(Name = "assets")] public List<Asset> Assets { get; set; } }
        [DataContract] private sealed class Asset { [DataMember(Name = "browser_download_url")] public string Url { get; set; } [DataMember(Name = "digest")] public string Digest { get; set; } }

        /// <summary>A newer version that can be installed.</summary>
        internal sealed class Update { public Version Version; public string Url, Sha256; }

        /// <summary>Gets a web address, up to a number of bytes. Tests answer this themselves.</summary>
        internal static Func<string, int, byte[]> Get = Fetch;

        public static Version Current { get { var v = typeof(Updates).Assembly.GetName().Version; return new Version(v.Major, v.Minor, v.Build); } }

        /// <summary>The newest version, or null when this is it. Slow: call off the UI thread. Throws <see cref="WebException"/> when offline.</summary>
        public static Update Check(Version current)
        {
            Release r;
            using (var s = new MemoryStream(Get(Latest, 1 << 20))) r = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(s);
            var tag = Regex.Match(r?.Tag ?? "", @"^v(\d{1,4}\.\d{1,4}\.\d{1,4})$");
            if (!tag.Success || r.Draft || r.Early) return null;
            var v = new Version(tag.Groups[1].Value);
            if (v <= current) return null;
            // Only our own file, at the address it must have, with the checksum GitHub gives for it.
            var url = Downloads + "v" + v + "/TaskStack-" + v + ".zip";
            var a = r.Assets?.FirstOrDefault(x => x.Url == url);
            var sum = Regex.Match(a?.Digest ?? "", "^sha256:([0-9a-f]{64})$");
            return sum.Success ? new Update { Version = v, Url = url, Sha256 = sum.Groups[1].Value } : null;
        }

        /// <summary>Downloads and checks a version. Returns its exe, which installs itself when it's run. Slow.</summary>
        public static string Download(Update u)
        {
            var zip = Get(u.Url, 30 << 20);
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", ""), u.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download was damaged on the way.");
            var exe = Path.Combine(Store.Dir("Update"), "TaskStack.exe");
            using (var z = new ZipArchive(new MemoryStream(zip)))
            {
                var e = z.GetEntry("TaskStack.exe") ?? throw new InvalidDataException("The download has no TaskStack in it.");
                using (var from = e.Open()) using (var to = File.Create(exe)) from.CopyTo(to);
            }
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (info.ProductName != "TaskStack" || new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != u.Version)
            {
                File.Delete(exe);
                throw new InvalidDataException("The download isn't the version it should be.");
            }
            return exe;
        }

        /// <summary>Removes what an earlier update left behind.</summary>
        public static void CleanUp()
        {
            var dir = Path.Combine(Store.Home, "Update");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static byte[] Fetch(string url, int max)
        {
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "TaskStack"; // GitHub wants a name; nothing else about the user or PC is sent
            q.Accept = "application/vnd.github+json, application/octet-stream";
            q.Timeout = q.ReadWriteTimeout = 20000;
            using (var r = q.GetResponse())
            {
                if (r.ResponseUri.Scheme != "https") throw new InvalidDataException("The download wasn't secure.");
                using (var s = r.GetResponseStream()) using (var m = new MemoryStream())
                {
                    var part = new byte[81920]; int n;
                    while ((n = s.Read(part, 0, part.Length)) > 0) { m.Write(part, 0, n); if (m.Length > max) throw new InvalidDataException("The download is too big."); }
                    return m.ToArray();
                }
            }
        }
    }
}
