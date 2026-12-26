using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace EndfieldSteamBridge
{
    internal static class CoreTests
    {
        private static int count;
        private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
        private static void Throws(Action action, string message)
        { bool threw = false; try { action(); } catch (IOException) { threw = true; } catch (InvalidDataException) { threw = true; } catch (InvalidOperationException) { threw = true; } Check(threw, message); }
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 3 && args[0] == "--qaqr-fixture")
            {
                if (args[1] == "handoff")
                    using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(args[2], "r123456789abc.exe"), "--qaqr-fixture hold " + Arguments.Quote(args[2])) { UseShellExecute = false, CreateNoWindow = true })) { }
                else
                {
                    App.Save(Path.Combine(args[2], "environment.json"), new {
                        SteamAppId = Environment.GetEnvironmentVariable("SteamAppId"), SteamGameId = Environment.GetEnvironmentVariable("SteamGameId"),
                        SteamOverlayGameId = Environment.GetEnvironmentVariable("SteamOverlayGameId"), UserData = Environment.GetEnvironmentVariable("QAQR_USER_DATA")
                    });
                    File.WriteAllText(Path.Combine(args[2], "pid.txt"), System.Diagnostics.Process.GetCurrentProcess().Id.ToString()); System.Threading.Thread.Sleep(3500);
                }
                return 0;
            }
            if (args.Length == 3 && args[0] == "--probe") { App.Save(args[1], SteamAccount.Probe(Detection.FindSteam(), GameProfile.Get(args[2]))); return 0; }
#if !QAQR_HOST
            if ((args.Length == 3 || args.Length == 4) && args[0] == "--preview")
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new MainForm()) form.SavePreview(args[1], "official", args[2], args.Length == 4 ? args[3] : null);
                return 0;
            }
#endif
            if (args.Length == 2 && args[0] == "--inspect-local")
            {
                var rows = new List<object>();
                foreach (var profile in GameProfile.All)
                {
                    var scan = Detection.Scan(null, null, null, profile.Id);
                    Metadata metadata = null; string error = null;
                    try { metadata = KeyValues.ReadAppInfo(Detection.FindSteam(), profile); } catch (Exception e) { error = e.Message; }
                    rows.Add(new { game = profile.Id, scan = scan, metadata = metadata, metadataError = error });
                }
                App.Save(args[1], rows); return 0;
            }
            if (args.Length == 2 && args[0] == "--inspect-qaqr")
            {
                string entry = QaqrLauncher.Find();
                App.Save(args[1], new {
                    entry = entry, valid = QaqrLauncher.Valid(entry), running = entry != null && new QaqrProcesses(entry).Running(),
                    scans = GameProfile.All.Select(p => Detection.Scan(null, null, null, p.Id, LaunchMethod.Qaqr)).ToArray()
                }); return 0;
            }
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EndfieldBridge-tests-空 格-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                LaunchOptionsTests(root);
                if (Environment.GetEnvironmentVariable("QAQR_STEAM_VDF_TESTS_ONLY") == "1")
                {
                    MultiGameTests(root);
                    Console.WriteLine("ALL " + count + " VDF CHECKS PASSED"); return 0;
                }
                AppInfoTests(root);
                ChannelTests(root);
                AutoSyncTests();
                MultiGameTests(root);
                QaqrTests(root);
                var vdf = KeyValues.Parse("//comment\n\"root\" { \"path\" \"D:\\\\游戏\\\\Endfield\" \"a\" { \"b\" \"quoted\\\"text\" } }");
                var roundtrip = KeyValues.Parse(KeyValues.Render(vdf));
                Check(KeyValues.String(KeyValues.Child(roundtrip, "root"), "path") == @"D:\游戏\Endfield", "VDF Unicode path roundtrip");
                Check(KeyValues.String(KeyValues.Child(KeyValues.Child(roundtrip, "root"), "a"), "b") == "quoted\"text", "VDF escaped quotes");
                Check(Arguments.Quote(@"C:\a b\") == "\"C:\\a b\\\\\"", "Windows trailing slash quoting");
                string exe = Path.Combine(root, "source.exe"); File.WriteAllBytes(exe, new byte[] { 77, 90, 1, 2 });
                var metadata = new Metadata { Executable = "Endfield.exe", Build = "123", Depots = new Dictionary<string, string> { { "4732691", "987" } } };
                for (int mode = 0; mode < 5; mode++)
                {
                    string steam = Path.Combine(root, "Steam " + mode), home = Path.Combine(root, "data " + mode);
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_4732690.acf"); Directory.CreateDirectory(Path.GetDirectoryName(manifest));
                    byte[] original = Encoding.UTF8.GetBytes("\ufeff\"AppState\"\r\n{\r\n\t\"installdir\" \"Original international\"\r\n}\r\n");
                    string official = Path.Combine(steam, "steamapps", "common", "Original international", "Endfield.exe");
                    if (mode == 1 || mode == 2 || mode == 4) { File.WriteAllBytes(manifest, original); Directory.CreateDirectory(Path.GetDirectoryName(official)); File.WriteAllText(official, "original game"); }
                    var service = new InstallFiles(home); var state = service.Prepare(steam, manifest, exe, metadata, 76561197960265728UL, mode == 4, null, exe);
                    Check(File.Exists(service.StatePath), "transaction state saved before mutation mode=" + mode);
                    if (mode == 2)
                    {
                        service.Commit(state); service.Rollback(state);
                        Check(File.ReadAllBytes(manifest).SequenceEqual(original), "rollback restores exact original bytes"); continue;
                    }
                    if (mode != 3) service.Commit(state);
                    if (mode == 1)
                    {
                        Throws(() => service.Prepare(steam, manifest, exe, metadata, 1, false, null, exe), "repeat enable cannot overwrite original backup");
                        File.WriteAllText(Path.Combine(state.BridgeDirectory, "user-note.txt"), "keep");
                    }
                    service.Restore(state); service.FinishRestore();
                    Check(!File.Exists(service.StatePath), "restore clears state mode=" + mode);
                    Check(state.WasInstalled ? File.ReadAllBytes(manifest).SequenceEqual(original) : !File.Exists(manifest), "restore previous Steam install state mode=" + mode);
                    if (mode == 1 || mode == 4) Check(File.ReadAllText(official) == "original game", "international game files preserved mode=" + mode);
                    if (mode == 1) Check(File.ReadAllText(Path.Combine(state.BridgeDirectory, "user-note.txt")) == "keep", "uninstall preserves unrelated files");
                }
                {
                    string steam = Path.Combine(root, "copy-failure"), home = Path.Combine(root, "copy-failure-data");
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_4732690.acf");
                    Directory.CreateDirectory(Path.GetDirectoryName(manifest)); File.WriteAllText(manifest, "original manifest");
                    var service = new InstallFiles(home);
                    Throws(() => service.Prepare(steam, manifest, exe + ".missing", metadata, 1, false, null, exe), "failed bridge copy rolls back");
                    Check(File.ReadAllText(manifest) == "original manifest" && !File.Exists(service.StatePath), "failed install leaves original manifest and no active state");
                }
                {
                    string steam = Path.Combine(root, "validation"), home = Path.Combine(root, "validation-data");
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_4732690.acf");
                    var service = new InstallFiles(home); var state = service.Prepare(steam, manifest, exe, metadata, 1, false, null, exe); service.Commit(state);
                    File.WriteAllText(manifest, "\"AppState\" { \"installdir\" \"External game\" }");
                    Throws(() => service.Restore(state), "external manifest changes are preserved for review");
                    File.Copy(state.ManagedManifestBackup, manifest, true); service.Restore(state); service.FinishRestore();
                }
                Console.WriteLine("ALL " + count + " CHECKS PASSED"); return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally
            {
                string full = Path.GetFullPath(root);
                if (full.StartsWith(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(full).StartsWith("EndfieldBridge-tests-")) Directory.Delete(full, true);
            }
        }
        private static void WriteAppInfoObject(BinaryWriter w, Dictionary<string, object> obj, string[] keys)
        {
            foreach (var pair in obj)
            {
                var child = pair.Value as Dictionary<string, object>;
                w.Write((byte)(child == null ? 1 : 0));
                if (keys == null) w.Write(Encoding.UTF8.GetBytes(pair.Key + "\0"));
                else w.Write(Array.IndexOf(keys, pair.Key));
                if (child == null) w.Write(Encoding.UTF8.GetBytes((string)pair.Value + "\0"));
                else WriteAppInfoObject(w, child, keys);
            }
            w.Write((byte)8);
        }
        private static byte[] AppInfoPayload(string build, string[] keys)
        {
            var obj = KeyValues.Parse("appinfo { config { launch { 0 { executable Endfield.exe } } } depots { branches { public { buildid " +
                build + " } } 4732691 { manifests { public { gid 987 } } } } }");
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream)) { WriteAppInfoObject(w, obj, keys); return stream.ToArray(); }
        }
        private static void AppInfoTests(string root)
        {
            var profile = GameProfile.Endfield;
            string steam = Path.Combine(root, "steam-cache"), cache = Path.Combine(steam, "appcache");
            Check(KeyValues.FindAppInfo(steam, profile) == null, "missing cache defers the optional launch-time check");
            Throws(() => KeyValues.ReadAppInfo(steam, profile), "installation requires cached Steam metadata");
            Directory.CreateDirectory(Path.Combine(cache, "appinfo"));
            var keys = new[] { "appinfo", "config", "launch", "0", "executable", "depots", "branches", "public", "buildid", "4732691", "manifests", "gid" };
            byte[] keyTable = Encoding.UTF8.GetBytes(String.Join("\0", keys) + "\0");
            string legacy = Path.Combine(cache, "appinfo.vdf");
            foreach (uint magic in new uint[] { 0x07564427, 0x07564428, 0x07564429 })
            {
                bool indexed = magic == 0x07564429;
                byte[] payload = AppInfoPayload("100", indexed ? keys : null);
                int infoSize = magic == 0x07564427 ? 40 : 60;
                using (var w = new BinaryWriter(File.Create(legacy)))
                {
                    w.Write(magic); w.Write(1);
                    if (indexed) w.Write(16L + 8 + infoSize + payload.Length + 4);
                    w.Write(profile.AppId); w.Write(infoSize + payload.Length); w.Write(new byte[infoSize]); w.Write(payload); w.Write(0);
                    if (indexed) { w.Write(keys.Length); w.Write(keyTable); }
                }
                Check(KeyValues.ReadAppInfo(steam, profile).Build == "100", "legacy appinfo format " + magic.ToString("x"));
            }
            // Steam routes Endfield to shard 0x25. The first index entry has extended info.
            string shard = Path.Combine(cache, "appinfo", "appinfo_25.vdf");
            byte[] current = AppInfoPayload("200", keys);
            const int firstSize = 24, infoA = 68, infoB = 64;
            using (var w = new BinaryWriter(File.Create(shard)))
            {
                w.Write(0x0756442a); w.Write(1); w.Write(0x25); w.Write(256); w.Write(2); w.Write(16 + infoA + 16 + infoB);
                w.Write(keys.Length); w.Write(keyTable.Length); w.Write(firstSize + 20 + current.Length); w.Write(0L);
                w.Write(208802); w.Write(0); w.Write(firstSize); w.Write(infoA); w.Write(new byte[infoA]);
                w.Write(profile.AppId); w.Write(firstSize); w.Write(20 + current.Length); w.Write(infoB); w.Write(new byte[infoB]);
                w.Write(keyTable); w.Write(new byte[firstSize]); w.Write(new byte[20]); w.Write(current);
            }
            var metadata = KeyValues.ReadAppInfo(steam, profile);
            Check(metadata.Build == "200" && metadata.Executable == "Endfield.exe" && metadata.Depots["4732691"] == "987",
                "v42 reads the indexed record and prefers its current metadata over the legacy file");
            using (var file = File.OpenWrite(shard)) file.SetLength(file.Length - 1);
            Throws(() => KeyValues.ReadAppInfo(steam, profile), "truncated shard is reported even when a legacy cache exists");
        }
        private static void AutoSyncTests()
        {
            var state = new Installation { Phase = "enabled", Executable = "steam-bridge.exe", SteamExecutable = "Endfield.exe", BridgeDirectory = @"D:\fixture\Endfield Steam CN Bridge" };
            var metadata = new Metadata { Build = "200", Executable = "Endfield.exe", Depots = new Dictionary<string, string> { { "1", "new" } } };
            var manifest = new Dictionary<string, object> { { "installdir", "Endfield Steam CN Bridge" }, { "buildid", "100" } };
            Check(AutoSync.NeedsSync(state, metadata, manifest), "Steam build update requires automatic sync");
            manifest["buildid"] = "200";
            Check(AutoSync.NeedsSync(state, metadata, manifest), "depot update requires sync even when build id matches");
            manifest["InstalledDepots"] = new Dictionary<string, object> { { "1", new Dictionary<string, object> { { "manifest", "new" } } } };
            Check(!AutoSync.NeedsSync(state, metadata, manifest), "current Steam metadata causes no repeated restart");
            manifest["installdir"] = "Real game";
            Throws(() => AutoSync.NeedsSync(state, metadata, manifest), "auto sync refuses an externally changed install directory");
            manifest["BytesToDownload"] = "100"; manifest["BytesDownloaded"] = "10";
            Check(AutoSync.HasPendingTransfer(manifest), "background sync defers pending downloads");
            manifest["BytesDownloaded"] = "100";
            Check(!AutoSync.HasPendingTransfer(manifest), "completed download counters do not block sync");
            var now = DateTime.UtcNow;
            var repair = new BridgeRuntime.Request { Repair = true, Id = Guid.NewGuid().ToString("N"), Pid = 1, StartTicks = now.Ticks, CreatedUtcTicks = now.Ticks };
            Check(AutoRepair.ValidRequest(repair, now) && !AutoRepair.ValidRequest(repair, now.AddMinutes(3)), "independent repair accepts a fresh request and rejects stale replay");
            var reply = App.Json.Deserialize<AutoRepair.Ready>(App.Json.Serialize(new AutoRepair.Ready { Id = repair.Id, Success = true }));
            Check(reply.Success && reply.Id == repair.Id, "separate repair processes exchange the same JSON handoff identity");
            var config = new RuntimeConfig { QaqrPath = @"D:\fixture\QAQ-Revival.exe", QaqrUserData = @"D:\fixture\profile" };
            Check(AutoSync.SameProfile(config, @"D:\fixture\profile") && !AutoSync.SameProfile(config, @"D:\fixture\another-profile"), "automatic sync cannot touch another QAQR profile's bridge installs");
        }
        private static void ChannelTests(string root)
        {
            Check(GameChannel.Get(App.Json.Deserialize<RuntimeConfig>("{\"Launcher\":\"legacy\"}").ChannelId) == GameChannel.Official, "legacy config defaults to official server");
            var games = new Dictionary<string, string>(); var launchers = new Dictionary<string, string>();
            foreach (var channel in GameChannel.All)
            {
                string folder = Path.Combine(root, channel.Id), launcher = Path.Combine(folder, "Launcher.exe"), gameRoot = Path.Combine(folder, "games", "Arknights Endfield");
                Directory.CreateDirectory(gameRoot); File.WriteAllText(launcher, "MZ public-build-marker/" + channel.LauncherCode);
                byte[] pe = new byte[256]; pe[0] = 0x4d; pe[1] = 0x5a; pe[0x3c] = 0x80; pe[0x80] = 0x50; pe[0x81] = 0x45; pe[0x84] = 0x64; pe[0x85] = 0x86;
                string game = Path.Combine(gameRoot, "Endfield.exe"); File.WriteAllBytes(game, pe);
                File.WriteAllText(Path.Combine(gameRoot, "UnityPlayer.dll"), "fixture");
                Directory.CreateDirectory(Path.Combine(gameRoot, "Endfield_Data")); File.WriteAllText(Path.Combine(gameRoot, "Endfield_Data", "app.info"), "Hypergryph\nEndfield\n");
                Directory.CreateDirectory(Path.Combine(gameRoot, "U8Data", "config")); File.WriteAllText(Path.Combine(gameRoot, "U8Data", "config", "config.gryph"), "fixture");
                File.WriteAllText(Path.Combine(gameRoot, "u8_channel.dll"), "MZ/" + channel.SdkMarker);
                games[channel.Id] = game; launchers[channel.Id] = launcher;
                bool ready; string status = Detection.ClientStatus(launcher, game, channel.Id, out ready);
                Check(ready, channel.Id + " launcher and game match without official-only SDK files");
                string wrong = channel == GameChannel.Official ? "bilibili" : "official";
                Detection.ClientStatus(launcher, game, wrong, out ready); Check(!ready, "reject wrong server selection for " + channel.Id);
                Detection.ClientStatus(launcher, null, channel.Id, out ready); Check(!ready, "launcher-only install cannot enable " + channel.Id);
            }
            bool matched;
            Detection.ClientStatus(launchers["official"], games["bilibili"], "official", out matched); Check(!matched, "reject official launcher paired with bilibili game");
            Detection.ClientStatus(launchers["bilibili"], games["official"], "bilibili", out matched); Check(!matched, "reject bilibili launcher paired with official game");
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string link, string existing, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLink(string link, string existing, uint flags);

        private static void LaunchOptionsTests(string root)
        {
            const ulong owner = 76561197960265729UL;
            string steam = Path.Combine(root, "VDF Steam");
            string config = LaunchOptions.ConfigPath(steam, owner), dir = Path.GetDirectoryName(config);
            string text = "// keep 中文\r\n\"UserLocalConfigStore\" { \"Software\" { \"Valve\" { \"Steam\" { \"apps\" { \"4732690\" { \"LaunchOptions\" \"-old\" } } } } } }\r\n";
            Directory.CreateDirectory(dir);
            File.WriteAllText(config, text, new UTF8Encoding(true));
            byte[] original = File.ReadAllBytes(config);
            var state = new Installation { SteamRoot = steam, RuntimeExecutable = Path.Combine(root, "Bridge 空 格.exe") };
            LaunchOptions.Prepare(state, owner);
            string oldTemp = config + ".steam-bridge-tmp";
            File.WriteAllText(oldTemp, "unrelated");
            LaunchOptions.Apply(state);
            Check(File.ReadAllBytes(config).Take(3).SequenceEqual(original.Take(3)) &&
                File.ReadAllText(config) == text.Replace("\"-old\"", KeyValues.Quote(state.ManagedLaunchOptions)),
                "only the launch option span changes; UTF-8 BOM and comments stay intact");
            LaunchOptions.Restore(state);
            Check(File.ReadAllBytes(config).SequenceEqual(original) && File.ReadAllText(oldTemp) == "unrelated",
                "restore preserves bytes and never consumes an old fixed-name temp file");

            string edited = text.Replace("-old", "-manual");
            File.WriteAllText(config, edited);
            Throws(() => LaunchOptions.Apply(state), "apply refuses manual edits");
            Throws(() => LaunchOptions.Restore(state), "restore refuses manual edits");
            Check(File.ReadAllText(config) == edited, "manual launch options survive both calls");
            File.WriteAllBytes(config, original);
            using (var snapshot = new SteamConfigFile(steam, owner, config, true))
            {
                File.WriteAllText(config, text + "// another writer");
                Throws(() => snapshot.Replace("wrong"), "a stale snapshot cannot overwrite an unrelated change");
            }
            Check(File.ReadAllText(config).EndsWith("// another writer"), "the newer VDF survives");
            File.WriteAllBytes(config, original);
            using (var snapshot = new SteamConfigFile(steam, owner, config, true))
            {
                string incoming = Path.Combine(dir, "new-config");
                File.WriteAllBytes(incoming, original);
                File.Replace(incoming, config, null);
                Throws(() => snapshot.Replace("wrong"), "refuse a different VDF even with identical bytes");
            }
            state.LaunchOptionsPath = LaunchOptions.ConfigPath(steam, owner + 1);
            File.WriteAllText(oldTemp, "sentinel");
            Throws(() => LaunchOptions.Validate(state), "reject an unexpected account path");
            state.LaunchOptionsPath = config;
            File.SetAttributes(config, FileAttributes.ReadOnly);
            try { Throws(() => LaunchOptions.Apply(state), "a failed replacement is reported"); }
            finally { File.SetAttributes(config, FileAttributes.Normal); }
            Check(File.ReadAllBytes(config).SequenceEqual(original) && Directory.GetFiles(dir).Length == 2 &&
                File.ReadAllText(oldTemp) == "sentinel", "a failed replace leaves the original and no owned temp");
            var legacy = new Installation();
            LaunchOptions.Validate(legacy); LaunchOptions.Restore(legacy);
            Check(legacy.LaunchOptionsPath == null, "0.2.x restore does not need a VDF");

            Throws(() => SteamConfigFile.CheckEntry(FileAttributes.ReparsePoint, 1, false), "reject a linked file handle");
            Throws(() => SteamConfigFile.CheckEntry(FileAttributes.Directory | FileAttributes.ReparsePoint, 1, true), "reject a junction handle");
            Throws(() => SteamConfigFile.CheckEntry(FileAttributes.Normal, 2, false), "reject an additional hard link");
            string other = Path.Combine(root, "other fixture.vdf");
            string prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
            if (!new[] { steam, config, other, dir }.All(p => Path.GetFullPath(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new Exception("unsafe fixture path");
            if (CreateHardLink(other, config, IntPtr.Zero))
            {
                try
                {
                    Throws(() => LaunchOptions.Prepare(state, owner), "prepare refuses a real multiply linked VDF");
                    Throws(() => LaunchOptions.Apply(state), "apply refuses a real multiply linked VDF");
                    Throws(() => LaunchOptions.Restore(state), "restore refuses a real multiply linked VDF");
                    Check(File.ReadAllBytes(other).SequenceEqual(original), "the second file name is unchanged");
                }
                finally { File.Delete(other); }
            }
            else Console.WriteLine("SKIP hard-link fixture: " + Marshal.GetLastWin32Error());

            File.WriteAllBytes(other, original);
            File.Delete(config);
            if (CreateSymbolicLink(config, other, 2))
            {
                try
                {
                    Throws(() => LaunchOptions.Prepare(state, owner), "prepare refuses a real file symlink");
                    Throws(() => LaunchOptions.Apply(state), "apply refuses a real file symlink");
                    Throws(() => LaunchOptions.Restore(state), "restore refuses a real file symlink");
                }
                finally { File.Delete(config); }
            }
            else Console.WriteLine("SKIP file symlink fixture: " + Marshal.GetLastWin32Error());
            File.WriteAllBytes(config, original);
            int index = 0;
            foreach (string suffix in new[] { "", "userdata", @"userdata\1", @"userdata\1\config" })
            {
                string alias = Path.Combine(root, "linked Steam " + index++);
                string link = Path.Combine(alias, suffix), destination = Path.Combine(steam, suffix);
                if (!new[] { link, destination }.All(p => Path.GetFullPath(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("unsafe fixture link");
                Directory.CreateDirectory(Path.GetDirectoryName(link));
                if (!CreateSymbolicLink(link, destination, 3))
                {
                    Console.WriteLine("SKIP directory symlink fixture: " + Marshal.GetLastWin32Error());
                    break;
                }
                try
                {
                    var throughLink = new Installation { SteamRoot = alias, SteamId = owner, LaunchOptionsPath = LaunchOptions.ConfigPath(alias, owner) };
                    Throws(() => LaunchOptions.Prepare(throughLink, owner), "prepare rejects directory link at Steam/" + suffix);
                    Throws(() => LaunchOptions.Validate(throughLink), "validate rejects directory link at Steam/" + suffix);
                    Throws(() => LaunchOptions.Apply(throughLink), "apply rejects directory link at Steam/" + suffix);
                    Throws(() => LaunchOptions.Restore(throughLink), "restore rejects directory link at Steam/" + suffix);
                }
                finally { Directory.Delete(link); }
            }
            Check(File.ReadAllBytes(config).SequenceEqual(original) && File.ReadAllBytes(other).SequenceEqual(original), "link targets preserved");
        }

        private static void MultiGameTests(string root)
        {
            Check(GameProfile.Get(null) == GameProfile.Endfield && GameProfile.Endfield.StatePath != GameProfile.Wuthering.StatePath && GameProfile.Endfield.TaskName != GameProfile.Wuthering.TaskName, "legacy defaults and per-game state/task isolation");
            string steam = Path.Combine(root, "two-games"), exe = Path.Combine(root, "steam-bridge.exe");
            File.WriteAllText(exe, "bridge fixture"); string native = Path.Combine(root, "native-game.exe"); File.WriteAllText(native, "real game fixture");
            var services = new List<InstallFiles>(); var states = new List<Installation>();
            ulong owner = 76561197960265729UL;
            string config = LaunchOptions.ConfigPath(steam, owner); Directory.CreateDirectory(Path.GetDirectoryName(config));
            string original = "// keep comments\r\n\"UserLocalConfigStore\" { \"Software\" { \"Valve\" { \"Steam\" { \"apps\" { \"4732690\" { \"LaunchOptions\" \"-old \\\"中文\\\"\" } \"730\" { \"LaunchOptions\" \"-untouched\" } } } } } }";
            File.WriteAllText(config, original);
            foreach (var profile in GameProfile.All)
            {
                var metadata = new Metadata { Executable = profile.ClientFile, Build = "100", Depots = new Dictionary<string, string> { { (profile.AppId + 1).ToString(), "123" } } };
                var files = new InstallFiles(Path.Combine(root, profile.Id + "-data"), profile);
                string manifest = Path.Combine(steam, "steamapps", profile.ManifestName);
                Directory.CreateDirectory(Path.GetDirectoryName(manifest)); File.WriteAllText(manifest, "\"AppState\" { \"installdir\" \"Original " + profile.Id + "\" }");
                byte[] originalManifest = File.ReadAllBytes(manifest);
                var state = files.Prepare(steam, manifest, exe, metadata, owner, false, null, native);
                LaunchOptions.Prepare(state, owner); App.Save(files.StatePath, state); LaunchOptions.Apply(state); files.Commit(state);
                Check(Path.GetFileName(state.RuntimeExecutable) == "steam-bridge.exe" && File.ReadAllText(state.RuntimeExecutable) == "bridge fixture" && File.ReadAllText(Path.Combine(state.BridgeDirectory, state.SteamExecutable)) == "real game fixture", "bridge is separate from unchanged native starter for " + profile.Id);
                metadata.Build = "200"; metadata.Depots[(profile.AppId + 1).ToString()] = "456";
                files.Synchronize(state, exe, metadata, owner, native);
                var acf = KeyValues.Child(KeyValues.Parse(File.ReadAllText(manifest)), "AppState");
                Check(KeyValues.String(acf, "appid") == profile.AppId.ToString() && KeyValues.String(acf, "buildid") == "200" && File.ReadAllBytes(state.OriginalManifestBackup).SequenceEqual(originalManifest), "version sync targets correct app and preserves first backup " + profile.Id);
                services.Add(files); states.Add(state);
            }
            Check(File.ReadAllText(config).Contains("// keep comments") && File.ReadAllText(config).Contains("\"730\" { \"LaunchOptions\" \"-untouched\" }"), "launch option edits preserve unrelated text verbatim");
            services[0].Restore(states[0]); LaunchOptions.Restore(states[0]); services[0].FinishRestore();
            Check(File.Exists(services[1].StatePath) && File.Exists(states[1].ManifestPath) && File.ReadAllText(config).Contains("--bridge wuthering-waves"), "Endfield restore leaves Wuthering installation and launch options intact");
            services[1].Restore(states[1]); LaunchOptions.Restore(states[1]); services[1].FinishRestore();
            var options = KeyValues.Child(KeyValues.Child(KeyValues.Child(KeyValues.Child(KeyValues.Child(KeyValues.Parse(File.ReadAllText(config)), "UserLocalConfigStore"), "Software"), "Valve"), "Steam"), "apps");
            Check(KeyValues.String(KeyValues.Child(options, "4732690"), "LaunchOptions") == "-old \"中文\"" && KeyValues.String(KeyValues.Child(options, "3513350"), "LaunchOptions") == null, "restore recovers original options and removes previously absent ones");
            Throws(() => GameProfile.Wuthering.ValidateExecutable(@"..\launcher.exe"), "reject executable path traversal");
            string launcher = Path.Combine(root, "wu", "launcher.exe"), version = Path.Combine(root, "wu", "3.0.1.0");
            Directory.CreateDirectory(Path.Combine(version, "Assets")); File.WriteAllText(launcher, "fixture"); File.WriteAllText(Path.Combine(version, "launcher_main.dll"), "fixture");
            byte[] settings = Encoding.UTF8.GetBytes("{\"gameId\":\"G152\"}"); for (int i = 0; i < settings.Length; i++) settings[i] ^= 0x63;
            File.WriteAllText(Path.Combine(version, "Assets", "KRApp.conf"), Convert.ToBase64String(settings));
            Check(WutheringLauncher.ValidLauncher(launcher), "recognize CN Kuro launcher from public settings without loading DLLs");
            File.WriteAllText(Path.Combine(version, "Assets", "KRApp.conf"), "{\"gameId\":\"G153\"}");
            Check(!WutheringLauncher.ValidLauncher(launcher), "reject other Kuro distribution");
        }
        private static void QaqrTests(string root)
        {
            var legacy = App.Json.Deserialize<RuntimeConfig>("{\"GameId\":\"endfield\",\"Launcher\":\"original.exe\"}");
            Check(LaunchMethod.Normalize(legacy.LaunchMethod) == LaunchMethod.Official, "legacy config retains official launcher mode");
            Check(!App.Json.Deserialize<RuntimeConfig>("{\"LaunchMethod\":\"qaqr\"}").QaqrSteamManaged, "existing QAQR config keeps independent mode until opted in");
            string folder = Path.Combine(root, "QAQR 空 格"), source = Path.Combine(folder, QaqrLauncher.FileName), random = Path.Combine(folder, "r123456789abc.exe");
            string app = Path.Combine(folder, "resources", "app"), userData = Path.Combine(root, "existing-profile");
            Directory.CreateDirectory(Path.Combine(app, "out", "main")); Directory.CreateDirectory(userData);
            File.Copy(System.Reflection.Assembly.GetExecutingAssembly().Location, source); File.Copy(source, random);
            File.WriteAllText(Path.Combine(app, "package.json"), "{\"name\":\"qaq-revival\",\"main\":\"./out/main/index.js\"}");
            File.WriteAllText(Path.Combine(app, "out", "main", "index.js"), "fixture");
            string configPath = Path.Combine(userData, "config.json");
            string endfield = Path.Combine(root, "official", "games", "Arknights Endfield", "Endfield.exe");
            string config = App.Json.Serialize(new { activeGameId = "wuthering-waves", randomLaunch = new { manager = true, xxmi = true }, games = new[] { new { id = "endfield", gamePath = endfield }, new { id = "wuthering-waves", gamePath = "D:\\fixture\\Wuthering Waves.exe" } } });
            File.WriteAllText(configPath, config);
            bool ready; Detection.ClientStatus(GameProfile.Endfield, null, endfield, "official", LaunchMethod.Qaqr, source, out ready);
            Check(ready && QaqrLauncher.FindGame(GameProfile.Endfield, source, userData) == endfield && File.ReadAllText(configPath) == config, "QAQR detects chosen game's real path without changing its profile or random settings");
            Check(QaqrLauncher.ResolveUserData(source, "ignored", userData) == userData && QaqrLauncher.ResolveUserData(source, userData, null) == userData && QaqrLauncher.ResolveUserData(source, null, null) == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QAQ-Revival"), "QAQR respects environment/saved profile and uses roaming default");
            var environment = new Dictionary<string, string>();
            var steamKeys = new[] { "SteamAppId", "SteamGameId", "SteamOverlayGameId" };
            System.Diagnostics.ProcessStartInfo managedLaunch;
            foreach (string key in steamKeys.Concat(new[] { "ELECTRON_RUN_AS_NODE" })) environment[key] = Environment.GetEnvironmentVariable(key);
            try
            {
                foreach (string key in steamKeys) Environment.SetEnvironmentVariable(key, "3513350");
                Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", "1");
                var launch = QaqrLauncher.StartInfo(source, userData);
                managedLaunch = QaqrLauncher.StartInfo(source, userData, true);
                Check(launch.FileName == source && launch.WorkingDirectory == folder && launch.Arguments == "" && !launch.UseShellExecute && !launch.EnvironmentVariables.ContainsKey("ELECTRON_RUN_AS_NODE") && steamKeys.All(k => !launch.EnvironmentVariables.ContainsKey(k)) && launch.EnvironmentVariables["QAQR_USER_DATA"] == userData, "independent QAQR strips inherited Steam and Node identity");
                Check(managedLaunch.FileName == source && managedLaunch.Arguments == "" && !managedLaunch.UseShellExecute && !managedLaunch.EnvironmentVariables.ContainsKey("ELECTRON_RUN_AS_NODE") && steamKeys.All(k => managedLaunch.EnvironmentVariables[k] == "3513350" && Environment.GetEnvironmentVariable(k) == "3513350"), "managed QAQR preserves every Steam identity without changing the parent environment");
            }
            finally { foreach (var pair in environment) Environment.SetEnvironmentVariable(pair.Key, pair.Value); }
            var scan = new DetectionResult { GameId = "endfield", ChannelId = "official", LaunchMethod = LaunchMethod.Qaqr, QaqrPath = source, QaqrUserData = userData, Game = endfield };
            var saved = App.Json.Deserialize<RuntimeConfig>(App.Json.Serialize(InstallService.RuntimeSettings(scan, "fixture-task")));
            Check(saved.LaunchMethod == LaunchMethod.Qaqr && saved.QaqrPath == source && saved.QaqrUserData == userData && saved.Launcher == null && saved.Game == endfield, "QAQR configuration roundtrip preserves independent launcher/profile fields");
            scan.QaqrSteamManaged = true;
            saved = App.Json.Deserialize<RuntimeConfig>(App.Json.Serialize(InstallService.RuntimeSettings(scan, "fixture-task")));
            Check(saved.QaqrSteamManaged, "Steam management selection survives settings persistence");
            string digest;
            using (var stream = File.OpenRead(random)) using (var sha = System.Security.Cryptography.SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            string marker = Path.Combine(folder, ".r123456789abc.exe.runtime.json");
            App.Save(marker, new { version = 2, source = QaqrLauncher.FileName, executable = Path.GetFileName(random), sha256 = digest, sourceSha256 = digest, activated = true });
            var processes = new QaqrProcesses(source);
            string oldEntry = Path.Combine(folder, QaqrLauncher.LegacyFileName);
            File.Copy(source, oldEntry);
            Check(QaqrLauncher.Valid(oldEntry) && new QaqrProcesses(oldEntry).IsManager(source, ""), "old shortcuts can hand off to Mira.exe");
            App.Save(marker, new { version = 2, source = QaqrLauncher.LegacyFileName, executable = Path.GetFileName(random), sha256 = digest, sourceSha256 = digest });
            Check(processes.IsManager(random, ""), "old manager markers are still recognized");
            App.Save(marker, new { version = 2, source = QaqrLauncher.FileName, executable = Path.GetFileName(random), sha256 = digest, sourceSha256 = digest, activated = true });
            Check(processes.IsManager(random, Arguments.Quote(random)) && !processes.IsManager(random, Arguments.Quote(random) + " --type=renderer") && !processes.IsManager(Path.Combine(root, "elsewhere", Path.GetFileName(random)), ""), "random manager identity excludes renderer and another installation");
            App.Save(marker, new { version = 2, source = QaqrLauncher.FileName, executable = Path.GetFileName(random), sha256 = new string('0', 64), sourceSha256 = digest });
            Check(!processes.IsManager(random, ""), "random image digest mismatch is not a QAQR main process");
            App.Save(marker, new { version = 2, source = QaqrLauncher.FileName, executable = Path.GetFileName(random), sha256 = digest, sourceSha256 = digest, activated = false });
            managedLaunch.Arguments = "--qaqr-fixture handoff " + Arguments.Quote(folder); managedLaunch.CreateNoWindow = true;
            using (var bootstrap = System.Diagnostics.Process.Start(managedLaunch))
            {
                Check(bootstrap.WaitForExit(10000) && bootstrap.ExitCode == 0, "stable QAQR fixture hands off and exits");
                string pidPath = Path.Combine(folder, "pid.txt"); var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!File.Exists(pidPath) && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(50);
                using (var child = System.Diagnostics.Process.GetProcessById(Int32.Parse(File.ReadAllText(pidPath))))
                {
                    try
                    {
                        Check(processes.Running(), "live random main process is tracked after initial process exits");
                        var inherited = QaqrLauncher.ReadObject(Path.Combine(folder, "environment.json"));
                        Check(steamKeys.All(k => KeyValues.String(inherited, k) == "3513350") && KeyValues.String(inherited, "UserData") == userData, "Steam identity and QAQR profile reach the random-name child process");
                    }
                    finally { if (!child.WaitForExit(8000) && Detection.Same(BridgeRuntime.ImagePath(child.Id), random)) { child.Kill(); child.WaitForExit(); } }
                }
            }
            DateTime now = DateTime.UtcNow; var session = new QaqrSession(now);
            Check(!session.Finished(now, true, false) && !session.Finished(now.AddSeconds(20), false, false) && !session.Finished(now.AddSeconds(21), true, true), "session survives random-name handoff until selected game starts");
            Check(!session.Finished(now.AddSeconds(22), false, true) && session.Finished(now.AddSeconds(25), true, false), "game can outlive manager and session ends even while shared QAQR remains open");
            var cancelled = new QaqrSession(now);
            Check(cancelled.Finished(now.AddSeconds(31), false, false), "failed/closed QAQR launch stops waiting after handoff grace");
            var managed = new QaqrSession(now, true);
            Check(!managed.Finished(now, true, false) && !managed.Finished(now.AddSeconds(1), false, true) && !managed.Finished(now.AddSeconds(5), true, false), "managed session stays active for either the game or QAQR");
            Check(!managed.Finished(now.AddSeconds(6), false, false) && managed.Finished(now.AddSeconds(7), false, false), "managed session ends after both QAQR and the game exit");
        }
    }
}
