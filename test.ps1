param([switch]$Stress, [string]$ReferenceFolder)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet build Platzblick.slnx -c Release
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    foreach ($project in 'ScannerTests', 'ViewTests', 'RecycleTests', 'UpdateTests', 'DesktopTests') {
        $testArgs = @()
        if ($project -eq 'ScannerTests') {
            $testArgs += if ($Stress) { '--stress' } else { '--burst' }
        }
        dotnet "tests/$project/bin/Release/net11.0-windows/$project.dll" @testArgs
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
    }
    if ($ReferenceFolder) {
        dotnet tests/DesktopTests/bin/Release/net11.0-windows/DesktopTests.dll $ReferenceFolder --compare
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
    }
}
finally { Pop-Location }
