@echo off
rem Ketchup : compile le C# puis lance le jeu.
rem Usage : Lancer.bat            (seed aleatoire)
rem         Lancer.bat 1337       (seed precise)
rem         Lancer.bat sprites    (exporte les atlas dans atlas_dump\ puis quitte)
rem         Lancer.bat editeur    (ouvre le projet dans l'editeur Godot)

setlocal
set "GODOT=%USERPROFILE%\Downloads\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
cd /d "%~dp0"

if not exist "%GODOT%" (
    echo Godot Mono introuvable : %GODOT%
    echo Modifie la variable GODOT en haut de ce fichier.
    pause
    exit /b 1
)

echo Compilation...
dotnet build -nologo -v q
if errorlevel 1 (
    echo.
    echo La compilation a echoue.
    pause
    exit /b 1
)

if /i "%~1"=="editeur" (
    start "" "%GODOT%" --path "%~dp0." -e
    exit /b 0
)

if not exist ".godot\imported" (
    echo Premier lancement : import du projet...
    "%GODOT%" --headless --path "%~dp0." --import >nul 2>&1
)

if /i "%~1"=="sprites" (
    "%GODOT%" --path "%~dp0." -- --dump-atlases
    start "" "%~dp0atlas_dump"
    exit /b 0
)

if "%~1"=="" (
    start "" "%GODOT%" --path "%~dp0."
) else (
    start "" "%GODOT%" --path "%~dp0." -- --seed=%~1
)
