# 참고 자료와 외부 코드

이 문서는 이 저장소가 무엇을 가져다 썼고 무엇을 참고했는지 적는다. 2026-11-28에 저장소 전체를 훑어 확인했다.

## 목차

1. [요약](#1-요약)
2. [그대로 들어 있는 외부 파일](#2-그대로-들어-있는-외부-파일)
3. [빌드할 때 내려받는 외부 라이브러리](#3-빌드할-때-내려받는-외부-라이브러리)
4. [알려진 알고리즘과 상수](#4-알려진-알고리즘과-상수)
5. [입력 정책이 착안한 공개 자료](#5-입력-정책이-착안한-공개-자료)
6. [지표와 조정 항목을 정할 때 본 자료](#6-지표와-조정-항목을-정할-때-본-자료)
7. [측정 방법과 통계에서 본 자료](#7-측정-방법과-통계에서-본-자료)
8. [AI 사용 고지](#8-ai-사용-고지)

## 1. 요약

- **복사해 붙인 외부 코드는 없다.** 서버(C), 부하 도구(C · Python), Unity 클라이언트(C#)의 소스는 이 프로젝트에서 새로 썼다.
- 그대로 들어 있는 외부 파일은 글꼴 3개뿐이다(2장).
- 외부 라이브러리는 uthash 하나이고, 저장소에 넣지 않고 빌드할 때 내려받는다(3장).
- 입력 정책 다섯 개는 공개 강연 · 문서의 **생각**에서 착안했다. 코드를 옮긴 것이 아니고, 규칙도 원본과 다르다(5장).
- 코드는 AI 코딩 에이전트가 작성했다(8장).

## 2. 그대로 들어 있는 외부 파일

| 파일 | 무엇 | 만든 곳 | 라이선스 | 받은 곳 |
|---|---|---|---|---|
| `client-unity/Assets/Resources/Fonts/SUIT-Medium.otf`, `SUIT-SemiBold.otf` | SUIT 글꼴 | SUNN | SIL Open Font License 1.1 (같은 폴더 `SUIT-OFL.txt`) | https://github.com/sun-typeface/SUIT |
| `client-unity/Assets/Resources/Fonts/BarlowCondensed-SemiBold.ttf` | Barlow Condensed 글꼴 | The Barlow Project Authors | SIL Open Font License 1.1 (같은 폴더 `BarlowCondensed-OFL.txt`) | https://github.com/jpt/barlow |

글꼴 파일은 고치지 않았다.

## 3. 빌드할 때 내려받는 외부 라이브러리

| 이름 | 판 | 쓰는 곳 | 라이선스 | 주소 |
|---|---|---|---|---|
| uthash | 2.3.0 | 서버의 해시 테이블(`server/src/conn.c`, `room.c`의 `HASH_FIND` · `HASH_ADD` · `HASH_DELETE`) | BSD revised | https://github.com/troydhanson/uthash |

- `Makefile`이 `uthash.h` 하나를 `build/uthash/`에 내려받는다. 저장소에는 들어 있지 않다.
- Unity 클라이언트는 Unity 6000.3.10f1과 Unity 패키지(Input System, UGUI, URP, Test Framework 등 `client-unity/Packages/manifest.json`에 적힌 것)를 쓴다. Unity 패키지는 Unity Package Distribution License를 따른다(https://unity.com/legal/licenses/unity-package-distribution-license).
- 소켓은 운영체제와 .NET의 표준 API(`epoll`, `System.Net.Sockets`)를 직접 부른다. 네트워크 라이브러리는 쓰지 않는다.

## 4. 알려진 알고리즘과 상수

코드를 옮긴 것이 아니라, 널리 알려진 방법을 직접 쓴 곳이다.

| 곳 | 방법 | 출처 |
|---|---|---|
| `tools/loadgen/bot.c`의 `rng_next` | xorshift32 난수(이동 13 · 17 · 5) | George Marsaglia, *Xorshift RNGs*, Journal of Statistical Software 8(14), 2003. https://www.jstatsoft.org/article/view/v008i14 |
| `tools/loadgen/main.c`의 봇 시드 섞기 상수 `2654435761`, `2246822519`, `0x9E3779B9` | 해시에 흔히 쓰는 곱셈 상수. 앞의 둘은 xxHash32의 소수와 같은 값이고, 셋째는 황금비 상수다. 값만 썼다 | Yann Collet, xxHash. https://github.com/Cyan4973/xxHash |
| `tools/loadgen/hist.c` | 고정 폭 칸 히스토그램과 분위수(순위 올림, 칸 위쪽 끝) | 일반적인 방법. 특정 출처 없음 |
| `server/src/server.c` | `epoll` 한 스레드 이벤트 루프 | Linux `epoll(7)` 문서의 사용법. 특정 코드를 옮기지 않음 |

## 5. 입력 정책이 착안한 공개 자료

정책을 처음 만들 때는 "공개 구현에서 착안했다"고만 적었다([protocol.md](protocol.md) 6.1절). 아래 표는 2026-11-28에 원문을 읽고 정책마다 가장 가까운 것을 찾아 맞춘 것이다. 규칙은 모두 이 프로젝트가 새로 정했다.

| 정책 | 가장 가까운 실제 기법 | 같은 점 | 다른 점 |
|---|---|---|---|
| 0 FIFO | 서버 입력 버퍼의 기본형. Rocket League [R1], VALORANT [R2] | 진행마다 입력 하나를 쓴다. 비면 직전 입력을 다시 쓴다 | 실제 쪽은 입력마다 진행 번호가 있고 버퍼를 줄이는 장치가 함께 있다. 정책 0은 도착 순서로만 쓰고 줄이는 장치가 없다 |
| 1 CatchUp | Rocket League의 "Downstream Throttle" [R1]: 버퍼가 차면 한 프레임에 입력 2개를 쓴다 | 서버가 한 진행에 2개까지 써서 버퍼를 줄인다 | Rocket League는 클라이언트 예측과 보정이 있다. 이 프로젝트는 예측이 없고, 2개 이상이면 바로 2개를 쓴다 |
| 2 DropLate | 늦은 입력을 버리는 규칙. Photon Quantum의 `Hard Tolerance` [R3], Unreal의 `net.UnreliableRPCQueueSize` [R4] | 오래된 입력을 버려 지연이 쌓이지 않게 한다 | 실제 쪽은 진행 번호로 늦었는지 본다. 이 프로젝트는 큐 길이로 본다 |
| 3 BudgetBurst | Source SDK 2013의 사용자 명령 처리 예산 [R5]: 진행마다 예산이 1씩 쌓이고, 예산 안에서 밀린 명령을 한꺼번에 처리한다 | 진행마다 쌓이는 예산, 상한, 몰아서 처리 | Source의 목적은 속도 조작 방지이고 상한이 24다. 이 프로젝트는 상한 4이고 큐가 비면 패들을 멈춘다 |
| 4 Adaptive | Overwatch의 time dilation [R6], Rocket League의 "Upstream Throttle" [R1], Unity Netcode for Entities의 명령 대기 시간 피드백 [R7] | 서버가 버퍼 상태를 알려 주고 클라이언트가 보내는 속도를 조금 바꾼다 | 실제 쪽은 클라이언트의 시뮬레이션 시계 전체를 빠르게 · 느리게 한다. 이 프로젝트는 입력을 보내는 간격만 0.97-1.03배로 바꾼다 |
| UDP 입력 묶음(방금 + 직전 3개) | Unity Netcode for Entities의 command stream [R8]: 최신 입력과 직전 3개를 함께 보낸다 | 손실에 대비해 입력을 겹쳐 보낸다. 개수도 같다 | 이 프로젝트는 개수가 4로 고정이다 |

- [R1] Jared Cone. *It IS Rocket Science! The Physics and Networking of Rocket League.* Psyonix, GDC 2018. 슬라이드. https://media.gdcvault.com/gdc2018/presentations/Cone_Jared_It_Is_Rocket.pdf
- [R2] Matt deWet, David Straily. *Peeking into VALORANT's Netcode.* Riot Games, 2020. https://technology.riotgames.com/news/peeking-valorants-netcode
- [R3] Photon Engine. *Quantum 3 - Config Files.* https://doc.photonengine.com/quantum/current/manual/config-files
- [R4] Epic Games. *Console Commands for Network Debugging in Unreal Engine.* https://dev.epicgames.com/documentation/en-us/unreal-engine/console-commands-for-network-debugging-in-unreal-engine
- [R5] Valve. *source-sdk-2013*, `src/game/server/player.cpp`. https://github.com/ValveSoftware/source-sdk-2013
- [R6] Timothy Ford. *'Overwatch' Gameplay Architecture and Netcode.* Blizzard, GDC 2017. https://www.gdcvault.com/play/1024001/-Overwatch-Gameplay-Architecture-and (강연 영상은 보지 않았다. 번역문 https://max2d.com/archives/956 을 읽었다)
- [R7] Unity. *Netcode for Entities 1.3 - Time synchronization.* https://docs.unity3d.com/Packages/com.unity.netcode@1.3/manual/time-synchronization.html
- [R8] Unity. *Netcode for Entities 1.3 - Command stream.* https://docs.unity3d.com/Packages/com.unity.netcode@1.3/manual/command-stream.html

[R5]의 코드는 읽기만 했다. 이 저장소에 옮긴 줄은 없다.

## 6. 지표와 조정 항목을 정할 때 본 자료

"실제 게임 서버가 무엇을 재고 무엇을 조정하는가"를 확인하려고 읽은 자료다.

- Valve. *Source Multiplayer Networking.* https://developer.valvesoftware.com/wiki/Source_Multiplayer_Networking
- Yahn W. Bernier. *Latency Compensating Methods in Client/Server In-game Protocol Design and Optimization.* Valve, GDC 2001. https://developer.valvesoftware.com/wiki/Latency_Compensating_Methods_in_Client/Server_In-game_Protocol_Design_and_Optimization
- Brent Randall. *VALORANT's 128-Tick Servers.* Riot Games, 2020. https://technology.riotgames.com/news/valorants-128-tick-servers
- Respawn Entertainment. *What Makes Apex Tick: A Developer Deep Dive into Servers and Netcode.* 2021. https://www.ea.com/games/apex-legends/news/servers-netcode-developer-deep-dive
- Gabriel Gambetta. *Fast-Paced Multiplayer.* https://www.gabrielgambetta.com/client-server-game-architecture.html
- Glenn Fiedler. *UDP vs. TCP* (2008), *Snapshot Interpolation* (2014), *Deterministic Lockstep* (2014). https://gafferongames.com/post/udp_vs_tcp/ · https://gafferongames.com/post/snapshot_interpolation/ · https://gafferongames.com/post/deterministic_lockstep/
- Photon Engine. *Fusion 2 - Network Project Config.* https://doc.photonengine.com/fusion/current/manual/network-project-config
- Mark Claypool, Kajal Claypool. *Latency and Player Actions in Online Games.* Communications of the ACM 49(11), 2006. https://web.cs.wpi.edu/%7Eclaypool/papers/precision-deadline/
- Tom Beigbeder 외. *The Effects of Loss and Latency on User Performance in Unreal Tournament 2003.* ACM NetGames 2004. https://web.cs.wpi.edu/%7Eclaypool/papers/ut2003/
- Shengmei Liu, Xiaokun Xu, Mark Claypool. *A Survey and Taxonomy of Latency Compensation Techniques for Network Computer Games.* ACM Computing Surveys 54(11s), 2022. https://web.cs.wpi.edu/%7Eclaypool/papers/lag-taxonomy/

구조를 정할 때 [ADR 0001](adr/0001-transport.md)과 [ADR 0002](adr/0002-game-interface.md)는 Nakama, Colyseus, Photon을 "방 단위 게임 서버"의 예로 이름만 든다. 그 제품들의 코드나 문서를 옮기지 않았다.

## 7. 측정 방법과 통계에서 본 자료

- `tc-netem` 설명서(지연 · 흔들림 · 손실 흉내, 한계). https://man7.org/linux/man-pages/man8/tc-netem.8.html
- Linux 커널 `net/sched/sch_netem.c`(흔들림이 균등분포로 뽑히는 방식). https://github.com/torvalds/linux/blob/master/net/sched/sch_netem.c
- HdrHistogram 설명 문서(빠진 측정이 나쁜 결과 쪽에 몰리는 문제, coordinated omission). https://github.com/HdrHistogram/HdrHistogram
- NIST/SEMATECH e-Handbook of Statistical Methods, Student t 임계값 표. https://www.itl.nist.gov/div898/handbook/eda/section3/eda3672.htm

이 자료들은 방법을 확인하는 데만 썼다. 코드는 가져오지 않았다.

## 8. AI 사용 고지

- 이 저장소의 코드, 테스트, 문서 초안은 AI 코딩 에이전트(Anthropic Claude)가 작성했다. [overview.md](overview.md) 2절에 같은 내용이 있다.
- 사람은 무엇을 만들지와 설계 결정, 직접 플레이 확인, 측정 결과 해석을 맡았다.
- AI가 쓴 코드는 자동 테스트(단위 · 통합 · Unity EditMode)와 부하 측정으로 확인했다. 확인 방법은 [overview.md](overview.md) 8절에 있다.
