param([switch]$RunSelfTest)

# SnapTool 编译脚本
# 直接用 VS2022 自带的 Roslyn 编译器 + .NET Framework 4.8 运行时程序集编译，
# 不需要安装 .NET SDK，也不需要目标框架包（Reference Assemblies）。

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$src = Join-Path $root 'src'
$outDir = Join-Path $root 'build'
$exe = Join-Path $outDir 'SnapTool.exe'

$cscCandidates = @(
    'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    $csc = (Get-ChildItem 'C:\Program Files\Microsoft Visual Studio' -Filter csc.exe -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'Roslyn' } | Select-Object -First 1 -ExpandProperty FullName)
}
if (-not $csc) { throw '找不到 Roslyn 编译器 csc.exe（需要 Visual Studio 2019/2022 或 Build Tools）' }

$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$refs = @(
    "$fw\System.dll",
    "$fw\System.Core.dll",
    "$fw\System.Drawing.dll",
    "$fw\System.Windows.Forms.dll",
    "$fw\System.Xml.dll",
    "$fw\Microsoft.CSharp.dll",
    "$fw\netstandard.dll",
    "$fw\WPF\WindowsBase.dll",
    "$fw\WPF\PresentationCore.dll",
    "$fw\WPF\PresentationFramework.dll",
    "$fw\System.Xaml.dll"
)

# ONNX Runtime（OCR 用）：托管 dll + 依赖，放在 lib\ 下
$lib = Join-Path $root 'lib'
foreach ($name in @('Microsoft.ML.OnnxRuntime.dll', 'System.Memory.dll', 'System.Buffers.dll',
                    'System.Numerics.Vectors.dll', 'System.Runtime.CompilerServices.Unsafe.dll')) {
    $p = Join-Path $lib $name
    if (Test-Path $p) { $refs += $p }
}
foreach ($r in $refs) { if (-not (Test-Path $r)) { throw "缺少程序集: $r" } }

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$sources = Get-ChildItem -Path $src -Filter *.cs -Recurse | ForEach-Object { $_.FullName }
$args = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/debug-',
    '/langversion:latest',
    '/codepage:65001',
    "/win32manifest:$root\app.manifest",
    "/win32icon:$root\assets\SnapTool.ico",
    "/out:$exe"
) + ($refs | ForEach-Object { "/r:$_" }) + $sources

& $csc @args
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

$info = Get-Item $exe
Write-Host ("编译成功: {0}  ({1:N0} KB)" -f $info.FullName, ($info.Length / 1KB))

# 把 OCR 依赖和模型复制到输出目录（exe 与它们必须同目录）
Copy-Item (Join-Path $lib '*.dll') $outDir -Force
$modelSrc = Join-Path $root 'models'
if (Test-Path $modelSrc) {
    $modelDst = Join-Path $outDir 'models'
    New-Item -ItemType Directory -Force -Path $modelDst | Out-Null
    Copy-Item (Join-Path $modelSrc '*') $modelDst -Force
    $mb = (Get-ChildItem $modelDst -File | Measure-Object -Property Length -Sum).Sum / 1MB
    Write-Host ("已复制运行库与模型: models = {0:N1} MB" -f $mb)
}

if ($RunSelfTest) {
    Write-Host '运行自检模式...'
    & $exe --selftest
    Start-Sleep -Milliseconds 800
    $log = Join-Path $env:TEMP 'SnapTool\uitest\selftest.log'
    if (Test-Path $log) { Get-Content $log }
}