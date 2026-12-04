#!/usr/bin/env bash
# Запускає API (5100) і сайт (5200). Для Linux/macOS у appsettings.json API змініть PythonExecutable на "python3".
cd "$(dirname "$0")"
(cd KeywordGraph.Api && dotnet run) &
(cd KeywordGraph.Web && dotnet run) &
wait
