#Requires -Version 7.0
param([ValidateSet('x64','arm64')][string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'PixelLift/PixelLift.csproj'
$platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }
$rid = "win-$Arch"
$build = Join-Path $root "artifacts/$([guid]::NewGuid().ToString('N'))"
$folder = Join-Path $build "PixelLift-$rid"
$zip = Join-Path $root "artifacts/PixelLift-$rid-portable.zip"

dotnet restore $project "-p:Platform=$platform" --locked-mode
if ($LASTEXITCODE) { throw 'Restore failed' }
dotnet publish $project -c Release "-p:Platform=$platform" -r $rid --no-restore -o $folder -p:PublishAot=true -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Native AOT publish failed' }

# App-local VC++ runtime from the selected VS installation's redistributable CRT.
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'MSVC Desktop C++ tools not found.' }
$crt = Get-ChildItem -Path "$vs/VC/Redist/MSVC/*/$Arch/Microsoft.VC*.CRT" -Directory |
    Where-Object { $_.Parent.Parent.Name -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Parent.Parent.Name } -Descending | Select-Object -First 1
if (!$crt) { throw "VC++ redistributable CRT for $Arch not found." }
Get-ChildItem -LiteralPath $crt.FullName -Filter '*.dll' | Copy-Item -Destination $folder
$licenses = New-Item -ItemType Directory -Path "$folder/licenses" -Force
$packages = (Get-Content (Join-Path $root 'PixelLift/obj/project.assets.json') -Raw | ConvertFrom-Json).packageFolders.PSObject.Properties.Name | Select-Object -First 1
$lock = Get-Content (Join-Path $root 'PixelLift/packages.lock.json') -Raw | ConvertFrom-Json
$dependencies = ($lock.dependencies.PSObject.Properties | Where-Object { $_.Name -notmatch '/' } | Select-Object -First 1).Value
$runtime = $dependencies.'Microsoft.DotNet.ILCompiler'.resolved
$paths = @("microsoft.netcore.app.runtime.$rid/$runtime")
foreach ($item in $dependencies.PSObject.Properties) {
    if ($item.Name -match 'WindowsAppSDK|MachineLearning|WebView2|System\.') {
        $paths += "$($item.Name.ToLowerInvariant())/$($item.Value.resolved)"
    }
}
foreach ($path in $paths) {
    $package = Join-Path $packages $path
    if (!(Test-Path -LiteralPath $package)) { continue }
    foreach ($file in Get-ChildItem -LiteralPath $package -File) {
        if ($file.Name -match '^(LICENSE|NOTICE|THIRD.PARTY.NOTICES|ThirdPartyNotices)(\.txt|\.md)?$') {
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $licenses.FullName "$($path.Split('/')[0])-$($file.Name)")
        }
    }
}

foreach ($file in 'PixelLift.exe','PixelLift.pri','Microsoft.UI.Xaml.dll','Microsoft.WindowsAppRuntime.dll','Microsoft.Windows.AI.MachineLearning.dll','onnxruntime.dll','DirectML.dll','vcruntime140.dll','msvcp140.dll','Assets/AppIcon.ico','Assets/TitleBar.svg','Assets/Landscape.svg') {
    if (!(Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)) { throw "Missing $file" }
}
$files = Get-ChildItem -LiteralPath $folder -File -Recurse -Force
$forbidden = $files | Where-Object {
    $_.Name -match '\.(pth|pt|ckpt|onnx|ort|safetensors|part|pfx|pdb)$|spanv2|^coreclr\.dll$|^PixelLift\.dll$' -or
    $_.FullName -match '[\\/](Data|Models)[\\/]' -or
    ($_.Length -eq 565288 -and (Get-FileHash -LiteralPath $_.FullName).Hash -eq 'FCA2743272B8A7FB32931ED3287454173C7D209F204CB2F58084EE868414D371')
}
if ($forbidden) { throw "Unexpected files: $($forbidden.FullName)" }
$temp = Join-Path $build 'portable.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $temp, [IO.Compression.CompressionLevel]::Optimal, $true)
[IO.File]::Move($temp, $zip, $true)
Write-Output "Native AOT archive ready: $zip"
Get-FileHash -LiteralPath $zip -Algorithm SHA256 | Format-List
