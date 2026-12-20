using System;
using System.IO;

namespace EndfieldSteamBridge
{
    internal static class LaunchOptions
    {
        private static string[] Keys(Installation state)
        { return new[] { "UserLocalConfigStore", "Software", "Valve", "Steam", "apps", GameProfile.Get(state.GameId).AppId.ToString(), "LaunchOptions" }; }
        public static string ConfigPath(string steam, ulong owner)
        { return Path.Combine(steam, "userdata", ((uint)owner).ToString(), "config", "localconfig.vdf"); }

        public static void Prepare(Installation state, ulong owner)
        {
            string path = ConfigPath(state.SteamRoot, owner);
            using (var config = new SteamConfigFile(state.SteamRoot, owner, path))
                state.OriginalLaunchOptions = Read(config.Text, Keys(state));
            state.SteamId = owner;
            state.LaunchOptionsPath = path;
            state.ManagedLaunchOptions = Arguments.Quote(state.RuntimeExecutable) + " --bridge " + GameProfile.Get(state.GameId).Id + " -- %command%";
        }

        public static void Validate(Installation state)
        {
            if (state.LaunchOptionsPath == null) return; // 0.2.x restore
            Edit(state, false, null);
        }
        public static void Apply(Installation state) { Edit(state, true, state.ManagedLaunchOptions); }
        public static void Restore(Installation state)
        {
            if (state.LaunchOptionsPath == null) return;
            Edit(state, true, state.OriginalLaunchOptions);
        }

        private static string Read(string text, string[] keys)
        {
            var node = KeyValues.Parse(text);
            for (int i = 0; i < keys.Length - 1; i++) node = KeyValues.Child(node, keys[i]);
            return KeyValues.String(node, keys[keys.Length - 1]);
        }

        private static void Edit(Installation state, bool write, string value)
        {
            using (var config = new SteamConfigFile(state.SteamRoot, state.SteamId, state.LaunchOptionsPath, write))
            {
                string[] keys = Keys(state);
                string current = Read(config.Text, keys);
                if (current != state.ManagedLaunchOptions && current != state.OriginalLaunchOptions)
                    throw new InvalidOperationException("Steam 启动选项已被手动更改，已保留。请先在游戏属性中恢复工具设置的启动选项再重试。");
                if (write) config.Replace(KeyValues.EditString(config.Text, keys, value));
            }
        }
    }
}
