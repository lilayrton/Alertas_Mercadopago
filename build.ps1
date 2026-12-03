$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "No se encontro el compilador de .NET Framework en $csc"
}

$speechDll = Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Speech" -Recurse -Filter "System.Speech.dll" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
if (-not $speechDll) {
    throw "No se encontro System.Speech.dll en el sistema."
}

$outExe = Join-Path $PSScriptRoot "AlertasMP.exe"
$srcFiles = @(
    (Join-Path $PSScriptRoot "desktop\Program.cs"),
    (Join-Path $PSScriptRoot "desktop\Config.cs"),
    (Join-Path $PSScriptRoot "desktop\SpeechNotifier.cs"),
    (Join-Path $PSScriptRoot "desktop\OAuthHelper.cs"),
    (Join-Path $PSScriptRoot "desktop\PaymentMonitor.cs"),
    (Join-Path $PSScriptRoot "desktop\Updater.cs"),
    (Join-Path $PSScriptRoot "desktop\UiControls.cs"),
    (Join-Path $PSScriptRoot "desktop\MainForm.cs")
)

Write-Host "Compilando AlertasMP.exe..." -ForegroundColor Cyan

& $csc `
    /nologo `
    /target:winexe `
    /optimize+ `
    /out:$outExe `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Net.Http.dll `
    /reference:System.Web.Extensions.dll `
    /reference:$speechDll `
    $srcFiles

if ($LASTEXITCODE -ne 0) {
    throw "Error al compilar AlertasMP.exe (codigo $LASTEXITCODE)"
}

$sizeKb = [math]::Round((Get-Item $outExe).Length / 1KB, 1)
Write-Host "Listo! Generado: $outExe ($sizeKb KB)" -ForegroundColor Green

$serverDownloads = Join-Path $PSScriptRoot "server\downloads"
New-Item -ItemType Directory -Force -Path $serverDownloads | Out-Null
Copy-Item -Path $outExe -Destination (Join-Path $serverDownloads "AlertasMP.exe") -Force
Write-Host "Copiado tambien a server\downloads\AlertasMP.exe para descarga web." -ForegroundColor Cyan
