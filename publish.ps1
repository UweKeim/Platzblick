param([switch]$OfficialRelease)
$ErrorActionPreference = 'Stop'
$project = "$PSScriptRoot/source/Platzblick/Platzblick.csproj"
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
dotnet publish $project -c Release -r win-x64 --self-contained true "-p:OfficialRelease=$($OfficialRelease.IsPresent)" -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=embedded -o "$PSScriptRoot/artifacts/win-x64-$version"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
