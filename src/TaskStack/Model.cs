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
        /// <summary>Where its windows go when the whole group is opened. Null if no layout was saved.</summary>
        [DataMember(Order = 5, EmitDefaultValue = false)] public List<Place> Places { get; set; }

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

    /// <summary>A window's position in screen pixels; for a maximised one, the size it goes back to.</summary>
    [DataContract]
    internal sealed class Place
    {
        [DataMember(Order = 0)] public int X { get; set; }
        [DataMember(Order = 1)] public int Y { get; set; }
        [DataMember(Order = 2)] public int Width { get; set; }
        [DataMember(Order = 3)] public int Height { get; set; }
        [DataMember(Order = 4, EmitDefaultValue = false)] public bool Maximised { get; set; }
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
        [DataMember(Order = 0)] public List<Group> Groups { get; set; } = new List<Group>();
        // Named for being off, so a file from an older version turns everything on.
        [DataMember(Order = 1, EmitDefaultValue = false)] public bool NoHotkeys { get; set; }
        [DataMember(Order = 2, EmitDefaultValue = false)] public bool NoBadges { get; set; }
        [DataMember(Order = 3, EmitDefaultValue = false)] public bool NoGestures { get; set; }
        [DataMember(Order = 4, EmitDefaultValue = false)] public bool NoUpdateCheck { get; set; }
        /// <summary>The newest version the user has been told about.</summary>
        [DataMember(Order = 5, EmitDefaultValue = false)] public string ToldAbout { get; set; }
        /// <summary>Record which group is in use. Named for being on, as nobody should find this running without having asked for it.</summary>
        [DataMember(Order = 6, EmitDefaultValue = false)] public bool Insights { get; set; }
        /// <summary>Whole taskbars to switch between. Empty until the first one is made.</summary>
        [DataMember(Order = 7, EmitDefaultValue = false)] public List<Profile> Profiles { get; set; } = new List<Profile>();
        /// <summary>Id of the profile in use. Its groups are the ones in <see cref="Groups"/>.</summary>
        [DataMember(Order = 8, EmitDefaultValue = false)] public string Profile { get; set; }
        public Group Find(string id) => Groups.FirstOrDefault(g => g.Id == id);
    }

    /// <summary>A taskbar of its own: its groups are kept here, its pinned icons in the Profiles folder.</summary>
    [DataContract]
    internal sealed class Profile
    {
        [DataMember(Order = 0)] public string Id { get; set; }
        [DataMember(Order = 1)] public string Name { get; set; }
        /// <summary>Its groups while another profile is in use; null while this one is.</summary>
        [DataMember(Order = 2, EmitDefaultValue = false)] public List<Group> Groups { get; set; }

        public string Label => string.IsNullOrWhiteSpace(Name) ? "Unnamed profile" : Name;
        public static Profile Create(string name) => new Profile { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Name = name };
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

        private static Config Read(string file) { using (var s = File.OpenRead(file)) return Read(s); }

        internal static Config Read(Stream s)
        {
            var c = (Config)new DataContractJsonSerializer(typeof(Config)).ReadObject(s) ?? new Config();
            c.Groups = c.Groups ?? new List<Group>();
            c.Profiles = c.Profiles ?? new List<Profile>();
            foreach (var p in c.Profiles) if (p.Id != c.Profile) p.Groups = p.Groups ?? new List<Group>();
            if (c.Profiles.Count > 0 && c.Profiles.All(p => p.Id != c.Profile))
            {
                // Whatever happened to it, the taskbar in use has to belong to a profile.
                var p = Profile.Create("My taskbar");
                c.Profiles.Insert(0, p);
                c.Profile = p.Id;
            }
            foreach (var g in c.Groups.Concat(c.Profiles.SelectMany(p => p.Groups ?? new List<Group>()))) g.Members = g.Members ?? new List<Member>();
            return c;
        }

        /// <summary>A copy that shares nothing with the original.</summary>
        internal static Config Clone(Config c)
        {
            using (var s = new MemoryStream()) { Write(c, s); return Read(new MemoryStream(s.ToArray())); }
        }

        internal static void Write(Config c, Stream s)
        {
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(s, Encoding.UTF8, false, true, "  "))
                new DataContractJsonSerializer(typeof(Config)).WriteObject(w, c);
        }

        public static void Save(Config c)
        {
            Directory.CreateDirectory(Home);
            var tmp = ConfigFile + ".tmp";
            using (var s = File.Create(tmp)) Write(c, s);
            // Swap in one step so a crash can't leave half a file, and keep the version before this one.
            if (File.Exists(ConfigFile)) File.Replace(tmp, ConfigFile, Path.Combine(Home, "groups.previous.json")); else File.Move(tmp, ConfigFile);
        }
    }
}
