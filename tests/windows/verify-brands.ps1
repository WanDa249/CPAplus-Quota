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
    Remove-Item Env:QUOTA_FIXTURE_ID
}
