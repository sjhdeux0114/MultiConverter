@echo off
setlocal
echo [1/2] Publishing self-contained single-file executable...
dotnet publish MultiConverter.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\self-contained
if errorlevel 1 exit /b 1

echo [2/2] Building Inno Setup installer...
set "ISCC=C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=C:\Program Files\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
    echo [ERROR] Inno Setup 6 ^(ISCC.exe^) not found.
    exit /b 1
)

"%ISCC%" installer\MultiConverter.iss
if errorlevel 1 exit /b 1

echo.
echo [SUCCESS] Installer built in dist\installer\
dir /b dist\installer\*.exe
endlocal
