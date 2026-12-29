# Pruebas con cobertura (constitucion General 8.6). Uso, desde cualquier carpeta:
#   pwsh tools/cobertura.ps1 [--detalle]
# Compila y pasa tests/RemoteSoc.Tests (WinForms en un hilo STA, servidor en proceso). El cliente Android
# no se compila en el banco: entra estimado. La E2E con RemoteSocRelay.exe solo corre con REMOTESOC_E2E_RELAY=1.
# Da la cobertura de toda la app, que cuenta solo codigo ejecutable (General 8.6, 2026-11-25), con el
# script comun Mobile/Shared/cobertura-app.py; lo que el banco no compila entra estimado y sin cubrir.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$tests = Join-Path $repo 'tests\RemoteSoc.Tests'
$results = Join-Path $tests 'TestResults'
if (Test-Path $results) { Remove-Item $results -Recurse -Force }

dotnet build $tests -m:1 -nodeReuse:false -p:UseSharedCompilation=false -v:q -nologo | Out-Host
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$settings = @('--settings', (Join-Path $tests 'coverage.runsettings'))
$watch = [Diagnostics.Stopwatch]::StartNew()
dotnet test $tests --no-build @settings --collect:"XPlat Code Coverage" --results-directory $results -nologo | Out-Host
$code = $LASTEXITCODE
$watch.Stop()
"Tiempo del banco de pruebas (dotnet test --no-build): {0:N1} s" -f $watch.Elapsed.TotalSeconds

$xml = (Get-ChildItem $results -Recurse -Filter coverage.cobertura.xml | Select-Object -First 1).FullName
python (Join-Path $repo '..\..\Mobile\Shared\cobertura-app.py') --app $repo --report $xml --defines '' @args
exit $code
