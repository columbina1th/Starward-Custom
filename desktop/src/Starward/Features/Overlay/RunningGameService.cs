using Starward.Core;
using Starward.Features.GamepadControl;
using Starward.Helpers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Timers;
using Vanara.PInvoke;

namespace Starward.Features.Overlay;

internal static class RunningGameService
{

    private static readonly Lock _runningGameLock = new();


    private static readonly List<RunningGame> _runningGames = new();


    // 游戏退出检测定时器：默认 100ms 轮询太密，后台挂机时每秒做 10 次跨进程查询，
    // 白耗 CPU 还会和游戏抢调度。2 秒感知退出对玩家完全无感。
    private static readonly System.Timers.Timer _timer = new(2000);


    private static RunningGame? _latestActiveGame;


    private static readonly User32.WinEventProc hookProc;


    static RunningGameService()
    {
        _timer.Elapsed += CheckGameExit;
        hookProc = new User32.WinEventProc(WinEventProc);
    }



    public static void AddRuninngGame(GameBiz gameBiz, Process process)
    {
        try
        {
            lock (_runningGameLock)
            {
                if (_runningGames.FirstOrDefault(x => x.Pid == process.Id) is not RunningGame runningGame)
                {
                    runningGame = new RunningGame(gameBiz, process);
                    runningGame.WinEventHook = User32.SetWinEventHook(User32.EventConstant.EVENT_SYSTEM_FOREGROUND, User32.EventConstant.EVENT_SYSTEM_FOREGROUND, HINSTANCE.NULL, hookProc, (uint)process.Id, 0, User32.WINEVENT.WINEVENT_OUTOFCONTEXT);
                    _runningGames.Add(runningGame);
                    _latestActiveGame = runningGame;
                    Debug.WriteLine($"Added running game: {runningGame.Name} ({runningGame.Pid})");
                }
                GamepadController.DisableGamepadGuideButtonForGameBarBecauseOfGameStart();
                _timer.Start();
            }
            // 游戏运行中压低启动器优先级，后台时把 CPU 让给游戏。
            // 放在锁外，避免系统调用延长持锁时间。
            ProcessPriorityHelper.LowerForGame();
        }
        catch { }
    }



    public static RunningGame? GetLatestActiveGame()
    {
        return _latestActiveGame;
    }


    public static int GetRunningGameCount()
    {
        return _runningGames.Count;
    }


    private static void CheckGameExit(object? sender, ElapsedEventArgs e)
    {
        lock (_runningGameLock)
        {
            for (int i = 0; i < _runningGames.Count; i++)
            {
                RunningGame runningGame = _runningGames[i];
                // HasExited 在进程对象失效时会抛异常；定时器线程未捕获异常会终结整个启动器，
                // 这里兜底当成"已退出"，保证清理流程照常走完。
                bool exited;
                try
                {
                    exited = runningGame.Process.HasExited;
                }
                catch
                {
                    exited = true;
                }
                if (exited)
                {
                    User32.UnhookWinEvent(runningGame.WinEventHook);
                    _runningGames.RemoveAt(i);
                    if (_latestActiveGame?.Pid == runningGame.Pid)
                    {
                        _latestActiveGame = null;
                    }
                    i--; // 删除后回退索引，避免跳过下一个元素
                    Debug.WriteLine($"Running game exited: {runningGame.Name} ({runningGame.Pid})");
                }
            }
            if (_runningGames.Count == 0)
            {
                // 没有游戏了就停表并恢复优先级，否则空表也会一直空转轮询。
                _timer.Stop();
                ProcessPriorityHelper.RestoreNormal();
                _overlayWindow?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (_overlayWindow?.AppWindow is not null)
                    {
                        _overlayWindow.Close();
                    }
                });
                GamepadController.RestoreGamepadGuideButtonForGameBarBecauseOfGameExit();
            }
        }
    }



    private static OverlayWindow? _overlayWindow;


    public static bool OpenOverlayWindow()
    {
        return false;
        if (_latestActiveGame is null || _latestActiveGame.WindowHandle is 0 || User32.IsIconic(_latestActiveGame.WindowHandle))
        {
            return false;
        }
        if (_overlayWindow?.AppWindow is null)
        {
            _overlayWindow = new OverlayWindow();
        }
        _overlayWindow.ShowActive(_latestActiveGame);
        return true;
    }



    private static void WinEventProc(User32.HWINEVENTHOOK hWinEventHook, User32.EventConstant winEvent, HWND hwnd, User32.ObjectIdentifier idObject, int idChild, uint idEventThread, uint dwmsEventTime)
    {
        // 回调在独立线程触发，CheckGameExit 同时会增删列表，必须用同一把锁保护。
        lock (_runningGameLock)
        {
            if (_runningGames.FirstOrDefault(x => x.WinEventHook == hWinEventHook) is RunningGame runningGame)
            {
                _latestActiveGame = runningGame;
                Debug.WriteLine($"Set to foreground: {runningGame.Name}");
            }
        }
    }


}
