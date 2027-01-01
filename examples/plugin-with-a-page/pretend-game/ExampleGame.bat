@echo off
rem stands in for a game: writes down how it was started, and ends
echo arguments: %*  EXAMPLE_ROOM=%EXAMPLE_ROOM% > "%~dp0last-start.txt"
