$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$out = Join-Path $root 'bin/regression'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$env:TEMP = $out
$env:TMP = $out
$sources = Get-ChildItem "$root/src" -Filter '*.cs' | ForEach-Object FullName
$references = @('System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions',
    'System.Xaml','System.Management') | ForEach-Object { "/reference:$_.dll" }
$references += "/reference:$framework/System.Net.Http.dll"
$references += @('UIAutomationClient','UIAutomationTypes','WindowsBase','PresentationFramework',
    'PresentationCore','WindowsFormsIntegration') | ForEach-Object { "/reference:$framework/WPF/$_.dll" }
foreach ($test in 'CpaRoutesTest','CpaNetworkTest','CpaCatalogTest','ModelCatalogRegressionTest','WindowsAppsAccessRegressionTest','TaskbarSpaceRegressionTest','MemberSessionRegressionTest','CodexLegacyRegressionTest') {
    $output = Join-Path $out "$test.exe"
    $testSource = (Get-Item -LiteralPath (Join-Path $PSScriptRoot "$test.cs")).FullName
    $defines = @()
    if ($test -in 'CpaCatalogTest','CpaRoutesTest','TaskbarSpaceRegressionTest') {
        # The updater's User-Agent reads UiFonts.AppVersion. Use a fresh font cache, never the installed app's.
        $env:QUOTA_FIXTURE_ID = [guid]::NewGuid().ToString('N')
        $defines = @('/define:CPA_BRAND','/define:QUOTA_FIXTURE')
        foreach ($font in 'SourceHanSansCN-Regular.otf','SourceHanSansCN-Medium.otf','LICENSE.txt') {
            $defines += "/resource:$root\assets\fonts\$font,BundledFonts.$font"
        }
        $defines += "/resource:$root\THIRD_PARTY_NOTICES.md,BundledFonts.THIRD_PARTY_NOTICES-v0.1.3-beta.txt"
    }
    & "$framework/csc.exe" $defines /nologo /target:exe /platform:x64 /codepage:65001 "/main:$test" "/out:$output" $references $sources $testSource
    if ($LASTEXITCODE -ne 0) { throw "$test compilation failed ($LASTEXITCODE)" }
    if ($test -eq 'CodexLegacyRegressionTest') {
        $fixture = Join-Path $out ('legacy-' + [guid]::NewGuid().ToString('N'))
        & $output $fixture
    } else { & $output }
    if ($LASTEXITCODE -ne 0) { throw "$test failed ($LASTEXITCODE)" }
}
