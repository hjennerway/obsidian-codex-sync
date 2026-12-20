$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet run --project .\tests\VaultTests.csproj -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Test suite failed' }
    dotnet publish .\app\CodexVaultSync.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:UseSharedCompilation=false -o dist
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    Compress-Archive -LiteralPath '.\dist\CodexVaultSync.exe','.\Install.cmd','.\README.md' -DestinationPath '.\dist\Codex-Vault-Sync-win-x64.zip' -Force
}
finally { Pop-Location }
