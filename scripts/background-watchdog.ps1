<#
.SYNOPSIS
  AgentMouse standalone background-window fallback watchdog (兜底守护脚本).
  Normally AgentMouse's built-in ActivationGuard + WinEvent sentinel prevents any background app
  from stealing foreground. Run this script only if you want an extra out-of-process safety net
  that watches specified app processes and pushes unsolicited foreground steals back to HWND_BOTTOM.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1
  powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -Processes Weixin,WeChatAppEx,QQ,Code,chrome,pdfcraft -KeepProcess ZCode
  powershell -ExecutionPolicy Bypass -File .\scripts\background-watchdog.ps1 -DryRun
#>
param(
  [string[]]$Processes = @('Weixin', 'WeChat', 'WeChatAppEx', 'QQ', 'Code', 'chrome', 'msedge', 'pdfcraft'),
  [string]$KeepProcess = '',
  [int]$PollMs = 40,
  [int]$UserGraceMs = 450,
  [switch]$DryRun
)

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class AmWatchdogNative {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();

    public static bool UserActivelySwitching() {
        int[] vks = { 0x01, 0x02, 0x04, 0x12, 0x5B, 0x5C, 0x09 }; // Mouse buttons, Alt, Win, Tab
        foreach (int vk in vks) if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }

    public static void TuckToBottom(IntPtr hWnd) {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
        if ((GetWindowLongPtr(hWnd, -20).ToInt64() & 0x8L) != 0)
            SetWindowPos(hWnd, new IntPtr(-2), 0, 0, 0, 0, 0x0013);
        SetWindowPos(hWnd, new IntPtr(1), 0, 0, 0, 0, 0x0013);
    }

    public static void RestoreForeground(IntPtr rogue, IntPtr restoreTarget) {
        TuckToBottom(rogue);
        if (restoreTarget == IntPtr.Zero || !IsWindow(restoreTarget)) return;
        if (SetForegroundWindow(restoreTarget) && GetForegroundWindow() == restoreTarget) return;
        uint curTid = GetCurrentThreadId();
        uint dummy;
        uint fgTid = GetWindowThreadProcessId(GetForegroundWindow(), out dummy);
        if (fgTid != 0 && fgTid != curTid) {
            bool attached = AttachThreadInput(curTid, fgTid, true);
            try { SetForegroundWindow(restoreTarget); }
            finally { if (attached) AttachThreadInput(curTid, fgTid, false); }
        }
    }
}
"@

$watchedSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($p in $Processes) {
  if ($p) {
    $norm = ($p.Trim() -replace '\.exe$', '')
    if ($norm) { [void]$watchedSet.Add($norm) }
  }
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$lastSafeFg = [IntPtr]::Zero
$prevFg = [IntPtr]::Zero
$userChosenHwnd = [IntPtr]::Zero
$lastSwitchMs = $sw.ElapsedMilliseconds
$recoveries = 0

Write-Host "[AgentMouse Watchdog] Running (PollMs=$PollMs, DryRun=$DryRun). Watched: $(($watchedSet | Sort-Object) -join ', '). Press Ctrl+C to stop."

while ($true) {
  Start-Sleep -Milliseconds $PollMs
  $nowMs = $sw.ElapsedMilliseconds
  if ([AmWatchdogNative]::UserActivelySwitching()) {
    $lastSwitchMs = $nowMs
  }

  $fg = [AmWatchdogNative]::GetForegroundWindow()
  if ($fg -eq [IntPtr]::Zero) { continue }
  $fgChanged = ($fg -ne $prevFg)
  $prevFg = $fg

  [uint32]$fgPid = 0
  [void][AmWatchdogNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
  if ($fgPid -eq 0) { continue }

  $procName = ''
  try { $procName = (Get-Process -Id $fgPid -ErrorAction Stop).ProcessName } catch { continue }

  $isWatched = $watchedSet.Contains($procName)
  if (-not $isWatched) {
    $userChosenHwnd = [IntPtr]::Zero
    if (-not $KeepProcess -or $procName -ieq $KeepProcess) {
      $lastSafeFg = $fg
    }
    continue
  }

  # If the user intentionally clicked or Alt+Tab/Win+Tab'd into this watched window, leave it alone until they switch away.
  if ($fg -eq $userChosenHwnd) { continue }
  if ($fgChanged -and (($nowMs - $lastSwitchMs) -lt $UserGraceMs)) {
    $userChosenHwnd = $fg
    continue
  }

  if ($lastSafeFg -ne [IntPtr]::Zero -and [AmWatchdogNative]::IsWindow($lastSafeFg) -and $lastSafeFg -ne $fg) {
    $recoveries++
    $ts = (Get-Date).ToString('HH:mm:ss.fff')
    if ($DryRun) {
      Write-Host "[$ts] [DRY-RUN #$recoveries] Detected foreground steal by $procName (pid=$fgPid, hwnd=$fg); would tuck behind $lastSafeFg"
    } else {
      [AmWatchdogNative]::RestoreForeground($fg, $lastSafeFg)
      Write-Host "[$ts] [RECOVERED #$recoveries] Tucked $procName (pid=$fgPid, hwnd=$fg) to HWND_BOTTOM and restored $lastSafeFg"
    }
  }
}
