dotnet publish "$PSScriptRoot\Halobar.csproj" -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PSScriptRoot\dist"
Write-Host "Done: $PSScriptRoot\dist\Halobar.exe (needs the .NET 8 Desktop Runtime)"

