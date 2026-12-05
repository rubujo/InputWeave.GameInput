#requires -Version 7.4

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Import-Module (Join-Path $PSScriptRoot 'Common.psm1') -Force

$repoRoot = Get-RepoRoot
$baselinePath = Join-Path $repoRoot 'eng\gameinput-baseline.json'
$baseline = Get-Content -LiteralPath $baselinePath -Raw -Encoding utf8 | ConvertFrom-Json
$packageRoot = Get-GameInputPackageRoot -Version $baseline.packageVersion

$headerPath = Join-Path $packageRoot $baseline.headerPath
$redistPath = Join-Path $packageRoot $baseline.redistPath
if ((Get-Sha256 -Path $headerPath) -ne $baseline.headerSha256)
{
    throw 'GameInput.h SHA256 與 baseline 不一致。'
}

$automationHeaderPath = $null
if ($null -ne $baseline.PSObject.Properties['automationHeaderPath'])
{
    $automationHeaderPath = Join-Path $packageRoot $baseline.automationHeaderPath
    if ((Get-Sha256 -Path $automationHeaderPath) -ne $baseline.automationHeaderSha256)
    {
        throw 'GameInputAutomation.h SHA256 與 baseline 不一致。'
    }
}

if ((Get-Sha256 -Path $redistPath) -ne $baseline.redistSha256)
{
    throw 'GameInputRedist.msi SHA256 與 baseline 不一致。'
}

$verifyRoot = Join-Path ([System.IO.Path]::GetTempPath()) 'inputweave-gameinput-verify'
if (Test-Path -LiteralPath $verifyRoot)
{
    Remove-Item -LiteralPath $verifyRoot -Recurse -Force
}

[System.IO.Directory]::CreateDirectory($verifyRoot) | Out-Null

$actualGeneratedDir = Join-Path $repoRoot $baseline.generatedInteropOutputDir
$expectedGeneratedDir = Join-Path $verifyRoot 'Generated'
[System.IO.Directory]::CreateDirectory($expectedGeneratedDir) | Out-Null

$expectedGenerated = Join-Path $expectedGeneratedDir 'GameInputEnums.g.cs'
$expectedManifest = Join-Path $expectedGeneratedDir 'gameinput-abi-manifest.json'
$docsPath = Join-Path $repoRoot 'eng\gameinput-xml-docs.json'
$generatorArgs = @('--header', $headerPath)
if ($null -ne $automationHeaderPath)
{
    $generatorArgs += @('--extra-header', $automationHeaderPath)
}
$generatorArgs += @('--output', $expectedGenerated, '--manifest', $expectedManifest, '--interop-output-dir', $expectedGeneratedDir, '--docs', $docsPath)
& dotnet run --project (Join-Path $repoRoot 'tools\InputWeave.GameInput.BindingsGenerator\InputWeave.GameInput.BindingsGenerator.csproj') -- @generatorArgs
if ($LASTEXITCODE -ne 0)
{
    throw 'GameInput 繫結產生器執行失敗。'
}

$expectedGeneratedFiles = @(
    'GameInputEnums.g.cs',
    'gameinput-abi-manifest.json',
    'GameInputConstants.g.cs',
    'GameInputHResult.g.cs',
    'GameInputIids.g.cs',
    'GameInputCallbacks.NetFramework.g.cs',
    'GameInputStructs.g.cs',
    'GameInputNativeInterfaces.g.cs'
)

$actualGeneratedFiles = @(Get-ChildItem -LiteralPath $actualGeneratedDir -File | Where-Object { $_.Name.EndsWith('.g.cs', [System.StringComparison]::Ordinal) -or $_.Name -eq 'gameinput-abi-manifest.json' } | Select-Object -ExpandProperty Name | Sort-Object)
$expectedGeneratedFileNames = @($expectedGeneratedFiles | Sort-Object)
if (@(Compare-Object -ReferenceObject $expectedGeneratedFileNames -DifferenceObject $actualGeneratedFiles).Count -ne 0)
{
    throw 'Interop/Generated 內的 GameInput 產生檔集合與 generator 預期不一致。'
}

foreach ($fileName in $expectedGeneratedFiles)
{
    $actualPath = Join-Path $actualGeneratedDir $fileName
    $expectedPath = Join-Path $expectedGeneratedDir $fileName

    if (-not (Test-Path -LiteralPath $actualPath -PathType Leaf))
    {
        throw "Interop/Generated 缺少 $fileName。"
    }

    $actual = Get-Content -LiteralPath $actualPath -Raw -Encoding utf8
    $expected = Get-Content -LiteralPath $expectedPath -Raw -Encoding utf8
    if ($actual -ne $expected)
    {
        throw "GameInput 產生檔 $fileName 不是由目前 baseline 產生。"
    }
}

$actualManifest = Join-Path $actualGeneratedDir 'gameinput-abi-manifest.json'
$actualAbi = Get-Content -LiteralPath $actualManifest -Raw -Encoding utf8
$manifest = $actualAbi | ConvertFrom-Json
foreach ($required in @('IGameInput', 'IGameInputReading', 'IGameInputDevice', 'IGameInputRawDeviceReport', 'IGameInputDispatcher', 'IGameInputForceFeedbackEffect', 'IGameInputMapper', 'IGameInputAutomation'))
{
    if (-not @($manifest.interfaces | Where-Object { $_.name -eq $required }))
    {
        throw "ABI manifest 缺少 $required。"
    }
}

if (-not @($manifest.hResults | Where-Object { $_.name -eq 'GAMEINPUT_E_INPUT_KIND_NOT_PRESENT' }))
{
    throw 'ABI manifest 缺少 GAMEINPUT_E_INPUT_KIND_NOT_PRESENT。'
}

$vtableSourcePath = Join-Path $actualGeneratedDir 'GameInputNativeInterfaces.g.cs'
$vtableSource = Get-Content -LiteralPath $vtableSourcePath -Raw -Encoding utf8
foreach ($interfaceDefinition in $manifest.interfaces)
{
    $vtableStructPattern = "internal unsafe struct $($interfaceDefinition.name)Vtbl\s*\{(?<body>.*?)\}"
    $vtableMatch = [System.Text.RegularExpressions.Regex]::Match($vtableSource, $vtableStructPattern, [System.Text.RegularExpressions.RegexOptions]::Singleline)
    if (-not $vtableMatch.Success)
    {
        throw "GameInputNativeInterfaces.g.cs 缺少 $($interfaceDefinition.name)Vtbl 結構。"
    }

    $methodNamePattern = 'delegate\*\s+unmanaged\[Stdcall\]<[^>]*>\s+(?<name>\w+);'
    $vtableMethodNames = @([System.Text.RegularExpressions.Regex]::Matches($vtableMatch.Groups['body'].Value, $methodNamePattern) |
        ForEach-Object { $_.Groups['name'].Value } |
        Where-Object { $_ -notin @('QueryInterface', 'AddRef', 'Release') })
    $expectedMethodNames = @($interfaceDefinition.methods | ForEach-Object { $_.name })

    if (@(Compare-Object -ReferenceObject $expectedMethodNames -DifferenceObject $vtableMethodNames -SyncWindow 0).Count -ne 0)
    {
        throw "$($interfaceDefinition.name)Vtbl 的方法順序與 ABI manifest 不一致，vtable slot 順序錯誤會導致執行期呼叫錯誤的原生方法。"
    }

    # 獨立由原生簽章核對 ABI 型別；不能只檢查同一份產生器的輸出是否一致。
    foreach ($method in $interfaceDefinition.methods)
    {
        $signature = [regex]::Replace($method.signature, '(?<!\w)_\w+_(?:\([^)]*\))?', '')
        $shape = [regex]::Match($signature, '^IFACEMETHOD(?:_\((?<return>[^,]+),\s*\w+\)|\(\w+\))\((?<parameters>.*)\) PURE;$')
        if (-not $shape.Success)
        {
            throw "無法獨立解析 $($interfaceDefinition.name).$($method.name) 的原生簽章。"
        }

        $nativeTypes = [System.Collections.Generic.List[string]]::new()
        $nativeTypes.Add('IntPtr')
        foreach ($parameter in ($shape.Groups['parameters'].Value -split ','))
        {
            if ([string]::IsNullOrWhiteSpace($parameter)) { continue }
            $type = [regex]::Replace($parameter, '\s*=.*$', '')
            $type = [regex]::Replace($type.Trim(), '\s+\w+$', '').Trim()
            $nativeTypes.Add($type)
        }
        $returnType = if ($shape.Groups['return'].Success) { $shape.Groups['return'].Value.Trim() } else { 'int' }
        $nativeTypes.Add($returnType)
        $field = [regex]::Match($vtableMatch.Groups['body'].Value, 'delegate\*\s+unmanaged\[Stdcall\]<(?<types>[^>]*)>\s+' + [regex]::Escape($method.name) + ';')
        $actualTypes = @($field.Groups['types'].Value -split ',' | ForEach-Object { $_.Trim() })
        if ($actualTypes.Count -ne $nativeTypes.Count)
        {
            throw "$($interfaceDefinition.name).$($method.name) 的 vtable 引數數量與主標頭不一致。"
        }
        $aliases = @{ uint8_t = 'byte'; uint16_t = 'ushort'; uint32_t = 'uint'; uint64_t = 'ulong'; int32_t = 'int'; int64_t = 'long'; size_t = 'UIntPtr'; bool = 'byte'; GUID = 'Guid'; APP_LOCAL_DEVICE_ID = 'AppLocalDeviceId'; GameInputCallbackToken = 'ulong'; HANDLE = 'IntPtr'; LPCWSTR = 'IntPtr' }
        for ($index = 0; $index -lt $nativeTypes.Count; $index++)
        {
            $expected = $nativeTypes[$index].Replace('const ', '').Trim()
            foreach ($alias in $aliases.GetEnumerator())
            {
                $expected = [regex]::Replace($expected, '\b' + $alias.Key + '\b', $alias.Value)
            }
            $expected = [regex]::Replace($expected, 'IGameInput\w*\*\*', 'void**')
            $expected = [regex]::Replace($expected, 'IGameInput\w*\*|GameInput\w+Callback|void\*(?!\*)', 'IntPtr')
            $actual = $actualTypes[$index]
            if ($expected -ne $actual -and -not ($actual -eq 'IntPtr' -and $expected.EndsWith('*')))
            {
                throw "$($interfaceDefinition.name).$($method.name) 的 ABI 型別不符：位置 $index，預期 $expected，實際 $actual。"
            }
        }
    }
}

Write-Information 'GameInput baseline、redist 雜湊、低階 interop 產生檔、ABI manifest 與 vtable 順序驗證通過。' -InformationAction Continue
