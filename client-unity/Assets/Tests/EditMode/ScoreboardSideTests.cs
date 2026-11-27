using NUnit.Framework;
using Pong.Game;
using Pong.Protocol;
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
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, () => { }, () => { });
                view.Setup(new PongSettings(), mySlot);
                view.SetFieldVisible(true);
                view.Draw(new PongPose { Score0 = 3, Score1 = 2 });
                Transform design = root.transform.Find("PongHud/Design1280");
                Text left = design.Find("ScoreLeft").GetComponent<Text>();
                Text right = design.Find("ScoreRight").GetComponent<Text>();
                Assert.AreEqual("3", left.text);
                Assert.AreEqual("2", right.text);
                Assert.AreEqual(mySlot == 0 ? MatchHud.Mine : MatchHud.Ink, left.color);
                Assert.AreEqual(mySlot == 1 ? MatchHud.Mine : MatchHud.Ink, right.color);
                Image paddle0 = design.Find("PongField/Paddle0").GetComponent<Image>();
                Image paddle1 = design.Find("PongField/Paddle1").GetComponent<Image>();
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
        public void ResultKeepsPhysicalScoreOrderAndOwnColor(int mySlot)
        {
            var camera = new GameObject("ResultCamera", typeof(Camera));
            var root = new GameObject("ResultUi", typeof(RectTransform));
            try
            {
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, () => { }, () => { });
                view.Setup(new PongSettings(), mySlot);
                view.ShowResult(4, 1);
                Transform result = root.transform.Find("PongHud/Design1280/ResultPanel");
                Assert.IsTrue(view.ResultVisible);
                Text left = result.Find("ResultScoreLeft").GetComponent<Text>();
                Text right = result.Find("ResultScoreRight").GetComponent<Text>();
                Assert.AreEqual("4", left.text);
                Assert.AreEqual("1", right.text);
                Assert.AreEqual(mySlot == 0 ? MatchHud.Mine : MatchHud.Ink, left.color);
                Assert.AreEqual(mySlot == 1 ? MatchHud.Mine : MatchHud.Ink, right.color);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(camera);
            }
        }
    }
}
