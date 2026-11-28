using System.Collections.Generic;
using Relay.Net;
using UnityEngine;

namespace Relay.Session
{
    /// <summary>
    /// 세션(접속 · 로비 · 방)이 게임 부분에 넘기는 일. overview 7절의 나눔 그대로:
    /// 세션은 접속 · 방 · 경기 시작 · 끝까지만 알고, 규칙 값과 GAME_IN · GAME_OUT의 뜻은 게임이 정한다.
    /// 모든 호출은 Unity 메인 스레드에서 온다.
    /// </summary>
    public interface IRoomGame
    {
        ushort GameId { get; }

        /// <summary>로비 화면 제목. 공통 로비는 게임 이름을 직접 쓰지 않는다.</summary>
        string Title { get; }

        /// <summary>
        /// 세션이 접속하기 전에 한 번 부른다. 게임은 여기서 자기 화면을 uiRoot 아래에 만들고 게임 전용 명령줄 옵션을 읽는다
        /// (자동 실행이 WELCOME 직후 방을 만들 때 그 값이 이미 있어야 한다). 로비 화면은 이 뒤에 만들어져 게임 화면 위에 놓인다.
        /// </summary>
        void Attach(IRoomSession session, RectTransform uiRoot);

        /// <summary>방을 만들 때 보낼 settings 바이트. null이면 0바이트(서버 기본값).</summary>
        byte[] CreateSettings();

        /// <summary>보내기 전 검사. 문제가 있으면 사람이 읽을 문장, 없으면 null.</summary>
        string ValidateSettings();

        /// <summary>
        /// 방 생성 화면 왼쪽 열에서 공개 범위 아래에 놓이는 게임 규칙 칸(Pong: 승리 점수 · 상대).
        /// parent는 폭 440의 빈 사각형이고 왼쪽 위가 (0, 0)이다. 공개 범위와 Transport는 로비가 그린다.
        /// </summary>
        void BuildRoomBasics(RectTransform parent);

        /// <summary>
        /// 네트워크 설정 화면 오른쪽 열(Pong: Input Buffer 정책). parent는 폭 576의 빈 사각형이다.
        /// 여기서 고른 값은 ApplyRoomNetwork(true) 뒤에만 방 생성에 쓰인다.
        /// </summary>
        void BuildRoomNetwork(RectTransform parent);

        /// <summary>네트워크 설정 화면을 닫는다. confirm이면 고른 값을 쓰고, 아니면 버리고 화면을 이전 값으로 되돌린다.</summary>
        void ApplyRoomNetwork(bool confirm);

        /// <summary>방 생성 화면의 네트워크 요약에서 Transport 뒤에 붙는 짧은 값(Pong: 입력 정책 이름).</summary>
        string RoomNetworkSummary { get; }

        /// <summary>
        /// 들어간 방(ROOM_JOINED)의 게임 규칙을 대기 화면에 보일 (라벨, 값) 목록. 두 개까지 보인다.
        /// 전송 방식 같은 공통 값은 넣지 않는다(로비가 앞에 놓는다).
        /// </summary>
        IReadOnlyList<KeyValuePair<string, string>> RoomFacts { get; }

        void OnRoomJoined(RoomJoined joined);
        void OnPlayerJoined(int slot);
        void OnPlayerLeft(int slot);
        void OnMatchStart(uint startTick);
        void OnMatchEnd(byte reason);
        void OnRematchVoted(int slot);
        /// <param name="arrivalMs">이 데이터가 도착한 시각(RelayClock ms, 수신 스레드 기준 · 흉내 낸 지연 포함). 모르면 NaN.</param>
        void OnGameOut(byte[] payload, double arrivalMs);

        /// <summary>방에서 나왔다(나가기 · 연결 끊김). 화면을 지운다.</summary>
        void OnLeftRoom();
    }
}
