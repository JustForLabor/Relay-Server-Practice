# Game Server Networking Lab

C로 직접 만든 게임 서버에 Unity Pong 클라이언트가 접속해 인터넷 대전을 한다. 경기 중 전송 방식(TCP, UDP)과 입력 처리 방식을 바꿔 가며 응답 시간이 어떻게 달라지는지 클라이언트와 부하 도구로 측정하는 프로젝트이다.

![봇 두 명이 Oracle Cloud 서버에서 경기하는 화면](docs/images/match.gif)

## 목차

1. [구성 요소](#구성-요소)
2. [화면](#화면)
3. [플레이](#플레이)
4. [조작 요약](#조작-요약)
5. [구조](#구조)
6. [측정 항목과 결과](#측정-항목과-결과)
7. [개인 서버 빌드와 실행](#개인-서버-빌드와-실행)
8. [저장소 구성](#저장소-구성)
9. [문서](#문서)
10. [참고 자료](#참고-자료)
11. [라이선스](#라이선스)

## 구성 요소


| 요소                       | 하는 일                                                                                    | 언어         |
| ------------------------ | --------------------------------------------------------------------------------------- | ---------- |
| 게임 서버                    | 접속, 로비, 방, 재경기를 처리한다. 1초에 30번 공과 패들 위치를 계산해 클라이언트에게 보낸다. 네트워크 라이브러리 없이 Linux epoll로 동작. | C          |
| Unity 클라이언트 (Relay Pong) | 방을 만들거나 들어가서 키 입력을 보내고 서버가 보낸 상태를 화면에 그림. 네트워크 응답 시간 등 확인 가능.                           | C# (Unity) |
| 부하 도구                    | 봇 수천 개를 접속시켜 지연, 손실, jitter 조건에서 서버와 전송 방식을 측정한다.                                       | C, Python  |


방마다 두 가지를 골라 비교할 수 있다. Transport는 경기 중 입력과 게임 상태를 TCP로 보낼지 UDP로 보낼지 정한다. Input Buffer는 서버가 늦게 쌓인 입력을 소비하는 방식이고 FIFO, CatchUp, DropLate, Budget, Adaptive 다섯 가지가 있다. 빠른 방식을 쓰면 패들 위치 오차가 생기고 정확한 방식은 느리다.

게임 계산은 서버만 한다. 클라이언트는 위, 아래, 멈춤만 보내고 서버가 알려 준 위치를 그린다.

## 화면


| 방 목록                                | 경기                            |
| ----------------------------------- | ----------------------------- |
| ![방 목록](docs/images/list.png)       | ![경기](docs/images/match.png)  |
| **Metrics (응답 분해)**                 | **결과**                        |
| ![Metrics](docs/images/metrics.png) | ![결과](docs/images/result.png) |


화면마다 무엇을 누르는지는 [조작 설명서](docs/guide.md)에 정리했다.

## 플레이

Windows 10 이상, macOS 12 이상, Ubuntu 22.04 이상(x86_64)이면 Unity 없이 해 볼 수 있다.

1. [Releases](https://github.com/JustForLabor/Relay-Server-Practice/releases/latest)에서 Windows는 `RelayPong-win64.zip`, Mac은 `RelayPong-mac.zip`, Linux는 `RelayPong-linux.zip`을 받아 압축을 푼다.
2. Windows는 `RelayPong.exe`, Mac은 `RelayPong.app`, Linux는 `RelayPong/RelayPong.x86_64`를 실행한다. Mac에서 "확인할 수 없는 개발자" 경고가 뜨면 시스템 설정 -> 개인정보 보호 및 보안에서 **그래도 열기**를 누른다. 터미널에서 `xattr -cr RelayPong.app`을 실행한 뒤 열어도 된다.
3. 접속 화면 Server 칸에는 배포 서버 주소 `152.67.218.76`(Port `7777`)이 이미 입력되어 있으니 그대로 **접속**을 누른다.
4. **방 생성** 탭에서 **상대**를 **봇**으로 고르고 **생성**을 누르면 경기가 시작된다.

두 사람이 하려면 각자 같은 서버에 접속한다. 한쪽이 **상대**를 **사람**으로 골라 방을 만들면 다른 쪽이 **입장**이나 **빠른 입장**으로 들어온다. 서버를 내 PC에서 돌릴 때는 [개인 서버 빌드와 실행](#개인-서버-빌드와-실행)대로 띄운 뒤 Server 칸에 `127.0.0.1`을 넣는다.

## 조작 요약


| 조작           | 키, 버튼                               |
| ------------ | ----------------------------------- |
| 패들 위로, 아래로   | W, S 또는 위, 아래 화살표                   |
| 응답 분해 카드 열기  | 경기 중 오른쪽 위 **Metrics**              |
| 경기에서 나가기     | 오른쪽 위 **나가기**                       |
| 같은 방에서 한 판 더 | 결과 화면 **재경기** (두 사람 모두)             |
| 네트워크 시뮬레이션   | 접속 화면 **내 환경**에서 지연, jitter, UDP 손실 |


라벨에 마우스를 올리면 설명이 뜬다. 화면별 버튼과 지표 읽는 법, 실행 옵션까지 [조작 설명서](docs/guide.md)에 있다.

## 구조

```mermaid
flowchart TB
    P1["플레이어 1의 클라이언트<br/>(Unity)"]
    P2["플레이어 2의 클라이언트<br/>(Unity)"]
    S["게임 서버 (C, Linux)<br/>공과 패들을 계산하고 점수를 센다"]
    B["부하 도구<br/>봇 수천 개"]
    P1 -->|"위, 아래, 멈춤 입력"| S
    P2 -->|"위, 아래, 멈춤 입력"| S
    S -->|"공, 패들 위치, 점수"| P1
    S -->|"공, 패들 위치, 점수"| P2
    B -->|"사람과 같은 방식으로 접속"| S
```

- 서버에서는 스레드 하나가 epoll로 모든 접속을 받는다. 1/30초마다 모든 방의 게임을 tick 하나씩 진행한다.
- 서버 코어(접속, 방, 전송)와 게임 모듈(Pong 규칙)은 [game_api.h](server/src/game_api.h) 하나로만 이어진다. 새 게임은 [registry.c](server/src/games/registry.c)에 한 줄을 더해 등록한다. 이 경계는 `make check-layers`가 검사한다.
- 메시지 형식과 순서는 [프로토콜](docs/protocol.md)에 있다.

## 측정 항목과 결과


| 항목                         | 결과                                                                                                                  |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------- |
| 서버 한 대 수용 인원               | 한 PC에서 4,000명(방 2,000개)까지 측정. tick 하나 계산에 0.14ms(제한 시간 33ms), 놓친 tick 0, 메모리 15MB                                   |
| 나쁜 인터넷 환경에서 TCP, UDP 성능 비교 | 손실이 있으면 UDP가 빠르다. 손실 5%에서 응답 시간 UDP 117ms, TCP 166ms(FIFO 기준)                                                       |
| Input Buffer 방식 비교         | 빠른 방식(CatchUp, Budget)은 패들 위치 오차가 크고, 정확한 방식(FIFO)은 느림. Adaptive는 jitter에서 FIFO만큼 정확하면서 더 빨랐지만, 손실 5%에서는 위치 오차가 생김. |
| 실제 인터넷 시험                  | Oracle Cloud 서버에 PC로 접속해 TCP와 UDP 경기를 진행함. 클라이언트의 응답 시간을 따로 측정한 RTT와 대조해 0.1-1.3ms 이내.                              |


측정 조건과 전체 표, 신뢰구간, 한계는 [보고서](docs/report.md)에 기재.

## 개인 서버 빌드와 실행

해당 항목은 `127.0.0.1` 주소 개인 PC 서버를 통해 접속하기 위한 사전 준비 작업을 설명한다. Linux, Windows 2개 OS에 대한 절차를 아래 명시함.

### Linux

Linux 또는 WSL2의 C 컴파일러, make, curl이 필요하다. 첫 빌드 때 uthash 헤더(고정 버전)를 다운받는다.

```bash
git clone https://github.com/JustForLabor/Relay-Server-Practice.git
cd Relay-Server-Practice
make test
make dist
./build/dist/relay-server --port 7777 --stats-interval 1
```


| 명령             | 하는 일                          |
| -------------- | ----------------------------- |
| `make`         | ASan, UBSan을 켠 디버그 서버         |
| `make release` | 최적화 빌드                        |
| `make dist`    | 정적 링크 배포 서버                   |
| `make test`    | 코어와 게임 모듈의 경계 검사 뒤 단위, 통합 테스트 |
| `make soak`    | 장시간 접속 반복 검사                  |

### Windows


Windows에서는 Docker로 실행한다.

```powershell
docker run --rm -p 7777:7777 -p 7777:7777/udp -v "${PWD}:/src" -w /src gcc:14 sh -c 'make dist && ./build/dist/relay-server --port 7777 --stats-interval 1'
```

서버 옵션은 `--port`, `--no-udp`, `--max-conns`, `--stats-interval`, `--quiet`이다. TCP와 UDP는 같은 포트 번호를 쓴다. 다른 컴퓨터에서 접속하려면 방화벽에서 그 포트의 TCP와 UDP를 열어야 한다.

## 저장소 구성


| 위치                              | 내용                                     |
| ------------------------------- | -------------------------------------- |
| [server](server/)               | C 서버와 Pong, Relay 게임 모듈                |
| [client-unity](client-unity/)   | Unity 클라이언트                            |
| [tools/loadgen](tools/loadgen/) | 부하 도구(C)와 netem 측정 스크립트, 결과 요약(Python) |
| [tools](tools/)                 | 문서 그림 규칙 검사, 코어와 게임 모듈 경계 검사           |
| [tests](tests/)                 | 서버 단위, 통합, 장시간 시험                      |
| [docs](docs/)                   | 설명서, 보고서, 설계, 프로토콜, 측정 원자료             |


## 문서


| 문서                                   | 내용                                      |
| ------------------------------------ | --------------------------------------- |
| [조작 설명서](docs/guide.md)              | 화면별 버튼, 지표 읽는 법, 실행 옵션                  |
| [보고서](docs/report.md)                | 서버 구조와 인터페이스, 실험 설계, 측정 결과, 한계          |
| [시스템 개요](docs/overview.md)           | 목표, 범위, 구성, 일정                          |
| [프로토콜](docs/protocol.md)             | 메시지 형식, 순서, 방 규칙, 입력 방식                 |
| [설계 결정](docs/adr/)                   | 전송 방식, 게임 인터페이스를 정한 이유                  |
| [측정 원자료](docs/report-data/README.md) | 보고서 표의 원자료. 기준 자료는 v6, 실제 인터넷 측정은 cloud |
| [참고 자료와 외부 코드](docs/REFERENCES.md)   | 외부 파일과 라이브러리, 착안한 공개 자료                 |


## 참고 자료

- 복사해 붙인 외부 코드는 없다. 서버, 부하 도구, 클라이언트의 소스는 이 프로젝트에서 새로 썼다.
- 외부 라이브러리는 [uthash](https://github.com/troydhanson/uthash) 2.3.0(BSD) 하나뿐이다. 저장소에 넣지 않고 빌드할 때 다운받는다. Unity 클라이언트는 Unity, Input System, UGUI, URP 패키지를 쓴다.
- 저장소에 그대로 포함된 외부 파일은 글꼴 3개(SUIT, Barlow Condensed, SIL Open Font License 1.1)뿐이다.
- 입력 방식 5개는 Rocket League, Overwatch의 GDC 강연과 Photon, Unreal, Unity 문서에 나온 방법을 보고 새로 정했다. 코드는 가져오지 않았다.

출처와 자세한 내용은 [참고 자료와 외부 코드](docs/REFERENCES.md)에 있다.

## 라이선스

[MIT](LICENSE). 글꼴 파일은 각 폴더의 SIL Open Font License 1.1을 따른다.