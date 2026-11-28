@echo off
chcp 65001 >nul
rem 혼자서 한 판 하기: 봇이 조종하는 창이 방을 만들고, 내 창이 그 방에 들어간다.
rem 사용법: play-vs-bot.bat [서버 주소] [udp|tcp] [FIFO|CatchUp|Deadline|BudgetBurst|Adaptive]
rem 예:     play-vs-bot.bat 152.67.218.76 udp FIFO
setlocal
set "HOST=%~1"
if "%HOST%"=="" set "HOST=127.0.0.1"
set "MODE=%~2"
if "%MODE%"=="" set "MODE=udp"
set "POLICY=%~3"
if "%POLICY%"=="" set "POLICY=FIFO"
set "EXE=%~dp0..\client-unity\Builds\Win64\RelayPong.exe"
set "LOG=%TEMP%\relay-play-bot.log"
if not exist "%EXE%" (
  echo 실행 파일이 없습니다: %EXE%
  echo Unity 메뉴나 PlayerBuild.Build 로 먼저 빌드하세요.
  exit /b 1
)
del "%LOG%" 2>nul
start "" "%EXE%" -relayHost %HOST% -transport %MODE% -inputPolicy %POLICY% -autoplay create -bot -autoRematch -log "%LOG%" -screen-width 640 -screen-height 400 -screen-fullscreen 0
rem 봇 창이 방에 들어간 것을 로그로 확인한 뒤에 내 창을 띄운다(최대 20초).
set /a TRIES=0
:wait
findstr /c:"ROOM_JOINED" "%LOG%" >nul 2>nul && goto join
set /a TRIES+=1
if %TRIES% geq 40 (
  echo 봇 창이 방을 만들지 못했습니다. 서버 주소와 %LOG% 를 확인하세요.
  exit /b 1
)
ping -n 1 -w 500 192.0.2.1 >nul
goto wait
:join
start "" "%EXE%" -relayHost %HOST% -transport %MODE% -autoplay quick -autoRematch -labOpen -screen-width 1280 -screen-height 800 -screen-fullscreen 0
endlocal
