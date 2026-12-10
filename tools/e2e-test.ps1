# SnapTool 端到端模拟测试（PowerShell 为 DPI-unaware，所有坐标均为虚拟化坐标 = DIP）
# 用法: pwsh -File tools\e2e-test.ps1
param([int]$X1 = 250, [int]$Y1 = 200, [int]$X2 = 650, [int]$Y2 = 450)

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class T {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(250); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(250); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(150);
    for(int i=1;i<=15;i++){ SetCursorPos(x1+(x2-x1)*i/15, y1+(y2-y1)*i/15); System.Threading.Thread.Sleep(40);} System.Threading.Thread.Sleep(150); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static string List(uint pid){ string s=""; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ RECT r; GetWindowRect(h,out r); s += string.Format("[({0},{1})-({2},{3}) dpi={4}]",r.L,r.T,r.R,r.B,GetDpiForWindow(h));} return true;},IntPtr.Zero); return s; }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\SnapTool.exe'
$log = Join-Path $env:TEMP 'SnapTool\debug.log'
if (Test-Path $log) { Remove-Item $log -Force }

Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Start-Process $exe
Start-Sleep -Milliseconds 1800
$p = Get-Process SnapTool
Write-Output ("pid=" + $p.Id + " start=" + $p.StartTime.ToString('HH:mm:ss'))

[T]::SetCursorPos(400,300); Start-Sleep -Milliseconds 250
[T]::CtrlRightClick(); Start-Sleep -Milliseconds 900
[T]::Click(452,343); Start-Sleep -Milliseconds 1300          # 点"截图"
[T]::Drag($X1,$Y1,$X2,$Y2); Start-Sleep -Milliseconds 1500   # 框选

Write-Output ("窗口: " + [T]::List($p.Id))
if (Test-Path $log) { Write-Output '--- debug.log ---'; Get-Content $log }