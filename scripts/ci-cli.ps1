# Engine and CLI gate on Windows; the steps are in scripts/ci-cli.cs, the same as for scripts/ci-cli.sh.
#   powershell -ExecutionPolicy Bypass -File scripts\ci-cli.ps1
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location (Join-Path $PSScriptRoot '..')
& dotnet run scripts/ci-cli.cs
exit $LASTEXITCODE
