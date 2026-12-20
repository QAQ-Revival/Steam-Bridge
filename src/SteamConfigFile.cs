using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Threading;

namespace EndfieldSteamBridge
{
    // Keep the entire directory chain open without delete sharing. Inspect each
    // component itself before opening its child, including the Steam root.
    internal sealed class SteamConfigFile : IDisposable
    {
        private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
        private const uint ReadAttributesAndTraverse = 0xA0, GenericRead = 0x80000000;
        private const int FileRenameInfo = 3, FileDispositionInfo = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public FileAttributes Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] buffer, int size);

        private readonly List<SafeFileHandle> parents = new List<SafeFileHandle>();
        private readonly string path;
        private readonly FileInfo identity;
        private readonly byte[] original;
        private readonly Encoding encoding;
        private readonly FileSecurity security;
        public readonly string Text;

        private static IOException Failure(int code)
        {
            return new IOException("无法安全访问 Steam 启动选项。", new Win32Exception(code));
        }

        internal static void CheckEntry(FileAttributes attributes, uint links, bool directory)
        {
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                ((attributes & FileAttributes.Directory) != 0) != directory || (!directory && links != 1))
                throw new InvalidDataException("Steam 启动选项路径包含链接或文件类型异常，已停止操作。");
        }

        private static FileInfo Inspect(SafeFileHandle handle, bool directory)
        {
            FileInfo info;
            if (!GetFileInformationByHandle(handle, out info)) throw Failure(Marshal.GetLastWin32Error());
            CheckEntry(info.Attributes, info.Links, directory);
            return info;
        }

        private static SafeFileHandle Open(string name, bool directory)
        {
            var file = CreateFile(name, directory ? ReadAttributesAndTraverse : GenericRead,
                directory ? FileShare.ReadWrite : FileShare.Read, IntPtr.Zero, FileMode.Open,
                OpenReparsePoint | (directory ? BackupSemantics : 0), IntPtr.Zero);
            if (file.IsInvalid) throw Failure(Marshal.GetLastWin32Error());
            return file;
        }

        internal SteamConfigFile(string steamRoot, ulong owner, string savedPath, bool writable = false)
        {
            if (String.IsNullOrWhiteSpace(steamRoot) || !Absolute(steamRoot) || !Absolute(savedPath))
                throw new InvalidDataException("Steam 启动选项路径无效。");
            path = Path.GetFullPath(LaunchOptions.ConfigPath(steamRoot, owner));
            if (!Detection.Same(savedPath, path)) throw new InvalidDataException("Steam 启动选项路径无效。");
            try
            {
                var chain = new Stack<string>();
                for (string dir = Path.GetDirectoryName(path); dir != null; dir = Path.GetDirectoryName(dir))
                    chain.Push(dir);
                foreach (string dir in chain)
                {
                    var handle = Open(dir, true);
                    parents.Add(handle);
                    Inspect(handle, true);
                }
                using (var handle = Open(path, false))
                {
                    identity = Inspect(handle, false);
                    using (var stream = new FileStream(handle, FileAccess.Read))
                    using (var reader = new BinaryReader(stream))
                    {
                        original = reader.ReadBytes(checked((int)stream.Length));
                        if (writable)
                        {
                            // The temporary file must not broaden access to account settings.
                            security = new FileSecurity();
                            security.SetSecurityDescriptorBinaryForm(stream.GetAccessControl().GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
                        }
                    }
                }
                using (var reader = new StreamReader(new MemoryStream(original), new UTF8Encoding(false, true), true))
                {
                    Text = reader.ReadToEnd();
                    encoding = reader.CurrentEncoding;
                }
            }
            catch { Dispose(); throw; }
        }

        private static bool Absolute(string value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            string root = Path.GetPathRoot(value.Replace('/', '\\'));
            return root != null && !root.StartsWith(@"\\?\") && !root.StartsWith(@"\\.\") &&
                ((root.Length == 3 && root[1] == ':' && root[2] == '\\') || root.StartsWith(@"\\"));
        }

        private void CheckOriginal()
        {
            foreach (var parent in parents) Inspect(parent, true);
            using (var handle = Open(path, false))
            {
                FileInfo current = Inspect(handle, false);
                using (var stream = new FileStream(handle, FileAccess.Read))
                using (var reader = new BinaryReader(stream))
                {
                    if (current.Volume != identity.Volume || current.IndexHigh != identity.IndexHigh ||
                        current.IndexLow != identity.IndexLow || stream.Length != original.Length ||
                        !original.SequenceEqual(reader.ReadBytes(original.Length)))
                        throw new InvalidOperationException("Steam 用户设置在操作期间已更改，已保留。请重试。");
                }
            }
        }

        public void Replace(string text)
        {
            if (text == Text) return;
            if (security == null || parents.Count == 0) throw new InvalidOperationException("Steam 启动选项未以写入方式打开。");
            foreach (var parent in parents) Inspect(parent, true);
            string temp = Path.Combine(Path.GetDirectoryName(path), ".steam-bridge-" + Guid.NewGuid().ToString("N") + ".tmp");
            var access = FileSystemRights.Write | FileSystemRights.ReadAttributes | FileSystemRights.Delete;
            using (var stream = new FileStream(temp, FileMode.CreateNew, access, FileShare.None, 4096, FileOptions.None, security))
            {
                SafeFileHandle handle = stream.SafeFileHandle;
                bool moved = false;
                try
                {
                    Inspect(handle, false);
                    byte[] preamble = encoding.GetPreamble(), content = encoding.GetBytes(text);
                    stream.Write(preamble, 0, preamble.Length);
                    stream.Write(content, 0, content.Length);
                    stream.Flush(true);

                    // FILE_RENAME_INFO: aligned ReplaceIfExists, null RootDirectory,
                    // DWORD byte length, then the absolute UTF-16 name. Rename the
                    // opened file itself. Never reopen or delete a temp by name.
                    byte[] name = Encoding.Unicode.GetBytes(path);
                    int offset = 2 * IntPtr.Size;
                    byte[] rename = new byte[offset + 4 + name.Length];
                    rename[0] = 1;
                    BitConverter.GetBytes(name.Length).CopyTo(rename, offset);
                    name.CopyTo(rename, offset + 4);
                    for (int attempt = 0; ; attempt++)
                    {
                        Inspect(handle, false);
                        CheckOriginal();
                        if (SetFileInformationByHandle(handle, FileRenameInfo, rename, rename.Length))
                        { moved = true; return; }
                        int code = Marshal.GetLastWin32Error();
                        if (attempt >= 6 || (code != 32 && code != 33 && code != 1175)) throw Failure(code);
                        Thread.Sleep(40 << attempt);
                    }
                }
                finally
                {
                    if (!moved && !SetFileInformationByHandle(handle, FileDispositionInfo, new byte[] { 1 }, 1))
                        throw Failure(Marshal.GetLastWin32Error());
                }
            }
        }

        public void Dispose()
        {
            for (int i = parents.Count - 1; i >= 0; i--) parents[i].Dispose();
            parents.Clear();
        }
    }
}
