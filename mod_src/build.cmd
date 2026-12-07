@echo off
rem Compile bs1live.c -> dinput8.dll (32 bits) avec zig. Usage: build.cmd
setlocal
set HERE=%~dp0
if not exist "%HERE%dinput8.def" (
  echo LIBRARY dinput8.dll> "%HERE%dinput8.def"
  echo EXPORTS>> "%HERE%dinput8.def"
  echo DirectInput8Create = DirectInput8Create@20>> "%HERE%dinput8.def"
)
zig cc -target x86-windows-gnu -shared -O2 -fno-omit-frame-pointer -Wall -Wno-unused-function -o "%HERE%dinput8.dll" "%HERE%bs1live.c" "%HERE%dinput8.def" -lkernel32 -luser32
if errorlevel 1 exit /b 1
echo Built %HERE%dinput8.dll
endlocal
