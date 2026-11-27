using System.Globalization;
using Relay.Net;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Lobby
{
    /// <summary>
    /// 서버 주소 · 포트 · 접속과 이 연결의 UDP 묶기 상태. 게임 데이터의 전송 방식은 방이 정하므로(7장) 여기서 고르지 않는다.
    /// </summary>
    public sealed class ConnectionOptionsView
    {
        private readonly LobbyController _lobby;
        private readonly InputField _host, _port;
        private readonly Button _connect;
        private readonly Text _bindStatus;

        public ConnectionOptionsView(LobbyController lobby, RectTransform parent)
        {
            _lobby = lobby;
            RectTransform row = UiKit.Row(parent, 44);
            UiKit.Width(UiKit.Label(row, "서버 주소", 17), 120);
            _host = UiKit.Input(row, "호스트 주소", 253);
            _host.text = lobby.Host;
            row = UiKit.Row(parent, 44);
            UiKit.Width(UiKit.Label(row, "포트", 17), 120);
            _port = UiKit.Input(row, "1–65535", 5);
            _port.text = lobby.Port.ToString(CultureInfo.InvariantCulture);
            row = UiKit.Row(parent, 44);
            UiKit.Width(UiKit.Label(row, "UDP", 17), 120);
            _bindStatus = UiKit.Label(row, "", 17);
            UiKit.Tooltip(_bindStatus, "접속하면 같은 포트의 UDP로 자동 연결을 시도합니다. 2초 안에 연결되지 않으면 " +
                "UDP 방은 서버가 거절하므로 TCP 방만 만들고 들어갈 수 있습니다. 방·득점 등 신뢰 메시지는 항상 TCP입니다.");
            _connect = UiKit.Button(parent, "접속", Connect);
        }

        public void Connect()
        {
            if (_lobby.State != LobbyState.Offline)
            {
                _lobby.Disconnect();
                return;
            }
            if (!int.TryParse(_port.text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
            {
                _lobby.ShowError("포트는 1–65535 정수로 입력하세요");
                return;
            }
            if (_lobby.ConfigureConnection(_host.text, port, _lobby.Simulation)) _lobby.Connect();
        }

        public void Refresh()
        {
            bool offline = _lobby.State == LobbyState.Offline;
            _host.interactable = _port.interactable = offline;
            UiKit.SetButtonText(_connect, offline ? "접속" : _lobby.State == LobbyState.Connecting ? "취소" : "연결 해제");
            _bindStatus.text = BindText(_lobby.Bind);
            _bindStatus.color = _lobby.Bind == UdpState.Failed ? UiKit.ErrorColor : _lobby.Bind == UdpState.Bound ? UiKit.InkColor : UiKit.MutedColor;
        }

        /// <summary>이 연결의 UDP 묶기 상태 한 줄. 로비 상단 상태 줄도 같은 글을 쓴다.</summary>
        public static string BindText(UdpState bind)
        {
            switch (bind)
            {
                case UdpState.Bound: return "UDP 연결됨";
                case UdpState.Binding: return "UDP 확인 중";
                case UdpState.Failed: return "UDP 사용 불가 · TCP 방만";
                default: return "접속 후 확인";
            }
        }
    }
}
