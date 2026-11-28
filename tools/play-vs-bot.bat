@echo off
chcp 65001 >nul
rem 혼자서 한 판 하기: 봇이 조종하는 창이 방을 만들고, 내 창이 그 방에 들어간다.
rem 인수 없이 실행하면 설정을 물어본다. Enter만 누르면 대괄호 안의 기본값을 쓴다.
rem 인수로 줄 수도 있다: play-vs-bot.bat [서버 주소] [udp|tcp] [정책 번호 0-4] [내 지연 ms] [내 UDP 손실 %%]
rem 예: play-vs-bot.bat 152.67.218.76 udp 1 40 5
setlocal
set "HOST=%~1"
set "MODE=%~2"
set "POLICY=%~3"
set "DELAY=%~4"
set "LOSS=%~5"
if not "%~1"=="" goto defaults
echo.
echo  Relay Pong - 혼자서 한 판 (상대는 봇)
echo.
set /p "HOST=서버 주소 [127.0.0.1] (Oracle 서버는 152.67.218.76): "
set /p "MODE=전송 방식 udp / tcp [udp]: "
echo 입력 처리 방식  0 FIFO  1 CatchUp  2 DropLate  3 Budget  4 Adaptive
set /p "POLICY=번호 [0]: "
set /p "DELAY=내 창에 넣을 지연 ms [0]: "
set /p "LOSS=내 창에 넣을 UDP 손실 %% [0]: "
:defaults
if "%HOST%"=="" set "HOST=127.0.0.1"
if "%MODE%"=="" set "MODE=udp"
if "%POLICY%"=="" set "POLICY=0"
if "%DELAY%"=="" set "DELAY=0"
if "%LOSS%"=="" set "LOSS=0"
set "EXE=%~dp0..\client-unity\Builds\Win64\RelayPong.exe"
set "LOG=%TEMP%\relay-play-bot.log"
if not exist "%EXE%" (
  echo 실행 파일이 없습니다: %EXE%
  echo Unity에서 Relay.EditorTools.PlayerBuild.Build 로 먼저 빌드하세요.
  pause
  exit /b 1
)
rem 앞서 띄운 창이 남아 있으면 닫는다. 남은 봇 창의 방에 잘못 들어가지 않게 한다.
taskkill /IM RelayPong.exe /F >nul 2>nul
del "%LOG%" 2>nul
start "" "%EXE%" -relayHost %HOST% -transport %MODE% -inputPolicy %POLICY% -autoplay create -bot -autoRematch -log "%LOG%" -screen-width 640 -screen-height 400 -screen-fullscreen 0
rem 봇 창이 방에 들어간 것을 로그로 확인한 뒤에 내 창을 띄운다(최대 20초).
set /a TRIES=0
:wait
findstr /c:"ROOM_JOINED" "%LOG%" >nul 2>nul && goto join
set /a TRIES+=1
if %TRIES% geq 40 (
  echo 봇 창이 방을 만들지 못했습니다. 서버 주소와 %LOG% 를 확인하세요.
  pause
  exit /b 1
)
ping -n 1 -w 500 192.0.2.1 >nul
goto wait
:join
start "" "%EXE%" -relayHost %HOST% -transport %MODE% -autoplay quick -labOpen -simDelay %DELAY% -simLoss %LOSS% -screen-width 1280 -screen-height 800 -screen-fullscreen 0
echo.
echo 설정을 바꾸려면 이 파일을 다시 실행하세요. 열려 있는 두 창은 자동으로 닫힙니다.
endlocal
