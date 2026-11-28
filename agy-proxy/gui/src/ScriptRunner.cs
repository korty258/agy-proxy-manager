using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace AgyProxyManager
{
    public sealed class ScriptRunResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; }
    }

    public static class ScriptRunner
    {
        public static Task<ScriptRunResult> RunPowerShellFileAsync(
            string scriptPath,
            string extraArguments,
            string workingDirectory,
            Action<string> onOutputLine)
        {
            return Task.Factory.StartNew(delegate()
            {
                StringBuilder allOutput = new StringBuilder();
                if (!File.Exists(scriptPath))
                {
                    string err = "[错误] 找不到脚本: " + scriptPath;
                    if (onOutputLine != null) onOutputLine(err);
                    return new ScriptRunResult { ExitCode = 1, Output = err };
                }

                string psExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psExe)) psExe = "powershell.exe";

                string escapedPath = scriptPath.Replace("'", "''");
                string invokeLine = "& '" + escapedPath + "'";
                if (!string.IsNullOrEmpty(extraArguments))
                {
                    invokeLine = invokeLine + " " + extraArguments;
                }
                string psCommand =
                    "$ProgressPreference = 'SilentlyContinue'; " +
                    "$utf8 = New-Object System.Text.UTF8Encoding($false); " +
                    "$swOut = New-Object System.IO.StreamWriter([Console]::OpenStandardOutput(), $utf8); $swOut.AutoFlush = $true; [Console]::SetOut($swOut); " +
                    "$swErr = New-Object System.IO.StreamWriter([Console]::OpenStandardError(), $utf8); $swErr.AutoFlush = $true; [Console]::SetError($swErr); " +
                    "$OutputEncoding = $utf8; " +
                    "try { [Console]::OutputEncoding = $utf8 } catch { }; " +
                    "$global:LASTEXITCODE = 0; " +
                    invokeLine + "; " +
                    "$swOut.Flush(); $swErr.Flush(); " +
                    "if ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE } else { exit 0 }";
                string b64Utf8 = Convert.ToBase64String(Encoding.UTF8.GetBytes(psCommand));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = psExe;
                psi.Arguments = "-NoProfile -InputFormat None -OutputFormat Text -ExecutionPolicy Bypass -Command \"Invoke-Expression ([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($env:AGY_RUN_B64)))\"";
                psi.WorkingDirectory = !string.IsNullOrEmpty(workingDirectory) ? workingDirectory : Path.GetDirectoryName(scriptPath);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.EnvironmentVariables["AGY_RUN_B64"] = b64Utf8;

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    object sync = new object();
                    int outClosed = 0;
                    int errClosed = 0;
                    int done = 0;
                    long lastDataTicks = DateTime.UtcNow.Ticks;

                    proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data == null)
                        {
                            System.Threading.Interlocked.Exchange(ref outClosed, 1);
                            return;
                        }
                        if (System.Threading.Interlocked.CompareExchange(ref done, 0, 0) != 0) return;
                        System.Threading.Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
                        lock (sync) { allOutput.AppendLine(e.Data); }
                        if (onOutputLine != null) onOutputLine(e.Data);
                    };
                    proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data == null)
                        {
                            System.Threading.Interlocked.Exchange(ref errClosed, 1);
                            return;
                        }
                        if (System.Threading.Interlocked.CompareExchange(ref done, 0, 0) != 0) return;
                        System.Threading.Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
                        lock (sync) { allOutput.AppendLine(e.Data); }
                        if (onOutputLine != null) onOutputLine(e.Data);
                    };

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    while (!proc.WaitForExit(200)) { }

                    int exitCode = proc.ExitCode;

                    System.Threading.Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);

                    DateTime drainDeadline = DateTime.UtcNow.AddMilliseconds(600);
                    while ((System.Threading.Interlocked.CompareExchange(ref outClosed, 0, 0) == 0 ||
                            System.Threading.Interlocked.CompareExchange(ref errClosed, 0, 0) == 0) &&
                           DateTime.UtcNow < drainDeadline)
                    {
                        long last = System.Threading.Interlocked.Read(ref lastDataTicks);
                        if ((DateTime.UtcNow - new DateTime(last, DateTimeKind.Utc)).TotalMilliseconds >= 180)
                        {
                            break;
                        }
                        System.Threading.Thread.Sleep(25);
                    }

                    System.Threading.Interlocked.Exchange(ref done, 1);
                    try { if (System.Threading.Interlocked.CompareExchange(ref outClosed, 0, 0) == 0) proc.CancelOutputRead(); } catch { }
                    try { if (System.Threading.Interlocked.CompareExchange(ref errClosed, 0, 0) == 0) proc.CancelErrorRead(); } catch { }

                    string finalOutput;
                    lock (sync) { finalOutput = allOutput.ToString(); }

                    return new ScriptRunResult
                    {
                        ExitCode = exitCode,
                        Output = finalOutput
                    };
                }
            });
        }

        public static string QuoteArg(string value)
        {
            if (value == null) return "''";
            return "'" + value.Replace("'", "''") + "'";
        }
    }
}
