@echo off
REM Одноразове встановлення Python-частини (Windows). Запускати подвійним кліком або з cmd з кореня проєкту.
cd /d %~dp0engine
where python >nul 2>nul || (echo Python не знайдено. Встановіть Python 3.10-3.12 з python.org і позначте "Add python.exe to PATH". & pause & exit /b 1)
python -m venv .venv || (echo Не вдалося створити venv & pause & exit /b 1)
call .venv\Scripts\activate.bat
python -m pip install --upgrade pip
pip install -r requirements.txt || (echo Помилка встановлення залежностей & pause & exit /b 1)
python -m spacy download en_core_web_sm || pip install https://github.com/explosion/spacy-models/releases/download/en_core_web_sm-3.8.0/en_core_web_sm-3.8.0-py3-none-any.whl
echo.
echo Готово. Тепер запустіть run-all.bat
pause
