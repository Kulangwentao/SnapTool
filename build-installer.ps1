# 编译 SnapTool 安装包
# 产物：build\SnapToolSetup.exe（双击即安装）
#
# 做法：把 SnapTool.exe、Uninstall.exe、models、lib、README 打成一个 payload.zip，
#       用 /resource 塞进安装程序的 exe 里，安装时再解压到用户选的目录。
#       这样不需要 Inno Setup / NSIS，机器上有 VS 的 csc 就能出包。

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Get-ChildItem 'C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe' |
        Select-Object -First 1 -ExpandProperty FullName
}
$fx = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$build = Join-Path $root 'build'
$icon = Join-Path $root 'assets\SnapTool.ico'
$setupOut = Join-Path $build 'SnapToolSetup.exe'
$uninstOut = Join-Path $build 'Uninstall.exe'
New-Item -ItemType Directory -Force -Path $build | Out-Null

# 1. 主程序必须先编译好
if (-not (Test-Path (Join-Path $build 'SnapTool.exe'))) {
    Write-Host '未找到 build\SnapTool.exe，先运行 build.ps1…'
    & (Join-Path $root 'build.ps1')
}

# 2. 编译卸载程序（体积很小，单独一个 exe 放进安装目录）
Write-Host '编译卸载程序…'
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /debug- /langversion:latest /codepage:65001 `
    "/win32icon:$icon" "/out:$uninstOut" `
    "/r:$fx\System.dll" "/r:$fx\System.Drawing.dll" "/r:$fx\System.Windows.Forms.dll" `
    (Join-Path $root 'installer\Uninstall.cs')
if ($LASTEXITCODE -ne 0) { throw "卸载程序编译失败（csc 退出码 $LASTEXITCODE）" }

# 3. 组装要打包的文件
$stage = Join-Path $env:TEMP 'snaptool-payload'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $build 'SnapTool.exe') $stage
Copy-Item $uninstOut $stage
Copy-Item (Join-Path $root 'README.md') $stage
Copy-Item (Join-Path $root 'models') $stage -Recurse
Copy-Item (Join-Path $root 'lib\*.dll') $stage

$payload = Join-Path $root 'installer\payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $payload -CompressionLevel Optimal
Remove-Item $stage -Recurse -Force
$payloadSize = [math]::Round((Get-Item $payload).Length / 1MB, 2)

# 4. 编译安装程序，把 payload 当资源塞进去
Write-Host "编译安装程序（payload $payloadSize MB）…"
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /debug- /langversion:latest /codepage:65001 `
    "/win32icon:$icon" "/out:$setupOut" "/resource:$payload,payload.zip" `
    "/r:$fx\System.dll" "/r:$fx\System.Drawing.dll" "/r:$fx\System.Windows.Forms.dll" `
    "/r:$fx\System.IO.Compression.dll" "/r:$fx\System.IO.Compression.FileSystem.dll" `
    (Join-Path $root 'installer\Setup.cs')
if ($LASTEXITCODE -ne 0) { throw "安装程序编译失败（csc 退出码 $LASTEXITCODE）" }

$setupSize = [math]::Round((Get-Item $setupOut).Length / 1MB, 2)
Write-Host ("安装包: $setupOut  ($setupSize MB)")
Write-Host ("卸载程序: $uninstOut  (" + [math]::Round((Get-Item $uninstOut).Length / 1KB, 0) + " KB)")