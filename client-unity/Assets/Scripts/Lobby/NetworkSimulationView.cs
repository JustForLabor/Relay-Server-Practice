using System.Globalization;
using Relay.Net;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Lobby
{
    /// <summary>연결 전에만 변경하는 개인 네트워크 조건. 방 규칙과 무관하다.</summary>
    public sealed class NetworkSimulationView
    {
        private readonly LobbyController _lobby;
        private readonly InputField _delay, _jitter, _loss, _seed;
        private readonly Button _apply;
        private readonly Text _note;

        public NetworkSimulationView(LobbyController lobby, RectTransform parent)
        {
            _lobby = lobby;
            NetworkSimulationSettings settings = lobby.Simulation;
            _delay = Number(parent, "Delay", "0–500 ms", settings.DelayMs, 3,
                "내 연결의 송신·수신 애플리케이션 프레임 각각에 적용하는 지연입니다. UDP bind는 제외합니다.");
            _jitter = Number(parent, "Jitter", "0–200 ms", settings.JitterMs, 3,
                "기본 지연 주변의 무작위 편차입니다. TCP는 순서를 보존하며 UDP는 순서가 바뀔 수 있습니다.");
            _loss = Number(parent, "UDP Loss", "0–30 %", settings.LossPercent, 2,
                "UDP 게임 프레임에만 적용합니다. TCP와 UDP bind는 손실 대상이 아닙니다.");
            _seed = Number(parent, "Seed", "정수", settings.Seed, 11,
                "개인 지연·지터·손실 난수 시드입니다. 같은 조건의 실험을 반복할 때 사용합니다.");
            _apply = UiKit.Button(parent, "적용", Apply);
            _note = UiKit.Label(parent, "", 16);
            UiKit.Tooltip(_note, "개인 조건은 접속 전에 적용하고 해당 연결 동안 고정됩니다. 방 공통 규칙은 방 만들기에서 선택합니다.");
            _delay.onValueChanged.AddListener(_ => _note.text = "변경됨 · 적용 필요");
            _jitter.onValueChanged.AddListener(_ => _note.text = "변경됨 · 적용 필요");
            _loss.onValueChanged.AddListener(_ => _note.text = "변경됨 · 적용 필요");
            _seed.onValueChanged.AddListener(_ => _note.text = "변경됨 · 적용 필요");
        }

        private static InputField Number(RectTransform parent, string label, string range, int value, int limit, string tooltip)
        {
            RectTransform row = UiKit.Row(parent, 44);
            Text title = UiKit.Label(row, label, 18);
            UiKit.Width(title, 180);
            UiKit.Tooltip(title, tooltip);
            InputField input = UiKit.Input(row, range, limit);
            input.text = value.ToString(CultureInfo.InvariantCulture);
            UiKit.Width(input, 220);
            UiKit.Label(row, range, 16);
            return input;
        }

        private bool TryValue(InputField field, string label, int min, int max, out int value)
        {
            if (!int.TryParse(field.text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                _lobby.ShowError(label + "는 정수로 입력하세요");
                return false;
            }
            if (value < min || value > max)
            {
                _lobby.ShowError($"{label} 범위: {min}–{max}");
                return false;
            }
            return true;
        }

        private void Apply()
        {
            if (_lobby.State != LobbyState.Offline)
            {
                _lobby.ShowError("연결 해제 후 적용하세요");
                return;
            }
            if (!TryValue(_delay, "Delay", 0, 500, out int delay) ||
                !TryValue(_jitter, "Jitter", 0, 200, out int jitter) ||
                !TryValue(_loss, "UDP Loss", 0, 30, out int loss) ||
                !TryValue(_seed, "Seed", int.MinValue, int.MaxValue, out int seed)) return;
            _lobby.SetSimulation(new NetworkSimulationSettings(delay, jitter, loss, seed));
            _note.text = "적용됨 · 내 연결";
        }

        public void Refresh()
        {
            bool editable = _lobby.State == LobbyState.Offline;
            _delay.interactable = _jitter.interactable = _loss.interactable = _seed.interactable = _apply.interactable = editable;
            if (!editable) _note.text = "내 연결 · 잠김";
            else if (_note.text == "내 연결 · 잠김" || _note.text.Length == 0) _note.text = "내 연결 · 미접속에서 변경";
        }
    }
}
