# 检查正在运行的 SnapTool 的 Ctrl+右键 是否还能唤出菜单
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class H {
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
  public static string List(uint pid){ string s=""; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ RECT r; GetWindowRect(h,out r); var sb=new StringBuilder(256); GetClassName(h,sb,256); s += string.Format("[{0} ({1},{2})-({3},{4})]",sb.ToString(),r.L,r.T,r.R,r.B);} return true;},IntPtr.Zero); return s; }
}
'@
$p = Get-Process SnapTool -ErrorAction SilentlyContinue
if (-not $p) { Write-Output 'SnapTool 未运行'; exit }
Write-Output ('before: ' + [H]::List($p.Id))
[H]::SetCursorPos(500,350); Start-Sleep -Milliseconds 300
[H]::CtrlRightClick(); Start-Sleep -Milliseconds 800
Write-Output ('after : ' + [H]::List($p.Id))
# 关掉可能弹出的菜单（Esc 由钩子处理，若钩子已死则用外部点击）
[H]::SetCursorPos(1200,900); [H]::mouse_event(0x02,0,0,0,[UIntPtr]::Zero); [H]::mouse_event(0x04,0,0,0,[UIntPtr]::Zero)
Start-Sleep -Milliseconds 400
Write-Output ('final : ' + [H]::List($p.Id))