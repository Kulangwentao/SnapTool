# OCR 端到端测试：面板 → OCR → 框选 → 结果窗口 → Ctrl+A/C 读回剪贴板
# 坐标均为虚拟化坐标（DIP），PowerShell 是 DPI-unaware 的
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class O {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(220); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(70); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(220); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(150);
    for(int i=1;i<=15;i++){ SetCursorPos(x1+(x2-x1)*i/15, y1+(y2-y1)*i/15); System.Threading.Thread.Sleep(35);} System.Threading.Thread.Sleep(120); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Ctrl(int vk, bool down){ keybd_event((byte)vk,0,down?(uint)0:(uint)2,UIntPtr.Zero); }
  public static string List(uint pid){ string s=""; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ RECT r; GetWindowRect(h,out r); var sb=new StringBuilder(256); GetWindowText(h,sb,256);
    string t=sb.ToString(); if(t.StartsWith("HwndWrapper")) t="HwndWrapper";
    s += string.Format("[{0} \"{1}\" ({2},{3})-({4},{5})]", t.Length>0?t:"(无标题)", t, r.L,r.T,r.R,r.B);} return true;},IntPtr.Zero); return s; }
  public static IntPtr Find(uint pid, string title){ IntPtr found=IntPtr.Zero; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ var sb=new StringBuilder(256); GetWindowText(h,sb,256); if(sb.ToString()==title){ found=h; return false; } } return true;},IntPtr.Zero); return found; }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\SnapTool.exe'

Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Start-Process $exe
Start-Sleep -Milliseconds 1500
$p = Get-Process SnapTool

# 触发面板（在空白处右键，避免右键菜单干扰）
[O]::SetCursorPos(60,60); Start-Sleep -Milliseconds 200
[O]::CtrlRightClick(); Start-Sleep -Milliseconds 900
Write-Output ("面板: " + [O]::List($p.Id))

# 面板从光标 (60,60) 往右下弹出，2x2 磁贴；第二格 = OCR
[O]::Click(60 + 14 + 4 + 92 + 46 + 3, 60 + 14 + 4 + 37)
Start-Sleep -Milliseconds 900

# 框选屏幕上的测试文字面板（screen-text.ps1 显示在 120,140 起、960x360）
[O]::Drag(130, 150, 1060, 480)
Start-Sleep -Milliseconds 3000

Write-Output ("OCR 后窗口: " + [O]::List($p.Id))

# 把 OCR 窗口拉到前面，全选复制，读回剪贴板
$h = [O]::Find($p.Id, 'OCR 识别结果')
if ($h -ne [IntPtr]::Zero) {
    [O]::SetForegroundWindow($h) | Out-Null
    Start-Sleep -Milliseconds 400
    [O]::Ctrl(0x11, $true); [O]::Ctrl(0x41, $true); [O]::Ctrl(0x41, $false); [O]::Ctrl(0x11, $false)
    Start-Sleep -Milliseconds 300
    [O]::Ctrl(0x11, $true); [O]::Ctrl(0x43, $true); [O]::Ctrl(0x43, $false); [O]::Ctrl(0x11, $false)
    Start-Sleep -Milliseconds 500
    Write-Output '--- 剪贴板文字 ---'
    Get-Clipboard
} else {
    Write-Output '未找到 OCR 窗口（失败）'
}