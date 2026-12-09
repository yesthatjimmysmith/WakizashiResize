param(
    [switch]$Installer
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'WakizashiResize\WakizashiResize.csproj'
$publishDir = Join-Path $root 'artifacts\publish'
$artifactsDir = Join-Path $root 'artifacts'
$version = '0.7.0'

if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null

dotnet publish $project -r win-x64 -c Release --self-contained true --output $publishDir
if ($LASTEXITCODE -ne 0) {
    throw 'Application publish failed.'
}

Copy-Item (Join-Path $root 'readme.md') -Destination $publishDir

if ($Installer) {
    wix build (Join-Path $root 'WakizashiResize.Installer\WakizashiResize.wxs') `
        -o (Join-Path $artifactsDir "WakizashiResize-$version-win-x64.msi") `
        -d "PublishDir=$publishDir" `
        -d "ProjectDir=$(Join-Path $root 'WakizashiResize.Installer')" `
        -d "Version=$version"
    if ($LASTEXITCODE -ne 0) {
        throw 'Installer build failed.'
    }
}