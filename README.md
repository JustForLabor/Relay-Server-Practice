# Game Server Networking Lab

외부 유료 게임 서버 서비스에 의존하지 않는 C 기반 자체 게임 서버와 Unity Pong 데모. 실제 플레이 중 전송 방식과 입력 처리 정책의 차이를 관찰하고, 부하 도구로 재현 가능한 측정 자료를 만든다.

> 개발 중. 발표 마감 2026-12-06. 아래의 실험 기능은 같은 버전의 서버·클라이언트·부하 도구를 함께 사용한다.

## 결과물과 범위

| 구성 | 역할 |
|---|---|
| C 서버 | 핵심 결과물. Linux epoll 단일 스레드, 30Hz 권위적 Pong 계산, 로비·방·다시 하기 |
| Unity Pong | 실제 게임 적용 검증. 방 생성 시 입력 정책 선택, TCP/UDP 선택, 실제 플레이 |
| Debug & Visualization | RTT·입력 응답 시간·STATE 도착 간격·서버 큐 상태의 실시간 그래프와 CSV |
| 부하 도구 | 접속 규모, 지연, 손실, jitter 조건에서 전송·입력 정책 비교 |

원래의 릴레이 서버 과제에서, 서버가 직접 계산하는 게임과 기술별 차이를 검증하는 방향으로 구체화했다. 범용 라이브러리화는 장기 목표로 보류한다. 멀티스레딩, 추가 데모 게임, 대규모 리팩토링은 이번 범위가 아니다.

## 전송과 입력 실험

로비·설정·득점·입력 피드백은 TCP다. 게임 입력과 STATE의 전송 방식은 **방을 만든 사람이 정하는 방 규칙**(TCP 방 / UDP 방)이며 서버가 같은 방의 모든 플레이어에게 똑같이 적용한다. UDP 방은 UDP 연결에 성공한 클라이언트만 들어갈 수 있고, 실패한 클라이언트는 TCP 방만 쓸 수 있다(조용히 TCP로 바꾸지 않는다).

| 정책 번호 | 이름 | 비교할 동작 |
|---|---|---|
| 0 | 단순 FIFO | 진행마다 1개 소비, 빈 큐는 직전 방향 반복 |
| 1 | 즉시 따라잡기 | 큐가 2개 이상이면 최대 2개 소비 |
| 2 | 늦은 입력 버림 | 첫 입력부터 예상 번호를 진행시키고 늦은 번호는 폐기 |
| 3 | 예산 내 몰아 실행 | 빈 큐는 정지, 진행마다 쌓는 이동 예산 안에서 최대 4개 소비 |
| 4 | 송신 간격 조절 | 서버 큐 길이 피드백으로 클라이언트 전송 간격을 0.9–1.1배 조절 |

정책은 방 규칙이다. 같은 방의 두 플레이어가 같은 정책을 쓰며 새 방에서 변경한다. 공개 구현에서 착안한 실험이며 Unity·Source·Rocket League·Overwatch의 완전한 구현이라고 주장하지 않는다. 세부 규칙과 바이트 형식은 [프로토콜](docs/protocol.md) 6.1절을 따른다.

### 지표를 읽을 때

- RTT는 클라이언트 PING/PONG 왕복 시간이다. 단방향 지연이 아니다.
- Unity 입력 응답 시간은 **네트워크 흉내에 넣기 직전 로컬 입력 생성 시각부터** 그 입력의 결과(반영 또는 폐기)가 처음 보인 STATE가 **수신 스레드에 도착할 때까지**다. 흉내 낸 대기 시간은 포함한다. 화면 프레임 대기(Client)와 보간 지연은 포함하지 않고 따로 표시한다. 확인 번호가 a에서 b로 늘면 a+1..b가 모두 표본이며, 부하 도구의 누적 확인 응답과 같은 규칙이다. 분해(Server · Network)는 STATE가 명시한 번호 하나로만 한다.
- 확인 번호가 건너뛴 입력을 모두 "버린 입력"으로 세면 안 된다. 한 진행에 여러 입력을 처리했거나 해당 STATE를 잃었을 수도 있다. 확인 표본 포함률과 서버 처리 계수를 따로 본다.
- 서버의 반복·추가 처리 횟수는 패들의 추가 이동 거리가 아니다. 반대 입력이나 경기장 경계 때문에 거리는 다를 수 있다.
- Unity의 네트워크 흉내는 애플리케이션 계층 실험이다. OS의 TCP 패킷 손실·재전송 실험은 `tc netem`으로 별도 수행한다. TCP 메시지를 임의로 버려 UDP 손실처럼 표현하지 않는다.
- 기존 [측정 자료](docs/report-data/README.md)는 과거 버전의 실험이다. 현재 다섯 정책을 모두 검증한 자료로 재사용하지 않는다.

## 구성

| 위치 | 내용 |
|---|---|
| [server](server/) | C 서버와 Pong·Relay 게임 모듈 |
| [client-unity](client-unity/) | Unity 6000.3.10f1 데모 |
| [tools/loadgen](tools/loadgen/) | C 더미 클라이언트와 netem 벤치마크 |
| [tests](tests/) | 서버 단위·통합·장시간 실행 시험 |
| [docs](docs/) | 설계, 프로토콜, 원자료 |

## 서버 빌드·실행

Linux/WSL2의 C 컴파일러와 make, curl이 필요하다. 첫 빌드는 고정 버전 uthash 헤더를 내려받는다.

```bash
git clone https://github.com/JustForLabor/Relay-Server-Practice.git
cd Relay-Server-Practice
make
make test
make dist
./build/dist/relay-server --port 7777 --stats-interval 1
```

`make`는 ASan/UBSan 디버그 서버, `make release`는 최적화 빌드, `make dist`는 정적 링크 배포 서버를 만든다. `make test`는 서버 코어와 게임 모듈의 경계 검사(`make check-layers`) 뒤 단위·통합 테스트를 돌린다. 게임 모듈은 [game_api.h](server/src/game_api.h)만 보고 빌드되며, 새 게임은 [registry.c](server/src/games/registry.c)에 한 줄을 더한다. `make soak`는 장시간 접속 반복 검증이다.

Windows에서 Docker로 실행:

```powershell
docker run --rm -p 7777:7777 -p 7777:7777/udp -v "${PWD}:/src" -w /src gcc:14 sh -c 'make dist && ./build/dist/relay-server --port 7777 --stats-interval 1'
```

서버 옵션: `--port`, `--no-udp`, `--max-conns`, `--stats-interval`, `--quiet`. TCP와 UDP는 같은 포트 번호를 사용한다. LAN·인터넷 접속에는 해당 주소와 방화벽 설정이 필요하다. Oracle 배포와 실제 망 검증은 별도 작업이며 아직 완료로 표시하지 않는다.

## Unity 실행

Unity Hub에서 [client-unity](client-unity/)를 Unity 6000.3.10f1로 연다. `Assets/Scenes/Main.unity`가 실행 씬이다. 같은 버전의 서버를 먼저 실행한다. 두 클라이언트를 같은 방에 입장시켜 검증한다. 게임 입력은 위·아래 키다.

화면은 Figma 시안(1280×800) 좌표 그대로다. 설명 문장은 화면에 쓰지 않고, 라벨에 마우스를 올리면 뜬다.

- **접속**: Server · Port, **내 환경**, **접속**. **내 환경**은 접속 전에만 열리며 개인 Delay · Jitter · UDP Packet Loss(슬라이더)와 Seed를 정하고 **적용**한다.
- **방 목록**: 공개 방의 Transport · 인원과 **입장**, **비공개 코드** + **코드 입장**, **갱신**, **빠른 입장**. 오른쪽 위에 `주소:포트  연결됨 · UDP`(UDP가 안 되면 `· TCP만`)가 보인다. 탭 줄 오른쪽 **연결 해제**로 접속 화면에 돌아간다.
- **방 생성**: 공개 범위(공개 / 비공개), 승리 점수(1–21), 상대(사람 / 봇), 네트워크 요약과 **네트워크 설정**. 네트워크 설정에서 방 공통 Transport(TCP / UDP)와 Input Buffer 정책 다섯 개 중 하나를 고르고 **확인**한다. 빠른 입장도 여기서 고른 Transport를 쓴다.
- **대기**: 방 이름, 비공개 방의 입장 코드와 **복사**, 나 · 상대, Transport · Input Buffer · 승리 점수, **방 나가기**.
- **경기**: 아래에 RTT · Input Response Time · State Interarrival · Input Queue의 최근 10초 그래프가 있다. 세로 눈금은 그래프마다 값에 맞춰 바뀌고, 튀는 표본에는 점과 값이 붙는다. 표본이 없거나 만료되면 `—`이며 0ms 측정값이 아니다. 오른쪽 위 **나가기**로 방에서 나온다.
- **Metrics**: 경기장이 왼쪽으로 줄고 오른쪽에 응답 분해 카드가 뜬다. 막대는 Server · Network(여기까지가 Response) · Client · 보간 순서이고 끝이 Visible이다. 보간 옆 **− · +**로 내 화면의 보간 지연을 진행 한 칸(1/30초)씩 0–300ms 사이에서 바꾼다. 서버 tick 지연 · Queue window · 처리 계수와 **CSV 저장**이 같은 카드에 있다.
- **결과**: 승리 / 패배, 최종 점수, 마지막 RTT · Input Response Time · Input Queue, **방 나가기** · **재경기** · **CSV 저장**. 재경기에 동의한 쪽은 이름 아래에 표시된다.
- UDP가 연결되지 않은 채 UDP 방에 들어가거나 만들려 하면 **UDP 연결 실패** 화면이 뜬다. **재시도**는 다시 접속해 UDP를 확인한 뒤 같은 행동을 한다. 그 밖의 오류는 화면 아래 한 줄이다.
- 모든 화면이 같은 배율로 확대 · 축소되며 다른 화면비는 여백으로 처리한다. 기본 경기장은 항상 4:3을 유지한다. 본문은 SUIT, 숫자는 Barlow Condensed를 사용하며 점수는 관찰자와 무관하게 왼쪽 플레이어 / 오른쪽 플레이어 순서다. 내 점수와 패들은 노란색이다.

혼자서 한 판 하려면 **방 생성**의 **상대**에서 **봇**을 고르고 **생성**한다. 이 프로그램이 서버에 한 번 더 접속해 그 방에 들어오고 경기가 바로 시작된다. 서버와 프로토콜은 그대로이며, 서버에게 봇은 보통 플레이어와 같다. 봇에는 지연 · 손실 흉내를 걸지 않는다. 조작은 W · S 또는 위 · 아래 화살표다.

재현용 플레이어 옵션:

```text
-relayHost 127.0.0.1 -relayPort 7777
-transport udp|tcp
-inputPolicy FIFO|CatchUp|Deadline|BudgetBurst|Adaptive
-simDelay 40 -simJitter 10 -simLoss 5 -simSeed 1
-csv C:/Temp/network-lab.csv
-interpMs 100
-labOpen
-vsBot
-winScore 5
-screen connect|env|list|create|network
```

`transport`는 `-autoplay quick|create|private`가 만들거나 찾는 방의 전송 방식이다(기본 udp). `simDelay`·`simJitter`는 방향별 애플리케이션 지연(ms), `simLoss`는 UDP만의 손실률(%)이다. 실제 TCP 손실 실험으로 읽으면 안 된다. 입력 정책과 Transport는 방 생성자의 값이 적용된다. `-labOpen`은 Metrics를 연 채로 시작하고, `-screen`은 화면을 찍을 때(`-shot`) 그 로비 화면을 열어 둔다. `-csv`가 없으면 CSV 저장 버튼이 사용자 데이터 폴더에 저장 시각이 든 파일로 쓴다.

## 의존성·문서

서버 소켓·epoll·프레이밍·게임 계산은 직접 구현하고, 해시 테이블은 [uthash](https://github.com/troydhanson/uthash) 2.3.0(BSD)을 사용한다. Unity 클라이언트는 Unity·Input System·UGUI·URP를 사용한다. 자체 서버 실행에 유료 게임 서버 서비스 가입은 필요하지 않지만, 실제 배포 기계와 네트워크 비용은 운영 환경에 따른다.

- [보고서](docs/report.md): 쉬운 말로 쓴 구조 설명과 측정 결과
- [시스템 개요](docs/overview.md)
- [프로토콜](docs/protocol.md)
- [설계 결정](docs/adr/)
- [측정 원자료](docs/report-data/README.md): 기준 자료는 v6, 실제 인터넷 측정은 cloud
- [참고 자료와 외부 코드](docs/REFERENCES.md): 글꼴·라이브러리 출처, 입력 정책이 착안한 공개 자료, AI 사용 고지

## 라이선스

[MIT](LICENSE)
