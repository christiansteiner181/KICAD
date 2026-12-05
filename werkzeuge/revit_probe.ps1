# Machbarkeitsprobe «KICAD-Kern in Revit» (src/Hlks.Revit): Add-in für Revit 2027 anmelden und auf Wunsch unbeaufsichtigt an einem Modell laufen lassen.
#   werkzeuge\revit_probe.ps1                      → nur bauen und anmelden (Knopf im Register «KICAD»)
#   werkzeuge\revit_probe.ps1 -Modell <pfad.rvt>   → zusätzlich Revit starten, Probe ausführen, Revit beenden; Bericht ausgeben
#   werkzeuge\revit_probe.ps1 -Abmelden            → Manifest entfernen
# Revit darf beim Bauen nicht laufen (es sperrt die geladene Hlks.Revit.dll).
param([string]$Modell, [switch]$Abmelden, [switch]$OhneBau, [int]$Minuten = 20)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$addins = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2027'
$manifest = Join-Path $addins 'KICAD_Probe.addin'
if ($Abmelden) { Remove-Item $manifest -ErrorAction SilentlyContinue; 'abgemeldet'; return }
if (Get-Process Revit -ErrorAction SilentlyContinue) { throw 'Revit läuft – bitte zuerst schliessen.' }

$dotnet = 'C:\Program Files\dotnet\dotnet.exe'   # SDK 10 (das benutzerlokale SDK 8 kann net10 nicht bauen)
if (-not $OhneBau) {
  & $dotnet build (Join-Path $repo 'src\Hlks.Revit\Hlks.Revit.csproj') -c Release -nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "Build fehlgeschlagen ($LASTEXITCODE)" }
}
$dll = Join-Path $env:USERPROFILE 'HLKS_CAD_build\Hlks.Revit\bin\Release\net10.0-windows\Hlks.Revit.dll'
if (-not (Test-Path $dll)) { throw "$dll fehlt" }
New-Item -ItemType Directory -Force $addins | Out-Null
$xml = (Get-Content (Join-Path $repo 'src\Hlks.Revit\KICAD_Probe.addin') -Raw -Encoding UTF8).Replace('ASSEMBLY_PFAD', $dll)
[IO.File]::WriteAllText($manifest, $xml, (New-Object Text.UTF8Encoding $false))
"angemeldet: $manifest"
if (-not $Modell) { return }

$aus = Join-Path $env:USERPROFILE "HLKS_CAD_build\revit_probe\autolauf_$(Get-Date -Format yyyyMMdd_HHmmss).json"
$env:HK_REVIT_PROBE = (Resolve-Path $Modell).Path
$env:HK_REVIT_PROBE_AUS = $aus
try { $p = Start-Process 'C:\Program Files\Autodesk\Revit 2027\Revit.exe' -PassThru }
finally { Remove-Item Env:HK_REVIT_PROBE, Env:HK_REVIT_PROBE_AUS -ErrorAction SilentlyContinue }
if (-not $p.WaitForExit($Minuten * 60 * 1000)) { "Revit nach $Minuten min nicht beendet – Bericht bisher:" }
if (Test-Path $aus) { Get-Content $aus -Raw -Encoding UTF8 } else { "kein Bericht ($aus)" }
