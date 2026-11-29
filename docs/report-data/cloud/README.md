# 실제 인터넷 측정 (2026-11-28)

서버를 Oracle Cloud에 올리고 다른 네트워크의 PC에서 접속해 잰 자료다. 결과 표는 [보고서](../../report.md) 6.1절에 있다.

| 항목 | 값 |
|---|---|
| 서버 | Oracle Cloud VM.Standard.E2.1.Micro(Always Free), 리전 South Korea North(춘천), Oracle Linux 9, 메모리 1GB |
| 서버 프로그램 | `make dist`로 만든 정적 링크 실행 파일. sha256 `ab10df7de79ac2348bfa8a942215b363aaa0d4e2225376af981fdddcffe7b2c8`([v6](../v6)을 잰 것과 같은 파일) |
| 실행 | `relay-server --port 7777 --stats-interval 10` (systemd 서비스) |
| 측정 도구 | 집 PC(Windows, Docker `gcc:14`)의 `tools/loadgen`. 커밋 `b21ac29` |
| 조건 | 봇 20명(방 10개), 측정 30초, 접속 나눠 열기 2초, 준비 3초, `--seed 1`, `--phase-spread` |
| 회차 | 전송 2개(TCP · UDP) × 입력 정책 5개 = 10번. 조건마다 한 번 |
| 네트워크 | 흉내 없음. 집 인터넷에서 서버까지 왕복 시간 가운데 값 6-7ms |

파일 이름은 `<전송>_p<정책 번호>.json`이다. 형식은 [v6](../v6)의 `loadgen.json`과 같다.

조건마다 한 번만 잰 값이다. 다른 네트워크에서 접속과 경기가 되는지 확인하는 자료이고, 정책 사이의 작은 차이를 가리는 자료가 아니다.
