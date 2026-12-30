# Offline smoke test. No device database, server or ARTIQ executable is used.
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..").Path
$out=New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("CiceroSmoke-"+[guid]::NewGuid()))
$tools=Split-Path (Get-Command MSBuild.exe).Source
Copy-Item "$root\WordGenerator\bin\Release\*.dll","$root\WordGenerator\bin\Release\WordGenerator.exe*" $out
Push-Location $out
try{
 & "$tools\Roslyn\csc.exe" /nologo /platform:x86 /r:DataStructures.dll /r:WordGenerator.exe "$PSScriptRoot\GUI132\RowTest.cs"
 if($LASTEXITCODE){throw "Smoke build failed"}
 & .\RowTest.exe
 if($LASTEXITCODE){throw "TTL check failed"}
 Write-Output $out.FullName
}finally{Pop-Location}
