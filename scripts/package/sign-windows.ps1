# Assina o instalador NSIS e o exe publicado (signtool, SHA256 + timestamp RFC3161).
# Segredos: WINDOWS_CERT_P12 (base64 do .p12) e WINDOWS_CERT_PASSWORD.
# Uso: pwsh scripts/package/sign-windows.ps1 -ArtifactsDir artifacts
#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ArtifactsDir
)

$ErrorActionPreference = 'Stop'

foreach ($name in 'WINDOWS_CERT_P12', 'WINDOWS_CERT_PASSWORD') {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        throw "$name vazio: configure o secret ou pule a assinatura no CI."
    }
}

# signtool não fica no PATH por padrão; o Windows SDK o instala em Windows Kits.
$signtool = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source
if (-not $signtool) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $signtool = Get-ChildItem -Path (Join-Path $kits '*\x64\signtool.exe') -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $signtool) {
    throw 'signtool.exe nao encontrado (instale o Windows SDK / Visual Studio C++ tools).'
}

$artifacts = (Resolve-Path -LiteralPath $ArtifactsDir).Path
$targets = @(
    Get-ChildItem -LiteralPath $artifacts -Filter 'Rdvex-Launcher-*-Setup.exe' -File -Recurse
    Get-ChildItem -LiteralPath $artifacts -Filter 'Rdvex.Launcher.Desktop.exe' -File -Recurse
)
if ($targets.Count -eq 0) {
    throw "nenhum instalador/exe para assinar em $artifacts"
}

$p12 = Join-Path ([IO.Path]::GetTempPath()) ("rdvex-signing-{0}.p12" -f [guid]::NewGuid().ToString('N'))
try {
    [IO.File]::WriteAllBytes($p12, [Convert]::FromBase64String($env:WINDOWS_CERT_P12))
    foreach ($target in $targets) {
        Write-Host "Assinando $($target.FullName)"
        & $signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $p12 /p $env:WINDOWS_CERT_PASSWORD $target.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "signtool falhou em $($target.FullName) (exit $LASTEXITCODE)"
        }
    }
}
finally {
    # O p12 tem a chave privada: não pode sobrar no runner.
    if (Test-Path -LiteralPath $p12) { Remove-Item -LiteralPath $p12 -Force }
}
