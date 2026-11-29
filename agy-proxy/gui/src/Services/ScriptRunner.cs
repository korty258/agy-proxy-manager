using System.Diagnostics;
using System.Text;

namespace AgyProxyManager.Services;

public sealed class ScriptRunResult
{
    public int ExitCode { get; set; }
    public string Output { get; set; } = string.Empty;
}

public static class ScriptRunner
{
    public static Task<ScriptRunResult> RunPowerShellFileAsync(
        string scriptPath,
        string extraArguments,
        string workingDirectory,
        Action<string>? onOutputLine)
    {
        return Task.Run(() =>
        {
            var allOutput = new StringBuilder();
            if (!File.Exists(scriptPath))
            {
                string err = "[错误] 找不到脚本: " + scriptPath;
                onOutputLine?.Invoke(err);
                return new ScriptRunResult { ExitCode = 1, Output = err };
            }

            string psExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe)) psExe = "powershell.exe";

            string escapedPath = scriptPath.Replace("'", "''");
            string invokeLine = $"& '{escapedPath}'";
            if (!string.IsNullOrEmpty(extraArguments))
            {
                invokeLine = $"{invokeLine} {extraArguments}";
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

            var psi = new ProcessStartInfo
            {
                FileName = psExe,
                Arguments = "-NoProfile -InputFormat None -OutputFormat Text -ExecutionPolicy Bypass -Command \"Invoke-Expression ([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($env:AGY_RUN_B64)))\"",
                WorkingDirectory = !string.IsNullOrEmpty(workingDirectory) ? workingDirectory : (Path.GetDirectoryName(scriptPath) ?? Environment.CurrentDirectory),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["AGY_RUN_B64"] = b64Utf8;

            using var proc = new Process { StartInfo = psi };
            object sync = new();
            int outClosed = 0;
            int errClosed = 0;
            int done = 0;
            long lastDataTicks = DateTime.UtcNow.Ticks;

            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    Interlocked.Exchange(ref outClosed, 1);
                    return;
                }
                if (Volatile.Read(ref done) != 0) return;
                Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
                lock (sync) { allOutput.AppendLine(e.Data); }
                onOutputLine?.Invoke(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    Interlocked.Exchange(ref errClosed, 1);
                    return;
                }
                if (Volatile.Read(ref done) != 0) return;
                Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
                lock (sync) { allOutput.AppendLine(e.Data); }
                onOutputLine?.Invoke(e.Data);
            };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Wait ONLY for powershell.exe itself to exit (never block on long-lived grandchildren like mihomo).
            while (!proc.WaitForExit(200)) { }

            int exitCode = proc.ExitCode;
            Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);

            DateTime drainDeadline = DateTime.UtcNow.AddMilliseconds(600);
            while ((Volatile.Read(ref outClosed) == 0 || Volatile.Read(ref errClosed) == 0) &&
                   DateTime.UtcNow < drainDeadline)
            {
                long last = Interlocked.Read(ref lastDataTicks);
                if ((DateTime.UtcNow - new DateTime(last, DateTimeKind.Utc)).TotalMilliseconds >= 180)
                {
                    break;
                }
                Thread.Sleep(25);
            }

            Interlocked.Exchange(ref done, 1);
            try { if (Volatile.Read(ref outClosed) == 0) proc.CancelOutputRead(); } catch { }
            try { if (Volatile.Read(ref errClosed) == 0) proc.CancelErrorRead(); } catch { }

            string finalOutput;
            lock (sync) { finalOutput = allOutput.ToString(); }

            return new ScriptRunResult
            {
                ExitCode = exitCode,
                Output = finalOutput
            };
        });
    }

    public static string QuoteArg(string? value)
    {
        if (value is null) return "''";
        return "'" + value.Replace("'", "''") + "'";
    }
}
