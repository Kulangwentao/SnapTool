# 打开 OCR 结果窗口并截图，用于人工检查界面
# 前置：先运行 tools\screen-text.ps1 让屏幕上有测试文字
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class S {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  public static IntPtr Find(uint pid, string title){ IntPtr found=IntPtr.Zero; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ var sb=new StringBuilder(256); GetWindowText(h,sb,256); if(sb.ToString()==title){ found=h; return false; } } return true;},IntPtr.Zero); return found; }
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(220); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(70); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(220); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(150);
    for(int i=1;i<=15;i++){ SetCursorPos(x1+(x2-x1)*i/15, y1+(y2-y1)*i/15); System.Threading.Thread.Sleep(35);} System.Threading.Thread.Sleep(120); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\SnapTool.exe'

Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Start-Process $exe
Start-Sleep -Milliseconds 1500

[S]::SetCursorPos(60,60); Start-Sleep -Milliseconds 200
[S]::CtrlRightClick(); Start-Sleep -Milliseconds 900
[S]::Click(60 + 14 + 4 + 92 + 46 + 3, 60 + 14 + 4 + 37)
Start-Sleep -Milliseconds 900
[S]::Drag(130, 150, 1060, 480)
Start-Sleep -Milliseconds 3500

# 把 OCR 窗口提到最前，避免被测试文字面板挡住
$h = [S]::Find((Get-Process SnapTool).Id, 'OCR 识别结果')
if ($h -ne [IntPtr]::Zero) { [S]::SetForegroundWindow($h) | Out-Null }
Start-Sleep -Milliseconds 800

# 用 SnapTool 自己的自检抓屏（DPI 感知，抓的是物理像素）
& $exe --selftest
Start-Sleep -Milliseconds 1200
Write-Output "自检输出目录: $env:TEMP\SnapTool\uitest"
Get-ChildItem "$env:TEMP\SnapTool\uitest" -Filter *.png | Select-Object Name, Length