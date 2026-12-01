[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$Publish,
    [switch]$RebuildShaders,
    [switch]$RebuildNative
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root

try {
    if ($RebuildNative) {
        Write-Host "==> Ricompilazione Native\LibretroShim.c..." -ForegroundColor Cyan
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        if (-not (Test-Path $vswhere)) { throw "vswhere.exe non trovato. Installa Visual Studio C++ Build Tools." }
        $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not $vsPath) { throw "Toolchain C++ MSVC x64 non trovata." }

        $vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
        if (-not (Test-Path $vcvars)) { throw "vcvars64.bat non trovato in $vcvars" }

        $nativeDir = Join-Path $root "Native"
        $cmdLine = "`"$vcvars`" && cl /nologo /O2 /MT /LD `"$nativeDir\LibretroShim.c`" /Fe:`"$nativeDir\LibretroShim.dll`" /Fo:`"$nativeDir\LibretroShim.obj`" opengl32.lib gdi32.lib user32.lib"
        cmd.exe /c $cmdLine
        if ($LASTEXITCODE -ne 0) { throw "Compilazione LibretroShim.dll fallita ($LASTEXITCODE)" }
    }

    if ($RebuildShaders) {
        Write-Host "==> Ricompilazione shader HLSL Shaders\*.fx..." -ForegroundColor Cyan
        $fxc = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\fxc.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
        if (-not $fxc) { throw "fxc.exe non trovato nel Windows 10/11 SDK." }

        foreach ($fx in Get-ChildItem (Join-Path $root "Shaders\*.fx")) {
            $ps = [System.IO.Path]::ChangeExtension($fx.FullName, ".ps")
            & $fxc /nologo /T ps_3_0 /E main /Fo $ps $fx.FullName
            if ($LASTEXITCODE -ne 0) { throw "Compilazione shader fallita per $($fx.Name)" }
            Write-Host "    $($fx.Name) -> $(Split-Path $ps -Leaf)"
        }
    }

    Write-Host "==> Build soluzione ($Configuration)..." -ForegroundColor Cyan
    dotnet build (Join-Path $root "OpenEmuWin.sln") -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet build fallito ($LASTEXITCODE)" }

    if ($Publish) {
        Write-Host "==> Pubblicazione standalone single-file (win-x64)..." -ForegroundColor Cyan
        $procs = Get-Process -Name "OpenEmuWin" -ErrorAction SilentlyContinue
        if ($procs) {
            foreach ($p in $procs) {
                if ($p.MainWindowHandle -ne 0) { $null = $p.CloseMainWindow() }
            }
            Start-Sleep -Milliseconds 1000
            Get-Process -Name "OpenEmuWin" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        }

        dotnet publish (Join-Path $root "OpenEmuWin.csproj") -c $Configuration -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -o (Join-Path $root "publish")
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish fallito ($LASTEXITCODE)" }

        $exe = Get-Item (Join-Path $root "publish\OpenEmuWin.exe")
        Write-Host "==> Pubblicato: $($exe.FullName) ($([math]::Round($exe.Length / 1MB, 2)) MB)" -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
