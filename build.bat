@echo off
setlocal
dotnet publish MultiConverter.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o dist
if errorlevel 1 exit /b 1
echo.
echo [SUCCESS] Built: dist\MultiConverter.exe
for %%A in (dist\MultiConverter.exe) do echo [SIZE] %%~zA bytes
endlocal
