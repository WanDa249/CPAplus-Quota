$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'bin/brand-fixtures'
$env:QUOTA_FIXTURE_ID = [guid]::NewGuid().ToString('N')
function Assert($condition, $message) {
    if (!$condition) { throw $message }
    Write-Output "PASS $message"
}
function Invoke-Resident($exe, $option, $expected) {
    $command = Start-Process -FilePath $exe -ArgumentList $option -PassThru -Wait
    Assert ($command.ExitCode -eq $expected) "$([IO.Path]::GetFileName($exe)) $option -> $expected"
}
function Start-Resident($exe) {
    $process = Start-Process -FilePath $exe -ArgumentList '--preview' -PassThru
    if (!$process.WaitForInputIdle(15000) -or $process.HasExited) { throw "GUI did not initialize: $exe" }
    return $process
}
$cpa = Join-Path $out 'CPAplusQuota.exe'
$switch = Join-Path $out 'SwitchboxQuota.exe'
& "$root/build.ps1" -Brand cpa -Fixture -OutputPath $cpa
& "$root/build.ps1" -Brand switchbox -Fixture -OutputPath $switch

$cpaRegistry = "HKCU:/Software/CPAplusQuota.Fixture.$env:QUOTA_FIXTURE_ID"
$switchRegistry = "HKCU:/Software/SwitchboxQuota.Fixture.$env:QUOTA_FIXTURE_ID"
$runRoot = "HKCU:/Software/Sub2Plus.QuotaFixture.$env:QUOTA_FIXTURE_ID"
$scheme = "sub2-codex-fixture-$env:QUOTA_FIXTURE_ID"
$protocol = "HKCU:/Software/Classes/$scheme"
$a = $null
$b = $null
try {
    $a = Start-Resident $cpa
    $b = Start-Resident $switch
    Invoke-Resident $cpa '--show' 0
    Invoke-Resident $switch '--show' 0
    Invoke-Resident $cpa '--exit' 0
    Assert ($a.WaitForExit(10000) -and !$b.HasExited) 'CPA exits independently'
    Invoke-Resident $cpa '--show' 2
    Invoke-Resident $switch '--exit' 0
    Assert ($b.WaitForExit(10000)) 'Switchbox exits independently'

    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $cpaVault = [Reflection.Assembly]::LoadFrom($cpa).GetType('CredentialStore')
    $switchVault = [Reflection.Assembly]::LoadFrom($switch).GetType('CredentialStore')
    $name = 'synthetic/example.invalid'
    try {
        $cpaVault.GetMethod('Save', $flags).Invoke($null, @($name, 'fixture-cpa', 'Fixture only'))
        $switchVault.GetMethod('Save', $flags).Invoke($null, @($name, 'fixture-member', 'Fixture only'))
        Assert ($cpaVault.GetMethod('Load', $flags).Invoke($null, @($name)) -eq 'fixture-cpa') 'CPA credential survives same synthetic account name'
        Assert ($switchVault.GetMethod('Load', $flags).Invoke($null, @($name)) -eq 'fixture-member') 'Switchbox has independent Credential Manager record'

        $cpaOrigin = 'https://shared.example.invalid'
        $cpaProfile = $cpaVault.Assembly.GetType('CodexDefaultProfile')
        $switchProfile = $switchVault.Assembly.GetType('CodexDefaultProfile')
        $cpaTarget = $cpaProfile.GetMethod('CredentialTarget', $flags).Invoke($null, @($cpaOrigin))
        $switchTarget = $switchProfile.GetMethod('CredentialTarget', $flags).Invoke($null, @($cpaOrigin))
        Assert ($cpaTarget -ne $switchTarget -and $cpaTarget.StartsWith('CPAplus/Codex/')) 'CPA and Switchbox Codex provider credentials are isolated'
        $cpaVault.GetMethod('Save', $flags).Invoke($null, @($cpaTarget, 'sk-cpa-synthetic-0001', 'Fixture CPA provider'))
        $switchVault.GetMethod('Save', $flags).Invoke($null, @($switchTarget, 'sk-sub2-synthetic-0002', 'Fixture Switchbox provider'))
        function Invoke-Capture($exe, $arg1, $arg2) {
            $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, "$arg1 `"$arg2`"")
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.CreateNoWindow = $true
            $p = [System.Diagnostics.Process]::Start($psi)
            $text = $p.StandardOutput.ReadToEnd()
            $p.WaitForExit(10000) | Out-Null
            return @{ Code = $p.ExitCode; Output = $text }
        }
        try {
            $cpaRes = Invoke-Capture $cpa '--codex-provider-credential' $cpaOrigin
            Assert ($cpaRes.Code -eq 0 -and $cpaRes.Output -eq 'sk-cpa-synthetic-0001') 'CPA --codex-provider-credential returns isolated CPA key'
            $switchRes = Invoke-Capture $switch '--codex-provider-credential' $cpaOrigin
            Assert ($switchRes.Code -eq 0 -and $switchRes.Output -eq 'sk-sub2-synthetic-0002') 'Switchbox --codex-provider-credential returns isolated Switchbox key'
        } finally {
            $cpaVault.GetMethod('Remove', $flags).Invoke($null, @($cpaTarget))
            $switchVault.GetMethod('Remove', $flags).Invoke($null, @($switchTarget))
        }
        $cpaToml = $cpaProfile.GetMethod('Team', $flags).Invoke($null, @("model = `"old`"`n", 'gpt-5.4', "$cpaOrigin/v1", $false, 'C:\test\sub2-team.models.json', 'C:\test\CPAplusCredential.exe', $false))
        Assert ($cpaToml.Contains('model_provider = "openai"') -and $cpaToml.Contains("openai_base_url = `"$cpaOrigin/v1`"") -and $cpaToml.Contains('cli_auth_credentials_store = "file"')) 'CPA CodexDefaultProfile.Team writes Cockpit official-format config'
        $officialToml = $cpaProfile.GetMethod('Official', $flags).Invoke($null, @($cpaToml))
        Assert ($officialToml.Contains('model_provider = "openai"') -and !$officialToml.Contains('openai_base_url') -and !$officialToml.Contains('model_catalog_json')) 'CPA CodexDefaultProfile.Official cleanly restores official config'
    } finally {
        $cpaVault.GetMethod('Remove', $flags).Invoke($null, @($name))
        $switchVault.GetMethod('Remove', $flags).Invoke($null, @($name))
    }

    foreach ($key in $cpaRegistry, $switchRegistry) {
        New-Item -Path "$key.Legacy" | Out-Null
        New-ItemProperty "$key.Legacy" -Name ServerUrl -Value 'https://cpa.example.invalid' | Out-Null
        New-ItemProperty "$key.Legacy" -Name Sub2ServerUrl -Value 'https://members.example.invalid' | Out-Null
        New-ItemProperty "$key.Legacy" -Name QuotaSource -Value 'Sub2' | Out-Null
        New-ItemProperty "$key.Legacy" -Name EdgeAutoHide -PropertyType DWord -Value 1 | Out-Null
    }
    Set-ItemProperty "$switchRegistry.Legacy" -Name Sub2ServerUrl -Value 'http://invalid.example.invalid'
    $b = Start-Resident $switch
    Invoke-Resident $switch '--show' 0
    Assert (!(Test-Path "$switchRegistry.Settings")) 'Invalid legacy origin creates no migrated state'
    Invoke-Resident $switch '--exit' 0
    Assert ($b.WaitForExit(10000)) 'App remains usable after invalid legacy state'
    Set-ItemProperty "$switchRegistry.Legacy" -Name Sub2ServerUrl -Value 'https://members.example.invalid'
    $a = Start-Resident $cpa
    $b = Start-Resident $switch
    Invoke-Resident $cpa '--mode=Always' 0
    Invoke-Resident $switch '--show' 0
    $c = Get-ItemProperty "$cpaRegistry.Settings"
    $s = Get-ItemProperty "$switchRegistry.Settings"
    Assert ($c.ServerUrl -eq 'https://cpa.example.invalid' -and !$c.Sub2ServerUrl -and !$c.EdgeAutoHide) 'CPA imports CPA endpoint only from mixed history'
    Assert ($s.Sub2ServerUrl -eq 'https://members.example.invalid' -and !$s.ServerUrl -and $s.EdgeAutoHide -eq 1) 'Switchbox imports member endpoint and matching preferences'
    $switchVault.Assembly.GetType('CodexConnection').GetMethod('Register', $flags).Invoke($null, [object[]]@($switch.ToString()))
    $command = (Get-Item "$protocol/shell/open/command").GetValue('')
    Assert ($command -eq ('"' + $switch + '" --sub2-codex "%1"')) 'Fixture URI protocol registers the Switchbox executable'
    $receipt = Join-Path $out "SwitchboxQuota.Fixture.$env:QUOTA_FIXTURE_ID/handoff.txt"
    $link = "${scheme}://connect/42/17?site=https%3A%2F%2Fmembers.example.invalid"
    Start-Process -FilePath $link -Wait
    for ($i=0; $i -lt 100 -and !(Test-Path $receipt); $i++) { Start-Sleep -Milliseconds 50 }
    Assert ((Test-Path $receipt) -and (Get-Content -LiteralPath $receipt -Raw) -eq '42:17') 'Windows shell delivers bound device and member to the resident Switchbox'
    $wrong = $link.Replace('members.example.invalid','other.example.invalid')
    $receiptTime = (Get-Item $receipt).LastWriteTimeUtc
    $intent = Start-Process -FilePath $switch -ArgumentList '--sub2-codex', $wrong -Wait -PassThru
    Assert ($intent.ExitCode -eq 2 -and (Get-Item $receipt).LastWriteTimeUtc -eq $receiptTime) 'Wrong service origin is rejected before resident message'
    $intent = Start-Process -FilePath $cpa -ArgumentList '--sub2-codex', $link -Wait -PassThru
    Assert ($intent.ExitCode -eq 2) 'CPA rejects the Switchbox handoff'

    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $legacyStub = Join-Path $out 'legacy-startup-stub.cs'
    $legacyExe = Join-Path $out 'legacy-startup-stub.exe'
    'using System.Reflection; [assembly: AssemblyProduct("Switchbox Quota Assistant")] class Legacy { static void Main() {} }' |
        Set-Content -Encoding ASCII $legacyStub
    & $compiler /nologo "/out:$legacyExe" $legacyStub
    if ($LASTEXITCODE -ne 0) { throw 'Legacy startup fixture compilation failed' }
    $legacyCommand = '"' + $legacyExe + '" --background'
    New-Item -Path "$runRoot/Run" -Force | Out-Null
    New-ItemProperty "$runRoot/Run" -Name CPAplusQuotaAssistant -Value $legacyCommand | Out-Null
    Invoke-Resident $cpa '--migrate-startup' 2
    Assert ((Get-Item "$runRoot/Run").GetValue('CPAplusQuotaAssistant') -eq $legacyCommand) 'CPA cannot claim a Switchbox legacy startup command'
    Invoke-Resident $switch '--migrate-startup' 0
    $switchRun = "SwitchboxQuota.Fixture.$env:QUOTA_FIXTURE_ID" + 'Assistant.V2'
    $cpaRun = "CPAplusQuota.Fixture.$env:QUOTA_FIXTURE_ID" + 'Assistant.V2'
    $registered = Get-Item "$runRoot/Run"
    Assert (!$registered.GetValue('CPAplusQuotaAssistant') -and $registered.GetValue($switchRun) -eq ('"' + $switch + '" --background')) 'Explicit migration replaces only the matched legacy Run entry'
    Invoke-Resident $switch '--migrate-startup' 0
    Invoke-Resident $cpa '--enable-startup' 0
    Invoke-Resident $switch '--restore-startup' 0
    $registered = Get-Item "$runRoot/Run"
    Assert ($registered.GetValue('CPAplusQuotaAssistant') -eq $legacyCommand -and !$registered.GetValue($switchRun) -and $registered.GetValue($cpaRun)) 'Rollback restores the old entry and preserves CPA startup'
    Invoke-Resident $cpa '--disable-startup' 0
    $legacyCpaExe = Join-Path $out 'legacy-cpa-startup-stub.exe'
    'using System.Reflection; [assembly: AssemblyProduct("CPAplus-Quota")] class Legacy { static void Main() {} }' |
        Set-Content -Encoding ASCII $legacyStub
    & $compiler /nologo "/out:$legacyCpaExe" $legacyStub
    if ($LASTEXITCODE -ne 0) { throw 'Legacy CPA startup fixture compilation failed' }
    $legacyCpaCommand = '"' + $legacyCpaExe + '" --background'
    Set-ItemProperty "$runRoot/Run" -Name CPAplusQuotaAssistant -Value $legacyCpaCommand
    Set-ItemProperty "$cpaRegistry.Legacy" -Name QuotaSource -Value 'CPA'
    Invoke-Resident $switch '--migrate-startup' 2
    Invoke-Resident $cpa '--migrate-startup' 0
    $registered = Get-Item "$runRoot/Run"
    Assert (!$registered.GetValue('CPAplusQuotaAssistant') -and $registered.GetValue($cpaRun) -and !$registered.GetValue($switchRun)) 'CPA migrates only its identified legacy Run entry'
    Invoke-Resident $cpa '--restore-startup' 0
    Assert ((Get-Item "$runRoot/Run").GetValue('CPAplusQuotaAssistant') -eq $legacyCpaCommand) 'CPA restore recovers its original command'
    Invoke-Resident $switch '--exit' 0
    Assert ($b.WaitForExit(10000) -and !$a.HasExited) 'Switchbox restart leaves CPA running'
    Set-ItemProperty "$switchRegistry.Legacy" -Name Sub2ServerUrl -Value 'https://changed.example.invalid'
    $b = Start-Resident $switch
    Invoke-Resident $switch '--show' 0
    Assert ((Get-ItemProperty "$switchRegistry.Settings").Sub2ServerUrl -eq 'https://members.example.invalid') 'Repeat launch preserves migrated settings'
    Assert ((Get-ItemProperty "$switchRegistry.Legacy").Sub2ServerUrl -eq 'https://changed.example.invalid') 'Legacy settings remain available for rollback'
    Invoke-Resident $switch '--exit' 0
    Invoke-Resident $cpa '--exit' 0
    Assert ($b.WaitForExit(10000) -and $a.WaitForExit(10000)) 'Both exit after restart'
} finally {
    foreach ($process in $a,$b) {
        if ($null -ne $process -and !$process.HasExited) { Stop-Process -Id $process.Id }
    }
    foreach ($key in $cpaRegistry, $switchRegistry) {
        foreach ($suffix in '.Legacy','.Settings') {
            if (Test-Path -LiteralPath "$key$suffix") { Remove-Item -LiteralPath "$key$suffix" }
        }
    }
    foreach ($testKey in "$runRoot/Run", $runRoot, "$protocol/shell/open/command", "$protocol/shell/open", "$protocol/shell", $protocol) {
        if (Test-Path -LiteralPath $testKey) { Remove-Item -LiteralPath $testKey }
    }
    Remove-Item Env:QUOTA_FIXTURE_ID
}
