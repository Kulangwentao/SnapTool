# 生成 README 用的界面截图，输出到 docs\screenshots\
# 说明：
#   1) 本脚本是 DPI-unaware 进程，所有鼠标/窗口坐标都是"虚拟化 DIP"；
#      SnapTool 的 --selftest 抓的 screen.png 是物理像素（200% 缩放 → 正好是 DIP 的两倍），
#      所以裁剪时统一 DIP × 2。窗口位置直接问 GetWindowRect，不靠猜。
#   2) 背景统一铺一块全屏白色示例面板（tools\screen-text.ps1），
#      既当 OCR 素材，也保证截图背景干净，不会拍到桌面或别的程序。
#   3) 每张图都重开一遍程序，避免上一步的贴图、菜单残留。
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk,byte scan,uint f,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  public static void CtrlRightClick(){ keybd_event(0x11,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); mouse_event(0x08,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(0x10,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80); keybd_event(0x11,0,2,UIntPtr.Zero); }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(260); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(70); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  public static void Drag(int x1,int y1,int x2,int y2){ SetCursorPos(x1,y1); System.Threading.Thread.Sleep(260); mouse_event(0x02,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(160);
    for(int i=1;i<=15;i++){ SetCursorPos(x1+(x2-x1)*i/15, y1+(y2-y1)*i/15); System.Threading.Thread.Sleep(35);} System.Threading.Thread.Sleep(160); mouse_event(0x04,0,0,0,UIntPtr.Zero); }
  // 列出进程所有可见窗口：每行 "left,top,right,bottom|title"
  public static string List(uint pid){ var sb=new StringBuilder(); EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ var t=new StringBuilder(128); GetWindowText(h,t,128); RECT r; GetWindowRect(h,out r); if(r.R-r.L>4) sb.AppendLine(string.Format("{0},{1},{2},{3}|{4}", r.L,r.T,r.R,r.B,t)); } return true;},IntPtr.Zero); return sb.ToString(); }
}
'@
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class B { [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h,uint m,UIntPtr w,string l,uint f,uint t,out UIntPtr r); }
'@

$root = Split-Path -Parent $PSScriptRoot
$exe  = Join-Path $root 'build\SnapTool.exe'
$out  = Join-Path $root 'docs\screenshots'
$tmp  = Join-Path $env:TEMP 'SnapTool\uitest\screen.png'
New-Item -ItemType Directory -Force -Path $out | Out-Null

# 示例文字块起始位置（DIP），也是框选素材的位置
$TX = 620; $TY = 330; $TW = 600; $TH = 300

function Get-Wins($pidNum) {
    $res = @()
    foreach ($line in ([W]::List($pidNum) -split "`r?`n")) {
        if (-not $line.Trim()) { continue }
        $rect, $title = $line -split '\|', 2
        $a = $rect -split ','
        $res += [pscustomobject]@{ L = [int]$a[0]; T = [int]$a[1]; R = [int]$a[2]; B = [int]$a[3]; Title = $title }
    }
    return $res
}

function ShotRect($w, [string]$name, [int]$margin = 20) {
    Start-Sleep -Milliseconds 600
    & $exe --selftest | Out-Null
    Start-Sleep -Milliseconds 900
    $src = [System.Drawing.Bitmap]::FromFile($tmp)
    $r = New-Object System.Drawing.Rectangle (($w.L - $margin) * 2), (($w.T - $margin) * 2), (($w.R - $w.L + $margin * 2) * 2), (($w.B - $w.T + $margin * 2) * 2)
    $r.Intersect((New-Object System.Drawing.Rectangle 0, 0, $src.Width, $src.Height))
    $crop = $src.Clone($r, $src.PixelFormat)
    $crop.Save((Join-Path $out $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $crop.Dispose(); $src.Dispose()
    Write-Output ("$name  " + $r.Width + "x" + $r.Height)
}

$script:txtProc = $null

# 重开一遍：全屏白色文字面板 + SnapTool
function Reset-Env {
    Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($script:txtProc) { Stop-Process -Id $script:txtProc.Id -ErrorAction SilentlyContinue; $script:txtProc = $null }
    Start-Sleep -Milliseconds 700
    $script:txtProc = Start-Process powershell -PassThru -ArgumentList @(
        '-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $root 'tools\screen-text.ps1'),
        '-X','0','-Y','0','-W','1536','-H','960','-Seconds','300','-PadX',$TX,'-PadY',$TY)
    Start-Sleep -Milliseconds 1500
    Start-Process $exe
    Start-Sleep -Milliseconds 1700
    return (Get-Process SnapTool).Id
}

# ---------- 1. 功能面板 ----------
$pid1 = Reset-Env
[W]::SetCursorPos(300, 300); Start-Sleep -Milliseconds 300
[W]::CtrlRightClick(); Start-Sleep -Milliseconds 1100
$wins = Get-Wins $pid1
if ($wins.Count -ge 1) { ShotRect $wins[0] '01-panel.png' 26 }

# ---------- 2. 贴图（阴影 + 黑色细边） ----------
$pid2 = Reset-Env
[W]::SetCursorPos(300, 300); Start-Sleep -Milliseconds 300
[W]::CtrlRightClick(); Start-Sleep -Milliseconds 1100
[W]::Click(300 + 14 + 4 + 46, 300 + 14 + 4 + 37); Start-Sleep -Milliseconds 1100
[W]::Drag($TX - 16, $TY - 16, $TX + $TW - 20, $TY + $TH - 20); Start-Sleep -Milliseconds 1800
$wins = Get-Wins $pid2
if ($wins.Count -ge 1) { ShotRect $wins[0] '02-pin.png' 18 }

# ---------- 3. OCR 结果窗口（浅色） ----------
$pid3 = Reset-Env
[W]::SetCursorPos(300, 300); Start-Sleep -Milliseconds 300
[W]::CtrlRightClick(); Start-Sleep -Milliseconds 1100
[W]::Click(300 + 14 + 4 + 92 + 46 + 3, 300 + 14 + 4 + 37); Start-Sleep -Milliseconds 1100
[W]::Drag($TX - 16, $TY - 16, $TX + $TW - 20, $TY + $TH - 20); Start-Sleep -Milliseconds 4500
$wins = Get-Wins $pid3
$ocr = $wins | Where-Object { $_.Title -eq 'OCR 识别结果' } | Select-Object -First 1
if ($ocr) { ShotRect $ocr '03-ocr.png' 18 } else { Write-Output '未找到 OCR 窗口' }

# ---------- 4. 同一窗口切深色再拍一张 ----------
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$old = (Get-ItemProperty $reg -Name AppsUseLightTheme).AppsUseLightTheme
try {
    Set-ItemProperty $reg -Name AppsUseLightTheme -Value 0
    $r2 = [UIntPtr]::Zero
    [B]::SendMessageTimeout([IntPtr]0xffff, 0x001A, [UIntPtr]::Zero, 'ImmersiveColorSet', 2, 1000, [ref]$r2) | Out-Null
    Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 800

    $pid4 = Reset-Env
    [W]::SetCursorPos(300, 300); Start-Sleep -Milliseconds 300
    [W]::CtrlRightClick(); Start-Sleep -Milliseconds 1100
    [W]::Click(300 + 14 + 4 + 92 + 46 + 3, 300 + 14 + 4 + 37); Start-Sleep -Milliseconds 1100
    [W]::Drag($TX - 16, $TY - 16, $TX + $TW - 20, $TY + $TH - 20); Start-Sleep -Milliseconds 4500
    $wins = Get-Wins $pid4
    $ocr2 = $wins | Where-Object { $_.Title -eq 'OCR 识别结果' } | Select-Object -First 1
    if ($ocr2) { ShotRect $ocr2 '04-ocr-dark.png' 18 } else { Write-Output '未找到深色 OCR 窗口' }
} finally {
    Set-ItemProperty $reg -Name AppsUseLightTheme -Value $old
    $r3 = [UIntPtr]::Zero
    [B]::SendMessageTimeout([IntPtr]0xffff, 0x001A, [UIntPtr]::Zero, 'ImmersiveColorSet', 2, 1000, [ref]$r3) | Out-Null
    Write-Output ("主题已还原为 " + $old)
}

if ($script:txtProc) { Stop-Process -Id $script:txtProc.Id -ErrorAction SilentlyContinue }
Get-Process SnapTool -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Output 'done'