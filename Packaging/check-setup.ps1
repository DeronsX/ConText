# Only for a fresh, disposable GitHub-hosted Windows runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Use an isolated GitHub-hosted runner'
}
$install = Join-Path $env:LOCALAPPDATA 'Programs\ConText'
$profilePath = Join-Path $env:LOCALAPPDATA 'ConText\UserData'
$arp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ConText'
if ((Test-Path $install) -or (Test-Path $profilePath) -or (Test-Path $arp) -or (Test-Path 'HKCU:\Software\ConText')) {
    throw 'Unexpected installation on runner'
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
function Wait-Until([scriptblock]$probe, [string]$message) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $result = & $probe
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    } while ($timer.Elapsed.TotalSeconds -lt 55)
    throw $message
}
function Find-Control($window,[string]$id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Find-Dialog([string]$title) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $title)
    return Wait-Until { $root.FindFirst([System.Windows.Automation.TreeScope]::Children,$condition) } 'Missing setup window'
}
function Invoke-Button($button) {
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Test-Install([string]$title) {
    $setup = Start-Process -FilePath "out\ConText-$env:VERSION-Setup.exe" -PassThru
    $dialog = Find-Dialog $title
    $folder = Find-Control $dialog 'Folder'
    if ($folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $install) {
        throw 'Unexpected destination'
    }
    Invoke-Button (Find-Control $dialog 'ApplyButton')
    $launch = Wait-Until { Find-Control $dialog 'Launch' } 'Setup did not finish'
    $toggle = $launch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -eq 'On') { $toggle.Toggle() }
    Invoke-Button (Find-Control $dialog 'ApplyButton')
    if (!$setup.WaitForExit(30000) -or $setup.ExitCode -ne 0) { throw 'Setup process failed' }
    if ((Get-ItemProperty $arp).DisplayVersion -ne $env:VERSION) { throw 'Invalid install registration' }
    foreach ($name in Get-Content "$install\ConText.files.txt") {
        if ((Get-FileHash -LiteralPath "$install\$name").Hash -ne (Get-FileHash -LiteralPath "out\ConText Portable\$name").Hash) {
            throw 'Unexpected installed file'
        }
    }
}
Test-Install 'Установка ConText'
Write-Output 'PASS Windows setup, Unicode and inventory'
$exe = Join-Path $install 'ConText.exe'
$app = Start-Process -FilePath $exe -ArgumentList '--tray','--no-update-check' -PassThru
$null = Wait-Until { Test-Path "$profilePath\data\library.db" } 'App failed to create database'
$marker = Join-Path $profilePath 'preserve.test'
Set-Content -Path $marker -Value 'preserve'
Test-Install 'Обновление ConText'
if (!$app.HasExited -or $app.ExitCode -ne 0 -or (Get-Content $marker) -ne 'preserve') { throw 'Upgrade failed' }
Write-Output 'PASS Windows upgrade, graceful close and data retention'
$hashes = Get-FileHash "$profilePath\data\library.db","$profilePath\config\settings.json"
Start-Process -FilePath "$install\Uninstall.exe"
$dialog = Find-Dialog 'Удаление ConText'
if ((Find-Control $dialog 'Purge').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') {
    throw 'Unexpected removal default'
}
Invoke-Button (Find-Control $dialog 'ApplyButton')
$null = Wait-Until { !(Test-Path $exe) -and !(Test-Path $arp) } 'Uninstall failed'
foreach ($file in $hashes) {
    if ((Get-FileHash $file.Path).Hash -ne $file.Hash) { throw 'User data changed' }
}
Write-Output 'PASS Windows uninstall preserves database and settings'
