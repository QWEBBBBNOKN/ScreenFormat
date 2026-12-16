@echo off
setlocal
cd /d "%~dp0"
set SC=false
if /i "%~1"=="standalone" set SC=true
dotnet publish ScreenFormat.csproj -c Release -r win-x64 --self-contained %SC% -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=%SC% -o dist
if errorlevel 1 exit /b 1
echo Built dist\ScreenFormat.exe
