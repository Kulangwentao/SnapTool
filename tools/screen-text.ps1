param(
    [int]$X = 40,
    [int]$Y = 520,
    [int]$W = 520,
    [int]$H = 300,
    [int]$Seconds = 60,
    [int]$PadX = 26,
    [int]$PadY = 20
)

# 在屏幕上显示一块带已知文字的面板，用于 OCR 端到端测试 / 界面截图
# 参数可指定位置与大小，避免挡住 OCR 结果窗口
# 注意：本文件必须保存为 UTF-8 with BOM，否则 Windows PowerShell 5.1 会按 ANSI 读，中文变乱码
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = 'None'
$form.StartPosition = 'Manual'
$form.Location = New-Object System.Drawing.Point($X, $Y)
$form.Size = New-Object System.Drawing.Size($W, $H)
$form.BackColor = [System.Drawing.Color]::White
$form.TopMost = $false
$form.ShowInTaskbar = $false

$label = New-Object System.Windows.Forms.Label
$label.AutoSize = $false
$label.Dock = 'Fill'
$label.Padding = New-Object System.Windows.Forms.Padding($PadX, $PadY, 26, 20)
$label.Font = New-Object System.Drawing.Font('Microsoft YaHei', 17)
$label.ForeColor = [System.Drawing.Color]::Black
$label.Text = @"
SnapTool 使用说明

按 Ctrl + 鼠标右键，随时唤出功能面板
截图后在贴图上标注、缩放，Ctrl 拖拽即可保存
OCR 全程本地离线，文字不会离开这台电脑
"@
$form.Controls.Add($label)
$form.Show()
$form.Activate()

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = $Seconds * 1000
$timer.Add_Tick({ $form.Close() })
$timer.Start()

[System.Windows.Forms.Application]::Run($form)