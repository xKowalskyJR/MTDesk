$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$project = Get-Content MTDesk.csproj -Encoding UTF8
$version = $project.Project.PropertyGroup.Version
if (-not $project.Project.PropertyGroup.UpdatePublicKey) { throw 'Preencha UpdatePublicKey no MTDesk.csproj.' }

dotnet publish MTDesk.csproj -c Release -o publish
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar.' }

dotnet run --project tools/Signer -- sign publish/MTDesk.exe
if ($LASTEXITCODE -ne 0) { throw 'Falha ao assinar.' }

if (Get-Command gh -ErrorAction SilentlyContinue) {
    gh release create "v$version" publish/MTDesk.exe publish/MTDesk.exe.sig --title "MTDesk $version" --generate-notes
} else {
    Write-Host "Crie a release v$version no GitHub e anexe publish\MTDesk.exe e publish\MTDesk.exe.sig"
}
