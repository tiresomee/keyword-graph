@echo off
REM Запускає API (порт 5100) і сайт (порт 5200) у двох вікнах
REM Перед першим запуском виконайте setup.bat
start "KeywordGraph API" cmd /k "cd /d %~dp0KeywordGraph.Api && dotnet run"
start "KeywordGraph Web" cmd /k "cd /d %~dp0KeywordGraph.Web && dotnet run"
timeout /t 8 >nul
start http://localhost:5200
