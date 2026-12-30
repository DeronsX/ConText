param([datetime]$Start=(Get-Date).AddDays(-3), [datetime]$End=(Get-Date))
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'diagnostics'
New-Item -ItemType Directory -Force -Path $root | Out-Null
$out = Join-Path $root ('windows-' + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $out | Out-Null
$info = [ordered]@{
  os = [Environment]::OSVersion.VersionString
  architecture = $env:PROCESSOR_ARCHITECTURE
  windows64 = [Environment]::Is64BitOperatingSystem
  build = (Get-CimInstance Win32_OperatingSystem).BuildNumber
  runtimes = if (Get-Command dotnet -ErrorAction SilentlyContinue) { @(dotnet --list-runtimes | ForEach-Object { ($_ -split ' \[')[0] }) } else { @() }
  start = $Start.ToString('o')
  end = $End.ToString('o')
}
$info | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $out environment.json)
$log = Join-Path $out windows-crash-events.log
"Filtered Application events for ConText.exe" | Set-Content -Encoding UTF8 $log
try {
  Get-WinEvent -FilterHashtable @{LogName='Application';Id=1000,1001,1002,1026;StartTime=$Start;EndTime=$End} |
    Where-Object { $_.Message -match '(?i)(?<![\w.-])ConText\.exe\b' } |
    ForEach-Object {
      # Store only structured metadata, never a CLR message or a dump.
      $xml = [xml]$_.ToXml()
      $row = [ordered]@{Time=$_.TimeCreated.ToString('o');Id=$_.Id;Provider=$_.ProviderName;Record=$_.RecordId}
      foreach ($d in $xml.Event.EventData.Data) {
        if ($d.Name -in 'AppName','ModuleName','AppVersion','ModuleVersion','ExceptionCode','FaultingOffset','ProcessId','ProcessCreationTime','ReportId','EventName','P1','P4','P7','P8') { $row[$d.Name]=$d.'#text' }
      }
      $row | ConvertTo-Json -Compress | Add-Content -Encoding UTF8 $log
    }
} catch { $_.Exception.GetType().Name | Add-Content -Encoding UTF8 $log }
$folders = @("$env:ProgramData\Microsoft\Windows\WER\ReportArchive","$env:ProgramData\Microsoft\Windows\WER\ReportQueue","$env:LOCALAPPDATA\Microsoft\Windows\WER","$env:LOCALAPPDATA\CrashDumps")
foreach ($f in $folders) {
  try {
    Get-ChildItem -LiteralPath $f -Recurse -Filter '*ConText.exe*' |
      Where-Object { $_.LastWriteTime -ge $Start -and $_.LastWriteTime -le $End } |
      Select-Object Name,LastWriteTime,Length | Out-String | Add-Content -Encoding UTF8 $log
  } catch { $_.Exception.GetType().Name | Add-Content -Encoding UTF8 $log }
}
