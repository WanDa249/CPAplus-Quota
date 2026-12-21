param([string]$OutputPath,[switch]$Hosted,[ValidateSet("cpa","switchbox")][string]$Brand,[switch]$Fixture,[ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$SigningThumbprint,[string]$TimestampUrl="http://timestamp.digicert.com")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (!$Brand) { $Brand = if ($Hosted) {'switchbox'} else {'cpa'} }
if ($Hosted -and $Brand -ne 'switchbox') { throw '-Hosted requires the Switchbox brand' }
$identity = (Get-Content -LiteralPath "$root/versions.json" -Raw | ConvertFrom-Json).$Brand
$version = $identity.windows
$exe = $identity.name + '.exe'
$icon = if ($Brand -eq 'cpa') {'cpa-quota.ico'} else {'quota.ico'}
$defines = @('/define:' + $(if ($Brand -eq 'cpa') {'CPA_BRAND'} else {'SWITCHBOX_BRAND'}))
if ($Hosted -and !$Fixture) { $defines += '/define:SWITCHBOX_HOSTED' }
if ($Fixture) {
    if (!$OutputPath -or $SigningThumbprint) { throw 'Fixture builds require a separate output path and cannot be signed' }
    $defines += '/define:QUOTA_FIXTURE'
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = if ($OutputPath) { $OutputPath } else { Join-Path $root ("bin\" + $exe) }
$work = Join-Path "$root/bin" ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($output)
$buildOutput = $output
if ($SigningThumbprint) {
    $signtool = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    if (!$signtool) { throw 'SignTool is required. Run from a Windows SDK command prompt.' }
    $staging = Join-Path ([IO.Path]::GetDirectoryName($output)) ('.sign-' + [guid]::NewGuid().ToString('N'))
    $buildOutput = Join-Path $staging ([IO.Path]::GetFileName($output))
}
$notice = Join-Path $work 'THIRD_PARTY_NOTICES-v0.1.3-beta.txt'
$documents = @('LICENSE.txt','THIRD_PARTY_NOTICES.md','licenses\echo-watcher-MIT.txt','licenses\lyricbar-MIT.txt','licenses\echo-native-MIT.txt','licenses\zstd-BSD.txt') | ForEach-Object {Get-Content -LiteralPath (Join-Path $root $_) -Raw -Encoding UTF8}
[System.IO.File]::WriteAllText($notice,($documents -join "`r`n`r`n"),(New-Object System.Text.UTF8Encoding($false)))
$assembly = Join-Path $work 'AssemblyInfo.cs'
$manifest = Join-Path $work 'app.manifest'
$numericVersion = ($version -split '-')[0] + '.0'
$assemblyText = Get-Content "$root/src/AssemblyInfo.cs" -Raw -Encoding UTF8
($assemblyText -replace 'Switchbox 额度助手', ($identity.name -replace 'Quota$', ' 额度助手') -replace 'Switchbox Quota Assistant', $identity.name -replace '\d+\.\d+\.\d+\.0', $numericVersion -replace '\d+\.\d+\.\d+-[0-9A-Za-z.]+', $version) | Set-Content -LiteralPath $assembly -Encoding UTF8
((Get-Content "$root/src/app.manifest" -Raw) -replace 'CPAplus\.QuotaTray', $identity.name -replace '\d+\.\d+\.\d+\.0', $numericVersion) | Set-Content -LiteralPath $manifest -Encoding UTF8
$sources = @(Get-ChildItem -LiteralPath "$root/src" -Filter '*.cs' | Where-Object Name -ne 'AssemblyInfo.cs' | ForEach-Object FullName) + @($assembly)
$resources = @("/resource:$root\assets\zstd\zstd.exe,BundledTools.zstd.exe", "/resource:$root\assets\fonts\SourceHanSansCN-Regular.otf,BundledFonts.SourceHanSansCN-Regular.otf", "/resource:$root\assets\fonts\SourceHanSansCN-Medium.otf,BundledFonts.SourceHanSansCN-Medium.otf", "/resource:$root\assets\fonts\LICENSE.txt,BundledFonts.LICENSE.txt", "/resource:$notice,BundledFonts.THIRD_PARTY_NOTICES-v0.1.3-beta.txt")
try {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($buildOutput)) | Out-Null
    & "$framework\csc.exe" /nologo /target:winexe /main:Program /platform:x64 /optimize+ /codepage:65001 /out:"$buildOutput" /win32manifest:"$manifest" "/win32icon:$root\assets\$icon" "/resource:$root\assets\$icon,QuotaIcon.ico" "/resource:$root\src\QuotaPopup.xaml,QuotaPopup.xaml" $resources $defines /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:"$framework\WPF\UIAutomationClient.dll" /reference:"$framework\WPF\UIAutomationTypes.dll" /reference:"$framework\WPF\WindowsBase.dll" /reference:"$framework\WPF\PresentationFramework.dll" /reference:"$framework\WPF\PresentationCore.dll" /reference:"$framework\WPF\WindowsFormsIntegration.dll" /reference:"$framework\System.Net.Http.dll" "/resource:$root\src\CodexActions.xaml,CodexActions.xaml" /reference:System.Xaml.dll /reference:System.Management.dll $sources
    if ($LASTEXITCODE -ne 0) {throw 'Windows x64 build failed'}
    if ($SigningThumbprint) {
        & $signtool sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $buildOutput
        if ($LASTEXITCODE -ne 0) { throw 'Authenticode signing failed' }
        & $signtool verify /pa /tw $buildOutput
        if ($LASTEXITCODE -ne 0) { throw 'Authenticode verification failed' }
        if ([IO.File]::Exists($output)) { [IO.File]::Replace($buildOutput,$output,$null) }
        else { [IO.File]::Move($buildOutput,$output) }
    } else {
        Write-Warning 'Built unsigned. Use -SigningThumbprint for a signed release.'
    }
    if (!$Fixture) {
        Copy-Item -LiteralPath $notice -Destination "$root/bin/THIRD_PARTY_NOTICES-v0.1.3-beta.txt" -Force
    }
} finally {
    foreach ($file in @($assembly, $manifest, $notice)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($work)
    if ($SigningThumbprint -and [IO.Directory]::Exists($staging)) {
        [IO.File]::Delete($buildOutput)
        [IO.Directory]::Delete($staging)
    }
}
$stream=[System.IO.File]::OpenRead($output)
try {
    $digest=[System.Security.Cryptography.SHA256]::Create()
    try {$hash=([System.BitConverter]::ToString($digest.ComputeHash($stream))).Replace('-','').ToLowerInvariant()} finally {$digest.Dispose()}
} finally {$stream.Dispose()}
Write-Output "Built: $output"
Write-Output "SHA256: $hash"

$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Source commit is unavailable' }
$dirty = [bool](git -C $root status --porcelain --untracked-files=no)
[ordered]@{brand=$Brand; platform='windows'; architecture='x64'; version=$version; commit=$commit; dirty=$dirty; hosted=[bool]($Hosted -and !$Fixture); fixture=[bool]$Fixture; sha256=$hash} |
    ConvertTo-Json | Set-Content -LiteralPath "$output.manifest.json" -Encoding UTF8
"$hash  $([IO.Path]::GetFileName($output))" | Set-Content -LiteralPath "$output.sha256" -Encoding ASCII
