@echo off
rem Pre-launch fingerprint check. Silent when nothing changed; opens a window with the changed mods (or a newer GABS release) otherwise.
rem Exit code 1 when the window opened: rw_gabs_start.cmd (desktop shortcut "RimWorld (GABS)") then does not start the game.
cd /d "%~dp0"
uv run --no-project --with dnfile python -I fpcheck.py > "%TEMP%\fpcheck.txt" 2>&1
if errorlevel 1 (
    start "RimWorld mod fingerprints changed" cmd /k type "%TEMP%\fpcheck.txt"
    exit /b 1
)
exit /b 0
