using System.Diagnostics;

namespace Starward.Helpers;

/// <summary>
/// 游戏运行期间压低启动器自身进程的调度优先级，把 CPU 时间片让给游戏。
/// 只影响当前进程，不碰游戏进程；权限不足时静默跳过，绝不影响启动流程。
/// </summary>
internal static class ProcessPriorityHelper
{

    /// <summary>
    /// 游戏启动后调用：降到低于正常，后台挂机时不再和游戏抢 CPU。
    /// </summary>
    public static void LowerForGame()
    {
        try
        {
            Process current = Process.GetCurrentProcess();
            if (current.PriorityClass != ProcessPriorityClass.BelowNormal)
            {
                current.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
        }
        catch { }
    }


    /// <summary>
    /// 游戏全部退出后调用：恢复正常优先级，避免启动器自身界面变迟钝。
    /// </summary>
    public static void RestoreNormal()
    {
        try
        {
            Process current = Process.GetCurrentProcess();
            if (current.PriorityClass != ProcessPriorityClass.Normal)
            {
                current.PriorityClass = ProcessPriorityClass.Normal;
            }
        }
        catch { }
    }


}
