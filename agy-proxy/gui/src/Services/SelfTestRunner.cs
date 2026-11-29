using AgyProxyManager.Models;
using AgyProxyManager.Services;

namespace AgyProxyManager;

public static class SelfTestRunner
{
    public static int Run()
    {
        try
        {
            ProxyPaths paths = ProxyPaths.Resolve();
            if (string.IsNullOrEmpty(paths.AgyMihomoScript) || !File.Exists(paths.AgyMihomoScript))
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] agy-mihomo.ps1 not found: " + paths.AgyMihomoScript);
                return 2;
            }
            if (string.IsNullOrEmpty(paths.UninstallScript) || !File.Exists(paths.UninstallScript))
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] uninstall-proxy.ps1 not found: " + paths.UninstallScript);
                return 3;
            }

            string sampleYaml = File.Exists(paths.ExampleConfig) ? paths.ExampleConfig : paths.BaseConfig;
            List<string> outlets = ProxyPaths.ReadAvailableOutlets(sampleYaml);
            if (outlets.Count == 0)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] Failed to parse outlets from: " + sampleYaml);
                return 4;
            }

            string tmpPrefs = Path.Combine(Path.GetTempPath(), $"agy-prefs-test-{Guid.NewGuid():N}.json");
            try
            {
                const string emojiNode = "\uD83C\uDDEF\uD83C\uDDF5 Sample | 01";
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
                try { if (File.Exists(tmpPrefs)) File.Delete(tmpPrefs); } catch { }
            }

            StatusSnapshot snap = StatusMonitor.Collect(paths);

            if (!TrayIconService.VerifyIconGeneration())
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] Win32 HICON shield generation failed.");
                return 8;
            }

            string utf8Script = Path.Combine(Path.GetTempPath(), $"agy-utf8-test-{Guid.NewGuid():N}.ps1");
            try
            {
                File.WriteAllText(utf8Script, "Write-Host 'Antigravity-Proxy 自检 体检 中文输出正常'\r\n", new System.Text.UTF8Encoding(true));
                ScriptRunResult utf8Res = ScriptRunner.RunPowerShellFileAsync(utf8Script, "", Path.GetTempPath(), null).GetAwaiter().GetResult();
                string outStr = utf8Res.Output ?? string.Empty;
                bool hasTitle = outStr.Contains("Antigravity-Proxy", StringComparison.Ordinal);
                bool hasCn = outStr.Contains("中文输出正常", StringComparison.Ordinal);
                bool hasBad = outStr.Contains('\uFFFD');
                bool hasClixml = outStr.Contains("#< CLIXML", StringComparison.Ordinal);
                if (!hasTitle || !hasCn || hasBad || hasClixml)
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] UTF-8 capture check failed: " + outStr);
                    return 5;
                }
            }
            finally
            {
                try { if (File.Exists(utf8Script)) File.Delete(utf8Script); } catch { }
            }

            string quoted = ScriptRunner.QuoteArg("US $1 `test` 'a'");
            if (!string.Equals(quoted, "'US $1 `test` ''a'''", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] QuoteArg mismatch: " + quoted);
                return 6;
            }

            string tmpScript = Path.Combine(Path.GetTempPath(), $"agy-pipe-test-{Guid.NewGuid():N}.ps1");
            string tmpOut = tmpScript + ".out.log";
            string tmpErr = tmpScript + ".err.log";
            int spawnedPid = 0;
            try
            {
                string body =
                    "$p = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c ping -n 6 127.0.0.1 >nul' -WindowStyle Hidden " +
                    $"-RedirectStandardOutput '{tmpOut.Replace("'", "''")}' " +
                    $"-RedirectStandardError '{tmpErr.Replace("'", "''")}' -PassThru\r\n" +
                    "Write-Host ('SPAWNED_PID=' + $p.Id)\r\n";
                File.WriteAllText(tmpScript, body, new System.Text.UTF8Encoding(true));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                ScriptRunResult pipeRes = ScriptRunner.RunPowerShellFileAsync(tmpScript, "", Path.GetTempPath(), null).GetAwaiter().GetResult();
                sw.Stop();
                if (!string.IsNullOrEmpty(pipeRes.Output))
                {
                    int idx = pipeRes.Output.IndexOf("SPAWNED_PID=", StringComparison.Ordinal);
                    if (idx >= 0)
                    {
                        string tail = pipeRes.Output[(idx + 12)..].Trim();
                        string[] parts = tail.Split(['\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length > 0) int.TryParse(parts[0], out spawnedPid);
                    }
                }
                if (pipeRes.ExitCode != 0 || spawnedPid <= 0 || sw.ElapsedMilliseconds > 3500)
                {
                    Console.Error.WriteLine($"[SELF-TEST FAIL] Inherited-pipe return check failed: pid={spawnedPid}, elapsed={sw.ElapsedMilliseconds}ms");
                    return 7;
                }
            }
            finally
            {
                if (spawnedPid > 0)
                {
                    try
                    {
                        using var gp = System.Diagnostics.Process.GetProcessById(spawnedPid);
                        if (!gp.HasExited) gp.Kill();
                    }
                    catch { }
                }
                try { if (File.Exists(tmpScript)) File.Delete(tmpScript); } catch { }
                try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                try { if (File.Exists(tmpErr)) File.Delete(tmpErr); } catch { }
            }

            Console.WriteLine($"[SELF-TEST OK] Runtime=WinUI3-Net10, SampleOutlets={outlets.Count}, HostTun={snap.HostTunActive}, Overall={snap.Overall}, TrayIcon=OK, Prefs=OK, Utf8=OK, QuoteArg=OK, PipeDetach=OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[SELF-TEST FAIL] " + ex);
            return 1;
        }
    }
}
