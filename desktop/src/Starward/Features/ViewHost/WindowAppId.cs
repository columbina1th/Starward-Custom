using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Starward.Features.ViewHost;

/// <summary>
/// 给窗口设置应用用户模型 ID (AUMID)。
/// 任务栏固定项(快捷方式)与运行窗口必须使用同一个 AUMID，
/// Windows 才会把它们合并成一个任务栏按钮；否则点击固定项会多出一个图标。
/// 全部用 unsafe 指针完成，避免依赖在特定运行时/trim 配置下可能缺失的 Marshal 方法。
/// </summary>
internal static unsafe class WindowAppId
{
    // 任务栏固定项(快捷方式)指向的是外层启动壳 Starward.exe，Windows 用它的完整路径作为隐式 AUMID。
    // 因此运行窗口必须使用同一个路径作为 AUMID，两者才会合并成一个任务栏按钮，图标也能正常显示。
    // 这里从当前内层程序目录向上找到外层启动壳，动态推导，安装目录/版本变化都能自动适配。
    public static readonly string AppId = ResolveLauncherAumid();

    private static string ResolveLauncherAumid()
    {
        try
        {
            string? procPath = Environment.ProcessPath;
            string startDir = !string.IsNullOrEmpty(procPath)
                ? Path.GetDirectoryName(procPath) ?? AppContext.BaseDirectory
                : AppContext.BaseDirectory;
            string selfPath = procPath is null ? string.Empty : Path.GetFullPath(procPath);
            // 从上一级目录开始：当前内层 app-v<版本> 目录里也有一个 Starward.exe，必须跳过它。
            DirectoryInfo? dir = new DirectoryInfo(startDir).Parent;
            for (int i = 0; i < 4 && dir is not null; i++)
            {
                string candidate = Path.GetFullPath(Path.Combine(dir.FullName, "Starward.exe"));
                if (File.Exists(candidate)
                    && !string.Equals(candidate, selfPath, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            // 推导失败时退回自身路径，至少是一个真实存在的 exe，不会出现空白图标的假 ID。
        }
        return Environment.ProcessPath ?? AppContext.BaseDirectory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    // PKEY_AppUserModelID (System.AppUserModel.ID): fmtid=9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3, pid=5
    private static readonly PROPERTYKEY PKEY_AppUserModelID = new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 5,
    };

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IntPtr ppv);

    [DllImport("ole32.dll")]
    private static extern IntPtr CoTaskMemAlloc(UIntPtr cb);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetValueDelegate(IntPtr pThis, ref PROPERTYKEY key, IntPtr pValue);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CommitDelegate(IntPtr pThis);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr pThis);

    public static bool SetForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        IntPtr pStore = IntPtr.Zero;
        try
        {
            Guid iidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            int hr = SHGetPropertyStoreForWindow(hwnd, ref iidPropertyStore, out pStore);
            if (hr < 0 || pStore == IntPtr.Zero)
            {
                return false;
            }

            IntPtr vtable = *(IntPtr*)pStore;
            IntPtr setValuePtr = *(IntPtr*)(vtable + IntPtr.Size * 6);
            IntPtr commitPtr = *(IntPtr*)(vtable + IntPtr.Size * 7);
            var setValue = (SetValueDelegate)Marshal.GetDelegateForFunctionPointer(setValuePtr, typeof(SetValueDelegate));
            var commit = (CommitDelegate)Marshal.GetDelegateForFunctionPointer(commitPtr, typeof(CommitDelegate));

            PROPERTYKEY key = PKEY_AppUserModelID;

            // PROPVARIANT: 32 字节, vt=VT_LPWSTR(31) @0, pwszVal @8
            byte* pValueBuf = stackalloc byte[32];
            for (int i = 0; i < 32; i++) pValueBuf[i] = 0;
            *(ushort*)pValueBuf = 31;

            int chars = AppId.Length + 1;
            IntPtr pString = CoTaskMemAlloc((UIntPtr)(chars * 2));
            fixed (char* src = AppId)
            {
                char* dst = (char*)pString;
                for (int i = 0; i < chars; i++) dst[i] = src[i];
            }
            *(IntPtr*)(pValueBuf + 8) = pString;

            int setHr = setValue(pStore, ref key, (IntPtr)pValueBuf);
            int commitHr = setHr >= 0 ? commit(pStore) : -1;

            CoTaskMemFree(pString);
            return setHr >= 0 && commitHr >= 0;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (pStore != IntPtr.Zero)
            {
                IntPtr vtable = *(IntPtr*)pStore;
                IntPtr releasePtr = *(IntPtr*)(vtable + IntPtr.Size * 2);
                var release = (ReleaseDelegate)Marshal.GetDelegateForFunctionPointer(releasePtr, typeof(ReleaseDelegate));
                release(pStore);
            }
        }
    }
}
