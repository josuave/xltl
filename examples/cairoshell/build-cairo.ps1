<#
.SYNOPSIS
  Clones CairoShell and publishes a self-contained x64 build to .cairo/publish, where the tests look for it.
.EXAMPLE
  ./build-cairo.ps1                 # master
  ./build-cairo.ps1 -Ref v0.4.434   # a release tag
  ./build-cairo.ps1 -Root D:\cairo  # build elsewhere, then set CAIRO_DIR=D:\cairo\publish
#>
param(
    [string]$Ref = 'master',
    [string]$Repo = 'https://github.com/cairoshell/cairoshell.git',
    [string]$Root = (Join-Path $PSScriptRoot '.cairo')
)
$ErrorActionPreference = 'Stop'
$src = Join-Path $root 'src'
$out = Join-Path $root 'publish'

New-Item -ItemType Directory -Force $root | Out-Null
# The clone sits inside the xltl repo. Keep xltl's central package versions out of Cairo's build.
Set-Content (Join-Path $root 'Directory.Packages.props') '<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>'

if (Test-Path $src) {
    git -C $src fetch --tags origin $Ref
    git -C $src checkout --detach FETCH_HEAD
} else {
    # Full clone: Cairo versions itself with Nerdbank.GitVersioning, which needs history.
    git clone $Repo $src
    git -C $src checkout --detach $Ref
}
if ($LASTEXITCODE) { throw "git failed ($LASTEXITCODE)" }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish (Join-Path $src 'Cairo Desktop/Cairo Desktop/Cairo Desktop.csproj') `
    -c Release -f net10.0-windows -r win-x64 -p:Platform=x64 `
    --self-contained -p:PublishReadyToRun=true -o $out
if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }
Write-Host "Cairo published to $out"
