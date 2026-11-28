using System;
using Relay.Net;

namespace Relay.Session
{
    /// <summary>
    /// 게임 부분이 세션(접속 · 로비 · 방)에 할 수 있는 일 전부. 연결 · 방 상태 기계 · 로비 화면은 여기로 보이지 않는다.
    /// 모든 호출은 Unity 메인 스레드에서 한다.
    /// </summary>
    public interface IRoomSession
    {
        /// <summary>이 실행의 명령줄 옵션. 게임 전용 옵션(-bot, -winScore 등)도 여기서 읽는다.</summary>
        RunOptions Options { get; }

        /// <summary>이 실행의 로그(-log).</summary>
        RunLog Log { get; }

        /// <summary>이 연결에 적용한 네트워크 조건. 접속 중에는 바뀌지 않는다.</summary>
        NetworkSimulationSettings Simulation { get; }

        /// <summary>접속한 서버 주소 · 포트. 게임이 같은 서버에 봇 상대를 접속시킬 때 쓴다.</summary>
        string Host { get; }
        int Port { get; }

        /// <summary>WELCOME에서 받은 이 게임의 정보(인원 · tick_hz). WELCOME 전이거나 서버에 없으면 null.</summary>
        GameInfo Game { get; }

        /// <summary>들어간 방의 전송 방식(ROOM_JOINED). 방 밖이면 null.</summary>
        RoomTransport? Transport { get; }

        /// <summary>
        /// PONG을 받을 때마다 왕복 시간(ms, 1ms 미만도 그대로)과 그 PONG이 실제로 온 길. 끝 시각은 PONG의 수신 스레드 도착
        /// (네트워크 조건이 켜져 있으면 흉내 낸 도착)이라 화면 프레임 대기는 들지 않는다. UDP 방 안에서는 PING을 UDP로 보내
        /// 게임 데이터와 같은 길의 왕복을 잰다(7장 UDP PING). 사라진 UDP PONG은 표본이 없을 뿐이다.
        /// </summary>
        event Action<double, RoomTransport> PingReceived;

        /// <summary>
        /// GAME_IN을 방의 전송 방식으로 보낸다(7장 표). 형식은 게임이 Transport를 보고 고른다.
        /// 방 밖이거나 UDP 송신에 실패하면 false. UDP 송신 실패는 오류로 띄우지 않고 TCP로 바꿔 보내지도 않는다.
        /// </summary>
        bool SendGameIn(byte[] payload);

        /// <summary>REMATCH를 보낸다(5.5절).</summary>
        void Rematch();

        /// <summary>방에서 나간다(LEAVE_ROOM). 방 밖이면 아무것도 하지 않는다.</summary>
        void LeaveRoom();

        /// <summary>화면 아래 오류 줄에 띄우고 로그에 남긴다.</summary>
        void ShowError(string text);
    }
}
