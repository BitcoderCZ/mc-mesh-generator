#!/usr/bin/env pwsh

Param (
	[Parameter(Mandatory=$false)]
	[ValidateSet("Debug", "Release")]
	[string]$Configuration = 'Release'
)

Remove-Item "./nupkgs/*" -ErrorAction SilentlyContinue
dotnet clean -c $Configuration
dotnet build -c $Configuration --no-incremental -p:WarningLevel=0 -p:PACKAGE_PUBLISH=true
dotnet pack -c $Configuration --no-build -o nupkgs/ -p:WarningLevel=0 -p:PACKAGE_PUBLISH=true
