# Regenerates the Obliterator icon files (obliterator.ico / -256.png / -tray.png) from the
# same SkiaSharp renderer the app uses for its in-app tile (src/Obliterator.App/Views/LogoRenderer.cs).
param([string]$OutDir = (Join-Path $PSScriptRoot '..\src\Obliterator.App\Assets'))
$project = Join-Path $PSScriptRoot '..\src\Obliterator.App'
dotnet build $project -c Debug -nologo -v q | Out-Null
$exe = Get-ChildItem (Join-Path $project 'bin\Debug') -Recurse -Filter 'Obliterator.exe' | Select-Object -First 1
# It's a GUI-subsystem exe, so PowerShell wouldn't wait for it without -Wait.
Start-Process $exe.FullName -ArgumentList '--export-icons', "`"$((Resolve-Path $OutDir).Path)`"" -Wait
Write-Output "Icons written to $OutDir (rebuild the app to embed the new .ico)"
