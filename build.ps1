param([switch]$Test)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler) -or !(Test-Path -LiteralPath $metadata)) {
    throw 'Use um Windows de 64 bits com o .NET Framework 4.8 disponível.'
}

$runtimeRoot = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime'
$runtime = Get-ChildItem -LiteralPath $runtimeRoot -Filter System.Runtime.dll -Recurse |
    Select-Object -First 1
if ($null -eq $runtime) { throw 'System.Runtime.dll não foi encontrado no .NET Framework.' }

$references = @(
    "/r:$($runtime.FullName)"
    "/r:$framework\Microsoft.VisualBasic.dll"
    "/r:$framework\System.Runtime.WindowsRuntime.dll"
    foreach ($contract in 'Media', 'Foundation', 'Globalization', 'Graphics', 'Storage') {
        "/r:$metadata\Windows.$contract.winmd"
    }
)
$assets = Join-Path $PSScriptRoot 'assets'
$sources = @(
    (Join-Path $PSScriptRoot 'src\Contador-Elden-Ring.cs')
    (Join-Path $PSScriptRoot 'src\CounterVisuals.cs')
)
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$exe = Join-Path $dist 'POG-COUNTRING.exe'

& $compiler /nologo /optimize+ /target:winexe "/out:$exe" @references @sources `
    "/win32icon:$assets\POG-COUNTRING.ico" "/resource:$assets\BrandMark.png,BrandMark"
if ($LASTEXITCODE -ne 0) { throw "O compilador retornou $LASTEXITCODE." }

if ($Test) {
    $testCsv = Join-Path $dist ("autoteste-{0}.csv" -f [Guid]::NewGuid())
    try {
        $process = Start-Process -FilePath $exe -ArgumentList ('--autoteste "{0}"' -f $testCsv) `
            -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "O autoteste retornou $($process.ExitCode)." }
        $attempts = @(Import-Csv -LiteralPath $testCsv -Delimiter ';')
        if ($attempts.Count -ne 5) { throw 'O autoteste não produziu o histórico esperado.' }
        Write-Host 'Autoteste concluído.'
    } finally {
        if (Test-Path -LiteralPath $testCsv) { Remove-Item -LiteralPath $testCsv }
    }
}

$zip = Join-Path $dist 'POG-COUNTRING.zip'
Compress-Archive -LiteralPath $exe -DestinationPath $zip -Force
Write-Host "Build disponível em $dist"
