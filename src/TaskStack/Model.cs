using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TaskStack
{
    /// <summary>One app inside a group.</summary>
    [DataContract]
    internal sealed class Member
    {
        [DataMember(Order = 0)] public string Name { get; set; }
        /// <summary>What to open: a file, folder, URL, .lnk or shell:AppsFolder\… id.</summary>
        [DataMember(Order = 1)] public string Launch { get; set; }
        [DataMember(Order = 2, EmitDefaultValue = false)] public string Args { get; set; }
        /// <summary>Exe whose windows belong to this app. May contain one * folder (self-updating apps).</summary>
        [DataMember(Order = 3, EmitDefaultValue = false)] public string Exe { get; set; }
        /// <summary>The app's own AppUserModelID, when it has one.</summary>
        [DataMember(Order = 4, EmitDefaultValue = false)] public string AppId { get; set; }

        /// <summary>Same app? Used to avoid adding or listing something twice.</summary>
        public bool SameAs(Member o)
        {
            if (Eq(Launch, o.Launch) && Eq(Args ?? "", o.Args ?? "")) return true;
            if (AppId != null && o.AppId != null) return Eq(AppId, o.AppId);
            // Two shortcuts can share an exe (cmd, python, a browser), so the name has to agree too.
            return Exe != null && Eq(Exe, o.Exe) && Eq(Name, o.Name);
        }
        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    [DataContract]
    internal sealed class Group
    {
        [DataMember(Order = 0)] public string Id { get; set; }
        [DataMember(Order = 1)] public string Name { get; set; }
        /// <summary>Move the apps' open windows under the group's taskbar button.</summary>
        [DataMember(Order = 2)] public bool StackWindows { get; set; }
        /// <summary>Picture to use instead of the generated mosaic.</summary>
        [DataMember(Order = 3, EmitDefaultValue = false)] public string CustomIcon { get; set; }
        [DataMember(Order = 4)] public List<Member> Members { get; set; } = new List<Member>();

        public const string AppIdPrefix = "TaskStack.Group.";
        public string AppId => AppIdPrefix + Id;

        public static Group Create(string name) =>
            new Group { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Name = name, StackWindows = true };
    }

    [DataContract]
    internal sealed class Config
    {
        [DataMember] public List<Group> Groups { get; set; } = new List<Group>();
        public Group Find(string id) => Groups.FirstOrDefault(g => g.Id == id);
    }

    /// <summary>Where things live on disk, and loading/saving the config.</summary>
    internal static class Store
    {
        /// <summary>Tests point this at a scratch folder.</summary>
        public static readonly string Home =
            Environment.GetEnvironmentVariable("TASKSTACK_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskStack");
        public static readonly string PinnedDir =
            Environment.GetEnvironmentVariable("TASKSTACK_PINNED") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        public static string Exe => Path.Combine(Home, "TaskStack.exe");
        public static string ConfigFile => Path.Combine(Home, "groups.json");
        public static string Dir(string name) => Directory.CreateDirectory(Path.Combine(Home, name)).FullName;

        public static Config Load()
        {
            if (!File.Exists(ConfigFile)) return new Config();
            try { return Read(ConfigFile); }
            catch (Exception ex) when (ex is SerializationException || ex is IOException || ex is FormatException || ex is System.Xml.XmlException)
            {
                // Never overwrite a file we could not read: set it aside and start clean.
                var aside = ConfigFile + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(ConfigFile, aside, true);
                LoadProblem = "Your saved groups couldn't be read, so TaskStack started empty. The old file was kept at " + aside;
                return new Config();
            }
        }
        public static string LoadProblem { get; private set; }

        private static Config Read(string file)
        {
            using (var s = File.OpenRead(file))
            {
                var c = (Config)new DataContractJsonSerializer(typeof(Config)).ReadObject(s) ?? new Config();
                c.Groups = c.Groups ?? new List<Group>();
                foreach (var g in c.Groups) g.Members = g.Members ?? new List<Member>();
                return c;
            }
        }

        public static void Save(Config c)
        {
            Directory.CreateDirectory(Home);
            var tmp = ConfigFile + ".tmp";
            using (var s = File.Create(tmp))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(s, Encoding.UTF8, false, true, "  "))
                new DataContractJsonSerializer(typeof(Config)).WriteObject(w, c);
            // Swap in one step so a crash can't leave half a file, and keep the version before this one.
            if (File.Exists(ConfigFile)) File.Replace(tmp, ConfigFile, Path.Combine(Home, "groups.previous.json")); else File.Move(tmp, ConfigFile);
        }
    }
}
