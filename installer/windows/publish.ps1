# Run in a clean Python 3.12 x64 virtual environment with requirements-build.txt.
[CmdletBinding()]
param(
    [string] $Python = 'python',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]*$')]
    [string] $OutputName = 'Artas-Qt',
    [switch] $Installer,
    [string] $Compiler = 'iscc.exe'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Push-Location -LiteralPath $root
try {
    $version = (Get-Content -Raw -LiteralPath 'src/Artas.Desktop/artas/assets/version.txt').Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected version X.Y.Z' }
    if ($Installer -and $Compiler -eq 'iscc.exe' -and -not (Get-Command $Compiler -ErrorAction SilentlyContinue)) {
        $Compiler = (Get-ChildItem "$env:USERPROFILE\.nuget\packages\tools.innosetup" -Recurse -Filter ISCC.exe |
            Sort-Object FullName -Descending | Select-Object -First 1).FullName
        if (-not $Compiler) { throw 'Install Inno Setup 6 or pass -Compiler.' }
    }
    $out = Join-Path $root "artifacts\$OutputName"
    $bundle = Join-Path $out 'Artas'
    $work = Join-Path $root 'artifacts\pyinstaller'
    if (Test-Path -LiteralPath $bundle) {
        throw 'Bundle already exists. Choose a new -OutputName to keep earlier builds intact.'
    }
    & $Python -m PyInstaller --log-level WARN --distpath $out --workpath $work "$PSScriptRoot\Artas.spec"
    if ($LASTEXITCODE) { throw 'PyInstaller failed.' }
    dotnet publish src/Artas.Engine/Artas.Engine.csproj -c Release -r win-x64 --self-contained true -o "$bundle\engine" --nologo -v:q
    if ($LASTEXITCODE) { throw 'Engine publish failed.' }

    $process = Start-Process -FilePath "$bundle\Artas.exe" -ArgumentList '--self-test' -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(55000)) {
        $process.Kill()
        $process.WaitForExit()
        throw 'Packaged desktop self-test timed out.'
    }
    if ($process.ExitCode -ne 0) {
        throw "Packaged desktop self-test failed ($($process.ExitCode))."
    }
    if (Get-ChildItem -LiteralPath $bundle -Force | Where-Object { $_.Name -match '^(data$|models$|\.artas-)' }) {
        throw 'Refusing to package a directory containing user data or test files.'
    }
    $zip = Join-Path $out 'Artas-win-x64.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle, $zip)
    $files = @($zip)
    if ($Installer) {
        & $Compiler '/Qp' "/DAppVersion=$version" "/DSourceRoot=$bundle" "/DOutputDir=$out\installer" "$PSScriptRoot\Artas.iss"
        if ($LASTEXITCODE) { throw 'Inno Setup failed.' }
        $setup = Join-Path $out "installer\ArtasSetup-$version-win-x64.exe"
        & $Python "$PSScriptRoot\verify_install.py" $setup $bundle $version
        if ($LASTEXITCODE) { throw 'Installed package self-test failed.' }
        $files += $setup
    }
    Get-FileHash -LiteralPath $files -Algorithm SHA256 | ForEach-Object {
        "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))"
    } | Set-Content -Encoding ascii -LiteralPath "$out\checksums.txt"
    Write-Output $bundle
} finally {
    Pop-Location
}
