using System.IO;
using Relay.Net;
using Relay.Session;
using UnityEngine;

namespace Relay.Lobby
{
    /// <summary>
    /// 명령줄 자동 실행: -autoplay quick|create|private|joincode=CODE [-transport udp|tcp], -shot 경로 -shotAt 초
    /// [-shotFrom start|match|matchend], -screen connect|env|list|create|network, -quitAfter 초, -autoRematch.
    /// 사람이 버튼을 누르는 것과 같은 LobbyController 메서드만 부른다. 옵션이 없으면 아무것도 하지 않는다.
    /// 방 행동은 사람처럼 UDP 묶기 결과가 나온 뒤에 한다(7장 묶기 1번). -transport는 quick · create · private가 만들거나 찾는
    /// 방의 전송 방식이며 기본은 udp다. UDP 방인데 묶이지 않았으면 TCP로 바꾸지 않고 오류를 띄운다.
    /// </summary>
    public sealed class AutoRun
    {
        private bool _quitting;
        private readonly LobbyController _lobby;
        private readonly string _autoplay;
        private readonly string _shotPath;
        private readonly float _shotDelay;
        private readonly string _shotFrom;
        private readonly float _quitAfter;
        private readonly bool _autoRematch;
        /// <summary>-transport 값. 잘못된 값이면 null이고 _transportError에 까닭이 있다.</summary>
        private readonly RoomTransport? _transport;
        private readonly string _transportError;

        private bool _welcomed;
        private bool _joined;
        private double _shotTime = -1;
        private bool _shotRequested;
        private bool _shotReported;
        private double _rematchTime = -1;
        /// <summary>-screen 값. 화면을 찍을 때까지 그 로비 화면을 열어 둔다(화면 확인용). connect · env는 접속 전 화면이다.</summary>
        private readonly string _screen;

        public AutoRun(LobbyController lobby, RunOptions o)
        {
            _lobby = lobby;
            _autoplay = o.Get("-autoplay");
            _shotPath = o.Get("-shot");
            // -shotAt은 기본으로 첫 MATCH_START로부터의 초다: 앱 시작 기준이면 접속 · 상대 대기 시간에 따라 경기 전 화면이 찍힐 수 있다.
            // -shotFrom start는 앱 시작 기준(로비 · 대기 화면), -shotFrom matchend는 첫 MATCH_END(0) 기준(결과 화면).
            _shotDelay = o.GetFloat("-shotAt") ?? 3f;
            _shotFrom = (o.Get("-shotFrom") ?? "match").ToLowerInvariant();
            if (_shotPath != null && _shotFrom == "start")
                _shotTime = _shotDelay;
            _quitAfter = o.GetFloat("-quitAfter") ?? 0f;
            _autoRematch = o.Has("-autoRematch");
            _screen = o.Get("-screen")?.ToLowerInvariant();
            string transport = (o.Get("-transport") ?? "udp").ToLowerInvariant();
            if (transport == "udp") _transport = RoomTransport.Udp;
            else if (transport == "tcp") _transport = RoomTransport.Tcp;
            else _transportError = "알 수 없는 -transport 값: " + o.Get("-transport") + " (udp|tcp)";
            if (_autoplay != null || _shotPath != null || _quitAfter > 0)
                lobby.Log.Write($"autorun autoplay={_autoplay ?? "-"} transport={_transport?.ToString() ?? "invalid"} " +
                                $"shot={_shotPath ?? "-"} shotAt={_shotDelay} quitAfter={_quitAfter} autoRematch={_autoRematch}");
        }

        /// <summary>WELCOME을 받았다. 방 행동은 묶기 결과가 나온 뒤 Tick에서 한 번 한다.</summary>
        public void OnWelcome() => _welcomed = true;

        private void TryAutoplay()
        {
            if (_autoplay == null || _joined || !_welcomed || _lobby.State != LobbyState.Lobby || !_lobby.BindSettled)
                return;
            _joined = true;
            _lobby.Log.Write($"autoplay after bind={_lobby.Bind}");
            string mode = _autoplay.ToLowerInvariant();
            if (_transport == null)
            {
                _lobby.ShowError(_transportError);
                return;
            }
            if (mode == "quick")
                _lobby.QuickJoin(_transport.Value);
            else if (mode == "create")
                _lobby.CreateRoom(false, _transport.Value);
            else if (mode == "private")
                _lobby.CreateRoom(true, _transport.Value);
            else if (mode.StartsWith("joincode="))
                _lobby.JoinByCode(_autoplay.Substring("joincode=".Length));
            else
                _lobby.ShowError("알 수 없는 -autoplay 값: " + _autoplay);
        }

        public void OnMatchStart()
        {
            if (_shotPath != null && _shotFrom == "match" && _shotTime < 0)
                _shotTime = Time.realtimeSinceStartupAsDouble + _shotDelay;
            _rematchTime = -1;
        }

        public void OnMatchEnd(byte reason)
        {
            if (_shotPath != null && _shotFrom == "matchend" && _shotTime < 0 && reason == Protocol.MatchEndByGame)
                _shotTime = Time.realtimeSinceStartupAsDouble + _shotDelay;
            // 결과 화면을 잠깐 보인 뒤 동의한다: 두 창이 같은 순간에 보내도 서버는 순서대로 처리한다.
            if (_autoRematch && reason == Protocol.MatchEndByGame)
                _rematchTime = Time.realtimeSinceStartupAsDouble + 2.0;
        }

        public void Tick()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (_screen != null && !_shotRequested)
                _lobby.View.Open(_screen);
            TryAutoplay();
            if (_shotTime >= 0 && !_shotRequested && now >= _shotTime)
            {
                _shotRequested = true;
                string dir = Path.GetDirectoryName(Path.GetFullPath(_shotPath));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                if (File.Exists(_shotPath))
                    File.Delete(_shotPath); // 지난 실행의 파일을 "찍힘"으로 착각하지 않게
                // 앱 안에서 찍는다: OS 캡처는 다른 창이 위에 있으면 그 창이 찍힌다.
                ScreenCapture.CaptureScreenshot(_shotPath);
                _lobby.Log.Write($"screenshot requested {_shotPath} state={_lobby.State}");
            }
            if (_shotRequested && !_shotReported && File.Exists(_shotPath))
            {
                _shotReported = true; // 파일은 프레임 끝에 비동기로 써지므로 생긴 뒤에 따로 남긴다
                _lobby.Log.Write($"screenshot written {_shotPath}");
            }
            if (_rematchTime >= 0 && now >= _rematchTime)
            {
                _rematchTime = -1;
                if (_lobby.ResultPhase)
                    _lobby.Rematch();
            }
            if (_quitAfter > 0 && !_quitting && now >= _quitAfter)
            {
                _quitting = true;
                _lobby.Log.Write($"quitAfter {_quitAfter}s reached");
                Application.Quit();
            }
        }
    }
}
