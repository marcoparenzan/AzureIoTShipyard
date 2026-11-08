@echo off
rem Launcher relocabile: %~dp0 indica sempre la cartella del package estratto.
setlocal
cd /d "%~dp0"
rem Inoltra tutti gli argomenti (incluso --config-path) all'eseguibile self-contained.
AzureIoTShipyard.exe --root "%~dp0procedures" %*
set EXIT_CODE=%ERRORLEVEL%
rem La pausa mantiene visibile l'esito quando il file viene aperto da Explorer.
echo.
echo Azure IoT Shipyard terminato con codice %EXIT_CODE%.
pause
exit /b %EXIT_CODE%
