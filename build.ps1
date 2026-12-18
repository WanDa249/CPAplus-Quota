param([string]$OutputPath,[switch]$Hosted,[ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$SigningThumbprint,[string]$TimestampUrl="http://timestamp.digicert.com")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = if ($OutputPath) { $OutputPath } else { Join-Path $root 'bin\CPAplusQuota.exe' }
New-Item -ItemType Directory -Path "$root\bin" -Force | Out-Null
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($output)
$buildOutput = $output
if ($SigningThumbprint) {
    $signtool = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    if (!$signtool) { throw 'SignTool is required. Run from a Windows SDK command prompt.' }
    $staging = Join-Path ([IO.Path]::GetDirectoryName($output)) ('.sign-' + [guid]::NewGuid().ToString('N'))
    $buildOutput = Join-Path $staging ([IO.Path]::GetFileName($output))
}
$notice = Join-Path $root 'bin\THIRD_PARTY_NOTICES-v0.1.3-beta.txt'
$documents = @('LICENSE.txt','THIRD_PARTY_NOTICES.md','licenses\echo-watcher-MIT.txt','licenses\lyricbar-MIT.txt','licenses\echo-native-MIT.txt','licenses\zstd-BSD.txt') | ForEach-Object {Get-Content -LiteralPath (Join-Path $root $_) -Raw -Encoding UTF8}
[System.IO.File]::WriteAllText($notice,($documents -join "`r`n`r`n"),(New-Object System.Text.UTF8Encoding($false)))
$sources = @(Get-ChildItem -LiteralPath "$root\src" -Filter '*.cs' | ForEach-Object FullName)
$resources = @("/resource:$root\assets\zstd\zstd.exe,BundledTools.zstd.exe", "/resource:$root\assets\fonts\SourceHanSansCN-Regular.otf,BundledFonts.SourceHanSansCN-Regular.otf", "/resource:$root\assets\fonts\SourceHanSansCN-Medium.otf,BundledFonts.SourceHanSansCN-Medium.otf", "/resource:$root\assets\fonts\LICENSE.txt,BundledFonts.LICENSE.txt", "/resource:$notice,BundledFonts.THIRD_PARTY_NOTICES-v0.1.3-beta.txt")
$defines = if ($Hosted) { '/define:SWITCHBOX_HOSTED' }
try {
    if ($SigningThumbprint) { [IO.Directory]::CreateDirectory($staging) | Out-Null }
    & "$framework\csc.exe" /nologo /target:winexe /main:Program /platform:x64 /optimize+ /codepage:65001 /out:"$buildOutput" /win32manifest:"$root\src\app.manifest" "/win32icon:$root\assets\quota.ico" "/resource:$root\assets\quota.ico,QuotaIcon.ico" "/resource:$root\src\QuotaPopup.xaml,QuotaPopup.xaml" $resources $defines /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:"$framework\WPF\UIAutomationClient.dll" /reference:"$framework\WPF\UIAutomationTypes.dll" /reference:"$framework\WPF\WindowsBase.dll" /reference:"$framework\WPF\PresentationFramework.dll" /reference:"$framework\WPF\PresentationCore.dll" /reference:"$framework\WPF\WindowsFormsIntegration.dll" /reference:"$framework\System.Net.Http.dll" "/resource:$root\src\CodexActions.xaml,CodexActions.xaml" /reference:System.Xaml.dll /reference:System.Management.dll $sources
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
} finally {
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
