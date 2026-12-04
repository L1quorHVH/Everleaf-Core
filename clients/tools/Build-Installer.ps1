param(
    [string]$MSBuildPath,
    [string]$InnoCompilerPath
)
$ErrorActionPreference = 'Stop'
$repo = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
    }
    if (-not $MSBuildPath) { $MSBuildPath = (Get-Command MSBuild.exe -ErrorAction SilentlyContinue).Source }
}
if (-not $MSBuildPath -or -not (Test-Path -LiteralPath $MSBuildPath)) { throw 'Install Visual Studio with WinUI C# tools, or provide -MSBuildPath.' }
if (-not $InnoCompilerPath) {
    $candidates = @(
        (Join-Path $repo 'artifacts/build-tools/InnoSetup/ISCC.exe'),
        "$env:LOCALAPPDATA/Programs/Inno Setup 7/ISCC.exe",
        "${env:ProgramFiles}/Inno Setup 7/ISCC.exe",
        "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe",
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    )
    $InnoCompilerPath = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $InnoCompilerPath -or -not (Test-Path -LiteralPath $InnoCompilerPath)) { throw 'Install Inno Setup 6/7, or provide -InnoCompilerPath.' }
[xml]$project = Get-Content -LiteralPath (Join-Path $repo 'Everleaf.WinUI/Everleaf.csproj') -Raw
$version = [string]($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Everleaf.csproj Version must contain major.minor.patch.' }
$buildId = "$version-$(Get-Date -Format 'yyyyMMdd-HHmmss')-$([guid]::NewGuid().ToString('N').Substring(0,8))"
$publish = Join-Path $repo "artifacts/publish/$buildId"
$output = Join-Path $repo 'artifacts/installer'
$null = New-Item -ItemType Directory -Path $publish, $output -Force

# Generate the ICO from the checked-in SVG before compiling the app resources.
& (Join-Path $PSScriptRoot 'Render-Brand.ps1')
& $MSBuildPath (Join-Path $repo 'Everleaf.WinUI/Everleaf.csproj') -restore -t:Publish `
    -p:Configuration=Release -p:Platform=x64 -p:PublishProfile=win-x64 `
    -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:WindowsAppSDKSelfContained=true `
    "-p:PublishDir=$publish/" -verbosity:minimal -nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)." }

# WinUI/Win2D native DLLs also require the redistributable VC++ CRT.
# Ship the VS redistributable app-locally to keep installation per-user.
$vsRoot = [System.IO.Path]::GetFullPath((Join-Path (Split-Path $MSBuildPath -Parent) '../../..'))
$crtRoot = Join-Path $vsRoot 'VC/Redist/MSVC'
$crt = Get-ChildItem -LiteralPath $crtRoot -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Get-ChildItem (Join-Path $_.FullName 'x64') -Directory -Filter 'Microsoft.VC*.CRT' -ErrorAction SilentlyContinue } |
    Select-Object -First 1
if (-not $crt) { throw 'Install the Visual Studio C++ x64/x86 build tools (including VC redistributable DLLs).' }
Copy-Item -Path (Join-Path $crt.FullName '*.dll') -Destination $publish
foreach ($required in @('Everleaf.exe', 'Everleaf.runtimeconfig.json', 'coreclr.dll', 'Microsoft.UI.Xaml.dll', 'Microsoft.UI.Xaml.Controls.pri', 'Everleaf.pri', 'App.xbf', 'MainWindow.xbf', 'Editor/EditorHost.xbf', 'msvcp140.dll', 'vcruntime140.dll', 'Assets/Brand/everleaf-icon.svg', 'Assets/Brand/everleaf.ico')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $required))) { throw "Publish output is missing $required" }
}
& $InnoCompilerPath "/DAppVersion=$version" "/DPublishDirectory=$publish" "/DInstallerOutputDirectory=$output" (Join-Path $repo 'installer/Everleaf.iss')
if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed ($LASTEXITCODE)." }
$setup = Join-Path $output "Everleaf-$version-win-x64-Setup.exe"
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText("$setup.sha256", "$hash  $([System.IO.Path]::GetFileName($setup))`n")
Write-Output "Installer: $setup"
Write-Output "Publish directory: $publish"
Write-Output "SHA256: $hash"
