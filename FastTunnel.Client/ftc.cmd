@echo off
if not exist "%~dp0FastTunnel.Client.exe" goto portable
"%~dp0FastTunnel.Client.exe" %*
exit /b %errorlevel%

:portable
dotnet "%~dp0FastTunnel.Client.dll" %*
exit /b %errorlevel%
