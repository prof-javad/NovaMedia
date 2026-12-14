@echo off
chcp 65001 >nul 2>&1
setlocal EnableExtensions

rem ======================================================================
rem  Nova Media - local backup + commit
rem
rem  Double-click this file. It does two things:
rem
rem    1. Zips the project - source, docs and the .git history - into
rem       .\backups\nova-media-YYYYMMDD-HHmmss.zip
rem       Build output and the vendored binaries/models are left out:
rem       they are rebuilt or downloaded again.
rem
rem    2. Stages every change, asks for a commit message and commits it
rem       with the identity below, so GitHub shows your account on it.
rem
rem  Git links a commit to an account by E-MAIL, and that address must be
rem  added and verified on the GitHub account. If GitHub still shows the
rem  commit without a link, use the account's noreply address instead -
rem  GitHub prints the exact one in Settings > Emails, for example:
rem      set "GIT_EMAIL=1234567+prof-javad@users.noreply.github.com"
rem
rem  Nothing is pushed. After the commit run:  git push origin main
rem
rem  Optional: pass the message as an argument to skip the prompt,
rem      backup-and-commit.bat "Fix the top bar on narrow windows"
rem ======================================================================

rem ---- who makes the commit (this repository only) ---------------------
set "GIT_NAME=prof-javad"
set "GIT_EMAIL=prof.mj007@gmail.com"

rem ---- where the snapshots go ------------------------------------------
set "BACKUP_DIR=backups"


cd /d "%~dp0"

git rev-parse --is-inside-work-tree >nul 2>&1
if errorlevel 1 (
    echo [x] This folder is not a git repository: %~dp0
    goto end
)
if "%GIT_NAME%"=="" goto noid
if "%GIT_EMAIL%"=="" goto noid
where tar.exe >nul 2>&1
if errorlevel 1 (
    echo [x] tar.exe is missing. It ships with Windows 10 1803 and later.
    goto end
)

git config --local user.name "%GIT_NAME%"
git config --local user.email "%GIT_EMAIL%"

for /f "delims=" %%I in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd-HHmmss" 2^>nul') do set "STAMP=%%I"
if not defined STAMP set "STAMP=backup"

set "PATTERNS=%TEMP%\nova-media-excludes-%STAMP%.txt"
(
echo bin
echo bin/*
echo */bin
echo */bin/*
echo obj
echo obj/*
echo */obj
echo */obj/*
echo .vs
echo .vs/*
echo */.vs
echo */.vs/*
echo scratch
echo scratch/*
echo */scratch
echo */scratch/*
echo artifacts
echo artifacts/*
echo */artifacts
echo */artifacts/*
echo backups
echo backups/*
echo */backups
echo */backups/*
echo third_party/libmpv
echo third_party/libmpv/*
echo third_party/vosk-model
echo third_party/vosk-model/*
) > "%PATTERNS%"

echo.
echo [1/2] Backup
set "ZIPTMP=%TEMP%\nova-media-%STAMP%.zip"
tar.exe -a -c -f "%ZIPTMP%" -X "%PATTERNS%" .
if errorlevel 1 (
    del "%PATTERNS%" >nul 2>&1
    echo [x] The backup failed. Nothing was committed.
    goto end
)
del "%PATTERNS%" >nul 2>&1
if not exist "%BACKUP_DIR%" mkdir "%BACKUP_DIR%"
move /y "%ZIPTMP%" "%BACKUP_DIR%\nova-media-%STAMP%.zip" >nul
if errorlevel 1 (
    echo [x] Could not move the snapshot into %BACKUP_DIR%. It is at %ZIPTMP%
    goto end
)
set "ZIPSIZE=0"
for %%F in ("%BACKUP_DIR%\nova-media-%STAMP%.zip") do set "ZIPSIZE=%%~zF"
set /a ZIPMB=%ZIPSIZE%/1048576
echo       %BACKUP_DIR%\nova-media-%STAMP%.zip  (%ZIPMB% MB)

echo.
echo [2/2] Commit
git add -A -- . ":(exclude)%BACKUP_DIR%"
git diff --cached --quiet
if not errorlevel 1 (
    echo       nothing to commit, the snapshot is still there
    goto done
)

set "MSG=%~1"
if not defined MSG set /p "MSG=  Commit message [Enter = Backup %STAMP%]: "
if not defined MSG set "MSG=Backup %STAMP%"

git commit -m "%MSG%"
if errorlevel 1 (
    echo [x] The commit did not go through. The snapshot is still there.
    goto end
)

echo.
git --no-pager log -1 --date=format:"%%Y-%%m-%%d %%H:%%M" --format="  %%h  %%ad  %%an [%%ae]%%n  %%s"
echo.
echo Next time you are online:  git push origin main

:done
echo.
echo Snapshots: %CD%\%BACKUP_DIR%
goto end

:noid
echo [x] Set GIT_NAME and GIT_EMAIL at the top of this file first.

:end
echo.
pause
endlocal