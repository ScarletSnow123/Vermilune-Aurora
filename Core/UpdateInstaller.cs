using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Vermilune.Core;

/// <summary>启动一个后台 PowerShell：等旧进程退出 → 覆盖 exe → 重新打开。</summary>
public static class UpdateInstaller
{
    public static string UpdateDirectory => Path.Combine(Path.GetTempPath(), "VermiluneUpdate");
    public static string ScriptPath => Path.Combine(UpdateDirectory, "apply-update.ps1");

    private const string Script = """
param([int]$WaitPid, [string]$NewExe, [string]$TargetExe)
$ErrorActionPreference = 'Stop'
try {
    $proc = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($proc) {
        if (-not $proc.WaitForExit(20000)) {
            try { Stop-Process -Id $WaitPid -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
    Start-Sleep -Milliseconds 500
    Copy-Item -LiteralPath $NewExe -Destination $TargetExe -Force
    try { Remove-Item -LiteralPath $NewExe -Force -ErrorAction SilentlyContinue } catch { }
    Start-Process -FilePath $TargetExe -WorkingDirectory (Split-Path -Parent $TargetExe)
}
catch {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show("自动更新失败：`n" + $_.Exception.Message + "`n`n请手动下载新版本。", "Vermilune Aurora") | Out-Null
    } catch { }
    try {
        if (Test-Path -LiteralPath $TargetExe) {
            Start-Process -FilePath $TargetExe -WorkingDirectory (Split-Path -Parent $TargetExe)
        }
    } catch { }
}
finally {
    try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
}
""";

    public static void Launch(string newExe, string targetExe)
    {
        Directory.CreateDirectory(UpdateDirectory);
        File.WriteAllText(ScriptPath, Script, new UTF8Encoding(true));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(ScriptPath);
        psi.ArgumentList.Add("-WaitPid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add("-NewExe");
        psi.ArgumentList.Add(newExe);
        psi.ArgumentList.Add("-TargetExe");
        psi.ArgumentList.Add(targetExe);
        var process = Process.Start(psi);
        if (process is null) throw new InvalidOperationException("无法启动更新程序。");
    }
}
