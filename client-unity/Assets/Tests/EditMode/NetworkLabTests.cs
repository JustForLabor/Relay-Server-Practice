using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Pong.Game;
using Pong.Protocol;
using Relay.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Tests
{
    public class NetworkLabTests
    {
        [Test]
        public void Settings_Require26BytesAndKnownPolicy()
        {
            Assert.AreEqual(0, PongSettings.Parse(Array.Empty<byte>()).input_policy);
            Assert.Throws<ProtocolException>(() => PongSettings.Parse(new byte[25]));
            for (int policy = 0; policy < 5; policy++)
            {
                byte[] bytes = new PongSettings { input_policy = policy }.ToBytes();
                Assert.AreEqual(26, bytes.Length);
                Assert.AreEqual(policy, bytes[25]);
                Assert.AreEqual(policy, PongSettings.Parse(bytes).input_policy);
            }
            byte[] invalid = new PongSettings().ToBytes();
            invalid[25] = 5;
            Assert.Throws<ProtocolException>(() => PongSettings.Parse(invalid));
            Assert.IsNotNull(new PongSettings { input_policy = -1 }.Validate());
        }

        [Test]
        public void Feedback_ParsesAllCountersAndRejectsWrongLengths()
        {
            byte[] bytes = new PayloadWriter(38).U8(3).U32(90).U8(2).U32(99)
                .U32(70).U32(20).U32(11).U32(5).U32(3).U8(15).U16(21).U8(3).U32(7).Done();
            PongFeedback f = PongFeedback.Parse(bytes);
            Assert.AreEqual(90u, f.Tick);
            Assert.AreEqual(2, f.QueueDepth);
            Assert.AreEqual(99u, f.LastReceivedSeq);
            Assert.AreEqual(70u, f.AppliedTotal);
            Assert.AreEqual(20u, f.RepeatedTotal);
            Assert.AreEqual(11u, f.ExtraTotal);
            Assert.AreEqual(5u, f.LateDroppedTotal);
            Assert.AreEqual(3u, f.OverflowDroppedTotal);
            Assert.AreEqual(15, f.WindowTicks);
            Assert.AreEqual(21, f.QueueDepthSum);
            Assert.AreEqual(3, f.QueueDepthMax);
            Assert.AreEqual(7u, f.StoppedTotal);
            Assert.AreEqual(1.4, f.QueueWindowMean, 1e-9);
            CollectionAssert.AreEqual(bytes, f.ToGameOut());
            Assert.AreEqual(PongIds.FeedbackLength, bytes.Length);
            byte[] old = new byte[34];
            Array.Copy(bytes, old, 34);
            Assert.Throws<ProtocolException>(() => PongFeedback.Parse(old), "old 34-byte feedback is rejected");
            Assert.Throws<ProtocolException>(() => PongFeedback.Parse(new byte[37]));
            byte[] badMax = (byte[])bytes.Clone();
            badMax[33] = 5;
            Assert.Throws<ProtocolException>(() => PongFeedback.Parse(badMax), "queue_depth_max over the cap of 4");
            Assert.IsTrue(double.IsNaN(new PongFeedback { WindowTicks = 0, QueueDepthSum = 0 }.QueueWindowMean),
                "empty window has no mean, not 0");
        }

        [Test]
        public void Simulation_SameSeedGivesSameLossAndDeliveryOrder()
        {
            var settings = new NetworkSimulationSettings(100, 150, 30, 42);
            var a = new SimulatedFrameQueue<int>(settings, 1);
            var b = new SimulatedFrameQueue<int>(settings, 1);
            for (int i = 0; i < 100; i++)
                Assert.AreEqual(a.Enqueue(i, i * .001, true, true), b.Enqueue(i, i * .001, true, true));
            var first = Drain(a, 2);
            CollectionAssert.AreEqual(first, Drain(b, 2));
            Assert.That(first.Count, Is.GreaterThan(0).And.LessThan(100));
            Assert.That(a.Dropped, Is.GreaterThan(0));
            bool reordered = false;
            for (int i = 1; i < first.Count; i++)
                reordered |= first[i] < first[i - 1];
            Assert.IsTrue(reordered, "UDP jitter must permit reordering");
        }

        [Test]
        public void Simulation_TcpNeverDropsAndPreservesFifoWithJitter()
        {
            var q = new SimulatedFrameQueue<int>(new NetworkSimulationSettings(50, 200, 30, 1), 0);
            for (int i = 0; i < 100; i++)
                Assert.IsTrue(q.Enqueue(i, i * .001, false, i % 2 == 0));
            var expected = new List<int>();
            for (int i = 0; i < 100; i++) expected.Add(i);
            CollectionAssert.AreEqual(expected, Drain(q, 2));
            Assert.AreEqual(0, q.Dropped);
        }

        [Test]
        public void Simulation_FlushGameKeepsControlAndClearResetsDeadline()
        {
            var q = new SimulatedFrameQueue<int>(new NetworkSimulationSettings(500, 0, 0, 1), 0);
            q.Enqueue(1, 0, false, true);
            q.Enqueue(2, 0, false, false);
            q.ClearGame();
            CollectionAssert.AreEqual(new[] { 2 }, Drain(q, 1));
            q.Enqueue(3, 100, false, true);
            q.Clear();
            q.Enqueue(4, 0, false, true);
            CollectionAssert.AreEqual(new[] { 4 }, Drain(q, .6));
        }

        [Test]
        public void Simulation_MatchStartFlushPreservesAlreadyQueuedNewMatchFrames()
        {
            var q = new SimulatedFrameQueue<RelayEvent>(new NetworkSimulationSettings(200, 0, 0, 1), 1);
            q.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.MatchStart, new byte[4]), null), 0, false, false);
            q.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.GameOut, new byte[] { PongIds.OutInputFeedback }), null), 0, false, true);
            q.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.GameOut, new byte[] { PongIds.OutState }), null), .01, false, true);
            Assert.IsTrue(q.TryDequeue(.3, out RelayEvent start));
            Assert.AreEqual(MsgType.MatchStart, start.Frame.Type);
            q.ClearGameBefore(q.LastDequeuedOrdinal);
            Assert.IsTrue(q.TryDequeue(.3, out RelayEvent feedback), "tick-0 feedback is after MATCH_START, not stale");
            Assert.AreEqual(PongIds.OutInputFeedback, feedback.Frame.Payload[0]);
            Assert.IsTrue(q.TryDequeue(.3, out RelayEvent state), "already queued current-match TCP STATE must not be dropped");
            Assert.AreEqual(PongIds.OutState, state.Frame.Payload[0]);
            Assert.IsFalse(q.TryDequeue(.3, out _));
        }

        [Test]
        public void Simulation_RemoteClosedIsDeliveredAfterEarlierReliableErrorAndMatchEnd()
        {
            var q = new SimulatedFrameQueue<RelayEvent>(new NetworkSimulationSettings(300, 200, 30, 42), 1);
            q.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.Error, new byte[0]), null), 0, false, false);
            q.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.MatchEnd, new byte[1]), null), .001, false, false);
            q.Enqueue(new RelayEvent(RelayEventKind.Closed, default, "server closed"), .002, false, false);
            Assert.IsFalse(q.TryDequeue(0, out _), "remote close must not bypass application delay");
            Assert.IsTrue(q.TryDequeue(1, out RelayEvent error));
            Assert.AreEqual(MsgType.Error, error.Frame.Type);
            Assert.IsTrue(q.TryDequeue(1, out RelayEvent end));
            Assert.AreEqual(MsgType.MatchEnd, end.Frame.Type);
            Assert.IsTrue(q.TryDequeue(1, out RelayEvent close));
            Assert.AreEqual(RelayEventKind.Closed, close.Kind);
        }

        [Test]
        public void Acknowledgements_CumulativeSampleEverySequenceUpToTheAckLikeLoadgen()
        {
            var metrics = new LabMetrics();
            metrics.Reset(10, 0, 100, 30);
            for (uint seq = 1; seq <= 4; seq++) metrics.InputGenerated(seq, 10 + seq * .01, "TCP");
            metrics.State(St(4), 10.2, 10.2, "TCP");
            Assert.AreEqual(1, metrics.AckSamples, "the breakdown uses the named sequence only");
            Assert.AreEqual(4, metrics.CumSamples, "skipped 1..3 are sampled at the STATE that first covered them");
            Assert.AreEqual(3u, metrics.SkippedSequences);
            Assert.AreEqual(4u, metrics.LastAcknowledged);
            Assert.AreEqual(160, metrics.Response.Latest, .0001);
            Assert.AreEqual((190 + 180 + 170 + 160) / 4.0, metrics.Response.Shown(10.2), .0001, "shown value is the mean, not the shortest sample");
            Assert.AreEqual(1, metrics.ResponseCoverage, 1e-9);
            metrics.State(St(4), 10.3, 10.3, "TCP");
            metrics.State(St(2), 10.4, 10.4, "UDP");
            Assert.AreEqual(4, metrics.CumSamples, "repeated or older ack: no sample");
            metrics.State(St(7), 10.5, 10.5, "UDP");
            Assert.AreEqual(1, metrics.AckSamples);
            Assert.AreEqual(4, metrics.CumSamples, "5..7 were never generated");
            Assert.AreEqual(1, metrics.UnknownAcknowledgements);
            Assert.AreEqual(5u, metrics.SkippedSequences);
        }

        [Test]
        public void Metrics_ResetClearsSamplesPendingFeedbackAndCounters()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 4, 100, 30);
            metrics.InputGenerated(1, .1, "UDP");
            metrics.State(St(1), .2, .2, "UDP");
            metrics.Ping(100, .3, "UDP");
            metrics.Feedback(new PongFeedback { QueueDepth = 3, ExtraTotal = 8 }, .4);
            metrics.Reset(1, 0, 100, 30);
            Assert.AreEqual(0, metrics.AckSamples);
            Assert.AreEqual(0u, metrics.LastAcknowledged);
            Assert.IsFalse(metrics.HasFeedback);
            Assert.IsFalse(metrics.HasBreakdown, "previous match's decomposition is not shown");
            Assert.IsTrue(double.IsNaN(metrics.Response.Latest));
            Assert.IsTrue(double.IsNaN(metrics.Rtt.Latest));
            Assert.IsTrue(double.IsNaN(metrics.Interarrival.Latest));
            metrics.State(St(1), 1.2, 1.2, "TCP");
            Assert.AreEqual(0, metrics.AckSamples, "old-match generation timestamp must not survive reset");
            Assert.AreEqual(1, metrics.UnknownAcknowledgements);
            metrics.Clear();
            Assert.IsFalse(metrics.Started, "disconnect clears match ownership and export state");
            Assert.AreEqual(0, metrics.RecordCount);
        }

        [Test]
        public void AdaptivePacing_StarvationSpeedsUpBacklogSlowsDownStaleIsBaseline()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 4, 100, 30);
            Assert.AreEqual(1, metrics.IntervalScale(0));
            // 구간에 빈 진행(반복)이 3번: 큐가 있어도 빨리 보내 굶지 않게 한다
            metrics.Feedback(new PongFeedback { RepeatedTotal = 3, WindowTicks = 15, QueueDepthSum = 15 }, 1);
            Assert.AreEqual(.97, metrics.IntervalScale(1.5));
            // 반복 증가 0, 구간 평균 큐 8/15 > 0.5: 늦게 보내 큐를 줄인다
            metrics.Feedback(new PongFeedback { RepeatedTotal = 3, WindowTicks = 15, QueueDepthSum = 8 }, 2);
            Assert.AreEqual(1.03, metrics.IntervalScale(2.5));
            // 반복 증가 0, 평균 7/15 <= 0.5: 그대로
            metrics.Feedback(new PongFeedback { RepeatedTotal = 3, WindowTicks = 15, QueueDepthSum = 7 }, 3);
            Assert.AreEqual(1, metrics.IntervalScale(3.5));
            metrics.Feedback(new PongFeedback { RepeatedTotal = 3, WindowTicks = 15, QueueDepthSum = 30 }, 4);
            Assert.AreEqual(1, metrics.IntervalScale(6.01), "2초 넘게 피드백이 없으면 1배");
            metrics.Reset(6, 0, 100, 30);
            metrics.Feedback(new PongFeedback { RepeatedTotal = 9, WindowTicks = 15 }, 6);
            Assert.AreEqual(1, metrics.IntervalScale(6.1), "only Adaptive may alter send cadence");
        }

        [Test]
        public void Csv_RecordsValidityRoomTransportAndSimulationWithoutInventingSamples()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 2, 100, 30);
            metrics.RoomTransport = "UDP";
            metrics.State(St(3), .1, .1, "UDP");
            var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            metrics.WriteCsv(text, new NetworkSimulationSettings(90, 20, 5, 42));
            string csv = text.ToString();
            StringAssert.Contains("valid", csv);
            StringAssert.Contains("Deadline", csv);
            StringAssert.Contains(",UDP,", csv);
            StringAssert.Contains(",90,20,5,42,", csv);
            StringAssert.Contains("ack_unknown,0,", csv);
            string[] lines = csv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(5, lines.Length); // header + match begin + first STATE interarrival + tick_late + unknown exact ack
            foreach (string line in lines) Assert.AreEqual(28, line.Split(',').Length);
            string[] unknown = lines[4].Split(',');
            Assert.AreEqual("UDP", unknown[2]);
            Assert.AreEqual("0", unknown[10]);
            Assert.AreEqual("", unknown[11], "invalid latency must be blank, not a fabricated zero");
            Assert.AreEqual("2", unknown[15], "seq 1 and 2 have no individually observed ack");
            Assert.AreEqual("", unknown[18], "no server feedback means N/A queue, never zero");
            Assert.AreEqual("", unknown[25], "no server feedback means N/A stopped count");
            Assert.AreEqual("input_generation_before_app_simulation", unknown[26]);
            Assert.AreEqual("UDP", unknown[27], "room_transport is the room's rule on every row");
        }

        [Test]
        public void Csv_InputGenerationHasTimestampButNoFabricatedMeasurement()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "TCP");
            var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            metrics.WriteCsv(text, new NetworkSimulationSettings(0, 0, 0, 1));
            string[] lines = text.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string[] generated = lines[2].Split(',');
            Assert.AreEqual("0.100000", generated[1]);
            Assert.AreEqual("input_generated", generated[9]);
            Assert.AreEqual("0", generated[10]);
            Assert.AreEqual("", generated[11]);
            Assert.AreEqual("1", generated[12]);
        }

        [Test]
        public void Acknowledgements_BoundedHistoryCollisionIsUnknownNotWrongLatency()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "TCP");
            metrics.InputGenerated(8193, .2, "UDP");
            metrics.State(St(1), .3, .3, "TCP");
            Assert.AreEqual(0, metrics.AckSamples);
            Assert.AreEqual(1, metrics.UnknownAcknowledgements);
            metrics.State(St(8193), .4, .4, "UDP");
            Assert.AreEqual(1, metrics.AckSamples);
            Assert.AreEqual(200, metrics.Response.Latest, .0001);
        }

        [Test]
        public void RecentSeries_DoesNotRenderMissingOrExpiredSamplesAsZero()
        {
            var series = new MetricSeries();
            Assert.IsTrue(double.IsNaN(series.Latest));
            Assert.IsFalse(series.Recent(0));
            series.Add(1, 90);
            Assert.IsTrue(series.Recent(11));
            Assert.IsFalse(series.Recent(11.001));
            series.Add(12, 120);
            Assert.AreEqual(1, series.Count);
            Assert.AreEqual(120, series.Latest);
            series.Clear();
            Assert.IsFalse(series.Recent(12));
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator FieldAndMovingPiecesShareUniformCanvasCoordinates()
        {
            foreach (Vector2Int resolution in new[] { new Vector2Int(1280, 800), new Vector2Int(1600, 900), new Vector2Int(800, 600) })
            {
            int width = resolution.x, height = resolution.y;
            var cameraObject = new GameObject("FieldTestCamera", typeof(Camera));
            var uiObject = new GameObject("FieldTestUi", typeof(RectTransform), typeof(Canvas));
            uiObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            RectTransform root = (RectTransform)uiObject.transform;
            root.sizeDelta = new Vector2(width, height);
            try
            {
                Camera camera = cameraObject.GetComponent<Camera>();
                var view = new PongView(camera, root, "Relay Pong", () => { }, () => { });
                view.Setup(new PongSettings(), 0);
                view.SetVisible(true);
                view.DrawInitial();
                Canvas.ForceUpdateCanvases();
                yield return null;
                RectTransform design = (RectTransform)root.Find("PongHud/Design1280");
                RectTransform field = (RectTransform)design.Find("Match/PongField");
                RectTransform ball = (RectTransform)field.Find("Ball");
                RectTransform left = (RectTransform)field.Find("Paddle0");
                RectTransform right = (RectTransform)field.Find("Paddle1");
                Assert.AreEqual(new Vector2(640, 480), field.rect.size);
                Assert.AreEqual(new Vector2(320, -128), field.anchoredPosition);
                float scale = Mathf.Min(width / 1280f, height / 800f);
                Assert.AreEqual(scale, design.localScale.x, .0001f);
                Assert.AreEqual(scale, design.localScale.y, .0001f);
                Assert.AreEqual(new Vector2(320, -240), ball.anchoredPosition);
                Assert.Less(Vector2.Distance(new Vector2(16, -240), left.anchoredPosition), .0001f);
                Assert.Less(Vector2.Distance(new Vector2(624, -240), right.anchoredPosition), .0001f);
                Assert.AreEqual(ball.rect.width, ball.rect.height, .0001f);
                Assert.AreEqual(new Rect(0, 0, 1, 1), camera.rect);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(uiObject);
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        public void ResultHud_UsesReliableFinalScoresDespiteStaleStateAndResetsOnRematch(int mySlot)
        {
            var cameraObject = new GameObject("ResultScoreTestCamera", typeof(Camera));
            var uiObject = new GameObject("ResultScoreTestUi", typeof(RectTransform));
            try
            {
                var view = new PongView(cameraObject.GetComponent<Camera>(), (RectTransform)uiObject.transform, "Relay Pong", () => { }, () => { });
                Transform design = uiObject.transform.Find("PongHud/Design1280/Match");
                Text left = design.Find("ScoreLeft").GetComponent<Text>();
                Text right = design.Find("ScoreRight").GetComponent<Text>();
                view.Setup(new PongSettings(), mySlot);
                view.DrawInitial();
                Assert.AreEqual("0", left.text);
                Assert.AreEqual("0", right.text);

                view.ShowResult(0, 1);
                Assert.AreEqual("0", left.text);
                Assert.AreEqual("1", right.text, "reliable GOAL totals immediately update the HUD");
                view.Draw(new PongPose { Score0 = 0, Score1 = 0 });
                Assert.AreEqual("1", right.text, "stale UDP STATE must not roll back the result");

                view.HideResult();
                view.DrawInitial();
                Assert.AreEqual("0", left.text);
                Assert.AreEqual("0", right.text, "rematch releases the final-score latch");
                view.Draw(new PongPose { Score0 = 1, Score1 = 0 });
                Assert.AreEqual("1", left.text);
                Assert.AreEqual("0", right.text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(uiObject);
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void MiniGraphsUseLiveSeriesAndMissingValuesStayAbsent()
        {
            var cameraObject = new GameObject("MetricTestCamera", typeof(Camera));
            var uiObject = new GameObject("MetricTestUi", typeof(RectTransform), typeof(Canvas));
            uiObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            try
            {
                var metrics = new LabMetrics();
                var view = new PongView(cameraObject.GetComponent<Camera>(), (RectTransform)uiObject.transform, "Relay Pong", () => { }, () => { });
                view.SetVisible(true);
                view.RefreshMetrics(metrics, 1);
                Transform design = uiObject.transform.Find("PongHud/Design1280/Match");
                Assert.AreEqual("—", design.Find("RTTValue").GetComponent<Text>().text);
                Assert.AreEqual("—", design.Find("Input Response TimeValue").GetComponent<Text>().text);
                metrics.Rtt.Add(1, 24);
                metrics.Response.Add(1, 118);
                metrics.Interarrival.Add(1, 33);
                metrics.Queue.Add(1, 2);
                view.RefreshMetrics(metrics, 1.2);
                Assert.AreEqual("24 ms", design.Find("RTTValue").GetComponent<Text>().text);
                Assert.AreEqual("118 ms", design.Find("Input Response TimeValue").GetComponent<Text>().text);
                Assert.AreEqual("33 ms", design.Find("State InterarrivalValue").GetComponent<Text>().text);
                Assert.AreEqual("2", design.Find("Input QueueValue").GetComponent<Text>().text);
                view.RefreshMetrics(metrics, 12);
                Assert.AreEqual("—", design.Find("RTTValue").GetComponent<Text>().text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(uiObject);
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void CustomFieldBoundsMatchServerCollisionArea()
        {
            var camera = new GameObject("CustomCamera", typeof(Camera));
            var root = new GameObject("CustomUi", typeof(RectTransform));
            try
            {
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, "Relay Pong", () => { }, () => { });
                view.Setup(new PongSettings { field_w = 1600, field_h = 600 }, 0);
                view.DrawInitial();
                Transform design = root.transform.Find("PongHud/Design1280/Match");
                var field = (RectTransform)design.Find("PongField");
                Assert.AreEqual(new Vector2(640, 240), field.rect.size);
                Assert.AreEqual(new Vector2(320, -248), field.anchoredPosition);
                var ball = (RectTransform)field.Find("Ball");
                Assert.Less(Vector2.Distance(new Vector2(320, -120), ball.anchoredPosition), .0001f);
                var border = (RectTransform)field.Find("Border");
                Assert.AreEqual(field.rect.size, border.rect.size, "the border is drawn on the field's own edge");
                foreach (RectTransform dash in field)
                    if (dash.name == "CenterDash" && dash.gameObject.activeSelf)
                        Assert.LessOrEqual(-dash.anchoredPosition.y + dash.rect.height, 240);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(camera);
            }
        }

        [Test]
        public void Breakdown_SplitsResponseIntoServerNetworkClientAndVisible()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "UDP");
            metrics.State(St(1, 3, 70_000, 250), .193, .198, "UDP");
            Assert.IsTrue(metrics.HasBreakdown);
            ResponseBreakdown b = metrics.LastBreakdown;
            Assert.AreEqual(1u, b.Seq);
            Assert.AreEqual(93, b.ResponseMs, 1e-6);
            Assert.AreEqual(70, b.ServerMs, 1e-9, "input_wait_us / 1000");
            Assert.AreEqual(23, b.NetworkMs, 1e-6, "response − server");
            Assert.AreEqual(5, b.ClientMs, 1e-6, "arrival → handled on the main thread");
            Assert.AreEqual(198, b.VisibleMs, 1e-6, "response + client + interpolation delay");
            Assert.AreEqual(2, b.QueueTicks, "(70000 − 250) / 33333 → 2 missed ticks");
            Assert.AreEqual(66.666667, b.QueueMs, 1e-5);
            Assert.AreEqual(3.333333, b.AlignMs, 1e-5);
            Assert.AreEqual(b.ServerMs, b.AlignMs + b.QueueMs, 1e-9, "Server = Align + Queue");
        }

        [Test]
        public void Breakdown_ServerWaitSplitsAtTickBoundaries()
        {
            const double tick30 = 1e6 / 30;
            // wait < tick_late: 큐에서 놓친 진행이 없다. 전부 Align.
            var early = new ResponseBreakdown(1, 50, 300, 500, tick30, double.NaN, 100);
            Assert.AreEqual(0, early.QueueTicks);
            Assert.AreEqual(0, early.QueueMs, 1e-9);
            Assert.AreEqual(.3, early.AlignMs, 1e-9);
            // 정확히 1진행 + late: 1진행을 놓쳤다.
            var exact = new ResponseBreakdown(1, 50, 20_000 + 700, 700, 1e6 / 50, double.NaN, 100);
            Assert.AreEqual(1, exact.QueueTicks);
            Assert.AreEqual(20, exact.QueueMs, 1e-9);
            Assert.AreEqual(.7, exact.AlignMs, 1e-9);
            var justUnder = new ResponseBreakdown(1, 50, 19_999 + 700, 700, 1e6 / 50, double.NaN, 100);
            Assert.AreEqual(0, justUnder.QueueTicks);
            Assert.AreEqual(1, ResponseBreakdown.QueueTicksOf(33_334, 0, tick30), "30 Hz: 33334 µs ≥ 1 tick");
            Assert.AreEqual(0, ResponseBreakdown.QueueTicksOf(33_333, 0, tick30), "30 Hz: 33333 µs < 1 tick");
            Assert.AreEqual(2, ResponseBreakdown.QueueTicksOf(40_000 + 66_667, 40_000, tick30), "late tick: lateness stays in Align");
            var unknown = new ResponseBreakdown(1, 50, 20_000, 0, double.NaN, double.NaN, 100);
            Assert.AreEqual(-1, unknown.QueueTicks);
            Assert.IsTrue(double.IsNaN(unknown.AlignMs) && double.IsNaN(unknown.QueueMs), "no tick rate → unknown, not 0");
        }

        [Test]
        public void Coverage_IsSamplesOverSentInputs()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            Assert.IsTrue(double.IsNaN(metrics.ResponseCoverage), "nothing sent → unknown");
            for (uint seq = 1; seq <= 4; seq++) metrics.InputGenerated(seq, seq * .01, "UDP");
            metrics.State(St(2), .1, .1, "UDP"); // seq 1 was skipped: sampled here too
            metrics.State(St(3), .12, .12, "UDP");
            Assert.AreEqual(2, metrics.AckSamples);
            Assert.AreEqual(3, metrics.CumSamples);
            Assert.AreEqual(.75, metrics.ResponseCoverage, 1e-9);
        }

        [Test]
        public void Breakdown_ClientIsMeasuredFrameWaitAndNeedsNoRtt()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "UDP");
            metrics.Ping(500, .12, "UDP"); // an unrelated RTT sample must not leak into the split
            metrics.State(St(1, 3, 40_000), .2, .216, "UDP");
            ResponseBreakdown b = metrics.LastBreakdown;
            Assert.AreEqual(100, b.ResponseMs, 1e-6, "ends at arrival, not at the frame that handled it");
            Assert.AreEqual(100, metrics.Response.Latest, 1e-6);
            Assert.AreEqual(40, b.ServerMs, 1e-9);
            Assert.AreEqual(60, b.NetworkMs, 1e-6);
            Assert.AreEqual(16, b.ClientMs, 1e-6);
            Assert.AreEqual(216, b.VisibleMs, 1e-6);

            // 도착 시각을 모르면 처리 시각으로 잰다: Client 0.
            metrics.InputGenerated(2, .3, "UDP");
            metrics.State(St(2, 6, 40_000), double.NaN, .4, "UDP");
            Assert.AreEqual(100, metrics.LastBreakdown.ResponseMs, 1e-6);
            Assert.AreEqual(0, metrics.LastBreakdown.ClientMs, 1e-9);
            Assert.AreEqual(200, metrics.Interarrival.Latest, 1e-6, "interarrival is between arrivals, not between handling frames");
        }

        [Test]
        public void Breakdown_RepeatedAckIsNotResampled()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "TCP");
            metrics.State(St(1, 3, 30_000), .2, .2, "TCP");
            metrics.State(St(1, 4, 30_000), .233, .233, "TCP");
            Assert.AreEqual(1, metrics.AckSamples);
            Assert.AreEqual(100, metrics.LastBreakdown.ResponseMs, 1e-6, "first advancing ack only");
            string csv = Csv(metrics);
            Assert.AreEqual(1, Count(csv, ",server_wait_ms,"));
            Assert.AreEqual(2, Count(csv, ",tick_late_ms,"), "tick lateness is per STATE");
        }

        [Test]
        public void Csv_DecompositionRowsCarryRealValuesAndPingCarriesItsPath()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 1, 100, 30);
            metrics.RoomTransport = "UDP";
            metrics.Ping(12, .05, "UDP");
            metrics.InputGenerated(1, .1, "UDP");
            metrics.State(St(1, 3, 70_000, 1_500), .2, .2, "UDP");
            metrics.Feedback(new PongFeedback { Tick = 15, QueueDepth = 1, WindowTicks = 15, QueueDepthSum = 21, QueueDepthMax = 3 }, .3);
            metrics.Feedback(new PongFeedback { Tick = 30, WindowTicks = 0 }, .4);
            string[] lines = Csv(metrics).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines) Assert.AreEqual(28, line.Split(',').Length);
            string[] ping = Row(lines, "ping_rtt_ms", 0);
            Assert.AreEqual("UDP", ping[2], "ping row carries the path its PONG took");
            Assert.AreEqual("12.000000", ping[11]);
            Assert.AreEqual("1.500000", Row(lines, "tick_late_ms", 0)[11]);
            Assert.AreEqual("100.000000", Row(lines, "input_response_ms", 0)[11]);
            string[] wait = Row(lines, "server_wait_ms", 0);
            Assert.AreEqual("1", wait[10]);
            Assert.AreEqual("70.000000", wait[11]);
            Assert.AreEqual("1", wait[12], "seq of the acked input");
            Assert.AreEqual("3.333333", Row(lines, "server_align_ms", 0)[11]);
            Assert.AreEqual("66.666667", Row(lines, "server_queue_ms", 0)[11]);
            Assert.AreEqual("30.000000", Row(lines, "network_ms", 0)[11]);
            Assert.AreEqual("0.000000", Row(lines, "client_wait_ms", 0)[11]);
            Assert.AreEqual("100.000000", Row(lines, "input_response_cum_ms", 0)[11]);
            Assert.AreEqual("200.000000", Row(lines, "visible_ms", 0)[11]);
            string[] mean = Row(lines, "queue_window_mean", 0);
            Assert.AreEqual("TCP", mean[2], "queue feedback always arrives over TCP");
            Assert.AreEqual("UDP", mean[27], "but the row still belongs to the UDP room");
            Assert.AreEqual("1.400000", mean[11]);
            Assert.AreEqual("3.000000", Row(lines, "queue_window_max", 0)[11]);
            string[] emptyMean = Row(lines, "queue_window_mean", 1);
            Assert.AreEqual("0", emptyMean[10], "empty window: no mean");
            Assert.AreEqual("", emptyMean[11]);
            Assert.AreEqual("", Row(lines, "queue_window_max", 1)[11]);
        }

        [Test]
        public void InterpolationStep_MovesOneTickAndStaysInsideZeroToMax()
        {
            const double tick = 1.0 / 30;
            Assert.AreEqual(2 * tick, GameManager.SteppedInterpolation(.1f, -1, tick), 1e-6, "100 ms is 3 ticks → 2 ticks");
            Assert.AreEqual(4 * tick, GameManager.SteppedInterpolation(.1f, 1, tick), 1e-6);
            Assert.AreEqual(0, GameManager.SteppedInterpolation((float)tick, -1, tick), 1e-9);
            Assert.AreEqual(0, GameManager.SteppedInterpolation(0f, -1, tick), 1e-9, "never negative");
            Assert.AreEqual(.3, GameManager.SteppedInterpolation(.3f, 1, tick), 1e-6, "capped at the Inspector range");
            Assert.AreEqual(8 * tick, GameManager.SteppedInterpolation(.3f, -1, tick), 1e-6, "steps back down from the cap");
            Assert.AreEqual(2 * tick, GameManager.SteppedInterpolation(.05f, 0, tick), 1e-6, "an off-grid -interpMs value snaps to the nearest tick");
        }

        [Test]
        public void MetricsOpen_ShrinksFieldToTheLeftAndHidesSideMeters()
        {
            var camera = new GameObject("MetricsOpenCamera", typeof(Camera));
            var root = new GameObject("MetricsOpenUi", typeof(RectTransform));
            try
            {
                var view = new PongView(camera.GetComponent<Camera>(), (RectTransform)root.transform, "Relay Pong", () => { }, () => { });
                view.Setup(new PongSettings(), 0);
                Transform match = root.transform.Find("PongHud/Design1280/Match");
                var field = (RectTransform)match.Find("PongField");
                view.SetMetricsOpen(true);
                view.DrawInitial();
                // 0.72배(576 / 800)는 float로 딱 떨어지지 않는다. 허용오차로 비교한다.
                Assert.Less(Vector2.Distance(new Vector2(576, 432), field.rect.size), .001f);
                Assert.Less(Vector2.Distance(new Vector2(64, -152), field.anchoredPosition), .001f);
                Assert.Less(Vector2.Distance(new Vector2(288, -216), ((RectTransform)field.Find("Ball")).anchoredPosition), .001f);
                Assert.IsFalse(match.Find("Side").gameObject.activeSelf, "side meters make room for the card");
                Assert.AreEqual("닫기", match.Find("MetricsButton/Label").GetComponent<Text>().text);
                foreach (RectTransform dash in field)
                    if (dash.name == "CenterDash" && dash.gameObject.activeSelf)
                        Assert.LessOrEqual(-dash.anchoredPosition.y + dash.rect.height, 432.001f);
                view.SetMetricsOpen(false);
                Assert.Less(Vector2.Distance(new Vector2(640, 480), field.rect.size), .001f);
                Assert.Less(Vector2.Distance(new Vector2(320, -128), field.anchoredPosition), .001f);
                Assert.IsTrue(match.Find("Side").gameObject.activeSelf);
                Assert.AreEqual("Metrics", match.Find("MetricsButton/Label").GetComponent<Text>().text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(camera);
            }
        }

        [Test]
        public void GraphScale_PicksSmallestStepWithTenPercentHeadroom()
        {
            Assert.AreEqual(25, GraphScale.Top(0, GraphScale.Milliseconds), "no samples: the smallest step");
            Assert.AreEqual(25, GraphScale.Top(22, GraphScale.Milliseconds), "22 × 1.1 = 24.2 fits 25");
            Assert.AreEqual(50, GraphScale.Top(23, GraphScale.Milliseconds), "23 × 1.1 = 25.3 does not fit 25");
            Assert.AreEqual(50, GraphScale.Top(30, GraphScale.Milliseconds), "an RTT of 30 uses 60% of the height, not 6%");
            Assert.AreEqual(200, GraphScale.Top(118, GraphScale.Response));
            Assert.AreEqual(500, GraphScale.Top(412, GraphScale.Response));
            Assert.AreEqual(4, GraphScale.Top(3, GraphScale.Queue));
            Assert.AreEqual(8, GraphScale.Top(4, GraphScale.Queue), "a full queue of 4 needs headroom too");
            Assert.AreEqual(1000, GraphScale.Top(600, GraphScale.Milliseconds), "beyond the list the last step doubles");
            Assert.AreEqual(2000, GraphScale.Top(1500, GraphScale.Response));
        }

        [Test]
        public void GraphScale_PeakIsTheWindowMaximumAndSpikeNeedsTwiceTheMean()
        {
            var series = new MetricSeries();
            Assert.IsFalse(GraphScale.Peak(series, 10, out _, out _, out _), "no samples: no peak");
            for (int i = 0; i < 9; i++) series.Add(1 + i, 100);
            series.Add(10, 412);
            Assert.IsTrue(GraphScale.Peak(series, 10.5, out MetricSeries.Point peak, out double mean, out int count));
            Assert.AreEqual(412, peak.Value);
            Assert.AreEqual(10, peak.Time);
            Assert.AreEqual(10, count);
            Assert.AreEqual(131.2, mean, 1e-9);
            Assert.IsTrue(GraphScale.IsSpike(peak.Value, mean, count));
            Assert.IsFalse(GraphScale.IsSpike(150, 100, 10), "ordinary variation is not marked");
            Assert.IsFalse(GraphScale.IsSpike(412, 131, 4), "too few samples to call anything a spike");
            Assert.IsTrue(GraphScale.Peak(series, 12, out _, out _, out count));
            Assert.AreEqual(9, count, "the sample at 1 s left the 10 s window");
            Assert.IsTrue(GraphScale.Peak(series, 9.5, out peak, out _, out _));
            Assert.AreEqual(100, peak.Value, "a sample after 'now' is not drawn yet");
        }

        [Test]
        public void ResponseBar_SegmentsFollowTheBreakdownAndResponseMarkEndsNetwork()
        {
            var metrics = new LabMetrics();
            metrics.Reset(0, 0, 100, 30);
            metrics.InputGenerated(1, .1, "UDP");
            metrics.State(St(1, 3, 70_000, 250), .193, .198, "UDP"); // Response 93 = Server 70 + Network 23, Client 5, Visible 198
            ResponseBar bar = ResponseBar.Layout(metrics.LastBreakdown, 432);
            Assert.AreEqual(432, bar.Total, 1e-3, "the whole bar is Visible");
            Assert.AreEqual(70 / 198.0 * 432, bar.Server, 1e-3);
            Assert.AreEqual(23 / 198.0 * 432, bar.Network, 1e-3);
            Assert.AreEqual(5 / 198.0 * 432, bar.Client, 1e-3);
            Assert.AreEqual(100 / 198.0 * 432, bar.Interpolation, 1e-3);
            Assert.AreEqual(93 / 198.0 * 432, bar.ResponseX, 1e-3, "Response = Server + Network");

            // 서버 대기가 응답보다 길게 잡혔거나(음수 Network) 모르는 값(NaN)은 폭을 갖지 않는다.
            var odd = new ResponseBreakdown(1, 20, 30_000, 0, 1e6 / 30, double.NaN, 100);
            ResponseBar clipped = ResponseBar.Layout(odd, 100);
            Assert.AreEqual(100, clipped.Server, 1e-3);
            Assert.AreEqual(0, clipped.Network + clipped.Client + clipped.Interpolation, 1e-6);
            Assert.AreEqual(0, ResponseBar.Layout(default, 432).Total, "no breakdown: nothing to draw");
        }

        private static PongState St(uint ack, uint tick = 0, uint inputWaitUs = 0, uint tickLateUs = 0) =>
            new PongState { LastInputSeq = ack, Tick = tick, InputWaitUs = inputWaitUs, TickLateUs = tickLateUs };

        private static string Csv(LabMetrics metrics)
        {
            var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            metrics.WriteCsv(text, new NetworkSimulationSettings(0, 0, 0, 1));
            return text.ToString();
        }

        private static int Count(string text, string part)
        {
            int n = 0;
            for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) n++;
            return n;
        }

        /// <summary>metric 열이 kind인 행 중 index번째(0부터).</summary>
        private static string[] Row(string[] lines, string kind, int index)
        {
            foreach (string line in lines)
            {
                string[] cells = line.Split(',');
                if (cells[9] == kind && index-- == 0) return cells;
            }
            Assert.Fail("no CSV row " + kind);
            return null;
        }

        private static List<int> Drain(SimulatedFrameQueue<int> q, double now)
        {
            var list = new List<int>();
            while (q.TryDequeue(now, out int value)) list.Add(value);
            return list;
        }
    }
}
