# 钩子抗压测试：连续做多次截图，然后检查 Ctrl+右键 是否还能唤出功能面板
# PowerShell 是 DPI-unaware，下面所有坐标都是虚拟化坐标（= DIP）
param([int]$Rounds = 4)

Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class S {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(200); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void DoubleClick(int x,int y){ Click(x,y); System.Threading.Thread.Sleep(90); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(200); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(120);
    for(int i=1;i<=12;i++){ SetCursorPos(x1+(x2-x1)*i/12, y1+(y2-y1)*i/12); System.Threading.Thread.Sleep(35);} System.Threading.Thread.Sleep(120); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Esc(){ keybd_event(0x1B,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(40); keybd_event(0x1B,0,2,UIntPtr.Zero); }
  public static string List(uint pid){ string s=""; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ RECT r; GetWindowRect(h,out r); var sb=new StringBuilder(128); GetClassName(h,sb,128);
    string cls = sb.ToString(); if(cls.StartsWith("HwndWrapper")) cls="HwndWrapper";
    s += string.Format("[{0} {1}x{2} @({3},{4})]",cls,r.R-r.L,r.B-r.T,r.L,r.T);} return true;},IntPtr.Zero); return s; }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\SnapTool.exe'
$hookLog = Join-Path $env:TEMP 'SnapTool\hook.log'
if (Test-Path $hookLog) { Remove-Item $hookLog -Force }

Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Start-Process $exe
Start-Sleep -Milliseconds 1800
$p = Get-Process SnapTool

for ($i = 1; $i -le $Rounds; $i++) {
    [S]::SetCursorPos(400,300); Start-Sleep -Milliseconds 200
    [S]::CtrlRightClick(); Start-Sleep -Milliseconds 700
    $menu = [S]::List($p.Id)
    [S]::Click(452,343); Start-Sleep -Milliseconds 1100        # 点"截图"
    [S]::Drag(300,200,600,400); Start-Sleep -Milliseconds 1200  # 框选
    $pin = [S]::List($p.Id)
    [S]::DoubleClick(450,300); Start-Sleep -Milliseconds 900    # 双击关闭贴图
    Write-Output ("round {0}: 菜单[{1}] 贴图[{2}]" -f $i, $menu, $pin)
}

# 关键检查：连续截图之后，Ctrl+右键 还能不能唤出面板
[S]::SetCursorPos(600,450); Start-Sleep -Milliseconds 250
[S]::CtrlRightClick(); Start-Sleep -Milliseconds 800
$after = [S]::List($p.Id)
Write-Output ("截图后 Ctrl+右键 -> " + $(if ($after) { $after } else { '无窗口（失败）' }))
[S]::Esc(); [S]::Esc(); Start-Sleep -Milliseconds 300
Write-Output ("清理后: " + [S]::List($p.Id))
if (Test-Path $hookLog) { Write-Output '--- hook.log ---'; Get-Content $hookLog } else { Write-Output 'hook.log: 无（钩子未发生重装）' }