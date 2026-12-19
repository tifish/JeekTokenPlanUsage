@echo off
setlocal
cd /d "%~dp0"

rem Release Native AOT publish into publish\. Strips PDBs/LIBs and copies docs/scripts.
rd /s /q "publish" 2>nul

dotnet publish JeekTokenPlanUsage\JeekTokenPlanUsage.csproj -c Release -r win-x64 -p:PublishAot=true -o publish
if errorlevel 1 pause

dotnet publish Tools\JeekTokenPlanUsageMcp\JeekTokenPlanUsageMcp.csproj -c Release -r win-x64 -p:PublishAot=true -o publish
if errorlevel 1 echo Warning: MCP adapter publish failed

copy /y "bin\MCP.md" "publish\" >nul
copy /y "bin\Setup.cmd" "publish\" >nul
copy /y "bin\dotnet-install.ps1" "publish\" >nul
if not exist "publish\Data" mkdir "publish\Data"
copy /y "bin\Data\Languages.tab" "publish\Data\" >nul

del /q /s publish\*.pdb publish\*.lib 2>nul

endlocal
