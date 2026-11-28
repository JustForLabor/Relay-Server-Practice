using NUnit.Framework;
using Pong.Game;
using Pong.Protocol;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Tests
{
    public sealed class ScoreboardSideTests
    {
        [TestCase(0)]
        [TestCase(1)]
        public void DisplayedScoresStayOnPhysicalPaddleSidesAndOwnSideIsYellow(int mySlot)
        {
            var camera = new GameObject("ScoreCamera", typeof(Camera));
            var root = new GameObject("ScoreUi", typeof(RectTransform));
            try
            {
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, "Relay Pong", () => { }, () => { });
                view.Setup(new PongSettings(), mySlot);
                view.SetVisible(true);
                view.Draw(new PongPose { Score0 = 3, Score1 = 2 });
                Transform match = root.transform.Find("PongHud/Design1280/Match");
                Text left = match.Find("ScoreLeft").GetComponent<Text>();
                Text right = match.Find("ScoreRight").GetComponent<Text>();
                Assert.AreEqual("3", left.text);
                Assert.AreEqual("2", right.text);
                Assert.AreEqual(mySlot == 0 ? UiKit.Mine : UiKit.Ink, left.color);
                Assert.AreEqual(mySlot == 1 ? UiKit.Mine : UiKit.Ink, right.color);
                Image paddle0 = match.Find("PongField/Paddle0").GetComponent<Image>();
                Image paddle1 = match.Find("PongField/Paddle1").GetComponent<Image>();
                Assert.AreEqual(left.color, paddle0.color);
                Assert.AreEqual(right.color, paddle1.color);
                Assert.Less(left.rectTransform.anchoredPosition.x, right.rectTransform.anchoredPosition.x);
                Assert.Less(paddle0.rectTransform.anchoredPosition.x, paddle1.rectTransform.anchoredPosition.x);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(camera);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        public void ResultKeepsPhysicalScoreOrderOwnColorAndNameSides(int mySlot)
        {
            var camera = new GameObject("ResultCamera", typeof(Camera));
            var root = new GameObject("ResultUi", typeof(RectTransform));
            try
            {
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, "Relay Pong", () => { }, () => { });
                view.Setup(new PongSettings(), mySlot);
                view.ShowResult(4, 1);
                Transform result = root.transform.Find("PongHud/Design1280/Result");
                Assert.IsTrue(view.ResultVisible);
                Assert.IsFalse(root.transform.Find("PongHud/Design1280/Match").gameObject.activeSelf, "the result replaces the match surface");
                Text left = result.Find("ResultScoreLeft").GetComponent<Text>();
                Text right = result.Find("ResultScoreRight").GetComponent<Text>();
                Assert.AreEqual("4", left.text);
                Assert.AreEqual("1", right.text);
                Assert.AreEqual(mySlot == 0 ? UiKit.Mine : UiKit.Ink, left.color);
                Assert.AreEqual(mySlot == 1 ? UiKit.Mine : UiKit.Ink, right.color);
                // 이름표도 점수와 같은 쪽에 선다: 내가 오른쪽 플레이어면 "나"가 오른쪽이다.
                Assert.AreEqual(mySlot == 0 ? "나" : "상대", result.Find("ResultLeftLabel").GetComponent<Text>().text);
                Assert.AreEqual(mySlot == 1 ? "나" : "상대", result.Find("ResultRightLabel").GetComponent<Text>().text);
                Assert.AreEqual(mySlot == 0 ? "승리" : "패배", result.Find("ResultTitle").GetComponent<Text>().text);

                // 재경기 동의는 동의한 사람 쪽 이름표 아래에 보이고, 내가 동의하면 버튼이 잠긴다.
                var votes = new bool[2];
                votes[1 - mySlot] = true;
                view.ShowVotes(votes);
                Text otherVote = result.Find(mySlot == 0 ? "ResultRightVote" : "ResultLeftVote").GetComponent<Text>();
                Text myVote = result.Find(mySlot == 0 ? "ResultLeftVote" : "ResultRightVote").GetComponent<Text>();
                Button rematch = result.Find("RematchButton").GetComponent<Button>();
                Assert.AreEqual("재경기 동의", otherVote.text);
                Assert.AreEqual("", myVote.text);
                Assert.IsTrue(rematch.interactable);
                votes[mySlot] = true;
                view.ShowVotes(votes);
                Assert.AreEqual("재경기 동의", myVote.text);
                Assert.IsFalse(rematch.interactable);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(camera);
            }
        }
    }
}
