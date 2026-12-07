using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace receive_function_keys
{
    public partial class Form1 : Form
    {
        private GlobalKeyboardHook _globalKeyboardHook;
        private ConfigRoot _config;
        private readonly ConcurrentDictionary<string, ManualResetEventSlim> _heldTriggers =
            new ConcurrentDictionary<string, ManualResetEventSlim>();

        public Form1()
        {
            InitializeComponent();

            this.ShowInTaskbar = false;
            this.WindowState = FormWindowState.Minimized;

            // Load Config
            _config = ConfigLoader.Load();

            // Initialize Hook
            try
            {
                _globalKeyboardHook = new GlobalKeyboardHook();
                _globalKeyboardHook.KeyDown += OnGlobalKeyDown;
                _globalKeyboardHook.KeyUp += OnGlobalKeyUp;
                _globalKeyboardHook.Hook();
                Logger.Log("Application started. Hook initialized.", _config.Settings.LoggingEnabled);
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to initialize hook: {ex.Message}", _config.Settings.LoggingEnabled);
                MessageBox.Show("キーボードフックの初期化に失敗しました。", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Application.Exit();
            }
        }

        private void OnGlobalKeyDown(object sender, GlobalKeyEventArgs e)
        {
            // Convert Keys to string (e.g., "F13")
            string keyName = e.Key.ToString();

            if (_config.Actions.ContainsKey(keyName))
            {
                // Mark as handled to block the key from reaching other applications
                e.Handled = true;

                // Ignore auto-repeat while the trigger key is held down
                if (_heldTriggers.ContainsKey(keyName))
                {
                    return;
                }

                var released = new ManualResetEventSlim(false);
                _heldTriggers[keyName] = released;

                // Start diagnostic tracing of all key events while the action runs
                if (_config.Settings.LoggingEnabled)
                {
                    Interlocked.Increment(ref _traceUsers);
                    _globalKeyboardHook.DiagnosticTrace = msg => Logger.Log(msg, true);
                    Logger.Log($"[trace] start (trigger {keyName} DOWN)", true);
                }

                // Execute actions asynchronously to avoid blocking the hook thread
                var actions = _config.Actions[keyName];
                Task.Run(() =>
                {
                    Logger.Log($"Trigger key detected: {keyName}", _config.Settings.LoggingEnabled);

                    // Wait until the trigger key and all modifier keys are released.
                    // When the trigger comes from a remapped shortcut (e.g. PowerToys
                    // Ctrl+F9 -> F13), the physical Ctrl is still held at this point and
                    // would combine with the keys we send (Alt becomes Ctrl+Alt, which
                    // breaks PowerPoint's key tips).
                    WaitForKeysReleased(released);

                    if (_config.Settings.LoggingEnabled)
                    {
                        Logger.Log($"[trace] foreground: {GetForegroundInfo()}", true);
                    }

                    ExecuteActions(actions);

                    if (_config.Settings.LoggingEnabled)
                    {
                        // Keep tracing a little longer to catch late events
                        Thread.Sleep(1500);
                        if (Interlocked.Decrement(ref _traceUsers) == 0)
                        {
                            _globalKeyboardHook.DiagnosticTrace = null;
                        }
                        Logger.Log("[trace] end", true);
                    }
                });
            }
        }

        private int _traceUsers;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static string GetForegroundInfo()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                GetWindowThreadProcessId(hwnd, out uint pid);
                using (var p = Process.GetProcessById((int)pid))
                {
                    return $"{p.ProcessName} (pid {pid}, hwnd 0x{hwnd.ToInt64():X})";
                }
            }
            catch (Exception ex)
            {
                return $"unknown ({ex.Message})";
            }
        }

        private void WaitForKeysReleased(ManualResetEventSlim triggerReleased)
        {
            const int timeoutMs = 3000;
            var sw = Stopwatch.StartNew();

            if (!triggerReleased.Wait(timeoutMs))
            {
                Logger.Log("Timed out waiting for trigger key release.", _config.Settings.LoggingEnabled);
            }

            while (_globalKeyboardHook.AnyPhysicalModifierDown || KeySender.AnyModifierPressed())
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    Logger.Log("Timed out waiting for modifier keys release.", _config.Settings.LoggingEnabled);
                    break;
                }
                Thread.Sleep(10);
            }

            // Give the target application a moment to settle after the key releases
            Thread.Sleep(50);
        }

        private void OnGlobalKeyUp(object sender, GlobalKeyEventArgs e)
        {
            // Convert Keys to string (e.g., "F13")
            string keyName = e.Key.ToString();

            if (_config.Actions.ContainsKey(keyName))
            {
                // Mark as handled to block the key Up event from reaching other applications
                e.Handled = true;

                if (_heldTriggers.TryRemove(keyName, out var released))
                {
                    released.Set();
                }
            }
        }

        private void ExecuteActions(List<ActionStep> steps)
        {
            foreach (var step in steps)
            {
                if (step.Type.Equals("key", StringComparison.OrdinalIgnoreCase))
                {
                    // Parse key
                    try
                    {
                        // Use KeysConverter to parse strings like "Alt", "Ctrl+C", "F13"
                        Keys k = (Keys)new KeysConverter().ConvertFromString(step.Value);
                        KeySender.SendKey(k, _config.Settings.KeyHoldTime);
                        Logger.Log($"Action executed: SendKey {step.Value}", _config.Settings.LoggingEnabled);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Error parsing key: {step.Value}. {ex.Message}", _config.Settings.LoggingEnabled);
                    }
                }
                else if (step.Type.Equals("input", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(step.Value))
                    {
                        KeySender.SendText(step.Value);
                        Logger.Log($"Action executed: SendText {step.Value}", _config.Settings.LoggingEnabled);
                    }
                }
                else if (step.Type.Equals("wait", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(step.Value, out int waitTime))
                    {
                        System.Threading.Thread.Sleep(waitTime);
                        Logger.Log($"Action executed: Wait {waitTime}ms", _config.Settings.LoggingEnabled);
                    }
                }
            }
        }

        // 起動時にフォームを一瞬も表示させないための核心部分
        protected override void SetVisibleCore(bool value)
        {
            if (!this.IsHandleCreated)
            {
                value = false;
                CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        private void 終了ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // タスクトレイのアイコンを明示的に非表示にする
            notifyIcon1.Visible = false;

            _globalKeyboardHook?.Dispose();
            Logger.Log("Application exiting.", _config.Settings.LoggingEnabled);

            // プロセスを完全に終了させる
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _globalKeyboardHook?.Dispose();
            base.OnFormClosing(e);
        }
    }
}
