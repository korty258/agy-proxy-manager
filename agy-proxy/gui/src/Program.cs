using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AgyProxyManager
{
    internal static class Program
    {
        public static readonly int WmShowMain = RegisterWindowMessage("AgyProxyManager_ShowMainWindow_v1");

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string message);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool selfTest = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase))
                    {
                        selfTest = true;
                        break;
                    }
                }
            }

            if (selfTest)
            {
                return RunSelfTest();
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\AgyProxyManager_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    PostMessage((IntPtr)0xFFFF, WmShowMain, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    MessageBox.Show("界面异常: " + e.Exception.Message, "agy-proxy 控制台", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };

                ProxyPaths paths = ProxyPaths.Resolve();
                Application.Run(new MainForm(paths));
                return 0;
            }
        }

        private static int RunSelfTest()
        {
            try
            {
                ProxyPaths paths = ProxyPaths.Resolve();
                if (string.IsNullOrEmpty(paths.AgyMihomoScript) || !System.IO.File.Exists(paths.AgyMihomoScript))
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] agy-mihomo.ps1 not found: " + paths.AgyMihomoScript);
                    return 2;
                }
                if (string.IsNullOrEmpty(paths.UninstallScript) || !System.IO.File.Exists(paths.UninstallScript))
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] uninstall-proxy.ps1 not found: " + paths.UninstallScript);
                    return 3;
                }

                // Verify YAML outlet parser against config.example.yaml (or user config.yaml)
                string sampleYaml = System.IO.File.Exists(paths.ExampleConfig) ? paths.ExampleConfig : paths.BaseConfig;
                List<string> outlets = ProxyPaths.ReadAvailableOutlets(sampleYaml);
                if (outlets.Count == 0)
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] Failed to parse outlets from: " + sampleYaml);
                    return 4;
                }

                // Verify preferences round-trip (including Unicode emoji node name)
                string tmpPrefs = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agy-prefs-test-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    string emojiNode = "\uD83C\uDDEF\uD83C\uDDF5 Sample | 01";
                    ProxyPaths.SavePreferencesTo(tmpPrefs, emojiNode, "rule");
                    UserPreferences loaded = ProxyPaths.LoadPreferencesFrom(tmpPrefs);
                    if (!string.Equals(loaded.Outlet, emojiNode, StringComparison.Ordinal) ||
                        !string.Equals(loaded.Mode, "rule", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("[SELF-TEST FAIL] Preferences round-trip mismatch.");
                        return 4;
                    }
                }
                finally
                {
                    try { if (System.IO.File.Exists(tmpPrefs)) System.IO.File.Delete(tmpPrefs); } catch { }
                }

                StatusSnapshot snap = StatusMonitor.Collect(paths);
                string layoutInfo = "";
                using (MainForm form = new MainForm(paths, false))
                {
                    form.CreateControl();
                    form.PerformLayout();
                    form.ApplySnapshot(snap);
                    layoutInfo = form.VerifySelectorLayout();
                }

                // Verify ScriptRunner UTF-8 capture (no mojibake, no CLIXML)
                string utf8Script = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agy-utf8-test-" + Guid.NewGuid().ToString("N") + ".ps1");
                try
                {
                    System.IO.File.WriteAllText(utf8Script, "Write-Host 'Antigravity-Proxy 自检 体检 中文输出正常'\r\n", new System.Text.UTF8Encoding(true));
                    ScriptRunResult utf8Res = ScriptRunner.RunPowerShellFileAsync(utf8Script, "", System.IO.Path.GetTempPath(), null).Result;
                    string outStr = utf8Res != null && utf8Res.Output != null ? utf8Res.Output : "";
                    bool hasTitle = outStr.IndexOf("Antigravity-Proxy", StringComparison.Ordinal) >= 0;
                    bool hasCn = outStr.IndexOf("中文输出正常", StringComparison.Ordinal) >= 0;
                    bool hasBad = outStr.IndexOf('\uFFFD') >= 0;
                    bool hasClixml = outStr.IndexOf("#< CLIXML", StringComparison.Ordinal) >= 0;
                    if (!hasTitle || !hasCn || hasBad || hasClixml)
                    {
                        Console.Error.WriteLine("[SELF-TEST FAIL] UTF-8 capture check failed: " + outStr);
                        return 5;
                    }
                }
                finally
                {
                    try { if (System.IO.File.Exists(utf8Script)) System.IO.File.Delete(utf8Script); } catch { }
                }

                string quoted = ScriptRunner.QuoteArg("US $1 `test` 'a'");
                if (!string.Equals(quoted, "'US $1 `test` ''a'''", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] QuoteArg mismatch: " + quoted);
                    return 6;
                }

                // Verify ScriptRunner does NOT hang when a script spawns a background grandchild inheriting handles
                string tmpScript = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agy-pipe-test-" + Guid.NewGuid().ToString("N") + ".ps1");
                string tmpOut = tmpScript + ".out.log";
                string tmpErr = tmpScript + ".err.log";
                int spawnedPid = 0;
                try
                {
                    string body =
                        "$p = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c ping -n 6 127.0.0.1 >nul' -WindowStyle Hidden " +
                        "-RedirectStandardOutput '" + tmpOut.Replace("'", "''") + "' " +
                        "-RedirectStandardError '" + tmpErr.Replace("'", "''") + "' -PassThru\r\n" +
                        "Write-Host ('SPAWNED_PID=' + $p.Id)\r\n";
                    System.IO.File.WriteAllText(tmpScript, body, new System.Text.UTF8Encoding(true));

                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    ScriptRunResult pipeRes = ScriptRunner.RunPowerShellFileAsync(tmpScript, "", System.IO.Path.GetTempPath(), null).Result;
                    sw.Stop();
                    if (pipeRes != null && pipeRes.Output != null)
                    {
                        int idx = pipeRes.Output.IndexOf("SPAWNED_PID=", StringComparison.Ordinal);
                        if (idx >= 0)
                        {
                            string tail = pipeRes.Output.Substring(idx + 12).Trim();
                            string[] parts = tail.Split(new char[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length > 0) int.TryParse(parts[0], out spawnedPid);
                        }
                    }
                    if (pipeRes == null || pipeRes.ExitCode != 0 ||
                        spawnedPid <= 0 ||
                        sw.ElapsedMilliseconds > 3500)
                    {
                        Console.Error.WriteLine("[SELF-TEST FAIL] Inherited-pipe return check failed: pid=" + spawnedPid + ", elapsed=" + sw.ElapsedMilliseconds + "ms");
                        return 7;
                    }
                }
                finally
                {
                    if (spawnedPid > 0)
                    {
                        try
                        {
                            using (System.Diagnostics.Process gp = System.Diagnostics.Process.GetProcessById(spawnedPid))
                            {
                                if (!gp.HasExited) gp.Kill();
                            }
                        }
                        catch { }
                    }
                    try { if (System.IO.File.Exists(tmpScript)) System.IO.File.Delete(tmpScript); } catch { }
                    try { if (System.IO.File.Exists(tmpOut)) System.IO.File.Delete(tmpOut); } catch { }
                    try { if (System.IO.File.Exists(tmpErr)) System.IO.File.Delete(tmpErr); } catch { }
                }

                Console.WriteLine("[SELF-TEST OK] SampleOutlets=" + outlets.Count +
                    ", Layout=(" + layoutInfo + ")" +
                    ", HostTun=" + snap.HostTunActive +
                    ", Overall=" + snap.Overall +
                    ", Prefs=OK, Utf8=OK, QuoteArg=OK, PipeDetach=OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] " + ex);
                return 1;
            }
        }
    }
}
