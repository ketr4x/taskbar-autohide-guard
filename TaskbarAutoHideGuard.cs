using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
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
                int dismissed = PopupDismisser.DismissAllMatchingPopups("manual --once");
                bool restored = TaskbarHelper.EnsureAutoHideEnabled("manual --once");
                Log(string.Format(
                    "One-shot check: dismissed={0}, restored={1}.",
                    dismissed,
                    restored
                ));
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

    internal static class PopupDismisser
    {
        private const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;
        private const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x00000020;
        private const uint EXPLORER_AUTOHIDE_CONFLICT_RES_ID = 705;
        private const uint WM_COMMAND = 0x0111;
        private const uint TDM_CLICK_BUTTON = 0x0466;
        private const int IDOK = 1;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int LoadString(IntPtr hInstance, uint uID, StringBuilder lpBuffer, int nBufferMax);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private static readonly string LocalizedConflictText = LoadExplorerConflictString();

        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        }

        private static string LoadExplorerConflictString()
        {
            try
            {
                string explorerPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe"
                );
                IntPtr hMod = LoadLibraryEx(
                    explorerPath,
                    IntPtr.Zero,
                    LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE
                );
                if (hMod == IntPtr.Zero) return string.Empty;
                try
                {
                    var sb = new StringBuilder(512);
                    int len = LoadString(hMod, EXPLORER_AUTOHIDE_CONFLICT_RES_ID, sb, sb.Capacity);
                    if (len > 0)
                    {
                        return Normalize(sb.ToString());
                    }
                }
                finally
                {
                    FreeLibrary(hMod);
                }
            }
            catch
            {
                // Fall back to known substrings.
            }
            return string.Empty;
        }

        private static bool MatchesConflictMessage(string text)
        {
            string norm = Normalize(text);
            if (norm.Length == 0) return false;

            if (!string.IsNullOrEmpty(LocalizedConflictText) &&
                norm.IndexOf(LocalizedConflictText, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            // Fallbacks for English and Polish in case resource loading fails
            return norm.IndexOf("already hidden on this side of your screen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   norm.IndexOf("only one auto-hide toolbar per side", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   norm.IndexOf("ukryty pasek narz", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool DialogContainsConflictText(IntPtr hWnd)
        {
            // 1. Check legacy Win32 Static child controls (fast path)
            bool matchedStatic = false;
            EnumChildWindows(hWnd, (child, lParam) =>
            {
                var childCls = new StringBuilder(64);
                GetClassName(child, childCls, childCls.Capacity);
                if (string.Equals(childCls.ToString(), "Static", StringComparison.OrdinalIgnoreCase))
                {
                    var sb = new StringBuilder(512);
                    if (GetWindowText(child, sb, sb.Capacity) > 0 && MatchesConflictMessage(sb.ToString()))
                    {
                        matchedStatic = true;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (matchedStatic) return true;

            // 2. ShellMessageBoxW on Windows 11 renders as a TaskDialog (DirectUIHWND),
            // where text is only exposed through UI Automation, not GetWindowText.
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hWnd);
                if (root == null) return false;

                AutomationElementCollection texts = root.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)
                );
                foreach (AutomationElement el in texts)
                {
                    string name = el.Current.Name;
                    if (MatchesConflictMessage(name))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Dialog may have closed while inspecting.
            }

            return false;
        }

        public static bool TryDismissIfMatching(IntPtr hWnd, string source, bool allowAnyProcessForTest = false)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd) || !IsWindowVisible(hWnd)) return false;

            var cls = new StringBuilder(64);
            GetClassName(hWnd, cls, cls.Capacity);
            if (!string.Equals(cls.ToString(), "#32770", StringComparison.Ordinal))
            {
                return false;
            }

            if (!allowAnyProcessForTest)
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                try
                {
                    using (Process proc = Process.GetProcessById((int)pid))
                    {
                        if (!string.Equals(proc.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
                catch
                {
                    return false;
                }
            }

            if (!DialogContainsConflictText(hWnd)) return false;

            PostMessage(hWnd, WM_COMMAND, (IntPtr)IDOK, IntPtr.Zero);
            PostMessage(hWnd, TDM_CLICK_BUTTON, (IntPtr)IDOK, IntPtr.Zero);
            Program.Log("Dismissed Explorer auto-hide conflict popup (HWND=0x" + hWnd.ToInt64().ToString("X") + ", via " + source + ").");
            return true;
        }

        public static int DismissAllMatchingPopups(string source)
        {
            int count = 0;
            EnumWindows((hWnd, lParam) =>
            {
                if (TryDismissIfMatching(hWnd, source))
                {
                    count++;
                }
                return true;
            }, IntPtr.Zero);
            return count;
        }
    }

    internal sealed class GuardWindow : NativeWindow, IDisposable
    {
        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_POWERBROADCAST = 0x0218;
        private const int WM_WTSSESSION_CHANGE = 0x02B1;

        private const int PBT_APMSUSPEND = 0x0004;
        private const int PBT_APMRESUMECRITICAL = 0x0006;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;

        private const int WTS_CONSOLE_CONNECT = 0x1;
        private const int WTS_SESSION_UNLOCK = 0x8;
        private const int NOTIFY_FOR_THIS_SESSION = 0;

        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        private const uint EVENT_SYSTEM_DIALOGSTART = 0x0010;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private static readonly Guid GUID_SESSION_DISPLAY_STATUS = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
        private static readonly Guid GUID_MONITOR_POWER_ON = new Guid("02731015-4510-4526-99E6-E5A17EBD1AEA");

        // Wait until monitor handshakes finish settling before restoring auto-hide.
        private static readonly int[] CheckDelaysMs = new[] { 1500, 4000, 8000, 14000 };

        private delegate void WinEventDelegate(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime
        );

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

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin,
            uint eventMax,
            IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc,
            uint idProcess,
            uint idThread,
            uint dwFlags
        );

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private readonly uint _taskbarCreatedMsg;
        private readonly IntPtr _hConsoleDisplay;
        private readonly IntPtr _hSessionDisplay;
        private readonly IntPtr _hMonitorPower;
        private readonly bool _wtsRegistered;
        private readonly WinEventDelegate _dialogHookDelegate;
        private readonly IntPtr _hDialogHook;
        private readonly System.Windows.Forms.Timer _checkTimer;
        private readonly System.Windows.Forms.Timer _popupSweepTimer;

        private bool _displayIsOn = true;
        private int _suppressedOffScreenDisplayChanges;
        private int _checkStepIndex;
        private string _pendingReason = "startup";
        private string _popupSweepReason = "dialog";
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

            _dialogHookDelegate = OnDialogStart;
            _hDialogHook = SetWinEventHook(
                EVENT_SYSTEM_DIALOGSTART,
                EVENT_SYSTEM_DIALOGSTART,
                IntPtr.Zero,
                _dialogHookDelegate,
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS
            );

            _checkTimer = new System.Windows.Forms.Timer();
            _checkTimer.Tick += OnCheckTimerTick;

            // Defer UI Automation inspection off the WinEvent callback by 120ms so
            // DirectUIHWND has finished initializing its text tree.
            _popupSweepTimer = new System.Windows.Forms.Timer { Interval = 120 };
            _popupSweepTimer.Tick += OnPopupSweepTimerTick;

            // Dismiss any already-open conflict dialog and verify initial state.
            PopupDismisser.DismissAllMatchingPopups("startup");
            ScheduleBurst("startup");
        }

        private void SchedulePopupSweep(string reason, int delayMs)
        {
            _popupSweepReason = reason;
            _popupSweepTimer.Stop();
            _popupSweepTimer.Interval = delayMs;
            _popupSweepTimer.Start();
        }

        private void OnPopupSweepTimerTick(object sender, EventArgs e)
        {
            _popupSweepTimer.Stop();
            try
            {
                PopupDismisser.DismissAllMatchingPopups(_popupSweepReason);
            }
            catch (Exception ex)
            {
                Program.Log("Popup sweep error: " + ex.Message);
            }
        }

        private void OnDialogStart(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            SchedulePopupSweep("EVENT_SYSTEM_DIALOGSTART", 120);
        }

        private void OnDisplayOff(string source)
        {
            if (!_displayIsOn) return;
            _displayIsOn = false;
            _suppressedOffScreenDisplayChanges = 0;
            _checkTimer.Stop();
            Program.Log("Event: " + source + " -> OFF (pausing auto-hide restores until wake)");
        }

        private void OnDisplayOn(string source)
        {
            bool wasOff = !_displayIsOn;
            _displayIsOn = true;
            if (wasOff)
            {
                Program.Log(string.Format(
                    "Event: {0} -> ON (suppressed {1} off-screen WM_DISPLAYCHANGE events)",
                    source,
                    _suppressedOffScreenDisplayChanges
                ));
                _suppressedOffScreenDisplayChanges = 0;
            }
            else
            {
                Program.Log("Event: " + source + " -> ON");
            }
            PopupDismisser.DismissAllMatchingPopups(source);
            ScheduleBurst(source);
        }

        private void ScheduleBurst(string reason)
        {
            if (!_displayIsOn) return;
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

            if (!_displayIsOn)
            {
                return;
            }

            try
            {
                string stepReason = _pendingReason + " +" + CheckDelaysMs[_checkStepIndex] + "ms";
                PopupDismisser.DismissAllMatchingPopups(stepReason);
                TaskbarHelper.EnsureAutoHideEnabled(stepReason);
            }
            catch (Exception ex)
            {
                Program.Log("Check error: " + ex.Message);
            }

            _checkStepIndex++;
            if (_checkStepIndex < CheckDelaysMs.Length)
            {
                int elapsed = (int)(DateTime.UtcNow - _burstStartUtc).TotalMilliseconds;
                int nextDelay = Math.Max(250, CheckDelaysMs[_checkStepIndex] - elapsed);
                _checkTimer.Interval = nextDelay;
                _checkTimer.Start();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreatedMsg != 0 && m.Msg == (int)_taskbarCreatedMsg)
            {
                Program.Log("Event: TaskbarCreated (explorer restarted)");
                SchedulePopupSweep("TaskbarCreated", 200);
                ScheduleBurst("TaskbarCreated");
            }
            else if (m.Msg == WM_DISPLAYCHANGE)
            {
                SchedulePopupSweep("WM_DISPLAYCHANGE", 300);
                if (!_displayIsOn)
                {
                    _suppressedOffScreenDisplayChanges++;
                }
                else
                {
                    Program.Log("Event: WM_DISPLAYCHANGE");
                    ScheduleBurst("WM_DISPLAYCHANGE");
                }
            }
            else if (m.Msg == WM_WTSSESSION_CHANGE)
            {
                int evt = m.WParam.ToInt32();
                if (evt == WTS_SESSION_UNLOCK || evt == WTS_CONSOLE_CONNECT)
                {
                    string name = evt == WTS_SESSION_UNLOCK ? "WTS_SESSION_UNLOCK" : "WTS_CONSOLE_CONNECT";
                    OnDisplayOn(name);
                }
            }
            else if (m.Msg == WM_POWERBROADCAST)
            {
                int wParam = m.WParam.ToInt32();
                if (wParam == PBT_APMSUSPEND)
                {
                    OnDisplayOff("PBT_APMSUSPEND");
                }
                else if (wParam == PBT_APMRESUMEAUTOMATIC || wParam == PBT_APMRESUMESUSPEND || wParam == PBT_APMRESUMECRITICAL)
                {
                    OnDisplayOn("PowerResume(" + wParam + ")");
                }
                else if (wParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                {
                    var pbs = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(m.LParam, typeof(POWERBROADCAST_SETTING));
                    int val = pbs.DataLength >= 4
                        ? Marshal.ReadInt32(m.LParam, Marshal.OffsetOf(typeof(POWERBROADCAST_SETTING), "Data").ToInt32())
                        : pbs.Data;

                    string name = null;
                    if (pbs.PowerSetting == GUID_SESSION_DISPLAY_STATUS) name = "SessionDisplayStatus";
                    else if (pbs.PowerSetting == GUID_CONSOLE_DISPLAY_STATE) name = "ConsoleDisplayState";
                    else if (pbs.PowerSetting == GUID_MONITOR_POWER_ON) name = "MonitorPowerOn";

                    if (name != null)
                    {
                        if (val == 0)
                        {
                            OnDisplayOff(name);
                        }
                        else if (val == 1)
                        {
                            OnDisplayOn(name);
                        }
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
            _popupSweepTimer.Stop();
            _popupSweepTimer.Dispose();

            if (_hDialogHook != IntPtr.Zero) UnhookWinEvent(_hDialogHook);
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
