@echo off
setlocal
where py >nul 2>&1
if %ERRORLEVEL%==0 (
  py -3 "%~dp0s3" %*
  exit /b %ERRORLEVEL%
)
python "%~dp0s3" %*
exit /b %ERRORLEVEL%
