param(
    [string]$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
)

$ErrorActionPreference = "Stop"
$pkgRoot = Join-Path $ProjectRoot "Assets\LayeredPostProcessing"
$labRoot = Join-Path $ProjectRoot "Assets\LayeredPostProcessingLab"

$errors = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]

Write-Host "=== Nova LayeredPostProcessing 源码与包隔离扫描 ===" -ForegroundColor Cyan

# 1. JSON / asmdef 语法校验
$jsonFiles = Get-ChildItem -Path $pkgRoot, $labRoot -Recurse -File | Where-Object { $_.Extension -eq ".json" -or $_.Extension -eq ".asmdef" }
foreach ($f in $jsonFiles) {
    try {
        Get-Content -LiteralPath $f.FullName -Raw | ConvertFrom-Json | Out-Null
    } catch {
        $errors.Add("JSON 解析失败: $($f.FullName) -> $_")
    }
}
Write-Host "[OK] JSON/asmdef 语法校验: $($jsonFiles.Count) 个文件"

# 2. 纯净包不得引用 Lab 命名空间或目录
$pkgCode = Get-ChildItem -Path $pkgRoot -Recurse -File | Where-Object { $_.Extension -eq ".cs" -or $_.Extension -eq ".asmdef" }
foreach ($f in $pkgCode) {
    $content = Get-Content -LiteralPath $f.FullName -Raw
    if ($f.Name -eq "AssemblyInfo.cs") { continue }
    if ($content -match "LayeredPostProcessingLab") {
        $errors.Add("纯净包违规引用 Lab: $($f.FullName)")
    }
    if ($f.Extension -eq ".cs" -and $content -match "#region") {
        $errors.Add("存在禁止的 #region 指令: $($f.FullName)")
    }
}
Write-Host "[OK] 纯净包隔离与 #region 检查: $($pkgCode.Count) 个文件"

# 3. Shader 名称与 D3D11 FXC 兼容性检查（禁止 HLSL 2021 select() 与误用 _CameraOpaqueTexture）
$shaderFiles = Get-ChildItem -Path (Join-Path $pkgRoot "Resources\Shaders") -Recurse -Filter "*.shader" -File
$declaredShaders = New-Object System.Collections.Generic.HashSet[string]
foreach ($sf in $shaderFiles) {
    $text = Get-Content -LiteralPath $sf.FullName -Raw
    if ($text -match 'Shader\s+"([^"]+)"') {
        [void]$declaredShaders.Add($Matches[1])
    } else {
        $errors.Add("Shader 缺少顶层名称声明: $($sf.FullName)")
    }
    if ($text -match '\bselect\s*\(') {
        $errors.Add("Shader 使用了 D3D11 FXC 不支持的 select(): $($sf.FullName)")
    }
    if ($text -match '_CameraOpaqueTexture') {
        $errors.Add("通道 2/3 Shader 不应引用 _CameraOpaqueTexture: $($sf.FullName)")
    }
}

$expectedShaders = @(
    "Hidden/Nova/LayeredPostProcessing/Bloom",
    "Hidden/Nova/LayeredPostProcessing/Composite",
    "Hidden/Nova/LayeredPostProcessing/Distortion",
    "Hidden/Nova/LayeredPostProcessing/SeedDepth",
    "Nova/LayeredPostProcessing/VFXColorTemplate",
    "Nova/LayeredPostProcessing/VFXDistortionTemplate",
    "Nova/LayeredPostProcessing/VFXDualPassTemplate"
)
foreach ($name in $expectedShaders) {
    if (-not $declaredShaders.Contains($name)) {
        $errors.Add("缺少规格书要求的 Shader 声明: $name")
    }
}
Write-Host "[OK] Shader 声明与 FXC 兼容性检查: $($shaderFiles.Count) 个着色器"

# 4. 检查核心 Pass 与 Feature 是否存在遗留事件 601 或非法访问 internal RenderingData.commandBuffer
$passFiles = Get-ChildItem -Path (Join-Path $pkgRoot "Runtime") -Recurse -Filter "*.cs" -File
foreach ($pf in $passFiles) {
    $text = Get-Content -LiteralPath $pf.FullName -Raw
    if ($text -match 'AfterRenderingPostProcessing\s*\+\s*1') {
        $errors.Add("检测到违规的 AfterRenderingPostProcessing + 1 事件偏移: $($pf.FullName)")
    }
    if ($text -match 'renderingData\.commandBuffer') {
        $errors.Add("禁止外部程序集访问 internal 的 renderingData.commandBuffer，请改用 CommandBufferPool.Get(): $($pf.FullName)")
    }
}

# 5. 检查所有 MonoBehaviour / ScriptableObject / VolumeComponent 类名与文件名一致（防止 Unity MonoScript 丢失）
$allCs = Get-ChildItem -Path $pkgRoot, $labRoot -Recurse -Filter "*.cs" -File
foreach ($cf in $allCs) {
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($cf.Name)
    $classMatches = Select-String -Path $cf.FullName -Pattern "class\s+(\w+)\s*:\s*(MonoBehaviour|ScriptableObject|ScriptableRendererFeature|VolumeComponent|UnityEditor\.Editor)"
    foreach ($m in $classMatches) {
        $cls = $m.Matches[0].Groups[1].Value
        if ($cls -ne $baseName) {
            $errors.Add("Unity 序列化脚本类名与文件名不一致: $($cf.Name) -> class $cls")
        }
    }
}

if ($warnings.Count -gt 0) {
    foreach ($w in $warnings) { Write-Host "[WARN] $w" -ForegroundColor Yellow }
}

if ($errors.Count -gt 0) {
    foreach ($e in $errors) { Write-Host "[ERROR] $e" -ForegroundColor Red }
    exit 1
}

Write-Host "=== 扫描全部通过（0 错误，0 告警） ===" -ForegroundColor Green
exit 0
