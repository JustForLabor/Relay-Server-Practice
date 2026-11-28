using System;
using UnityEngine.UI;

namespace Relay.UI
{
    /// <summary>여럿 중 하나를 고르는 버튼 묶음(세그먼트 · 탭 · 라디오 목록). 모양만 맡고 고른 값의 뜻은 만든 쪽이 정한다.</summary>
    public sealed class UiChoice
    {
        private readonly Button[] _buttons;
        private readonly Action<Button, bool> _style;

        public int Selected { get; private set; } = -1;
        public int Count => _buttons.Length;
        public Button this[int index] => _buttons[index];

        public UiChoice(Button[] buttons, Action<Button, bool> style)
        {
            _buttons = buttons;
            _style = style;
            Select(-1);
        }

        /// <summary>index 칸을 고른 모양으로 바꾼다. 콜백은 부르지 않는다. -1이면 아무것도 고르지 않은 모양.</summary>
        public void Select(int index)
        {
            Selected = index;
            for (int i = 0; i < _buttons.Length; i++) _style(_buttons[i], i == index);
        }
    }
}
