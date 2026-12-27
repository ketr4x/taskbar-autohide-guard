using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TaskbarAutoHideGuard
{
    internal static class Program
    {
        private const string MutexName = @"Local\TaskbarAutoHideGuard_SingleInstance";
        private static readonly string AppDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TaskbarAutoHideFix"
        );
        private static readonly string LogPath = Path.Combine(AppDir, "guard.log");

        [STAThread]
        private static int Main(string[] args)
        {
            Directory.CreateDirectory(AppDir);

            bool onceMode = false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--once", StringComparison.OrdinalIgnoreCase))
                {
                    onceMode = true;
                }
            }

            if (onceMode)
            {
                bool restored = TaskbarHelper.EnsureAutoHideEnabled("manual --once");
                Log(restored ? "One-shot check: restored auto-hide." : "One-shot check: auto-hide already enabled.");
                return 0;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Log("TaskbarAutoHideGuard started (PID=" + Process.GetCurrentProcess().Id + ").");
                using (var guardWindow = new GuardWindow())
                {
                    Application.Run();
                }
                Log("TaskbarAutoHideGuard exiting.");
            }

            return 0;
        }

        internal static void Log(string message)
        {
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 131072)
                {
                    string backup = LogPath + ".old";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(LogPath, backup);
                }
                File.AppendAllText(
                    LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine
                );
            }
            catch
            {
                // Logging must never crash the guard.
            }
        }
    }

    internal static class TaskbarHelper
    {
        private const uint ABM_GETSTATE = 0x00000004;
        private const uint ABM_SETSTATE = 0x0000000A;
        private const int ABS_AUTOHIDE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")]
        private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        public static bool IsAutoHideEnabled(out IntPtr trayHwnd)
        {
            trayHwnd = FindWindow("Shell_TrayWnd", null);
            if (trayHwnd == IntPtr.Zero)
            {
                return true; // Explorer not ready yet; skip.
            }

            var abd = new APPBARDATA
            {
                cbSize = Marshal.SizeOf(typeof(APPBARDATA)),
                hWnd = trayHwnd
            };
            int state = (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
            return (state & ABS_AUTOHIDE) != 0;
        }

        public static bool EnsureAutoHideEnabled(string reason)
        {
            IntPtr trayHwnd;
            if (IsAutoHideEnabled(out trayHwnd))
            {
                return false;
            }
            if (trayHwnd == IntPtr.Zero)
            {
                return false;
            }

            var abd = new APPBARDATA
            {
                cbSize = Marshal.SizeOf(typeof(APPBARDATA)),
                hWnd = trayHwnd,
                lParam = (IntPtr)ABS_AUTOHIDE
            };
            SHAppBarMessage(ABM_SETSTATE, ref abd);

            IntPtr unused;
            bool nowEnabled = IsAutoHideEnabled(out unused);
            Program.Log("Detected auto-hide OFF after [" + reason + "]; re-enabled via ABM_SETSTATE (verified=" + nowEnabled + ").");
            return true;
        }
    }

    internal sealed class GuardWindow : NativeWindow, IDisposable
    {
        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_POWERBROADCAST = 0x0218;
        private const int WM_WTSSESSION_CHANGE = 0x02B1;

        private const int PBT_APMRESUMECRITICAL = 0x0006;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;

        private const int WTS_CONSOLE_CONNECT = 0x1;
        private const int WTS_SESSION_UNLOCK = 0x8;
        private const int NOTIFY_FOR_THIS_SESSION = 0;

        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private static readonly Guid GUID_SESSION_DISPLAY_STATUS = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
        private static readonly Guid GUID_MONITOR_POWER_ON = new Guid("02731015-4510-4526-99E6-E5A17EBD1AEA");

        private static readonly int[] CheckDelaysMs = new[] { 500, 1500, 3000, 6000, 10000, 15000 };

        [StructLayout(LayoutKind.Sequential)]
        private struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public byte Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern uint RegisterWindowMessage(string lpString);

        private readonly uint _taskbarCreatedMsg;
        private readonly IntPtr _hConsoleDisplay;
        private readonly IntPtr _hSessionDisplay;
        private readonly IntPtr _hMonitorPower;
        private readonly bool _wtsRegistered;
        private readonly System.Windows.Forms.Timer _checkTimer;

        private int _checkStepIndex;
        private string _pendingReason = "startup";
        private DateTime _burstStartUtc;
        private bool _disposed;

        public GuardWindow()
        {
            // Normal hidden top-level window (NOT HWND_MESSAGE) so it receives broadcast
            // messages such as WM_DISPLAYCHANGE, WM_POWERBROADCAST, and TaskbarCreated.
            var cp = new CreateParams
            {
                Caption = "TaskbarAutoHideGuardHiddenWindow",
                Style = 0,
                ExStyle = 0,
                X = 0,
                Y = 0,
                Width = 0,
                Height = 0
            };
            CreateHandle(cp);

            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

            Guid g1 = GUID_CONSOLE_DISPLAY_STATE;
            Guid g2 = GUID_SESSION_DISPLAY_STATUS;
            Guid g3 = GUID_MONITOR_POWER_ON;
            _hConsoleDisplay = RegisterPowerSettingNotification(Handle, ref g1, DEVICE_NOTIFY_WINDOW_HANDLE);
            _hSessionDisplay = RegisterPowerSettingNotification(Handle, ref g2, DEVICE_NOTIFY_WINDOW_HANDLE);
            _hMonitorPower = RegisterPowerSettingNotification(Handle, ref g3, DEVICE_NOTIFY_WINDOW_HANDLE);
            _wtsRegistered = WTSRegisterSessionNotification(Handle, NOTIFY_FOR_THIS_SESSION);

            _checkTimer = new System.Windows.Forms.Timer();
            _checkTimer.Tick += OnCheckTimerTick;

            // Check once shortly after logon/startup as well.
            ScheduleBurst("startup");
        }

        private void ScheduleBurst(string reason)
        {
            _pendingReason = reason;
            _burstStartUtc = DateTime.UtcNow;
            _checkStepIndex = 0;
            _checkTimer.Stop();
            _checkTimer.Interval = CheckDelaysMs[0];
            _checkTimer.Start();
        }

        private void OnCheckTimerTick(object sender, EventArgs e)
        {
            _checkTimer.Stop();

            try
            {
                TaskbarHelper.EnsureAutoHideEnabled(_pendingReason + " +" + CheckDelaysMs[_checkStepIndex] + "ms");
            }
            catch (Exception ex)
            {
                Program.Log("Check error: " + ex.Message);
            }

            _checkStepIndex++;
            if (_checkStepIndex < CheckDelaysMs.Length)
            {
                int elapsed = (int)(DateTime.UtcNow - _burstStartUtc).TotalMilliseconds;
                int nextDelay = Math.Max(200, CheckDelaysMs[_checkStepIndex] - elapsed);
                _checkTimer.Interval = nextDelay;
                _checkTimer.Start();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreatedMsg != 0 && m.Msg == (int)_taskbarCreatedMsg)
            {
                Program.Log("Event: TaskbarCreated (explorer restarted)");
                ScheduleBurst("TaskbarCreated");
            }
            else if (m.Msg == WM_DISPLAYCHANGE)
            {
                Program.Log("Event: WM_DISPLAYCHANGE");
                ScheduleBurst("WM_DISPLAYCHANGE");
            }
            else if (m.Msg == WM_WTSSESSION_CHANGE)
            {
                int evt = m.WParam.ToInt32();
                if (evt == WTS_SESSION_UNLOCK || evt == WTS_CONSOLE_CONNECT)
                {
                    string name = evt == WTS_SESSION_UNLOCK ? "WTS_SESSION_UNLOCK" : "WTS_CONSOLE_CONNECT";
                    Program.Log("Event: " + name);
                    ScheduleBurst(name);
                }
            }
            else if (m.Msg == WM_POWERBROADCAST)
            {
                int wParam = m.WParam.ToInt32();
                if (wParam == PBT_APMRESUMEAUTOMATIC || wParam == PBT_APMRESUMESUSPEND || wParam == PBT_APMRESUMECRITICAL)
                {
                    Program.Log("Event: WM_POWERBROADCAST resume (" + wParam + ")");
                    ScheduleBurst("PowerResume");
                }
                else if (wParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                {
                    var pbs = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(m.LParam, typeof(POWERBROADCAST_SETTING));
                    int val = pbs.DataLength >= 4
                        ? Marshal.ReadInt32(m.LParam, Marshal.OffsetOf(typeof(POWERBROADCAST_SETTING), "Data").ToInt32())
                        : pbs.Data;

                    if (pbs.PowerSetting == GUID_SESSION_DISPLAY_STATUS && val == 1)
                    {
                        Program.Log("Event: GUID_SESSION_DISPLAY_STATUS -> ON");
                        ScheduleBurst("SessionDisplayOn");
                    }
                    else if (pbs.PowerSetting == GUID_CONSOLE_DISPLAY_STATE && val == 1)
                    {
                        Program.Log("Event: GUID_CONSOLE_DISPLAY_STATE -> ON");
                        ScheduleBurst("ConsoleDisplayOn");
                    }
                    else if (pbs.PowerSetting == GUID_MONITOR_POWER_ON && val == 1)
                    {
                        Program.Log("Event: GUID_MONITOR_POWER_ON -> ON");
                        ScheduleBurst("MonitorPowerOn");
                    }
                }
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _checkTimer.Stop();
            _checkTimer.Dispose();

            if (_hConsoleDisplay != IntPtr.Zero) UnregisterPowerSettingNotification(_hConsoleDisplay);
            if (_hSessionDisplay != IntPtr.Zero) UnregisterPowerSettingNotification(_hSessionDisplay);
            if (_hMonitorPower != IntPtr.Zero) UnregisterPowerSettingNotification(_hMonitorPower);
            if (_wtsRegistered && Handle != IntPtr.Zero) WTSUnRegisterSessionNotification(Handle);

            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
