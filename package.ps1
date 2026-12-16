$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    & .\build.bat standalone
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    $version = ([xml](Get-Content ScreenFormat.csproj -Raw)).Project.PropertyGroup.Version
    $name = "ScreenFormat-$version-win-x64"
    $folder = "artifacts/$name"
    New-Item -ItemType Directory "$folder/licenses" -Force | Out-Null
    Copy-Item dist/ScreenFormat.exe,CHANGELOG.md,LICENSE $folder
    foreach ($readme in 'README.md', 'README.en.md') {
        $text = Get-Content $readme -Raw -Encoding UTF8
        $text.Replace('](src/', "](https://github.com/QWEBBBBNOKN/ScreenFormat/tree/v$version/src/") |
            Set-Content "$folder/$readme" -Encoding UTF8 -NoNewline
    }
    Copy-Item docs "$folder/" -Recurse -Force
    Copy-Item licenses/*.txt "$folder/licenses/"
    $assets = Get-Content obj/project.assets.json -Raw | ConvertFrom-Json
    $packages = @($assets.packageFolders.psobject.Properties.Name)
    foreach ($pack in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64') {
        $entry = $assets.project.frameworks.psobject.Properties.Value.downloadDependencies |
            Where-Object name -eq $pack | Select-Object -First 1
        if (!$entry) { throw "Missing runtime version for $pack" }
        $runtime = $entry.version.TrimStart('[').Split(',')[0]
        $path = $packages | ForEach-Object { Join-Path $_ "$pack/$runtime" } |
            Where-Object { Test-Path $_ } | Select-Object -First 1
        if (!$path) { throw "Missing runtime pack $pack" }
        $license = Get-ChildItem $path -File -Filter 'LICENSE*' | Select-Object -First 1
        Copy-Item $license.FullName "$folder/licenses/$pack.txt"
        if (Test-Path "$path/THIRD-PARTY-NOTICES.TXT") {
            Copy-Item "$path/THIRD-PARTY-NOTICES.TXT" "$folder/licenses/$pack-notices.txt"
        }
    }
    $zip = "artifacts/$name.zip"
    Compress-Archive -Path "$folder/*" -DestinationPath $zip -Force
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name.zip" | Set-Content "$zip.sha256" -Encoding ascii
    Write-Output $zip
} finally {
    Pop-Location
}
