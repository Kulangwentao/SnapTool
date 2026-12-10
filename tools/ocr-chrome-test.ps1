# 验证 OCR 窗口的阴影/黑边改动：截图看效果，并检查边缘拖拽缩放、最大化是否还正常
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class V {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(220); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(70); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(260); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(160);
    for(int i=1;i<=18;i++){ SetCursorPos(x1+(x2-x1)*i/18, y1+(y2-y1)*i/18); System.Threading.Thread.Sleep(30);} System.Threading.Thread.Sleep(140); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static IntPtr Find(uint pid, string title){ IntPtr found=IntPtr.Zero; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ var sb=new StringBuilder(256); GetWindowText(h,sb,256); if(sb.ToString()==title){ found=h; return false; } } return true;},IntPtr.Zero); return found; }
  public static string Rect(IntPtr h){ RECT r; GetWindowRect(h,out r); return string.Format("({0},{1})-({2},{3}) {4}x{5}", r.L,r.T,r.R,r.B, r.R-r.L, r.B-r.T); }
}
'@

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\SnapTool.exe'

Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Start-Process $exe
Start-Sleep -Milliseconds 1500

[V]::SetCursorPos(60,60); Start-Sleep -Milliseconds 200
[V]::CtrlRightClick(); Start-Sleep -Milliseconds 900
[V]::Click(60 + 14 + 4 + 92 + 46 + 3, 60 + 14 + 4 + 37)
Start-Sleep -Milliseconds 900
[V]::Drag(180, 240, 1100, 760)
Start-Sleep -Milliseconds 3500

$p = Get-Process SnapTool
$h = [V]::Find($p.Id, 'OCR 识别结果')
if ($h -eq [IntPtr]::Zero) { Write-Output 'OCR 窗口没出来'; exit 1 }

[V]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 600
Write-Output ("初始: " + [V]::Rect($h))

# 抓一张带阴影的图
& $exe --selftest
Start-Sleep -Milliseconds 1000

# 拖左边缘尝试缩放（虚拟坐标，PowerShell 是 DPI-unaware）
[V]::Drag(391, 450, 300, 450)
Start-Sleep -Milliseconds 700
Write-Output ("拖左边缘后: " + [V]::Rect($h))

# 双击标题栏最大化
[V]::SetCursorPos(600, 205); Start-Sleep -Milliseconds 100
[V]::Click(600, 205); Start-Sleep -Milliseconds 90
[V]::Click(600, 205)
Start-Sleep -Milliseconds 900
Write-Output ("双击标题栏后: " + [V]::Rect($h))
& $exe --selftest
Start-Sleep -Milliseconds 1000