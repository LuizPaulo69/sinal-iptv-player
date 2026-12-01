<#
.SYNOPSIS
  Gera os arquivos de uma versão em artefatos\: o instalador, o zip e o SHA256SUMS.txt.

.DESCRIPTION
  Publica o app já com o .NET dentro (quem baixa não precisa instalar nada), junta a licença e os avisos
  de terceiros, compacta o zip e monta o instalador com o Inno Setup 6. A versão sai do
  Directory.Build.props. Roda igual no Windows PowerShell 5.1 e no PowerShell 7 (o da Release no GitHub).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\empacotar.ps1
#>
param(
    # Caminho do compilador do Inno Setup, se não estiver no lugar de sempre.
    [string]$Iscc = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

[xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw "Não achei a <Version> no Directory.Build.props." }

$out = Join-Path $root "artefatos"
$app = Join-Path $out "Sinal IPTV Player"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null

Write-Host "== Sinal IPTV Player $version"
Write-Host "== publicando (com o .NET dentro)"
dotnet publish (Join-Path $root "src\IptvPlayer.App") -c Release -r win-x64 --self-contained true -o $app -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou." }

# Licença e avisos de terceiros vão junto do programa.
Copy-Item (Join-Path $root "LICENSE") (Join-Path $app "LICENSE.txt")
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $app
Copy-Item -Recurse (Join-Path $root "licencas") (Join-Path $app "licencas")

Write-Host "== zip"
$zip = Join-Path $out "SinalIPTVPlayer-$version-win-x64.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
# Com a pasta "Sinal IPTV Player" dentro, para o zip não espalhar arquivos onde for aberto.
[System.IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

Write-Host "== instalador"
if (-not $Iscc) {
    $Iscc = @(
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw "Inno Setup 6 não encontrado (winget install JRSoftware.InnoSetup)." }
& $Iscc /Qp "/DAppVersion=$version" "/DSourceDir=$app" "/DOutputDir=$out" (Join-Path $root "instalador\sinal.iss")
if ($LASTEXITCODE -ne 0) { throw "O Inno Setup falhou." }
$setup = Join-Path $out "SinalIPTVPlayer-$version-instalador-win-x64.exe"

Write-Host "== somas SHA-256"
$sums = Get-FileHash -Algorithm SHA256 $setup, $zip |
    ForEach-Object { "{0}  {1}" -f $_.Hash.ToLowerInvariant(), (Split-Path $_.Path -Leaf) }
# Quebra de linha do Linux, para o `sha256sum -c` funcionar também fora do Windows.
[System.IO.File]::WriteAllText((Join-Path $out "SHA256SUMS.txt"), (($sums -join "`n") + "`n"))

Write-Host ""
Get-ChildItem $out -File | ForEach-Object { "{0,-50} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
