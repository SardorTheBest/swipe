using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Swipe
{
    // Один элемент папки, как его видит Windows.
    public sealed class Ent
    {
        public string Name;
        public uint Attr;
        public uint Tag;
        public long Size;
        public long Mtime; // FILETIME

        public bool IsDir { get { return (Attr & 0x10) != 0; } }
        // Облачная заготовка OneDrive/iCloud: содержимого на диске нет.
        public bool CloudOnly { get { return (Attr & (0x400000u | 0x40000u | 0x1000u)) != 0; } }
        // Любая ссылка (junction, symlink и т. п.), кроме меток облачных папок.
        public bool IsLink { get { return (Attr & 0x400) != 0 && (Tag & 0xFFFF0FFFu) != 0x9000001Au; } }
        public bool InCloudFolder { get { return (Attr & 0x400) != 0 && (Tag & 0xFFFF0FFFu) == 0x9000001Au; } }
        public bool Hidden { get { return (Attr & 0x2) != 0; } }
        public bool System { get { return (Attr & 0x4) != 0; } }
    }

    public sealed class FileFacts
    {
        public uint Attr;
        public long Size, Mtime, Ctime;
        public string Id;       // том + номер файла
        public uint Links;
        public string FinalPath; // куда путь ведёт на самом деле
    }

    public static unsafe class Fs
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindData
        {
            public uint Attr;
            public uint C1, C2, A1, A2, W1, W2;
            public uint SizeHi, SizeLo;
            public uint R0, R1;
            public fixed char Name[260];
            public fixed char Alt[14];
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HandleInfo
        {
            public uint Attr;
            public uint C1, C2, A1, A2, W1, W2;
            public uint Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int level, FindData* data, int op, IntPtr filter, int flags);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool FindNextFileW(IntPtr h, FindData* data);
        [DllImport("kernel32")]
        static extern bool FindClose(IntPtr h);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr tmpl);
        [DllImport("kernel32")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GetFileInformationByHandle(IntPtr h, out HandleInfo info);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder buf, uint len, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string name, out uint high);
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        static extern uint GetLongPathNameW(string s, StringBuilder buf, uint len);

        static readonly IntPtr Bad = new IntPtr(-1);

        public static string Long(string p) { return p.StartsWith(@"\\") ? p : @"\\?\" + p; }

        public static string Expand(string p)
        {
            var sb = new StringBuilder(1024);
            uint n = GetLongPathNameW(p, sb, 1024);
            return (n > 0 && n < 1024 ? sb.ToString() : p).TrimEnd('\\');
        }

        // Содержимое папки или null, если её нельзя прочитать.
        public static List<Ent> List(string dir)
        {
            FindData d;
            IntPtr h = FindFirstFileExW(Long(dir.TrimEnd('\\')) + @"\*", 1, &d, 0, IntPtr.Zero, 2);
            if (h == Bad) return null;
            var res = new List<Ent>();
            try
            {
                do
                {
                    if (d.Name[0] == '.' && (d.Name[1] == 0 || (d.Name[1] == '.' && d.Name[2] == 0))) continue;
                    var e = new Ent();
                    e.Name = new string(d.Name);
                    e.Attr = d.Attr;
                    e.Tag = (d.Attr & 0x400) != 0 ? d.R0 : 0;
                    e.Size = ((long)d.SizeHi << 32) | d.SizeLo;
                    e.Mtime = ((long)d.W2 << 32) | d.W1;
                    res.Add(e);
                } while (FindNextFileW(h, &d));
            }
            finally { FindClose(h); }
            return res;
        }

        // Точные сведения о файле без чтения содержимого и без скачивания из облака.
        public static FileFacts Facts(string path)
        {
            IntPtr h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000 | 0x00100000, IntPtr.Zero);
            if (h == Bad) return null;
            try
            {
                HandleInfo i;
                if (!GetFileInformationByHandle(h, out i)) return null;
                var f = new FileFacts();
                f.Attr = i.Attr;
                f.Size = ((long)i.SizeHi << 32) | i.SizeLo;
                f.Mtime = ((long)i.W2 << 32) | i.W1;
                f.Ctime = ((long)i.C2 << 32) | i.C1;
                f.Id = i.Volume.ToString("x8") + "-" + i.IndexHi.ToString("x8") + i.IndexLo.ToString("x8");
                f.Links = i.Links;
                var sb = new StringBuilder(2048);
                uint n = GetFinalPathNameByHandleW(h, sb, 2048, 0);
                string fp = n > 0 && n < 2048 ? sb.ToString() : "";
                f.FinalPath = fp.StartsWith(@"\\?\") ? fp.Substring(4) : fp;
                return f;
            }
            finally { CloseHandle(h); }
        }

        // Сколько файл занимает на диске (важно для сжатых и разреженных).
        public static long OnDisk(string path, long size, uint attr)
        {
            if ((attr & (0x200u | 0x800u)) == 0) return size;
            uint hi;
            uint lo = GetCompressedFileSizeW(Long(path), out hi);
            if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return size;
            return ((long)hi << 32) | lo;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateHardLinkW(string link, string file, IntPtr sec);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool MoveFileW(string from, string to);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetFileInformationByHandle(IntPtr h, int cls, ref uint data, int size);

        // Снимает одно имя файла, только если у тех же данных есть ещё хотя бы одно. Последнее имя не снимет никогда.
        public static bool DropExtraLink(string path)
        {
            IntPtr h = CreateFileW(Long(path), 0x10000 | 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
            if (h == Bad) return false;
            try
            {
                HandleInfo i;
                if (!GetFileInformationByHandle(h, out i) || i.Links < 2) return false;
                uint how = 0x1 | 0x2 | 0x10; // удалить имя, даже если файл «только для чтения»
                return SetFileInformationByHandle(h, 21, ref how, 4);
            }
            finally { CloseHandle(h); }
        }

        public static bool Exists(string path)
        {
            return Facts(path) != null;
        }

        public static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        }
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem2
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent([MarshalAs(UnmanagedType.IUnknown)] out object ppsi);
        void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes(uint mask, out uint attrs);
        void Compare([MarshalAs(UnmanagedType.IUnknown)] object psi, uint hint, out int order);
        void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreWithCreateObject(int flags, IntPtr unk, ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreForKeys(IntPtr keys, uint n, int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(IntPtr key, ref Guid riid, out IntPtr ppv);
        void Update(IntPtr pbc);
        void GetProperty(ref PropKey key, IntPtr pv);
        void GetCLSID(ref PropKey key, out Guid clsid);
        void GetFileTime(ref PropKey key, out long ft);
        void GetInt32(ref PropKey key, out int i);
        void GetString(ref PropKey key, [MarshalAs(UnmanagedType.LPWStr)] out string s);
        [PreserveSig] int GetUInt32(ref PropKey key, out uint u);
        [PreserveSig] int GetUInt64(ref PropKey key, out ulong u);
        [PreserveSig] int GetBool(ref PropKey key, out int b);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PropKey
    {
        public Guid Fmt; public uint Pid;
        public PropKey(string g, uint p) { Fmt = new Guid(g); Pid = p; }
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes(uint mask, out uint attrs);
        void Compare(IShellItem psi, uint hint, out int order);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint f, IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostRenameItem(uint f, IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem c);
        [PreserveSig] int PreMoveItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostMoveItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem c);
        [PreserveSig] int PreCopyItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostCopyItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem c);
        [PreserveSig] int PreDeleteItem(uint f, IShellItem i);
        [PreserveSig] int PostDeleteItem(uint f, IShellItem i, int hr, IShellItem c);
        [PreserveSig] int PreNewItem(uint f, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostNewItem(uint f, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, [MarshalAs(UnmanagedType.LPWStr)] string t, uint a, int hr, IShellItem c);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string msg);
        void SetProgressDialog(IntPtr dlg);
        void SetProperties(IntPtr props);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        void MoveItems(IntPtr items, IShellItem dest);
        void CopyItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        void CopyItems(IntPtr items, IShellItem dest);
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem dest, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string tmpl, IFileOperationProgressSink sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
