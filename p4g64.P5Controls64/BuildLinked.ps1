# Set Working Directory
Split-Path $MyInvocation.MyCommand.Path | Push-Location
[Environment]::CurrentDirectory = $PWD

Remove-Item "$env:RELOADEDIIMODS/p4g64.P5Controls64/*" -Force -Recurse
dotnet publish "./p4g64.P5Controls64.csproj" -c Release -o "$env:RELOADEDIIMODS/p4g64.P5Controls64" /p:OutputPath="./bin/Release" /p:ReloadedILLink="true"

# The project target already removes these; retain an explicit final safeguard
# for linked builds in case a dependency copies documentation or symbols late.
Get-ChildItem "$env:RELOADEDIIMODS/p4g64.P5Controls64" -Include *.pdb,*.md -Recurse |
    Remove-Item -Force -ErrorAction SilentlyContinue

# Restore Working Directory
Pop-Location