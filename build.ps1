# Builds dist\ConfigPad.exe (needs .NET 10 on the PC) and ConfigPad-Setup.msi (has everything inside).
$ErrorActionPreference = 'Stop'
$single = '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=none'
dotnet publish "$PSScriptRoot\src" -c Release --self-contained false @single -o "$PSScriptRoot\dist"
if ($LASTEXITCODE) { exit 1 }
dotnet publish "$PSScriptRoot\src" -c Release --self-contained true @single -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot\src\bin\setup"
if ($LASTEXITCODE) { exit 1 }
dotnet build "$PSScriptRoot\setup" -c Release
if ($LASTEXITCODE) { exit 1 }
Copy-Item "$PSScriptRoot\setup\bin\Release\ConfigPad-Setup.msi" $PSScriptRoot -Force
